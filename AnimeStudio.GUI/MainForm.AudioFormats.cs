using System;
using System.Drawing;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private void InitializeAudioFormats()
        {
            AudioFileFormats.SetUserExtensions(Properties.Settings.Default.AudioExtraExtensions);
            var command = new ToolStripMenuItem("Audio file extensions…");
            command.Click += (_, _) =>
            {
                using var dialog = new Form { Text = "Audio file extensions", StartPosition = FormStartPosition.CenterParent,
                    Size = new Size(760, 400), MinimumSize = new Size(600, 360), MaximizeBox = false, MinimizeBox = false };
                var info = new Label { Dock = DockStyle.Top, Height = 150, Padding = new Padding(16),
                    Text = "Map builds and folder scans include supported audio formats automatically.\r\nWwise .pck packages are recognized by their AKPK header.\r\nCustom extensions still require a supported audio format. Rebuild existing maps.\r\nAdditional extensions (example: .wem .hca .customaudio):" };
                var input = new TextBox { Dock = DockStyle.Top, Multiline = true, Height = 70,
                    Text = Properties.Settings.Default.AudioExtraExtensions, PlaceholderText = "Example: .wem .bnk .hca .acb .awb .ogg .wav .customaudio", AccessibleName = "Additional audio extensions" };
                var save = new Button { Text = "Apply", AutoSize = true };
                var reset = new Button { Text = "Use automatic formats", AutoSize = true };
                var close = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
                var buttons = StudioUi.Row(save, reset, close); buttons.Dock = DockStyle.Bottom;
                dialog.Controls.Add(input); dialog.Controls.Add(info); dialog.Controls.Add(buttons); StudioUi.Apply(dialog);
                reset.Click += (_, _) => input.Clear();
                save.Click += (_, _) =>
                {
                    try { AudioFileFormats.SetUserExtensions(input.Text); Properties.Settings.Default.AudioExtraExtensions = input.Text;
                        Properties.Settings.Default.Save(); dialog.DialogResult = DialogResult.OK; dialog.Close(); }
                    catch (ArgumentException error) { MessageBox.Show(dialog, error.Message, "Audio extensions"); }
                };
                dialog.ShowDialog(this);
            };
            miscToolStripMenuItem.DropDownItems.Insert(miscToolStripMenuItem.DropDownItems.IndexOf(buildAssetMapToolStripMenuItem) + 1, command);
        }
    }
}
