using AnimeStudio.Hub;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Reflection;
using AnimeStudio.Yuna;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "checks");
        Directory.CreateDirectory(root);
        try
        {
            var package = CheckLaunchContract(root);
            var app = new App();
            app.InitializeComponent();
            if (args is ["--unreal-aes-dialog", _])
            {
                UnrealAesChecks.RenderDialog(args[1]);
                return 0;
            }
            if (args is ["--unreal-aes-scan", _])
            {
                UnrealAesChecks.RunLocalScan(args[1]);
                return 0;
            }
            if (args is ["--unreal-aes-live", _, _, _])
            {
                UnrealAesChecks.RunLive(args[1], args[2], args[3] == "scan");
                return 0;
            }
            if (args is ["--unreal-aes-check"])
            {
                UnrealAesChecks.Run(root);
                return 0;
            }
            if (args is ["--unreal-profile-check"])
            {
                var path = Path.Combine(root, "unreal-profile-settings.json");
                new HubSettings
                {
                    Engine = "Unreal",
                    UnityExecutable = Path.Combine(package, "Unity", "AnimeStudio.GUI.exe"),
                    UnrealExecutable = Path.Combine(package, "Unreal", "FModel.exe"),
                    UnrealProfile = "GAME_Borderlands4"
                }.Save(path);
                var hub = new HubWindow(path);
                var list = (ComboBox)hub.FindName("ProfileBox");
                Require((string)list.SelectedValue == "GAME_Borderlands4", "Hub restores the named Unreal profile");
                Require(list.Items.OfType<UnrealProfile>().Any(profile => profile.Id == "GAME_MongilStarDive") &&
                    list.Items.OfType<UnrealProfile>().Any(profile => profile.Id == "GAME_NevernessToEverness"),
                    "Hub displays named game profiles from the selected executable's CUE4Parse DLL");
                ((RadioButton)hub.FindName("UnityChoice")).IsChecked = true;
                ((RadioButton)hub.FindName("UnrealChoice")).IsChecked = true;
                Require((string)list.SelectedValue == "GAME_Borderlands4" &&
                    ((Button)hub.FindName("LaunchButton")).IsEnabled, "Unreal choice survives engine switches");
                Require(hub.FindName("UnrealKeyFindButton") is Button { IsEnabled: true },
                    "Unreal AES key finder button is available");
                Console.WriteLine($"PASS Unreal profile menu: {list.Items.Count} profiles, saved selection restored");
                return 0;
            }
            if (args is ["--cache-check"])
            {
                CheckCacheWindow(root);
                return 0;
            }
            UnrealAesChecks.Run(root);
            var uiPath = Path.Combine(root, "ui-settings.json");
            new HubSettings { UnityExecutable = Path.Combine(package, "Unity", "AnimeStudio.GUI.exe"), UnityProfileType = "ZZZ", UnityProfileName = "Live" }.Save(uiPath);
            var originalSettings = File.ReadAllText(uiPath);
            var window = new HubWindow(uiPath);
            Require(window.Title.StartsWith("SmithStudio"), "Launcher branding");
            var games = (ComboBox)window.FindName("UnityGameBox");
            var variants = (ComboBox)window.FindName("UnityVariantBox");
            var search = (TextBox)window.FindName("UnitySearchBox");
            Require(((UnityProfileOption)games.SelectedItem).Name == "Zenless Zone Zero" && variants.Items.Count == 3 &&
                ((UnityProfileVariant)variants.SelectedItem).Type == "ZZZ", "Remembered Unity game and variants loaded from real catalog");
            search.Text = "no-such-profile";
            Require(games.Items.Count == 0 && !((Button)window.FindName("LaunchButton")).IsEnabled, "Empty search cannot launch a wrong profile");
            search.Text = "";
            Require(((UnityProfileVariant)variants.SelectedItem).Type == "ZZZ", "Clearing search restores preferred selection");
            search.Text = "Punishing Gray Raven - Global/Korea";
            Require(((UnityProfileVariant)variants.SelectedItem).Type == "PGR_GLB_KR", "Region-specific PGR profile available");
            search.Text = "Zenless"; variants.SelectedIndex = 1;
            Require(((UnityProfileVariant)variants.SelectedItem).Type == "ZZZ_CB1", "Version selection remains distinct from Live");
            Render(window, 960, 650, Path.Combine(root, "hub-unity.png"));
            Render(window, 800, 600, Path.Combine(root, "hub-unity-small.png"));
            ((RadioButton)window.FindName("UnrealChoice")).IsChecked = true;
            Render(window, 960, 650, Path.Combine(root, "hub-unreal.png"));
            Render(window, 800, 600, Path.Combine(root, "hub-small.png"));
            var unreal = (FrameworkElement)window.FindName("UnrealPanel");
            var launch = (FrameworkElement)window.FindName("LaunchButton");
            var unrealBottom = unreal.TranslatePoint(new Point(0, unreal.ActualHeight), (UIElement)window.Content).Y;
            var launchTop = launch.TranslatePoint(new Point(), (UIElement)window.Content).Y;
            Require(unrealBottom <= launchTop, "Unreal settings must not overlap launch actions at minimum size");
            Require(File.ReadAllText(uiPath) == originalSettings, "Constructing/filtering the Hub must not persist or launch a session");
            ((RadioButton)window.FindName("UnityChoice")).IsChecked = true;
            search.Text = "UnityCN Custom Key";
            Require(((FrameworkElement)window.FindName("UnityKeyPanel")).Visibility == Visibility.Visible && !((Button)window.FindName("LaunchButton")).IsEnabled,
                "Custom profile requires a valid key");
            var secret = new string('b', 32);
            ((PasswordBox)window.FindName("UnityKeyBox")).Password = secret;
            Require(((Button)window.FindName("LaunchButton")).IsEnabled, "Custom key validation enables launch");
            Require(window.FindName("UnityKeyRecoverButton") is Button { IsEnabled: true }, "UnityCN key recovery is available from the custom key panel");
            ((RadioButton)window.FindName("YunaChoice")).IsChecked = true;
            Require(((FrameworkElement)window.FindName("YunaPanel")).Visibility == Visibility.Visible && ((Button)window.FindName("LaunchButton")).IsEnabled,
                "Yuna workspace is independently selectable");
            Render(window, 960, 650, Path.Combine(root, "hub-yuna.png"));
            CheckYuna(root, args.FirstOrDefault());
            window.Close();
            CheckUnityCNRecovery(root);
            Require(!File.ReadAllText(uiPath).Contains(secret), "Custom key never persists in Hub settings");
            Console.WriteLine("PASS Hub UI: engine switching, minimum layout, offscreen render, no automatic session launch");
            Console.WriteLine("Images: " + root);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void CheckCacheWindow(string root)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var temp = Directory.CreateTempSubdirectory("SmithStudio-CacheChecks-");
        try
        {
            var key = new string('A', 64);
            var unity = Directory.CreateDirectory(Path.Combine(temp.FullName, "FolderCatalog-v1"));
            var animation = unity.CreateSubdirectory("AnimationBindings-v1").CreateSubdirectory(key);
            var yuna = temp.CreateSubdirectory("YunaCatalog-v1");
            var index = Path.Combine(unity.FullName, key + ".cache");
            var binding = Path.Combine(animation.FullName, key + ".binding");
            var package = Path.Combine(yuna.FullName, key + ".index");
            var other = Path.Combine(unity.FullName, "other.cache");
            File.WriteAllBytes(index, new byte[1024]);
            File.WriteAllBytes(binding, new byte[2048]);
            File.WriteAllBytes(package, new byte[4096]);
            File.WriteAllBytes(other, new byte[50]);
            var window = new CacheWindow(temp.FullName) { ShowInTaskbar = false, Left = -20000, Top = -20000,
                WindowStartupLocation = WindowStartupLocation.Manual };
            window.Show();
            var refresh = (Button)window.FindName("RefreshButton");
            var delete = (Button)window.FindName("DeleteButton");
            var select = (CheckBox)window.FindName("SelectAll");
            for (int i = 0; i < 100 && !refresh.IsEnabled; i++) Pump(20);
            Require(((TextBlock)window.FindName("TotalLabel")).Text.Contains(StudioCache.Size(7168)), "Cache total across three groups");
            Require(!delete.IsEnabled, "No implicit selection");
            select.IsChecked = true;
            select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(delete.IsEnabled && delete.Content.ToString()!.Contains(StudioCache.Size(7168)), "Selected cache size");
            Render(window, 580, 460, Path.Combine(root, "cache-settings.png"));
            using (File.Open(index, FileMode.Open, FileAccess.Read, FileShare.Read))
                Require(StudioCache.Inspect(temp.FullName, StudioCache.Kind.Unity, default, true).Errors == 1, "Active index skipped");
            Require(StudioCache.Inspect(temp.FullName, StudioCache.Kind.Animation, default, true).Bytes == 2048
                && File.Exists(index) && File.Exists(package) && !File.Exists(binding), "Only selected cache was deleted");
            foreach (var kind in Enum.GetValues<StudioCache.Kind>())
                StudioCache.Inspect(temp.FullName, kind, default, true);
            Require(File.Exists(other) && !File.Exists(index) && !File.Exists(package), "Preserved unrelated files");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 100 && !refresh.IsEnabled; i++) Pump(20);
            Require(!select.IsEnabled && !delete.IsEnabled && ((TextBlock)window.FindName("TotalLabel")).Text.Contains("0 B"), "Empty cache after refresh");
            window.Close();
            Console.WriteLine("PASS cache settings: totals, selection, locked file, selective cleanup, unrelated file, empty state.");
        }
        finally { temp.Delete(recursive: true); }
    }

    private static void CheckYuna(string root, string? source)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new YunaWindow(source ?? "", Path.Combine(root, "yuna-cache"));
        Require(window.Background is SolidColorBrush background && background.Color == ((SolidColorBrush)Application.Current.FindResource("Background")).Color,
            "Yuna window margin uses the dark background instead of default white");
        window.ShowActivated = false; window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -20000; window.Top = -20000; window.Show(); Pump(50);
        object? Field(string name) => typeof(YunaWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
        var grid = (DataGrid)window.FindName("FilesGrid");
        Require(grid.Items.Count == 0 && Field("package") == null, "Yuna starts empty even when its source folder is remembered");
        if (source != null)
        {
            var task = window.OpenPackageAsync(); Wait(task); Require(task.Result && grid.Items.Count > 1000, "Yuna UI asynchronously loads the installed package");
            var search = (TextBox)window.FindName("SearchBox"); search.Text = "portrait_character_20033"; Pump(350);
            Require(grid.Items.Count > 0 && grid.Items.Count < 30, "Yuna file search filters metadata");
            grid.SelectedIndex = 0; if (Field("previewTask") is Task preview) Wait(preview);
            Require(((System.Windows.Controls.Image)window.FindName("PreviewImage")).Source != null, "single-click real SCT preview loads");
            var selected = (HashSet<YunaEntry>)Field("selected")!;
            Require(selected.Count == 1, "Yuna selection recorded");
            Render(window, 1280, 800, Path.Combine(root, "yuna-preview.png"));
            Render(window, 850, 600, Path.Combine(root, "yuna-small.png"));
            search.Text = "no-such-yuna-file"; Pump(350);
            Require(grid.Items.Count == 0 && selected.Count == 1, "selection survives search changes");
            search.Text = ""; Pump(350);
            Require(grid.SelectedItems.Count == 1 && selected.Count == 1, "visible selection restored after clearing search");
            grid.SelectedItems.Add(grid.Items.OfType<YunaEntry>().First(f => !selected.Contains(f)));
            if (Field("previewTask") is Task secondPreview) Wait(secondPreview);
            Require(selected.Count == 2, "Yuna supports multiple selected files");
            var export = (FrameworkElement)window.FindName("ExportButton");
            Require(export.TranslatePoint(new Point(), (UIElement)window.Content).Y + export.ActualHeight <= ((FrameworkElement)window.Content).ActualHeight,
                "Yuna export controls remain reachable at minimum size");
            search.Text = "face/portrait/20033.scsp"; Pump(350); grid.SelectedIndex = 0;
            if (Field("previewTask") is Task spinePreview) Wait(spinePreview);
            var spineControl = (YunaSpinePreviewControl)window.FindName("SpinePreview");
            Pump(120); Wait(spineControl.PendingFrame);
            Require(spineControl.Player != null && ((System.Windows.Controls.Image)spineControl.FindName("FrameImage")).Source != null, "SCSP selection loads a textured Spine animation preview");
            float startTime = spineControl.Player!.Seconds; Pump(150); Wait(spineControl.PendingFrame);
            Require(spineControl.Playing && spineControl.Player.Seconds > startTime, "Spine automatically plays after selection");
            ((Button)spineControl.FindName("PlayButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Wait(spineControl.PendingFrame);
            float paused = spineControl.Player.Seconds; Pump(120); Wait(spineControl.PendingFrame);
            Require(!spineControl.Playing && Math.Abs(spineControl.Player.Seconds - paused) < .001, "Spine pause holds the current pose");
            var seekBar = (Slider)spineControl.FindName("SeekBar"); double target = seekBar.Maximum * .4; seekBar.Value = target; Pump(100); Wait(spineControl.PendingFrame);
            Require(Math.Abs(spineControl.Player.Seconds - target) < .01, "Spine seek bar poses the skeleton at the requested time");
            ((Button)spineControl.FindName("StopButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100); Wait(spineControl.PendingFrame);
            Require(spineControl.Player.Seconds == 0 && !spineControl.Playing, "Spine stop resets to frame zero");
            int normalTriangles = spineControl.Player.TriangleCount;
            ((ComboBox)spineControl.FindName("SkinBox")).SelectedItem = "angry"; Pump(100); Wait(spineControl.PendingFrame);
            Require(spineControl.Player.Skin == "angry" && spineControl.Player.TriangleCount >= normalTriangles - 10, "expression skin retains the base body and face attachments");
            ((ComboBox)spineControl.FindName("SkinBox")).SelectedItem = "normal"; Pump(100); Wait(spineControl.PendingFrame);
            Require(((Button)window.FindName("ConvertButton")).IsEnabled, "Spine conversion is available for selection");
            Render(window, 1280, 800, Path.Combine(root, "yuna-spine.png"));
            Render(window, 850, 600, Path.Combine(root, "yuna-spine-small.png")); Pump(100); Wait(spineControl.PendingFrame);
            Require(seekBar.TranslatePoint(new Point(), spineControl).Y + seekBar.ActualHeight <= spineControl.ActualHeight, "Spine playback controls fit the minimum window size");
            var archive = (YunaPackage)Field("package")!;
            var spineVersion = (ComboBox)window.FindName("SpineVersionBox");
            spineVersion.SelectedValue = "3.8"; if (Field("previewTask") is Task readerReload) Wait(readerReload); Pump(100); Wait(spineControl.PendingFrame);
            Require(spineControl.Player != null && new SmithStudio.SpineInputSettings("Yuna").Version == "3.8", "changing Yuna input version persists the choice and reloads the current preview");
            spineVersion.SelectedValue = "Auto"; if (Field("previewTask") is Task autoReload) Wait(autoReload); Pump(100); Wait(spineControl.PendingFrame);
            string converted = Path.Combine(root, "converted-한글-" + Guid.NewGuid().ToString("N"));
            var conversion = YunaWindow.ExportConvertedAsync(archive, (YunaEntry)grid.SelectedItem, converted); Wait(conversion);
            Require(conversion.Result.Written == 3 && File.Exists(Path.Combine(converted, "face/portrait/20033.json")), "Spine export saves JSON, atlas and PNG together");
            string atlas = File.ReadAllText(Path.Combine(converted, "face/portrait/20033.atlas"));
            Require(atlas.Contains("20033.png") && !atlas.Contains("20033.sct"), "converted atlas references exported PNG");
            var png = new BitmapImage(new Uri(Path.Combine(converted, "face/portrait/20033.png")));
            Require(png.PixelWidth == 2028 && png.PixelHeight == 2032, "Spine atlas page PNG decodes at its original size");
            var repeat = YunaWindow.ExportConvertedAsync(archive, (YunaEntry)grid.SelectedItem, converted); Wait(repeat);
            Require(repeat.Result.Written == 0 && repeat.Result.Skipped == 3, "repeat conversion preserves existing output");
            var db = archive.Entries.First(f => f.Type == "DB");
            var dbExport = YunaWindow.ExportConvertedAsync(archive, db, converted); Wait(dbExport);
            Require(dbExport.Result.Written == 1, "DB converted export writes JSON");
            foreach (string path in new[] { "effect/adelheid_unique_technical_attack_target_firework8.scsp", "background/story/hyperion_corridor.scsp",
                "camera/1006008_cha_node.scsp", "camera/1005006_fatal_cm_shake.scsp" })
            {
                search.Text = path; Pump(350); grid.SelectedIndex = 0;
                if (Field("previewTask") is Task regression) Wait(regression); Pump(100); Wait(spineControl.PendingFrame);
                Require(spineControl.Player != null && spineControl.Visibility == Visibility.Visible, "reported asset opens in the actual preview UI: " + path);
                if (path.StartsWith("camera/"))
                {
                    Require(((TextBlock)spineControl.FindName("NodeInfo")).Text.Contains("이미지 없는"), "node preview explains the lack of an atlas and displays its pose");
                    var nodeExport = YunaWindow.ExportConvertedAsync(archive, archive.FindEntry(path)!, converted); Wait(nodeExport);
                    Require(nodeExport.Result.Written == 1 && File.Exists(Path.Combine(converted, Path.ChangeExtension(path, ".json")))
                        && !File.Exists(Path.Combine(converted, Path.ChangeExtension(path, ".atlas"))), "node export writes JSON without a fictitious atlas");
                    Render(window, 1280, 800, Path.Combine(root, "yuna-" + Path.GetFileNameWithoutExtension(path) + ".png"));
                }
            }
            var sharedExport = YunaWindow.ExportConvertedAsync(archive, archive.FindEntry("effect/adelheid_unique_technical_attack_target_firework8.scsp")!, converted); Wait(sharedExport);
            string sharedAtlas = File.ReadAllText(Path.Combine(converted, "effect/adelheid_unique_technical_attack_target_firework8.atlas"));
            Require(sharedExport.Result.Written == 3 && sharedAtlas.Contains("size:") && sharedAtlas.Contains("adel_firework.png") && File.Exists(Path.Combine(converted, "effect/adel_firework.png")),
                "shared atlas export expands the reference and includes its real PNG page");
            foreach (string path in new[] { "face/portrait/1049.scsp", "model/1008001.scsp", "effect/tenebria_1069_u3_attack_target_b2.scsp" })
            {
                var exported = YunaWindow.ExportConvertedAsync(archive, archive.FindEntry(path)!, converted); Wait(exported);
                Require(exported.Result.Written == 3, "recovered skeleton exports a complete JSON/atlas/PNG bundle: " + path);
                string json = File.ReadAllText(Path.Combine(converted, Path.ChangeExtension(path, ".json")));
                string atlasText = File.ReadAllText(Path.Combine(converted, Path.ChangeExtension(path, ".atlas")));
                var exportedAtlas = new Spine.Atlas(new StringReader(atlasText), "", new AtlasMetadataLoader());
                var data = new Spine.SkeletonJson(exportedAtlas).ReadSkeletonData(new StringReader(json));
                var document = System.Text.Json.Nodes.JsonNode.Parse(json)!; int checkedMeshes = 0;
                foreach (var skin in document["skins"]!.AsArray())
                    foreach (var (slot, attachments) in skin!["attachments"]!.AsObject())
                        foreach (var (name, attachment) in attachments!.AsObject())
                            if (attachment?["path"]?.GetValue<string>().StartsWith("__yuna_") == true
                                && attachment["_yunaUVs"] is System.Text.Json.Nodes.JsonArray uv)
                            {
                                var mesh = (Spine.MeshAttachment)data.FindSkin(skin["name"]!.GetValue<string>()).GetAttachment(data.FindSlotIndex(slot), name);
                                Require(mesh.UVs.Zip(uv, (a, b) => Math.Abs(a - b!.GetValue<float>())).All(d => d < .0001), "standard Spine loader preserves recovered UVs: " + name);
                                checkedMeshes++;
                            }
                Require(checkedMeshes > 0, "recovered export is usable without SmithStudio's private UV override");
            }
            search.Text = "model/liveevent_1055_bg_f_01.scsp"; Pump(350); grid.SelectedIndex = 0;
            if (Field("previewTask") is Task multiAnimation) Wait(multiAnimation); Pump(100); Wait(spineControl.PendingFrame);
            var animations = (ComboBox)spineControl.FindName("AnimationBox");
            Require(animations.Items.Count > 1, "all animations of the selected Spine asset are listed");
            animations.SelectedIndex = 1; Pump(100); Wait(spineControl.PendingFrame);
            Require(spineControl.Player!.Animation == (string)animations.SelectedItem && spineControl.Playing, "choosing an animation switches playback immediately");
            search.Text = "portrait_character_20033"; Pump(350); grid.SelectedIndex = 0;
            grid.ScrollIntoView(grid.Items[0]); Pump(50);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            grid.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent, Source = row });
            if (Field("previewTask") is Task imagePreview) Wait(imagePreview); Wait(spineControl.PendingFrame);
            Require(spineControl.Player == null && spineControl.Visibility == Visibility.Collapsed, $"switching to an image releases Spine playback and texture references (selected={row.IsSelected}, visibility={spineControl.Visibility}, preview={((TextBlock)window.FindName("PreviewName")).Text})");
        }
        window.Close(); Pump(50);
        Console.WriteLine("PASS Yuna UI: empty startup, async package loading, texture preview, preserved multi-selection and minimum layout");
    }
    private static void Wait(Task task)
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted) { Pump(15); if (time.Elapsed.TotalSeconds > 60) throw new TimeoutException("Yuna UI stalled"); }
        task.GetAwaiter().GetResult();
    }
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame(); var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame);
    }

    private static string CheckLaunchContract(string root)
    {
        var package = Path.Combine(root, "portable package 한글");
        Directory.CreateDirectory(Path.Combine(package, "Unity"));
        Directory.CreateDirectory(Path.Combine(package, "Unreal"));
        File.WriteAllText(Path.Combine(package, "Unity", "AnimeStudio.GUI.exe"), "test executable");
        File.Copy(Path.GetFullPath("dist/StudioHub/Unity/game-profiles.json"), Path.Combine(package, "Unity", "game-profiles.json"), true);
        File.WriteAllText(Path.Combine(package, "Unreal", "FModel.exe"), "test executable");
        File.Copy(Path.GetFullPath("dist/StudioHub/Unreal/CUE4Parse.dll"), Path.Combine(package, "Unreal", "CUE4Parse.dll"), true);
        File.WriteAllText(Path.Combine(package, "Unreal", "studio-bridge.json"), "{\"Protocol\":1}");
        var assets = Path.Combine(root, "game folder 한글");
        Directory.CreateDirectory(assets);
        var data = Path.Combine(root, "session settings");
        var settings = new HubSettings { Engine = "Unity", UnrealFolder = "missing-folder" };
        var start = ToolLauncher.Prepare(settings, package, data);
        Require(start.ArgumentList.Count == 0 && !start.Environment.ContainsKey("ANIMESTUDIO_GAME_DIRECTORY"), "Unity must start empty");
        Require(start.Environment["ANIMESTUDIO_HUB_THEME"] == "FModel", "Unity uses common theme");
        settings.UnityProfileType = "ZZZ_CB1"; settings.UnityProfileName = "CBT 1";
        start = ToolLauncher.Prepare(settings, package, data);
        Require(start.Environment["SMITHSTUDIO_UNITY_PROFILE_TYPE"] == "ZZZ_CB1" && start.Environment["SMITHSTUDIO_UNITY_PROFILE_NAME"] == "CBT 1" &&
            !start.Environment.ContainsKey("ANIMESTUDIO_GAME_DIRECTORY") && start.ArgumentList.Count == 0, "Stable Unity game/version identity forwarded without auto-loading a folder");
        settings.UnityProfileName = "wrong version";
        ExpectFailure(() => ToolLauncher.Prepare(settings, package, data));
        settings.UnityProfileType = "UnityCNCustomKey"; settings.UnityProfileName = "UnityCN Custom Key";
        ExpectFailure(() => ToolLauncher.Prepare(settings, package, data));
        var unityKey = new string('b', 32);
        start = ToolLauncher.Prepare(settings, package, data, unityKey: unityKey);
        Require(start.Environment["SMITHSTUDIO_UNITY_PROFILE_KEY"] == unityKey && !start.Arguments.Contains(unityKey), "Custom Unity key stays out of command line");
        settings.Engine = "Unreal";
        settings.UnrealFolder = assets;
        var mapping = Path.Combine(root, "mapping file.usmap");
        File.WriteAllText(mapping, "test");
        settings.MappingPath = mapping;
        var key = new string('A', 64);
        start = ToolLauncher.Prepare(settings, package, data, key);
        Require(start.Environment["ANIMESTUDIO_GAME_DIRECTORY"] == assets, "Folder with spaces and Unicode preserved");
        Require(start.Environment["ANIMESTUDIO_GAME_PROFILE"] == "GAME_WutheringWaves", "Game profile delivered");
        var profiles = UnrealProfileCatalog.Read(start.FileName);
        Require(profiles.Any(profile => profile.Id == "GAME_Borderlands4" && profile.Label == "GAME_Borderlands4 (GAME_UE5_5)"),
            "Catalog includes named profiles and their engine versions from the bundled FModel");
        settings.UnrealProfile = "GAME_Borderlands4";
        Require(ToolLauncher.Prepare(settings, package, data).Environment["ANIMESTUDIO_GAME_PROFILE"] == "GAME_Borderlands4",
            "A named Unreal profile is forwarded by identity");
        settings.UnrealProfile = "GAME_WutheringWaves";
        Require(start.Environment["ANIMESTUDIO_MAPPING"] == mapping, "Mappings delivered");
        Require(start.Environment["ANIMESTUDIO_AES"] == "0x" + key && start.Arguments.Length == 0, "Key delivered without command-line exposure");
        Require(!Directory.Exists(data), "Preparing a launch does not create FModel state or scan assets");
        ExpectFailure(() => ToolLauncher.Prepare(settings, package, data, "bad-key"));
        settings.MappingPath = "missing.usmap";
        ExpectFailure(() => ToolLauncher.Prepare(settings, package, data));
        settings.MappingPath = "";
        settings.UnrealProfile = "invalid";
        ExpectFailure(() => ToolLauncher.Prepare(settings, package, data));
        settings.UnrealProfile = "GAME_WutheringWaves";
        var dynamicKeys = new[]
        {
            new UnrealDynamicKey("0123456789ABCDEF0123456789ABCDEF", "0x" + new string('C', 64), "test"),
        };
        var marker = Path.Combine(package, "Unreal", "studio-bridge.json");
        ExpectFailure(() => ToolLauncher.Prepare(settings, package, data, key, "", dynamicKeys));
        File.WriteAllText(marker, "{\"Protocol\":1,\"DynamicKeys\":true}");
        start = ToolLauncher.Prepare(settings, package, data, key, "", dynamicKeys);
        var dynamicPath = start.Environment["ANIMESTUDIO_DYNAMIC_AES_FILE"];
        var dynamicText = dynamicPath is { Length: > 0 } && File.Exists(dynamicPath) ? File.ReadAllText(dynamicPath) : "";
        Require(dynamicText.Contains(dynamicKeys[0].Guid) && dynamicText.Contains(dynamicKeys[0].Key),
            "Dynamic keys delivered via transient file");
        Require(!start.Arguments.Contains(dynamicKeys[0].Guid, StringComparison.OrdinalIgnoreCase),
            "Dynamic keys stay out of command line");
        if (dynamicPath is { Length: > 0 }) File.Delete(dynamicPath);
        File.Delete(Path.Combine(package, "Unreal", "studio-bridge.json"));
        ExpectFailure(() => ToolLauncher.Prepare(settings, package, data));
        var statePath = Path.Combine(root, "hub-settings.json");
        settings.Save(statePath);
        var state = File.ReadAllText(statePath);
        Require(!state.Contains(key) && !state.Contains(unityKey) && !state.Contains("AES", StringComparison.OrdinalIgnoreCase), "Hub must not persist encryption keys");
        Require(HubSettings.Load(statePath).UnrealFolder == assets, "Settings round trip");
        File.WriteAllText(statePath, "broken");
        Require(HubSettings.Load(statePath).Engine == "Unity", "Damaged settings fall back to empty Unity workspace");
        Console.WriteLine("PASS launch contract: separate engines, Unicode paths, profile/key/mapping forwarding, validation, settings isolation");
        return package;
    }

    private static void Render(Window window, int width, int height, string path)
    {
        window.Width = width; window.Height = height;
        if (window.IsVisible) Pump(30);
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        if (window.IsVisible) Pump(30);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void CheckUnityCNRecovery(string root)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var bundle = Path.Combine(root, "unitycn-recovery.bundlefile");
        var metadata = Path.Combine(root, "global-metadata.dat");
        WriteUnityCNFixture(bundle, metadata, "Nightingale@2019");
        var window = new UnityCNRecoveryWindow
        {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000, Top = -20000
        };
        var recoverButton = (Button)window.FindName("RecoverButton");
        var useKeyButton = (Button)window.FindName("UseKeyButton");
        var resultBox = (TextBox)window.FindName("ResultBox");
        var status = (TextBlock)window.FindName("StatusText");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        Exception? failure = null;
        var clicked = false;
        var started = System.Diagnostics.Stopwatch.StartNew();
        timer.Tick += (_, _) =>
        {
            try
            {
                if (started.Elapsed.TotalSeconds > 30) throw new TimeoutException("UnityCN recovery dialog stalled");
                if (!clicked && window.IsLoaded)
                {
                    ((TextBox)window.FindName("BundleBox")).Text = bundle;
                    ((TextBox)window.FindName("MetadataBox")).Text = metadata;
                    clicked = true;
                    recoverButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (clicked && useKeyButton.IsEnabled)
                {
                    timer.Stop();
                    Require(resultBox.Text.Contains("4E69676874696E67616C654032303139") && resultBox.Text.Contains("Nightingale@2019"),
                        "Recovery dialog shows the ASCII and hex keys");
                    Render(window, 720, 520, Path.Combine(root, "unitycn-recovery.png"));
                    useKeyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (clicked && status.Text.Contains("찾지 못했습니다", StringComparison.Ordinal))
                {
                    throw new Exception("Recovery dialog did not find the test key: " + status.Text);
                }
            }
            catch (Exception error) { failure = error; timer.Stop(); window.Close(); }
        };
        window.Loaded += (_, _) => timer.Start();
        var accepted = window.ShowDialog();
        timer.Stop();
        if (failure != null) throw failure;
        Require(accepted == true && window.RecoveredKey == "4E69676874696E67616C654032303139", "Recovery dialog returns the found key");
        Console.WriteLine("PASS Hub UnityCN recovery: files selected, key found and shown, key returned to launcher");
    }

    private static void WriteUnityCNFixture(string bundlePath, string metadataPath, string keyText)
    {
        byte[] key = Encoding.ASCII.GetBytes(keyText);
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
        metadata.Write(Encoding.ASCII.GetBytes("Prefix" + keyText + "Suffix"));
        metadata.Write(new byte[] { 0x00, 0x7F, 0xFF, 0x00 });
        File.WriteAllBytes(metadataPath, metadata.ToArray());
    }

    private static void ExpectFailure(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { return; }
        throw new Exception("Invalid input was accepted");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class AtlasMetadataLoader : Spine.TextureLoader
    {
        public void Load(Spine.AtlasPage page, string path) { }
        public void Unload(object texture) { }
    }
}
