using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    internal sealed class UnityCNRecoverDialog : Form
    {
        private readonly TextBox bundleBox = new() { Dock = DockStyle.Fill, PlaceholderText = "UnityCN encrypted UnityFS bundle", AccessibleName = "Bundle file" };
        private readonly TextBox metadataBox = new() { Dock = DockStyle.Fill, PlaceholderText = "global-metadata.dat from the same game", AccessibleName = "global-metadata.dat" };
        private readonly CheckBox rawKeys = new() { Text = "Also test raw 16-byte keys (-r, slower)", AutoSize = true, AccessibleName = "Raw 16-byte key mode" };
        private readonly Button browseBundle = new() { Text = "Browse…", AutoSize = true };
        private readonly Button browseMetadata = new() { Text = "Browse…", AutoSize = true };
        private readonly Button recover = new() { Text = "Recover key", AutoSize = true };
        private readonly Button cancelScan = new() { Text = "Cancel scan", AutoSize = true, Enabled = false };
        private readonly Button useKey = new() { Text = "Add to key list", AutoSize = true, Enabled = false };
        private readonly Button close = new() { Text = "Close", AutoSize = true };
        private readonly Label status = new() { Dock = DockStyle.Fill, AutoSize = false, Height = 46, Text = "Select a UnityCN bundle file and the game's global-metadata.dat.", AccessibleName = "Recovery status" };
        private readonly TextBox result = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = StudioUi.Monospace, AccessibleName = "Recovery result" };
        private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Height = 4, Style = ProgressBarStyle.Marquee, Visible = false };
        private CancellationTokenSource scan;
        private bool closeRequested;

        public UnityCNKeyRecoveryResult Recovered { get; private set; }
        public string SuggestedName { get; private set; } = "";

        public UnityCNRecoverDialog()
        {
            Text = "Recover UnityCN key";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(760, 620);
            MinimumSize = new Size(620, 520);
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            var title = new Label
            {
                Text = "UNITYCN KEY RECOVERY", Font = StudioUi.Title, ForeColor = StudioUi.Text,
                AutoSize = true, Margin = new Padding(0, 0, 0, 4)
            };
            var description = new Label
            {
                Text = "Finds the 16-byte UnityCN key by testing candidate keys from the game's global-metadata.dat against the encrypted bundle header. Files are only read, never modified.",
                AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10)
            };

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, BackColor = StudioUi.Surface,
                Margin = new Padding(0, 6, 0, 0)
            };
            actions.Controls.AddRange(new Control[] { recover, cancelScan, useKey, close });

            var main = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9,
                Padding = new Padding(14, 12, 14, 12), BackColor = StudioUi.Surface
            };
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int index = 0; index < 9; index++)
                main.RowStyles.Add(new RowStyle(index == 7 ? SizeType.Percent : SizeType.AutoSize, index == 7 ? 100F : 0F));
            main.Controls.Add(title, 0, 0);
            main.Controls.Add(description, 0, 1);
            main.Controls.Add(FileRow("Bundle file", bundleBox, browseBundle), 0, 2);
            main.Controls.Add(FileRow("global-metadata.dat", metadataBox, browseMetadata), 0, 3);
            main.Controls.Add(rawKeys, 0, 4);
            main.Controls.Add(actions, 0, 5);
            main.Controls.Add(status, 0, 6);
            main.Controls.Add(result, 0, 7);
            main.Controls.Add(progress, 0, 8);
            Controls.Add(main);

            StudioUi.Apply(this);
            StudioUi.Button(recover, true);
            title.ForeColor = StudioUi.Text;
            result.MinimumSize = new Size(0, 120);

            AcceptButton = recover;
            CancelButton = close;
            browseBundle.Click += (_, _) => Browse(bundleBox, "Select UnityCN bundle file",
                "Unity bundles (*.bundle;*.bundlefile;*.ab)|*.bundle;*.bundlefile;*.ab|All files (*.*)|*.*");
            browseMetadata.Click += (_, _) => Browse(metadataBox, "Select global-metadata.dat",
                "IL2CPP metadata (global-metadata.dat;*.dat)|global-metadata.dat;*.dat|All files (*.*)|*.*");
            recover.Click += async (_, _) => await RecoverAsync();
            cancelScan.Click += (_, _) => { scan?.Cancel(); status.Text = "Cancelling the key search…"; };
            useKey.Click += (_, _) =>
            {
                if (Recovered?.Found != true) return;
                SuggestedName = Path.GetFileNameWithoutExtension(bundleBox.Text.Trim());
                DialogResult = DialogResult.OK;
                Close();
            };
            close.Click += (_, _) => Close();
            FormClosing += (_, e) =>
            {
                if (scan == null) return;
                closeRequested = true;
                scan.Cancel();
                e.Cancel = true;
            };
        }

        private static TableLayoutPanel FileRow(string labelText, TextBox box, Button browse)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var label = StudioUi.Label(labelText);
            label.Margin = new Padding(0, 6, 10, 6);
            browse.Margin = new Padding(8, 0, 0, 0);
            row.Controls.Add(label, 0, 0);
            row.Controls.Add(box, 1, 0);
            row.Controls.Add(browse, 2, 0);
            return row;
        }

        private void Browse(TextBox target, string title, string filter)
        {
            using var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
            var current = target.Text.Trim();
            if (current.Length > 0)
            {
                var directory = Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory)) dialog.InitialDirectory = directory;
                if (File.Exists(current)) dialog.FileName = Path.GetFileName(current);
            }
            if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.FileName;
        }

        private async Task RecoverAsync()
        {
            if (scan != null) return;
            var bundlePath = bundleBox.Text.Trim();
            var metadataPath = metadataBox.Text.Trim();
            if (bundlePath.Length == 0 || !File.Exists(bundlePath)) { status.Text = "Select the UnityCN bundle file first."; return; }
            if (metadataPath.Length == 0 || !File.Exists(metadataPath)) { status.Text = "Select global-metadata.dat first."; return; }

            var cancellation = scan = new CancellationTokenSource();
            Recovered = null;
            useKey.Enabled = false;
            recover.Enabled = false;
            cancelScan.Enabled = true;
            browseBundle.Enabled = browseMetadata.Enabled = rawKeys.Enabled = false;
            bundleBox.Enabled = metadataBox.Enabled = false;
            progress.Visible = true;
            result.Text = "";
            status.Text = "Recovering the UnityCN key…";
            var updates = new Progress<UnityCNKeyRecoveryProgress>(value =>
            {
                if (!cancellation.IsCancellationRequested && !IsDisposed)
                    status.Text = $"Checking candidate keys… {value.KeysChecked:N0} checked ({value.Elapsed.TotalSeconds:0.0} s)";
            });
            try
            {
                var raw = rawKeys.Checked;
                var recovered = await Task.Run(() => UnityCNKeyRecovery.Recover(bundlePath, metadataPath, raw, updates, cancellation.Token), cancellation.Token);
                if (recovered.Found)
                {
                    Recovered = recovered;
                    result.Text = "Valid key found:" + Environment.NewLine
                        + "ASCII: " + (recovered.AsciiKey ?? "(not printable)") + Environment.NewLine
                        + "Hex: " + recovered.HexKey + Environment.NewLine + Environment.NewLine
                        + "Candidates checked: " + recovered.KeysChecked.ToString("N0") + Environment.NewLine
                        + "Elapsed: " + recovered.Elapsed.TotalSeconds.ToString("0.000") + " s (" + recovered.KeysPerSecond.ToString("N0") + "/s)" + Environment.NewLine
                        + "Mode: " + (recovered.RawKeys ? "raw 16-byte windows (-r)" : "printable ASCII runs");
                    status.Text = "Key found. Add it to the key list, or select and copy the hex value above.";
                    useKey.Enabled = true;
                }
                else
                {
                    status.Text = $"No matching key was found after checking {recovered.KeysChecked:N0} candidates.";
                    result.Text = "No valid key found." + Environment.NewLine + Environment.NewLine
                        + "Candidates checked: " + recovered.KeysChecked.ToString("N0") + Environment.NewLine
                        + "Elapsed: " + recovered.Elapsed.TotalSeconds.ToString("0.000") + " s" + Environment.NewLine
                        + "Mode: " + (recovered.RawKeys ? "raw 16-byte windows (-r)" : "printable ASCII runs");
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                status.Text = "UnityCN key recovery cancelled.";
            }
            catch (Exception error)
            {
                status.Text = error.Message;
                Logger.Error("UnityCN key recovery: " + error);
            }
            finally
            {
                scan = null;
                cancellation.Dispose();
                progress.Visible = false;
                recover.Enabled = true;
                cancelScan.Enabled = false;
                browseBundle.Enabled = browseMetadata.Enabled = rawKeys.Enabled = true;
                bundleBox.Enabled = metadataBox.Enabled = true;
                if (closeRequested) Close();
            }
        }
    }
}
