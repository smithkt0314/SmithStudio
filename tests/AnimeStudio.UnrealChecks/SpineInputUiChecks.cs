using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Versions;
using SmithStudio;

internal static class SpineInputUiChecks
{
    public static void Run(string repo)
    {
        string root = Path.Combine(repo, "artifacts", "spine-unreal-ui-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("SMITHSTUDIO_SPINE_SETTINGS", Path.Combine(root, "settings"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var menu = new Menu(); var settings = new MenuItem { Header = "Settings" }; menu.Items.Add(settings);
        var window = new Window { Content = menu, Width = 600, Height = 300, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        window.Show(); window.UpdateLayout();
        var type = typeof(FModel.Settings.UserSettings).Assembly.GetType("FModel.StudioSpineInput") ?? throw new Exception("Missing Unreal Spine integration");
        type.GetMethod("Attach", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [window]);
        var input = settings.Items.OfType<MenuItem>().Single(i => i.Header.ToString() == "Spine input version");
        if (input.Items.Count != 3) throw new Exception("Unreal version menu is incomplete");
        ((MenuItem)input.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (new SpineInputSettings("Unreal").Version != "3.8" || new SpineInputSettings("Unity").Version != "Auto") throw new Exception("Workspace input settings are not isolated");
        ((MenuItem)input.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (new SpineInputSettings("Unreal").Version != "Auto") throw new Exception("Unreal Auto choice was not persisted");
        var versions = new VersionContainer(EGame.GAME_UE4_27);
        using var provider = new DefaultFileProvider(root, SearchOption.AllDirectories, versions, StringComparer.OrdinalIgnoreCase);
        string path = Path.Combine(root, "ordinary.json"); File.WriteAllText(path, "{\"hello\":\"world\"}");
        var ordinary = new OsGameFile(new FileInfo(path), versions);
        var open = type.GetMethod("TryOpen", BindingFlags.Static | BindingFlags.NonPublic)!;
        if ((bool)open.Invoke(null, [ordinary, provider, CancellationToken.None])!) throw new Exception("Ordinary Unreal JSON was hijacked");
        path = Path.Combine(root, "skeleton.uasset"); File.WriteAllBytes(path, [0]);
        if ((bool)open.Invoke(null, [new OsGameFile(new FileInfo(path), versions), provider, CancellationToken.None])!) throw new Exception("Unreal USkeleton route was changed");
        window.Close(); app.Shutdown();
        Console.WriteLine("PASS Unreal Spine input menu: Auto/3.8/4.3, per-workspace persistence, ordinary JSON and UE skeleton routes unchanged");
    }
}
