using System.Reflection;
using System.Diagnostics;
using AnimeStudio;
using AnimeStudio.GUI;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        Form window = null;
        try
        {
            Environment.SetEnvironmentVariable("SMITHSTUDIO_SPINE_SETTINGS", Path.GetFullPath("artifacts/spine-worker-ui-settings"));
            SpinePreviewLoader.Input.Select("Auto");
            Application.SetHighDpiMode(HighDpiMode.SystemAware); Application.EnableVisualStyles();
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            var type = typeof(AssetItem).Assembly.GetType("AnimeStudio.GUI.StandaloneSpinePreview")!;
            window = (Form)Activator.CreateInstance(type, [Path.GetFullPath("artifacts/spine-input-checks/quad.json")])!;
            window.StartPosition = FormStartPosition.Manual; window.Location = new Point(-20000, -20000); window.ShowInTaskbar = false; window.Show();
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var preview = (Control)type.GetField("preview", flags)!.GetValue(window)!;
            var version = (ComboBox)type.GetField("version", flags)!.GetValue(window)!;
            SpinePreviewPlayer Player() => (SpinePreviewPlayer)preview.GetType().GetField("player", flags)!.GetValue(preview);
            void Wait(string reader)
            {
                var clock = Stopwatch.StartNew();
                while (Player()?.Asset.ReaderVersion != reader || !((Label)type.GetField("message", flags)!.GetValue(window)!).Text.StartsWith("감지:"))
                {
                    Application.DoEvents(); Thread.Sleep(5);
                    if (clock.Elapsed.TotalSeconds > 15) throw new Exception("Worker preview did not load: " + ((Label)type.GetField("message", flags)!.GetValue(window)!).Text);
                }
                for (int i = 0; i < 8; i++) { Application.DoEvents(); Thread.Sleep(5); }
                if (!preview.Visible || Player().VertexCount != 6) throw new Exception($"Worker preview has no geometry: visible={preview.Visible}, vertices={Player().VertexCount}");
            }
            Wait("3.8"); version.SelectedItem = "4.3"; Wait("4.3"); version.SelectedItem = "3.8"; Wait("3.8");
            if (window.BackColor.GetBrightness() > .3f || !version.Visible) throw new Exception("Worker theme/version controls are incorrect");
            window.Size = window.MinimumSize; Application.DoEvents();
            var location = version.PointToClient(window.PointToScreen(Point.Empty));
            if (version.Width <= 0 || window.ClientSize.Width < version.Right) throw new Exception("Version control is clipped at minimum size");
            window.Close(); Application.DoEvents();
            Console.WriteLine("PASS Spine preview UI: dark theme, automatic 3.8 load, manual 4.3/3.8 reload, geometry, minimum layout and cleanup"); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { try { window?.Dispose(); } catch (Exception ex) { Console.Error.WriteLine("Cleanup: " + ex); } }
    }
}
