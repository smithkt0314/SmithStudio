using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    using Color = System.Drawing.Color;
    partial class MainForm
    {
        private FlowLayoutPanel workspaceActions;

        private void InitializeWorkspaceUi()
        {
            SuspendLayout();
            StudioUi.Apply(this);
            InitializeOptionsUi();
            InitializeAudioFormats();
            BackColor = splitContainer1.BackColor = StudioUi.Background;
            splitContainer1.BorderStyle = BorderStyle.None;
            splitContainer1.SplitterWidth = 5;
            splitContainer1.Panel1.Padding = new Padding(5, 0, 0, 5);
            splitContainer1.Panel2.Padding = new Padding(0, 0, 5, 5);
            splitContainer1.Panel1MinSize = 430;
            splitContainer1.Panel2MinSize = 430;
            splitContainer1.Panel1.BackColor = splitContainer1.Panel2.BackColor = StudioUi.Background;
            foreach (var tabs in new[] { tabControl1, tabControl2 })
            {
                tabs.Padding = new Point(10, 4);
                foreach (TabPage page in tabs.TabPages) { page.UseVisualStyleBackColor = false; page.BackColor = StudioUi.Surface; }
            }
            tabPage4.Text = "Preview"; tabPage5.Text = "Asset data";
            textPreviewBox.Font = classTextBox.Font = StudioUi.Monospace;
            previewPanel.BackColor = glControl.BackColor = StudioUi.Canvas;
            previewPanel.BackgroundImage = null;
            previewPanel.Paint += PaintPreviewEmptyState;
            previewPanel.Resize += (_, _) => previewPanel.Invalidate();
            progressBar1.Height = 4; progressbarPanel.Height = 8;
            statusStrip1.BackColor = StudioUi.Background;
            toolStripStatusLabel1.ForeColor = StudioUi.Muted;

            var folderButton = new System.Windows.Forms.Button { Text = "Open folder", AutoSize = true };
            var filesButton = new System.Windows.Forms.Button { Text = "Open files", AutoSize = true };
            var libraryButton = new System.Windows.Forms.Button { Text = "Animator Library", AutoSize = true };
            workspaceActions = StudioUi.Row(folderButton, filesButton, libraryButton);
            workspaceActions.WrapContents = false;
            workspaceActions.AutoSize = true;
            workspaceActions.Dock = DockStyle.None; workspaceActions.Anchor = AnchorStyles.Right;
            StudioUi.Apply(workspaceActions); StudioUi.Button(folderButton, primary: true);
            folderButton.Click += loadFolder_Click; filesButton.Click += loadFile_Click;
            libraryButton.Click += (_, _) => ShowAnimatorLibrary();
            // Mirror existing menu gating for both catalog operations and ordinary imports.
            menuStrip1.EnabledChanged += (_, _) => workspaceActions.Enabled = menuStrip1.Enabled;
            workspaceActions.Enabled = menuStrip1.Enabled;
            var brand = new Label { Text = "SmithStudio · Unity", Font = StudioUi.Strong, ForeColor = StudioUi.Text,
                AutoSize = true, Location = new Point(0, 0) };
            var subtitle = new Label { Text = "ASSET WORKSPACE", Font = StudioUi.Body, ForeColor = StudioUi.Muted,
                AutoSize = true, Location = new Point(1, 21) };
            var identity = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            identity.Controls.Add(brand); identity.Controls.Add(subtitle);
            var header = StudioUi.WorkspaceHeader(identity, workspaceActions);
            identity.BackColor = workspaceActions.BackColor = StudioUi.Background;
            Controls.Add(header); Controls.SetChildIndex(menuStrip1, Controls.Count - 1);
            InitializeLogPanel();
            CompactAnimationSettings();
            spinePreview.ApplyWorkspaceStyle();
            var work = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(1000, work.Width), Math.Min(640, work.Height));
            Size = new Size(Math.Min(1540, work.Width - 32), Math.Min(940, work.Height - 40));
            splitContainer1.SplitterDistance = Math.Clamp(splitContainer1.Width / 2, splitContainer1.Panel1MinSize,
                Math.Max(splitContainer1.Panel1MinSize, splitContainer1.Width - splitContainer1.SplitterWidth - splitContainer1.Panel2MinSize));
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Shown += (_, _) =>
            {
                // WinForms applies the initial DPI scale after the constructor. Clamp and
                // center afterwards so a mixed-DPI desktop never starts with buttons offscreen.
                var area = Screen.FromControl(this).WorkingArea;
                var scale = DeviceDpi / 96f;
                var paneMinimum = Math.Min((int)(430 * scale), Math.Max(160, (area.Width - 80) / 2));
                splitContainer1.Panel1MinSize = splitContainer1.Panel2MinSize = paneMinimum;
                MinimumSize = new Size(Math.Min((int)(1000 * scale), area.Width - 16), Math.Min((int)(640 * scale), area.Height - 16));
                Size = new Size(Math.Min((int)(1440 * scale), area.Width - 40), Math.Min((int)(900 * scale), area.Height - 48));
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
                splitContainer1.SplitterDistance = Math.Max(splitContainer1.Panel1MinSize,
                    Math.Min(splitContainer1.Width / 2, splitContainer1.Width - splitContainer1.Panel2MinSize - splitContainer1.SplitterWidth));
            };
            ResumeLayout(true);
        }

        private void CompactAnimationSettings()
        {
            // Keep playback visible; less-used rendering controls can be expanded on demand.
            var advanced = new FlowLayoutPanel { AutoSize = true, WrapContents = true,
                Margin = Padding.Empty, Padding = new Padding(0, 8, 0, 0), Visible = false, BackColor = StudioUi.Surface };
            foreach (var control in animationPanel.Controls.Cast<Control>().Skip(8).ToArray())
            {
                animationPanel.Controls.Remove(control); advanced.Controls.Add(control);
            }
            var toggle = new System.Windows.Forms.Button { Text = "Render settings  ▾", AutoSize = true };
            StudioUi.Button(toggle);
            toggle.Click += (_, _) => { advanced.Visible = !advanced.Visible; toggle.Text = advanced.Visible ? "Render settings  ▴" : "Render settings  ▾"; };
            animationPanel.Controls.Add(toggle); animationPanel.SetFlowBreak(toggle, true);
            animationPanel.Controls.Add(advanced); animationPanel.Padding = new Padding(10, 8, 10, 8);
            animationPanel.AutoSize = false;
            animationPanel.Layout += (_, _) =>
            {
                if (animationPanel.Width <= animationPanel.Padding.Horizontal) return;
                var height = animationPanel.GetPreferredSize(new Size(animationPanel.ClientSize.Width, 0)).Height;
                if (animationPanel.Height != height) animationPanel.Height = height;
            };
            void ResizeSettings()
            {
                var width = Math.Max(120, previewPanel.ClientSize.Width - 32);
                advanced.MaximumSize = new Size(width, 0);
                originalShaderStatus.MaximumSize = new Size(width - 8, 0);
            }
            previewPanel.SizeChanged += (_, _) => ResizeSettings(); ResizeSettings();
            animationCaption.Font = StudioUi.Strong; animationCaption.ForeColor = StudioUi.Text;
            StudioUi.Button(animationPlay, primary: true);
        }

        private void PaintPreviewEmptyState(object sender, PaintEventArgs e)
        {
            if (previewPanel.BackgroundImage != null || previewPanel.Controls.Cast<Control>().Any(c => c.Visible && c != assetInfoLabel)) return;
            var bounds = previewPanel.ClientRectangle;
            if (bounds.Width < 150 || bounds.Height < 150) return;
            var center = new Point(bounds.Width / 2, bounds.Height / 2 - 40);
            using var pen = new Pen(Color.FromArgb(95, 125, 174), 2);
            var points = new[] { new Point(center.X, center.Y - 22), new Point(center.X + 24, center.Y - 9),
                new Point(center.X + 24, center.Y + 18), new Point(center.X, center.Y + 31),
                new Point(center.X - 24, center.Y + 18), new Point(center.X - 24, center.Y - 9) };
            e.Graphics.DrawPolygon(pen, points);
            e.Graphics.DrawLine(pen, points[1], new Point(center.X, center.Y + 4));
            e.Graphics.DrawLine(pen, points[5], new Point(center.X, center.Y + 4));
            e.Graphics.DrawLine(pen, center.X, center.Y + 4, center.X, center.Y + 31);
            TextRenderer.DrawText(e.Graphics, "Select an asset to preview", StudioUi.Strong,
                new Rectangle(10, center.Y + 58, bounds.Width - 20, 28), Color.FromArgb(222, 230, 242),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, "Models · Textures · Animation · Spine", StudioUi.Body,
                new Rectangle(10, center.Y + 86, bounds.Width - 20, 24), Color.FromArgb(140, 156, 181),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
