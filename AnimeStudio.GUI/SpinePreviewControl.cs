using OpenTK.GLControl;
using OpenTK.Windowing.Common;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    internal sealed class SpinePreviewControl : UserControl
    {
        private readonly GLControl canvas = new(new GLControlSettings { API = ContextAPI.OpenGL, APIVersion = new Version(3, 3), Profile = ContextProfile.Core }) { Dock = DockStyle.Fill };
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 16 };
        private readonly Stopwatch clock = new();
        private readonly Button play = new() { Text = "Pause", AutoSize = true };
        private readonly Button stop = new() { Text = "Stop", AutoSize = true };
        private readonly Button fit = new() { Text = "Fit (F)", AutoSize = true };
        private readonly CheckBox loop = new() { Text = "Loop", Checked = true, AutoSize = true };
        private readonly ComboBox animations = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
        private readonly ComboBox skins = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
        private readonly ComboBox scenes = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240 };
        private readonly NumericUpDown speed = new() { Minimum = .1m, Maximum = 4, DecimalPlaces = 1, Increment = .1m, Value = 1, Width = 55 };
        private readonly TrackBar seek = new() { Minimum = 0, Maximum = 10000, SmallChange = 100, LargeChange = 500, TickStyle = TickStyle.None, Width = 210, Height = 28 };
        private readonly Label time = new() { AutoSize = true, Text = "0.00 / 0.00 s" };
        private readonly Label caption = new() { Dock = DockStyle.Top, Height = 54, AutoEllipsis = true, Padding = new Padding(12, 9, 12, 4) };
        private SpinePreviewPlayer player;
        private SpinePreviewRenderer renderer;
        private bool loading, playing, scrubbing, failed;
        private float centerX, centerY, basePixels = 1, zoom = 1;
        private Point? drag;
        public event Action<string> PreviewError;

        public SpinePreviewControl()
        {
            Dock = DockStyle.Fill; Visible = false;
            var fields = new TableLayoutPanel { Dock = DockStyle.Top, Height = 77, ColumnCount = 4, RowCount = 2,
                Padding = new Padding(12, 4, 10, 0) };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 75));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 45));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 35)); fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            fields.Controls.Add(StudioUi.Label("Scene"), 0, 0); fields.Controls.Add(scenes, 1, 0); fields.SetColumnSpan(scenes, 3);
            fields.Controls.Add(StudioUi.Label("Animation"), 0, 1); fields.Controls.Add(animations, 1, 1);
            fields.Controls.Add(StudioUi.Label("Skin"), 2, 1); fields.Controls.Add(skins, 3, 1);
            scenes.Dock = animations.Dock = skins.Dock = DockStyle.Fill;
            scenes.DropDownWidth = animations.DropDownWidth = 440;
            var transport = StudioUi.Row(play, stop, loop, StudioUi.Label("Speed"), speed, fit);
            var timeline = new TableLayoutPanel { Dock = DockStyle.Top, Height = 39, ColumnCount = 2, RowCount = 1, Padding = new Padding(8, 3, 12, 0) };
            timeline.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            timeline.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125));
            timeline.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            seek.Dock = DockStyle.Fill; seek.AutoSize = false;
            time.AutoSize = false; time.Dock = DockStyle.Fill; time.TextAlign = ContentAlignment.MiddleRight;
            time.Margin = Padding.Empty;
            timeline.Controls.Add(seek, 0, 0); timeline.Controls.Add(time, 1, 0);
            var hint = new Label { Text = "Wheel: zoom   ·   Drag: pan   ·   F: fit", Dock = DockStyle.Top,
                Height = 25, Padding = new Padding(12, 2, 12, 0) };
            var controls = StudioUi.Stack(DockStyle.Bottom, fields, transport, timeline, hint);
            VisibleChanged += (_, _) => { if (Visible) controls.PerformLayout(); };
            Controls.Add(canvas); Controls.Add(controls); Controls.Add(caption);
            canvas.Paint += (_, _) => PaintFrame();
            canvas.Resize += (_, _) => { FitView(); canvas.Invalidate(); };
            canvas.MouseDown += (_, e) => { canvas.Focus(); if (e.Button is MouseButtons.Left or MouseButtons.Middle) { drag = e.Location; canvas.Capture = true; } };
            canvas.MouseUp += (_, _) => { drag = null; canvas.Capture = false; };
            canvas.MouseCaptureChanged += (_, _) => { if (!canvas.Capture) drag = null; };
            canvas.MouseMove += (_, e) =>
            {
                if (drag is not { } previous) return;
                var scale = Math.Max(.00001f, basePixels * zoom);
                centerX -= (e.X - previous.X) / scale; centerY += (e.Y - previous.Y) / scale;
                drag = e.Location; canvas.Invalidate();
            };
            canvas.MouseWheel += (_, e) => { zoom = Math.Clamp(zoom * MathF.Exp(e.Delta / 120f * .15f), .02f, 100); canvas.Invalidate(); };
            canvas.KeyDown += (_, e) => { if (e.KeyCode == Keys.F) { FitView(); canvas.Invalidate(); e.Handled = true; } };
            play.Click += (_, _) => { playing = !playing; clock.Restart(); UpdateControls(); };
            stop.Click += (_, _) => { playing = false; player?.Seek(0); UpdateControls(); canvas.Invalidate(); };
            fit.Click += (_, _) => { FitView(); canvas.Invalidate(); };
            loop.CheckedChanged += (_, _) => { if (player != null) player.Loop = loop.Checked; };
            animations.SelectedIndexChanged += (_, _) =>
            {
                if (loading || player == null) return;
                TryPose(() => { player.SetAnimation(animations.SelectedIndex > 0 ? animations.Text : null); player.Loop = loop.Checked; playing = player.AnimationName != null; clock.Restart(); FitView(); });
            };
            skins.SelectedIndexChanged += (_, _) => { if (!loading && player != null) TryPose(() => player.SetSkin(skins.Text)); };
            scenes.SelectedIndexChanged += (_, _) =>
            {
                if (loading || player == null || player.Asset.Scenes == null) return;
                TryPose(() => { player.SetScene(scenes.SelectedIndex); RefreshChoices(); playing = player.AnimationName != null; clock.Restart(); FitView(); });
            };
            seek.MouseDown += (_, _) => scrubbing = true;
            seek.MouseUp += (_, _) => { scrubbing = false; clock.Restart(); };
            seek.Scroll += (_, _) => { if (player != null) TryPose(() => player.Seek(seek.Value / 10000f * player.Duration)); };
            timer.Tick += (_, _) =>
            {
                var elapsed = Math.Min(.1, clock.Elapsed.TotalSeconds); clock.Restart();
                if (player == null || failed || !Visible || FindForm()?.WindowState == FormWindowState.Minimized || !playing || scrubbing) return;
                TryPose(() => player.Advance((float)elapsed * (float)speed.Value));
                if (player.Finished) playing = false;
                UpdateControls();
            };
        }
        internal void ApplyWorkspaceStyle()
        {
            StudioUi.Button(play, primary: true);
            caption.Font = StudioUi.Strong; caption.ForeColor = StudioUi.Text;
        }
        public void SetAsset(SpinePreviewAsset asset)
        {
            ClearAsset();
            try { player = new SpinePreviewPlayer(asset); }
            catch { asset.Dispose(); throw; }
            loading = true;
            try
            {
                scenes.Items.Clear(); scenes.Items.AddRange(asset.Scenes?.Select(s => s.Name).ToArray() ?? new[] { "Single skeleton" });
                scenes.SelectedIndex = 0; scenes.Enabled = asset.Scenes?.Length > 1;
            }
            finally { loading = false; }
            RefreshChoices();
            playing = player.AnimationName != null; failed = false;
            player.Loop = loop.Checked; Visible = true; BringToFront(); PerformLayout(); FitView();
            clock.Restart(); timer.Start(); UpdateControls(); canvas.Invalidate();
        }
        private void RefreshChoices()
        {
            loading = true;
            try
            {
                animations.Items.Clear(); animations.Items.Add("(Setup pose)"); animations.Items.AddRange(player.Animations);
                animations.SelectedIndex = player.AnimationName == null ? 0 : animations.Items.IndexOf(player.AnimationName);
                skins.Items.Clear(); skins.Items.AddRange(player.Skins);
                if (skins.Items.Count > 0) skins.SelectedIndex = Math.Max(0, skins.Items.IndexOf(player.SkinName ?? "default"));
                caption.Text = $"{player.Asset.Name}\nSpine {player.Asset.Version} · Reader {player.Asset.ReaderVersion ?? player.Asset.Version}   ·   {player.LayerCount} layers   ·   {player.BoneCount:N0} bones";
            }
            finally { loading = false; }
        }
        private void FitView()
        {
            if (player == null) return;
            var bounds = player.Bounds(); centerX = bounds.X + bounds.Width * .5f; centerY = bounds.Y + bounds.Height * .5f;
            basePixels = Math.Max(.001f, Math.Min(Math.Max(1, canvas.ClientSize.Width - 36) / bounds.Width, Math.Max(1, canvas.ClientSize.Height - 36) / bounds.Height));
            zoom = 1;
        }
        private void UpdateControls()
        {
            play.Text = playing ? "Pause" : "Play";
            play.Enabled = stop.Enabled = seek.Enabled = player?.Duration > 0;
            if (player == null) return;
            time.Text = $"{player.Seconds:F2} / {player.Duration:F2} s";
            if (!scrubbing) seek.Value = player.Duration <= 0 ? 0 : Math.Clamp((int)(player.Seconds / player.Duration * 10000), 0, 10000);
        }
        private void TryPose(Action action)
        {
            try { action(); UpdateControls(); canvas.Invalidate(); }
            catch (Exception e) { Failed(e); }
        }
        private void PaintFrame()
        {
            if (player == null || failed || !canvas.IsHandleCreated) return;
            try
            {
                canvas.MakeCurrent(); renderer ??= new SpinePreviewRenderer(player.Asset);
                renderer.Draw(player, Math.Max(1, canvas.Width), Math.Max(1, canvas.Height), centerX, centerY, basePixels * zoom);
                canvas.SwapBuffers();
            }
            catch (Exception e) { Failed(e); }
        }
        private void Failed(Exception error)
        {
            failed = true; playing = false; timer.Stop(); caption.Text = "Spine preview: " + error.Message;
            PreviewError?.Invoke(error.Message);
        }
        public void ClearAsset()
        {
            timer.Stop(); playing = false;
            if (renderer != null) { canvas.MakeCurrent(); renderer.Dispose(); renderer = null; }
            player?.Asset.Dispose(); player = null; Visible = false; failed = false;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { ClearAsset(); timer.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
