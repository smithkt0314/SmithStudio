using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    internal sealed class HcaKeyFinderDialog : Form
    {
        private readonly AudioInput input;
        private readonly int track;
        private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, AccessibleName = "HCA key candidates" };
        private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 76, Padding = new Padding(10), AutoEllipsis = true };
        private readonly Button apply = new() { Text = "Apply to this track", AutoSize = true, Enabled = false };
        private readonly Button deep = new() { Text = "Deep recovery", AutoSize = true };
        private readonly Button cancel = new() { Text = "Cancel scan", AutoSize = true };
        private readonly ProgressBar progress = new() { Dock = DockStyle.Bottom, Height = 5, Style = ProgressBarStyle.Marquee };
        private CancellationTokenSource scan;
        private bool closeRequested;
        public ulong? SelectedKey { get; private set; }
        public HcaKeyFinderDialog(AudioInput source, int track, string name)
        {
            input = source; this.track = track;
            Text = "Find HCA key"; StartPosition = FormStartPosition.CenterParent; Size = new Size(1120, 620); MinimumSize = new Size(780, 420);
            list.Columns.Add("Key (hex)", 175); list.Columns.Add("Decode score ↓", 110); list.Columns.Add("Track validation", 220);
            list.Columns.Add("Method", 160); list.Columns.Add("Game / recovery details", 380);
            var copy = new Button { Text = "Copy key", AutoSize = true };
            var close = new Button { Text = "Close", AutoSize = true };
            var title = StudioUi.Label($"HCA KEY FINDER · Track {track} · {name}", true);
            var top = StudioUi.Stack(DockStyle.Top, StudioUi.Row(title), StudioUi.Row(apply, copy, deep, cancel, close));
            Controls.Add(list); Controls.Add(status); Controls.Add(progress); Controls.Add(top); StudioUi.Apply(this);
            list.SelectedIndexChanged += (_, _) => apply.Enabled = scan == null && Candidate?.CanApply == true;
            apply.Click += (_, _) => { if (scan == null && Candidate?.CanApply == true) { SelectedKey = Candidate.Key; DialogResult = DialogResult.OK; Close(); } };
            copy.Click += (_, _) => { if (Candidate != null) { try { Clipboard.SetText(Candidate.Key.ToString("X16")); } catch (ExternalException) { status.Text = "Clipboard busy. Try again."; } } };
            deep.Click += async (_, _) => await ScanAsync(true);
            cancel.Click += (_, _) => { scan?.Cancel(); status.Text = "검사를 취소하는 중…"; };
            close.Click += (_, _) => Close();
            FormClosing += (_, e) => { if (scan != null) { closeRequested = true; scan.Cancel(); e.Cancel = true; } };
            Shown += async (_, _) => await ScanAsync(false);
        }
        private HcaKeyFinder.Candidate Candidate => list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as HcaKeyFinder.Candidate;
        private async Task ScanAsync(bool forceDeep)
        {
            if (scan != null) return;
            var cancellation = scan = new CancellationTokenSource();
            apply.Enabled = deep.Enabled = false; cancel.Enabled = true; progress.Visible = true; list.Items.Clear();
            var updates = new Progress<string>(text => { if (!cancellation.IsCancellationRequested && !IsDisposed) status.Text = text; });
            try
            {
                var result = await Task.Run(() => HcaKeyFinder.Find(input.Path, track, updates, cancellation.Token, forceDeep), cancellation.Token);
                foreach (var key in result.Candidates)
                {
                    string details = key.Game + (key.RecoveryScore.HasValue ? $" · recovery score {key.RecoveryScore:0.###}, unresolved bits {key.UnknownBits}" : "");
                    list.Items.Add(new ListViewItem(new[] { key.Key.ToString("X16"), key.DecodeScore > 0 ? key.DecodeScore.ToString() : key.DecodeScore == 0 ? "Inconclusive" : "Failed",
                        key.Validation, key.Origin, details }) { Tag = key });
                }
                status.Text = $"AWB subkey: 0x{result.Subkey:X4} · {result.TracksTested} tracks tested\r\n" + result.Message;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { status.Text = "키 검사를 취소했습니다."; }
            catch (Exception error) { status.Text = error.Message; Logger.Error("HCA key finder: " + error); }
            finally
            {
                scan = null; cancellation.Dispose(); progress.Visible = false; cancel.Enabled = false; deep.Enabled = true;
                if (list.Items.Count > 0) list.Items[0].Selected = true;
                apply.Enabled = Candidate?.CanApply == true;
                if (closeRequested) Close();
            }
        }
    }
}
