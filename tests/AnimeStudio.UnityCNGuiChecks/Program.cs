using System.Buffers.Binary;
using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using AnimeStudio;
using AnimeStudio.GUI;

internal static class Program
{
    private const string KeyText = "Nightingale@2019";
    private const string KeyHex = "4E69676874696E67616C654032303139";

    [STAThread]
    private static int Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "SmithStudio-UnityCNGuiChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string artifacts = Path.GetFullPath("artifacts/unitycn-recovery-check");
            Directory.CreateDirectory(artifacts);

            string bundle = Path.Combine(root, "Nightingale_11501001.bundlefile");
            string metadata = Path.Combine(root, "global-metadata.dat");
            WriteFixture(bundle, metadata);

            using (var dialog = new UnityCNRecoverDialog())
            {
                FindText(dialog, "Bundle file").Text = bundle;
                FindText(dialog, "global-metadata.dat").Text = metadata;
                var recover = FindButton(dialog, "Recover key");
                var add = FindButton(dialog, "Add to key list");
                var status = Find<Label>(dialog, c => c.AccessibleName == "Recovery status");
                var result = FindText(dialog, "Recovery result");
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Left = -20000;
                dialog.Top = -20000;
                dialog.ShowInTaskbar = false;
                Exception failure = null;
                var timer = new System.Windows.Forms.Timer { Interval = 15 };
                var started = System.Diagnostics.Stopwatch.StartNew();
                dialog.Shown += (_, _) => { recover.PerformClick(); timer.Start(); };
                timer.Tick += (_, _) =>
                {
                    try
                    {
                        if (started.Elapsed.TotalSeconds > 30) throw new TimeoutException("UnityCN recovery dialog stalled");
                        if (!add.Enabled) return;
                        timer.Stop();
                        Require(result.Text.Contains("ASCII: " + KeyText) && result.Text.Contains("Hex: " + KeyHex),
                            "recovery dialog shows ASCII and hex keys");
                        using (var bitmap = new Bitmap(dialog.Width, dialog.Height))
                        {
                            dialog.DrawToBitmap(bitmap, new Rectangle(0, 0, dialog.Width, dialog.Height));
                            bitmap.Save(Path.Combine(artifacts, "unitycn-recover-dialog.png"));
                        }
                        add.PerformClick();
                    }
                    catch (Exception error)
                    {
                        failure = error;
                        timer.Stop();
                        dialog.Close();
                    }
                };
                var accepted = dialog.ShowDialog();
                timer.Dispose();
                if (failure != null) throw failure;
                Require(accepted == DialogResult.OK && dialog.Recovered?.Found == true && dialog.Recovered.HexKey == KeyHex,
                    "Add to key list returns the recovered key");
                Require(dialog.SuggestedName == "Nightingale_11501001", "suggested name comes from the bundle file");
                Console.WriteLine("PASS Unity GUI recovery dialog: files selected, key found and shown, result returned");
            }

            using (var edit = new UnityCNEdit())
            {
                Require(FindButton(edit, "Recover key") != null, "UnityCN key editor exposes the recovery button");
                var grid = Find<DataGridView>(edit, _ => true);
                var recovered = UnityCNKeyRecovery.Recover(bundle, metadata);
                Require(recovered.Found && recovered.HexKey == KeyHex, "fixture recovers key");
                int firstIndex = edit.AddRecoveredKey(recovered, "Nightingale_11501001");
                var row = grid.Rows[firstIndex];
                Require((string)row.Cells[0].Value == "Recovered_4E696768", "recovered row id");
                Require((string)row.Cells[1].Value == "Nightingale_11501001 (recovered)", "recovered row display name");
                Require((string)row.Cells[2].Value == KeyHex, "recovered row key");
                int count = grid.Rows.Count;
                int duplicateIndex = edit.AddRecoveredKey(recovered, "another name");
                Require(duplicateIndex == firstIndex && grid.Rows.Count == count, "same key is selected instead of duplicated");

                edit.StartPosition = FormStartPosition.Manual;
                edit.Left = -20000;
                edit.Top = -20000;
                edit.ShowInTaskbar = false;
                edit.Show();
                Application.DoEvents();
                using (var bitmap = new Bitmap(edit.Width, edit.Height))
                {
                    edit.DrawToBitmap(bitmap, new Rectangle(0, 0, edit.Width, edit.Height));
                    bitmap.Save(Path.Combine(artifacts, "unitycn-key-editor.png"));
                }
                edit.Close();
                Console.WriteLine("PASS Unity GUI key editor: recovery button present, recovered key row added once and selected");
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static T Find<T>(Control root, Func<T, bool> predicate) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T match && predicate(match)) return match;
            var nested = Find(child, predicate);
            if (nested != null) return nested;
        }
        return null;
    }

    private static TextBox FindText(Control root, string accessibleName)
    {
        var result = Find<TextBox>(root, c => c.AccessibleName == accessibleName);
        if (result == null) throw new InvalidOperationException("Text box not found: " + accessibleName);
        return result;
    }

    private static Button FindButton(Control root, string text)
    {
        return Find<Button>(root, c => c.Text != null && c.Text.StartsWith(text, StringComparison.Ordinal));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("Unity GUI check failed: " + message);
    }

    private static void WriteFixture(string bundlePath, string metadataPath)
    {
        byte[] key = Encoding.ASCII.GetBytes(KeyText);
        byte[] signatureKey = Encoding.ASCII.GetBytes("SignatureKey1234");
        using var aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.Key = key;
        byte[] encrypted = aes.EncryptEcb(signatureKey, PaddingMode.None);
        byte[] signature = Encoding.ASCII.GetBytes("#$unity3dchina!@");
        byte[] signatureBytes = new byte[16];
        for (int i = 0; i < 16; i++) signatureBytes[i] = (byte)(encrypted[i] ^ signature[i]);

        using var stream = new MemoryStream();
        void Text(string value) { stream.Write(Encoding.ASCII.GetBytes(value)); stream.WriteByte(0); }
        void U32(uint value) { Span<byte> buffer = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(buffer, value); stream.Write(buffer); }
        void U64(ulong value) { Span<byte> buffer = stackalloc byte[8]; BinaryPrimitives.WriteUInt64BigEndian(buffer, value); stream.Write(buffer); }
        Text("UnityFS"); U32(6); Text("5.x.x"); Text("2021.3.18f1"); U64(0x200); U32(0); U32(0); U32(0x400);
        U32(0); stream.Write(new byte[16]); stream.Write(new byte[16]); stream.WriteByte(0);
        stream.Write(signatureBytes); stream.Write(signatureKey); stream.WriteByte(0);
        while (stream.Length < 220) stream.WriteByte(0);
        File.WriteAllBytes(bundlePath, stream.ToArray());

        using var metadata = new MemoryStream();
        metadata.Write(new byte[] { 0xAF, 0x1B, 0xB1, 0xFA });
        metadata.Write(new byte[] { 0x00, 0x01, 0x02, 0x03, 0xFE, 0xFF });
        metadata.Write(Encoding.ASCII.GetBytes("decoy__candidate__value__not__used"));
        metadata.Write(Encoding.ASCII.GetBytes("Prefix" + KeyText + "Suffix"));
        metadata.Write(new byte[] { 0x00, 0x7F, 0xFF, 0x00 });
        File.WriteAllBytes(metadataPath, metadata.ToArray());
    }
}
