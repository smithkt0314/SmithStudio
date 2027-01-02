using System.Diagnostics;
using System.Buffers.Binary;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Threading;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.Json;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using FModel.Api.Models;
using FModel.Settings;
using Newtonsoft.Json;

internal static class Program
{
    private static bool inspectVideo500;
    private static bool checkVideoExport;
    [STAThread]
    private static int Main(string[] args)
    {
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
        var binaries = Environment.GetEnvironmentVariable("SMITHSTUDIO_UNREAL_TEST_BUILD") ?? Path.Combine(repo, "dist/StudioHub/Unreal");
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            var path = Path.Combine(binaries, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        if (args.Contains("--usm-check"))
        {
            try { CheckUsm(repo); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Contains("--spine-input"))
        {
            try { SpineInputUiChecks.Run(repo); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        inspectVideo500 = args.Contains("--video500");
        checkVideoExport = args.Contains("--export-video");
        try { return Check(args.FirstOrDefault(a => !a.StartsWith("--")) ?? @"E:\Game\Kuro\Wuthering Waves\Wuthering Waves Game\Client", repo, args.Contains("--video") || checkVideoExport, args.Contains("--audio-links") || inspectVideo500); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static int Check(string folder, string repo, bool checkVideo, bool inspectAudio)
    {
        var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FModel");
        var hashes = new[] { "AppSettings.json", "AppSettings_Debug.json" }.Select(n => Path.Combine(legacy, n))
            .Where(File.Exists).ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
        var data = Path.GetFullPath(Path.Combine(repo, "tests/AnimeStudio.UnrealChecks/obj/session"));
        Environment.SetEnvironmentVariable("ANIMESTUDIO_FMODEL_DATA", data);
        Environment.SetEnvironmentVariable("ANIMESTUDIO_GAME_DIRECTORY", folder);
        Environment.SetEnvironmentVariable("ANIMESTUDIO_GAME_PROFILE", "GAME_WutheringWaves");
        Environment.SetEnvironmentVariable("ANIMESTUDIO_AES", null);
        var type = typeof(UserSettings).Assembly.GetType("FModel.StudioBootstrap")!;
        CheckKeyMerge(type);
        var isolatedPath = (string)type.GetMethod("SettingsPath", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, ["original.json"])!;
        Require(isolatedPath == Path.Combine(data, "AppSettings.json"), "Isolated settings path");
        UserSettings.Default = new UserSettings();
        var dynamicGuid = "0123456789ABCDEF0123456789ABCDEF";
        var dynamicKey = "0x" + new string('E', 64);
        var dynamicFile = Path.Combine(data, "dynamic-keys-test.json");
        Directory.CreateDirectory(data);
        File.WriteAllText(dynamicFile, JsonConvert.SerializeObject(new
        {
            dynamicKeys = new[] { new { guid = dynamicGuid, key = dynamicKey, name = "test" } },
        }));
        Environment.SetEnvironmentVariable("ANIMESTUDIO_DYNAMIC_AES_FILE", dynamicFile);
        // Reproduce the already-saved Hub profile from the older Release settings.
        var releasePath = Path.Combine(legacy, "AppSettings.json");
        var priorKeyCount = 0;
        if (File.Exists(releasePath))
        {
            var previous = JsonConvert.DeserializeObject<UserSettings>(File.ReadAllText(releasePath));
            var saved = previous?.PerDirectory.Values.FirstOrDefault(p => folder.StartsWith(p.GameDirectory, StringComparison.OrdinalIgnoreCase));
            if (saved != null)
            {
                UserSettings.Default.PerDirectory[folder] = saved;
                priorKeyCount = saved.AesKeys.DynamicKeys?.Count ?? 0;
            }
        }
        type.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
        Require(UserSettings.Default.GameDirectory == folder, "Selected folder applied");
        Require(UserSettings.Default.CurrentDir.UeVersion == EGame.GAME_WutheringWaves, "Game-specific parsing profile");
        Require(UserSettings.Default.OutputDirectory.StartsWith(data, StringComparison.OrdinalIgnoreCase), "Separate export/cache root");
        Require(Environment.GetEnvironmentVariable("ANIMESTUDIO_AES") == null, "Transient key cleared");
        Require(!File.Exists(dynamicFile), "Transient dynamic key file removed");
        Require(UserSettings.Default.CurrentDir.AesKeys.DynamicKeys?.Any(key => key.Guid == dynamicGuid && key.Key == dynamicKey) == true,
            "Transient dynamic keys applied");
        Console.WriteLine($"Profile sync: saved={priorKeyCount}, merged={UserSettings.Default.CurrentDir.AesKeys.DynamicKeys?.Count ?? 0} dynamic keys");
        Console.WriteLine("PASS FModel bootstrap: isolated settings, game profile, no original settings overwrite");

        var timer = Stopwatch.StartNew();
        using var provider = new DefaultFileProvider(folder, SearchOption.AllDirectories,
            new VersionContainer(EGame.GAME_WutheringWaves), StringComparer.OrdinalIgnoreCase);
        provider.Initialize();
        var archives = provider.UnloadedVfs.Count + provider.MountedVfs.Count;
        provider.Mount();
        var keys = UserSettings.Default.CurrentDir.AesKeys;
        var submitted = new List<KeyValuePair<FGuid, FAesKey>>();
        if (keys.MainKey?.Length == 66) submitted.Add(new(default, new FAesKey(keys.MainKey)));
        if (keys.DynamicKeys != null)
            foreach (var key in keys.DynamicKeys.Where(k => k.IsValid)) submitted.Add(new(new FGuid(key.Guid), new FAesKey(key.Key)));
        provider.SubmitKeys(submitted);
        provider.PostMount();
        Console.WriteLine($"LIVE WuWa: archives={archives}, mounted={provider.MountedVfs.Count}, files={provider.Files.Count:N0}, pending={provider.UnloadedVfs.Count}, elapsed={timer.Elapsed.TotalSeconds:F1}s");
        Console.WriteLine($"Pending archives with encrypted indexes: {provider.UnloadedVfs.Count(v => v.IsEncrypted)}, required key GUIDs: {provider.RequiredKeys.Count}");
        Console.WriteLine($"Process memory: {Process.GetCurrentProcess().PrivateMemorySize64 / 1024 / 1024:N0} MiB; only archive indexes mounted");
        Require(archives > 0, "Real game archives discovered");
        if (provider.Files.Count > 0)
        {
            provider.Files.TryGetValue("Client/Content/Aki/WwiseAudio/Events/map_huodong_characttowertest.uasset", out var sample);
            sample ??= provider.Files.Values.FirstOrDefault(f => f.Path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase));
            Console.WriteLine("Sample package: " + sample?.Path);
            if (sample != null)
            {
                var package = provider.LoadPackage(sample);
                var export = package.GetExports().FirstOrDefault();
                Console.WriteLine($"Parsed package: exports={package.ExportMapLength}, first={export?.GetType().Name}");
                Require(export != null, "Real asset export parsed");
            }
        }
        else Console.WriteLine("NEEDS KEY: archive indexes remain locked; a valid key is required before package preview can be verified.");
        if (checkVideo) CheckVideo(provider, repo);
        if (inspectAudio) InspectAudioLinks(provider, repo);
        foreach (var pair in hashes) Require(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pair.Key))) == pair.Value, "Original FModel settings changed");
        return 0;
    }

    private static void CheckUsm(string repo)
    {
        var root = Path.Combine(repo, "tests/AnimeStudio.UnrealChecks/obj/usm-check");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        var ffmpeg = Path.Combine(repo, "ThirdParty/FFmpeg/bin/ffmpeg.exe");
        var ffprobe = Path.Combine(repo, "ThirdParty/FFmpeg/bin/ffprobe.exe");
        var ivf = Path.Combine(root, "tiny.ivf");
        var usm = Path.Combine(root, "synthetic.usm");
        try
        {
            RunMedia(ffmpeg, new[]
            {
                "-hide_banner", "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc=size=64x64:rate=10",
                "-t", "0.4", "-c:v", "libvpx-vp9", "-pix_fmt", "yuv420p", ivf,
            }, true);
            using (var stream = File.Create(usm))
            {
                WriteUsmChunk(stream, "CRID", []);
                WriteUsmChunk(stream, "@SFV", File.ReadAllBytes(ivf));
            }
            var entry = new OsGameFile(new FileInfo(usm), new VersionContainer(EGame.GAME_UE5_4));
            var assembly = typeof(UserSettings).Assembly;
            var leaseType = assembly.GetType("FModel.StudioVideoFile")!;
            var extract = leaseType.GetMethod("Extract", BindingFlags.Static | BindingFlags.NonPublic)!;
            using var lease = (IDisposable)extract.Invoke(null, [entry, CancellationToken.None])!;
            var output = (string)leaseType.GetProperty("FilePath")!.GetValue(lease)!;
            Require(File.Exists(output) && output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && new FileInfo(output).Length > 0,
                "USM extraction returns a converted MP4");
            var probe = RunMedia(ffprobe, new[]
            {
                "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name,width,height",
                "-of", "default=nw=1", output,
            }, false);
            Require(probe.Contains("codec_name=h264", StringComparison.OrdinalIgnoreCase) &&
                probe.Contains("width=64") && probe.Contains("height=64"), "Converted USM is playable H.264 MP4");
            Console.WriteLine("PASS USM integration: CRID/@SFV extraction, VP9 IVF to H.264 MP4, temporary file cleanup");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static void WriteUsmChunk(Stream stream, string kind, byte[] payload)
    {
        var header = new byte[32];
        Encoding.ASCII.GetBytes(kind, 0, 4, header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), (uint)(24 + payload.Length));
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8, 2), 24);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(14, 2), 0);
        stream.Write(header);
        stream.Write(payload);
    }

    private static void InspectAudioLinks(DefaultFileProvider provider, string repo)
    {
        if (inspectVideo500)
        {
            var movies = provider.Files.Values.Where(f => f is CUE4Parse.UE4.VirtualFileSystem.VfsEntry v && v.Vfs.Name.StartsWith("Video_500", StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var movie in movies) Console.WriteLine($"VIDEO500: {movie.Path}");
            foreach (var candidate in provider.Files.Values.Where(f => f.Path.Contains("M0395", StringComparison.OrdinalIgnoreCase)).Take(100))
                Console.WriteLine("M0395 MATCH: " + candidate.Path);
            var root500 = Path.Combine(repo, "tests/AnimeStudio.UnrealChecks/obj/audio-links-500");
            Directory.CreateDirectory(root500);
            foreach (var candidate in provider.Files.Values.Where(f => f.Path.Contains("M0395", StringComparison.OrdinalIgnoreCase) &&
                f.Path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && (f.Path.Contains("/WwiseAudio/Events/") || f.Name.StartsWith("DA_")))
                .GroupBy(f => f.Path).Select(g => g.First()))
            {
                provider.Files.TryGetValue(candidate.Path, out var current);
                var json = JsonConvert.SerializeObject(provider.LoadPackage(current ?? candidate).GetExports().ToArray(), Formatting.Indented);
                File.WriteAllText(Path.Combine(root500, candidate.Name + ".json"), json);
                Console.WriteLine($"VIDEO500 METADATA: {candidate.Name}, {json.Length} chars");
            }
            return;
        }
        var candidates = provider.Files.Values.Where(f => f.Path.Contains("M3_13_03", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Path).ToArray();
        Console.WriteLine("Movie ID matches: " + candidates.Length);
        foreach (var candidate in candidates.Take(90)) Console.WriteLine(candidate.Path);
        var root = Path.Combine(repo, "tests/AnimeStudio.UnrealChecks/obj/audio-links");
        Directory.CreateDirectory(root);
        foreach (var bank in candidates.Where(f => f.Extension.Equals("bnk", StringComparison.OrdinalIgnoreCase)))
        {
            using var ar = new CUE4Parse.UE4.Wwise.FWwiseArchive(bank.CreateReader());
            var reader = new CUE4Parse.UE4.Wwise.WwiseReader(ar, new CUE4Parse.UE4.Wwise.WwiseGameFileSource(bank));
            File.WriteAllText(Path.Combine(root, bank.Name + ".json"), JsonConvert.SerializeObject(reader, Formatting.Indented));
        }
        foreach (var entry in candidates.Where(f => f.Extension.Equals("uasset", StringComparison.OrdinalIgnoreCase)).Take(20))
        {
            try
            {
                var package = provider.LoadPackage(entry);
                var exports = package.GetExports().ToArray();
                var json = JsonConvert.SerializeObject(exports, Formatting.Indented);
                var path = Path.Combine(root, entry.Name + ".json");
                File.WriteAllText(path, json);
                Console.WriteLine($"METADATA {entry.Name}: {string.Join(",", exports.Select(e => e.GetType().Name).Distinct())}, {json.Length} chars -> {path}");
            }
            catch (Exception ex) { Console.WriteLine("METADATA FAILED " + entry.Path + ": " + ex.Message); }
        }
        foreach (var id in new[] { "817140007", "1043209021", "1068797994" })
        {
            var matches = provider.Files.Values.Where(f => f.Name.Equals(id + ".wem", StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var media in matches.Take(3))
            {
                var bytes = media.Read(new CUE4Parse.UE4.Assets.Objects.FByteBulkDataHeader(default, 64, 64, 0, default));
                Console.WriteLine($"LINKED AUDIO {id}: {media.Path}, {media.Size:N0} bytes, header={System.Text.Encoding.ASCII.GetString(bytes, 0, 4)}/{System.Text.Encoding.ASCII.GetString(bytes, 8, 4)}");
            }
            Require(matches.Length > 0, "Referenced Wwise media exists: " + id);
        }
    }

    private static void CheckVideo(DefaultFileProvider provider, string repo)
    {
        provider.Files.TryGetValue(inspectVideo500 ? "Client/Content/Aki/Movies/LevelA_Seq/03_8/M0395_Nvzhu.mp4" : "Client/Content/Aki/Movies/LevelB_Seq/03_7/M3_13_03_1_Nvzhu.mp4", out var entry);
        entry ??= provider.Files.Values.Where(f => f.Name.Equals("M3_13_03_1_Nvzhu.mp4", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Path).FirstOrDefault();
        if (entry == null) throw new FileNotFoundException("The reported MP4 asset was not found.");
        var assembly = typeof(UserSettings).Assembly;
        var leaseType = assembly.GetType("FModel.StudioVideoFile")!;
        var extract = leaseType.GetMethod("Extract", BindingFlags.Static | BindingFlags.NonPublic)!;
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { extract.Invoke(null, [entry, canceled.Token]); throw new Exception("Canceled video extraction was accepted"); }
        catch (TargetInvocationException ex) when (ex.InnerException is OperationCanceledException) { }
        using var lease = (IDisposable)extract.Invoke(null, [entry, CancellationToken.None])!;
        var path = (string)leaseType.GetProperty("FilePath")!.GetValue(lease)!;
        using (var stream = File.OpenRead(path))
            Require(SHA256.HashData(stream).SequenceEqual(SHA256.HashData(entry.Read())), "Chunked extraction must match original video bytes");
        Console.WriteLine($"PASS MP4 extraction: {entry.Path}, {entry.Size / 1024 / 1024} MiB, 1 MiB ranges, original bytes preserved, cancellation honored");
        var probe = new ProcessStartInfo(Path.Combine(repo, "ThirdParty/FFmpeg/bin/ffprobe.exe"))
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-v", "error", "-show_entries", "stream=index,codec_type,codec_name,channels,sample_rate", "-of", "json", path }) probe.ArgumentList.Add(arg);
        using (var process = Process.Start(probe)!)
        {
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, "Video stream inspection failed: " + error);
            using var info = JsonDocument.Parse(output);
            Console.WriteLine("MP4 streams: " + info.RootElement.GetProperty("streams").GetRawText());
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Match Application.Run's UI context even when test actions run between dispatcher frames.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        app.Resources.Add("BoolToVisibilityConverter", new BooleanToVisibilityConverter());
        foreach (var resource in new[] {
            "AdonisUI;component/ColorSchemes/Dark.xaml", "AdonisUI.ClassicTheme;component/Resources.xaml",
            "FModel;component/Views/Resources/Colors.xaml", "FModel;component/Views/Resources/Icons.xaml",
            "FModel;component/Views/Resources/Resources.xaml" })
        {
            try { app.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/" + resource, UriKind.Relative))); }
            catch (Exception ex) { throw new Exception("Failed to load FModel resource: " + resource, ex); }
        }
        var previewType = assembly.GetType("FModel.StudioVideoPreview")!;
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var audioType = assembly.GetType("FModel.StudioVideoAudio")!;
        var audioTracks = (Array)audioType.GetMethod("Discover", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [provider, entry, CancellationToken.None])!;
        Console.WriteLine($"Discovered {audioTracks.Length} tracks: " + string.Join("; ", audioTracks.Cast<object>()));
        Require(audioTracks.Length == (inspectVideo500 ? 4 : 3), "Unique related media, duplicate events/silence/opposite protagonist excluded");
        var trackType = audioTracks.GetValue(0)!.GetType();
        Require(audioTracks.Cast<object>().Count(t => (bool)trackType.GetField("DefaultEnabled")!.GetValue(t)!) == (inspectVideo500 ? 3 : 2),
            "SFX/music enabled, exactly one installed dialogue language/protagonist when available");
        Console.WriteLine("Related audio: " + string.Join("; ", audioTracks.Cast<object>()));
        var control = (UserControl)Activator.CreateInstance(previewType, BindingFlags.Instance | BindingFlags.NonPublic,
            null, [lease, entry.Name, audioTracks], null)!;
        var media = (MediaElement)previewType.GetField("media", flags)!.GetValue(control)!;
        media.Volume = 0;
        var seek = (Slider)previewType.GetField("seek", flags)!.GetValue(control)!;
        Exception? failure = null;
        var opened = false;
        media.MediaOpened += (_, _) => opened = true;
        media.MediaFailed += (_, args) => failure = args.ErrorException;
        var tabs = new FModel.ViewModels.TabControlViewModel();
        tabs.SelectedTab.Entry = entry;
        tabs.SelectedTab.GetType().GetProperty("VideoPreview")!.SetValue(tabs.SelectedTab, control);
        var tabControl = new TabControl { Name = "TabControlName", Style = (Style)app.FindResource("GameFilesTabControl"),
            ItemsSource = tabs.TabsItems, SelectedItem = tabs.SelectedTab,
            DataContext = new { CUE4Parse = new { TabControl = tabs } } };
        var window = new Window { Content = tabControl, Width = 900, Height = 600, Left = -10000, Top = -10000,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        NameScope.SetNameScope(window, new NameScope());
        window.RegisterName("TabControlName", tabControl);
        try
        {
            window.Show();
            PumpUntil(() => opened || failure != null, 15000);
            if (failure != null) throw new Exception("Windows video decoder failed", failure);
            Require(opened && media.NaturalVideoWidth > 0 && media.NaturalVideoHeight > 0,
                $"MP4 video stream opened (loaded={control.IsLoaded}, visible={control.IsVisible}, selected={tabControl.SelectedItem != null}, hasVideo={tabs.SelectedTab.HasVideo})");
            var videoWidth = media.NaturalVideoWidth;
            var videoHeight = media.NaturalVideoHeight;
            Console.WriteLine($"Windows playback: HasAudio={media.HasAudio}, IsMuted={media.IsMuted}, initial volume={media.Volume:F1}");
            var audio = previewType.GetField("audio", flags)!.GetValue(control)!;
            var voices = ((System.Collections.IEnumerable)audioType.GetField("voices", flags)!.GetValue(audio)!).Cast<object>().ToArray();
            object? Field(object voice, string name) => voice.GetType().GetField(name)!.GetValue(voice);
            var enabled = voices.Where(v => ((CheckBox)Field(v, "Check")!).IsChecked == true).ToArray();
            PumpUntil(() => enabled.All(v => (bool)Field(v, "Opened")!), 20000);
            Require(enabled.All(v => (bool)Field(v, "Opened")!), "Associated WEM decodes and opens as playable WAV");
            var wavePaths = new List<string>();
            foreach (var voice in enabled)
            {
                var wave = Field(voice, "Wave")!;
                var wavePath = (string)wave.GetType().GetProperty("FilePath")!.GetValue(wave)!;
                wavePaths.Add(wavePath);
                using var pcm = new BinaryReader(File.OpenRead(wavePath));
                Require(new string(pcm.ReadChars(4)) == "RIFF" && pcm.BaseStream.Length > 48000, "Decoded WAV contains PCM frames");
                pcm.BaseStream.Position = 44;
                var peak = 0;
                var samples = new byte[65536];
                int count;
                while ((count = pcm.BaseStream.Read(samples)) > 0)
                    for (var i = 0; i + 2 <= count; i += 2)
                        peak = Math.Max(peak, Math.Abs((int)System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(i, 2))));
                Require(peak > 8, "Decoded Wwise audio is not silent");
                Console.WriteLine($"PASS audio decode: {Path.GetFileName(wavePath)}, {pcm.BaseStream.Length:N0} bytes, peak={peak}");
                Require(((System.Windows.Media.MediaPlayer)Field(voice, "Player")!).Volume == 0, "QA audio remains muted");
            }
            PumpUntil(() => media.Position.TotalSeconds > .3, 5000);
            Require(media.Position.TotalSeconds > .3, "Video starts playing automatically");
            previewType.GetMethod("Pause")!.Invoke(control, null);
            var paused = media.Position;
            var wait = Stopwatch.StartNew(); PumpUntil(() => wait.ElapsedMilliseconds > 300, 1000);
            Require(Math.Abs((media.Position - paused).TotalSeconds) < .1, "Pause freezes position");
            Require(enabled.All(v => !(bool)Field(v, "Playing")!), "Pause stops all external audio");
            if (checkVideoExport) CheckMovieExport(control, previewType, path, repo, media.NaturalDuration.TimeSpan.TotalSeconds);
            seek.ApplyTemplate();
            var timelineTrack = (System.Windows.Controls.Primitives.Track)seek.Template.FindName("PART_Track", seek);
            Require(seek.ActualHeight >= 28 && timelineTrack.Thumb.ActualHeight >= 20, "Dedicated timeline has a visible, usable drag handle");
            var beforeDrag = media.Position;
            timelineTrack.Thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
            timelineTrack.Thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(70, 0)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            Require(seek.Value > beforeDrag.TotalSeconds && Math.Abs(media.Position.TotalSeconds - beforeDrag.TotalSeconds) < .1,
                "Dragging previews new time without constantly reseeking video/audio");
            timelineTrack.Thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(70, 0, false)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
            Require(Math.Abs(media.Position.TotalSeconds - seek.Value) < .1, "Releasing the playhead seeks the video");
            Console.WriteLine("PASS playback bar: visible track/thumb, drag routing, deferred seek on release");
            seek.Value = Math.Min(2, media.NaturalDuration.TimeSpan.TotalSeconds / 2);
            Require(Math.Abs(media.Position.TotalSeconds - seek.Value) < .1, "Seek updates playback position");
            Require(enabled.All(v => Math.Abs(((System.Windows.Media.MediaPlayer)Field(v, "Player")!).Position.TotalSeconds - media.Position.TotalSeconds) < .2),
                "Video seek updates all external audio positions");
            previewType.GetMethod("Play", flags)!.Invoke(control, null);
            var syncWait = Stopwatch.StartNew(); PumpUntil(() => syncWait.ElapsedMilliseconds > 700, 2000);
            Require(enabled.All(v => (bool)Field(v, "Playing")! && Math.Abs(((System.Windows.Media.MediaPlayer)Field(v, "Player")!).Position.TotalSeconds - media.Position.TotalSeconds) < .3),
                "Video/audio advance together after seek and resume");
            var vocal = voices.Single(v => ((CheckBox)Field(v, "Check")!).IsChecked != true);
            if (inspectVideo500)
            {
                var view = (Border)audioType.GetProperty("View")!.GetValue(audio)!;
                var rows = (StackPanel)((ScrollViewer)view.Child).Content;
                var language = rows.Children.OfType<StackPanel>().SelectMany(p => p.Children.Cast<object>()).OfType<ComboBox>().Single();
                Require((string)language.SelectedItem == "ko", "Installed Korean dialogue is selected by default");
                language.SelectedItem = "ja";
                PumpUntil(() => (bool)Field(vocal, "Opened")!, 10000);
                Require((bool)Field(vocal, "Playing")! && voices.Where(v => (bool)Field(v, "Track")!.GetType().GetField("Dialogue")!.GetValue(Field(v, "Track"))!)
                    .Count(v => ((CheckBox)Field(v, "Check")!).IsChecked == true) == 1, "Language switch plays one voice and stops the previous language");
                language.SelectedItem = "ko";
                Require(((CheckBox)Field(vocal, "Check")!).IsChecked == false, "Restoring Korean disables Japanese voice");
                Console.WriteLine("PASS localized movie: compact M0395 ID, shared SFX/music once, female protagonist, Korean/Japanese dialogue switching");
            }
            ((CheckBox)Field(vocal, "Check")!).IsChecked = true;
            PumpUntil(() => (bool)Field(vocal, "Opened")! || ((TextBlock)Field(vocal, "State")!).Text.Contains("Failed"), 20000);
            Console.WriteLine($"Vocal: opened={Field(vocal, "Opened")}, playing={Field(vocal, "Playing")}, loading={Field(vocal, "Loading")}, state={((TextBlock)Field(vocal, "State")!).Text}, error={((TextBlock)Field(vocal, "State")!).ToolTip}, video={media.Position.TotalSeconds:F2}");
            Require((bool)Field(vocal, "Opened")! && (bool)Field(vocal, "Playing")!, "Optional vocal joins at current video position");
            wavePaths.Add((string)Field(vocal, "Wave")!.GetType().GetProperty("FilePath")!.GetValue(Field(vocal, "Wave"))!);
            ((CheckBox)Field(vocal, "Check")!).IsChecked = false;
            Require(!(bool)Field(vocal, "Playing")!, "Disabling optional audio pauses it");
            previewType.GetMethod("Stop", flags)!.Invoke(control, null);
            Require(media.Position.TotalSeconds < .1 && enabled.All(v => !(bool)Field(v, "Playing")! &&
                ((System.Windows.Media.MediaPlayer)Field(v, "Player")!).Position.TotalSeconds < .1), "Stop resets video and external audio");
            var musicTrack = Field(enabled[0], "Track")!;
            musicTrack.GetType().GetField("Offset")!.SetValue(musicTrack, 10d);
            seek.Value = 2;
            previewType.GetMethod("Play", flags)!.Invoke(control, null);
            Require(!(bool)Field(enabled[0], "Playing")! && (bool)Field(enabled[1], "Playing")!, "Positive offset delays only the selected track");
            musicTrack.GetType().GetField("Offset")!.SetValue(musicTrack, -1d);
            audioType.GetMethod("Sync", flags)!.Invoke(audio, [true]);
            Require((bool)Field(enabled[0], "Playing")! &&
                Math.Abs(((System.Windows.Media.MediaPlayer)Field(enabled[0], "Player")!).Position.TotalSeconds - media.Position.TotalSeconds - 1) < .2,
                "Negative offset seeks forward in the selected audio");
            musicTrack.GetType().GetField("Offset")!.SetValue(musicTrack, 0d);
            ((CheckBox)previewType.GetField("loop", flags)!.GetValue(control)!).IsChecked = true;
            seek.Value = Math.Max(0, seek.Maximum - .3);
            PumpUntil(() => media.Position.TotalSeconds < 1 && enabled.All(v => (bool)Field(v, "Playing")!), 8000);
            Console.WriteLine($"Loop: position={media.Position.TotalSeconds:F3}/{seek.Maximum:F3}, audio=" + string.Join("; ", enabled.Select(v => $"playing={Field(v, "Playing")}, offset={Field(v, "Track")!.GetType().GetField("Offset")!.GetValue(Field(v, "Track"))}, pos={((System.Windows.Media.MediaPlayer)Field(v, "Player")!).Position.TotalSeconds:F3}")));
            Require(media.Position.TotalSeconds < 1 && enabled.All(v => (bool)Field(v, "Playing")!), "Video loop restarts all selected audio");
            var afterLoop = Stopwatch.StartNew(); PumpUntil(() => afterLoop.ElapsedMilliseconds > 800, 2000);
            Require(media.Position.TotalSeconds is > .1 and < 3 && enabled.All(v => (bool)Field(v, "Playing")! &&
                Math.Abs(((System.Windows.Media.MediaPlayer)Field(v, "Player")!).Position.TotalSeconds - media.Position.TotalSeconds) < .3),
                "Loop continues from beginning with synchronized audio");
            previewType.GetMethod("Pause")!.Invoke(control, null);
            var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)control.ActualWidth, (int)control.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(control);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using (var shot = File.Create(Path.Combine(repo, "tests/AnimeStudio.UnrealChecks/obj/video-audio-preview.png"))) png.Save(shot);
            window.Content = null;
            PumpUntil(() => media.Source == null, 2000);
            Require(media.Source == null && File.Exists(path), "Inactive tab releases decoder but keeps disk-backed video");
            Require(voices.All(v => Field(v, "Player") == null), "Inactive tab releases every external audio player");
            window.Content = tabControl;
            PumpUntil(() => voices.Where(v => ((CheckBox)Field(v, "Check")!).IsChecked == true).All(v => (bool)Field(v, "Opened")!), 10000);
            Require(enabled.All(v => (bool)Field(v, "Opened")!), "Returning to tab reopens selected audio");
            Require(enabled.All(v => !(bool)Field(v, "Playing")!), "Returning to tab keeps media paused");
            tabs.RemoveTab();
            PumpUntil(() => !File.Exists(path) && wavePaths.All(p => !File.Exists(p)), 4000);
            Require(!File.Exists(path) && wavePaths.All(p => !File.Exists(p)), "Closing video deletes video/audio temporary files");
            Console.WriteLine("PASS related Wwise audio: dedup, non-silent PCM, optional vocal, shared pause/seek/resume, tab release/reopen and cleanup");
            Console.WriteLine($"PASS MP4 player: {videoWidth}×{videoHeight}, automatic playback, pause, seek, tab suspension and temporary-file cleanup");
        }
        finally { ((IDisposable)control).Dispose(); window.Close(); }
    }

    private static void PumpUntil(Func<bool> done, int timeoutMs)
    {
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { if (done() || elapsed.ElapsedMilliseconds >= timeoutMs) frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
    }

    private sealed class CallbackProgress(Action<string> action) : IProgress<string>
    {
        public void Report(string message) => action(message);
    }

    private static void CheckMovieExport(UserControl control, Type previewType, string source, string repo, double duration)
    {
        var root = Path.Combine(repo, "tests/AnimeStudio.UnrealChecks/obj/video-export");
        Directory.CreateDirectory(root);
        var destination = Path.Combine(root, inspectVideo500 ? "M0395_Nvzhu_with_audio.mp4" : "M3_13_03_1_Nvzhu_with_audio.mp4");
        var export = previewType.GetMethod("ExportToAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var job = (Task)export.Invoke(control, [destination, true, CancellationToken.None, new CallbackProgress(Console.WriteLine)])!;
        PumpUntil(() => job.IsCompleted, 60000);
        Require(job.IsCompleted, "Video export finishes"); job.GetAwaiter().GetResult();
        var ffmpeg = Path.Combine(repo, "dist/StudioHub/Unreal/ffmpeg/ffmpeg.exe");
        var ffprobe = Path.Combine(repo, "ThirdParty/FFmpeg/bin/ffprobe.exe");
        using var info = JsonDocument.Parse(RunMedia(ffprobe, "-v", "error", "-show_streams", "-show_format", "-of", "json", destination));
        var streams = info.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var audio = streams.Single(s => s.GetProperty("codec_type").GetString() == "audio");
        Require(audio.GetProperty("codec_name").GetString() == "aac" && audio.GetProperty("channels").GetInt32() == 2 && audio.GetProperty("sample_rate").GetString() == "48000", "Exported MP4 contains stereo AAC 48 kHz");
        var outputDuration = double.Parse(info.RootElement.GetProperty("format").GetProperty("duration").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        Require(Math.Abs(outputDuration - duration) < .15, "Mixed audio follows full video duration");
        var originalHash = RunMedia(ffmpeg, "-v", "error", "-i", source, "-map", "0:v:0", "-c:v", "copy", "-f", "hash", "-hash", "sha256", "-").Trim();
        var savedHash = RunMedia(ffmpeg, "-v", "error", "-i", destination, "-map", "0:v:0", "-c:v", "copy", "-f", "hash", "-hash", "sha256", "-").Trim();
        Require(originalHash.StartsWith("SHA256=") && savedHash == originalHash, "Video packet payloads are identical (no video re-encode)");
        var levels = RunMedia(ffmpeg, ["-hide_banner", "-i", destination, "-map", "0:a:0", "-af", "volumedetect", "-vn", "-f", "null", "-"], stderr: true);
        Require(levels.Contains("mean_volume:") && !levels.Contains("mean_volume: -inf"), "Exported mixed audio is audible signal even when preview monitor volume is zero");
        var player = new System.Windows.Media.MediaPlayer { Volume = 0 };
        var savedOpened = false;
        Exception? savedFailure = null;
        player.MediaOpened += (_, _) => savedOpened = true;
        player.MediaFailed += (_, e) => savedFailure = e.ErrorException;
        try
        {
            player.Open(new Uri(destination)); player.Play();
            PumpUntil(() => savedOpened || savedFailure != null, 10000);
            Require(savedOpened && savedFailure == null && player.HasAudio && player.HasVideo, "Saved MP4 opens in Windows playback with video and audio");
        }
        finally { player.Close(); }
        Console.WriteLine($"PASS MP4 export: {destination}, AAC stereo, full {outputDuration:F3}s, original video hash preserved, non-silent mix");
        var canceledOutput = Path.Combine(root, "cancellation-target.mp4");
        File.WriteAllText(canceledOutput, "original-output-must-survive");
        var before = SHA256.HashData(File.ReadAllBytes(canceledOutput));
        using var cancellation = new CancellationTokenSource();
        var cancelProgress = new CallbackProgress(message => { if (message.StartsWith("Exporting MP4", StringComparison.Ordinal)) cancellation.Cancel(); });
        var canceledJob = (Task)export.Invoke(control, [canceledOutput, true, cancellation.Token, cancelProgress])!;
        PumpUntil(() => canceledJob.IsCompleted, 60000);
        Require(canceledJob.IsCompleted, "Canceled video export stops");
        try { canceledJob.GetAwaiter().GetResult(); throw new Exception("Canceled export completed unexpectedly"); }
        catch (OperationCanceledException) { }
        Require(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(canceledOutput))), "Cancellation preserves an existing output file");
        Require(!Directory.EnumerateFiles(root, "*.partial.mp4").Any(), "Cancellation/success leave no staging MP4 behind");
        Console.WriteLine("PASS MP4 export cancellation: process stopped, previous output preserved, partial output removed");
        CheckExportOffsets(previewType.Assembly, ffmpeg, root);
    }

    private static void CheckExportOffsets(Assembly assembly, string ffmpeg, string root)
    {
        var tinyVideo = Path.Combine(root, "offset-fixture.mp4");
        RunMedia(ffmpeg, "-v", "error", "-y", "-f", "lavfi", "-i", "color=c=black:s=32x32:r=10:d=4", "-an", "-c:v", "mpeg4", tinyVideo);
        var tone = Path.Combine(root, "offset-tone.wav");
        using (var writer = new BinaryWriter(File.Create(tone)))
        {
            const int frames = 48000 * 3, bytes = frames * 4;
            writer.Write("RIFF"u8); writer.Write(bytes + 36); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((short)1); writer.Write((short)2); writer.Write(48000); writer.Write(192000); writer.Write((short)4); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(bytes);
            for (var i = 0; i < frames; i++)
            {
                var value = i < 48000 ? (short)0 : (short)(4000 * Math.Sin(2 * Math.PI * 440 * i / 48000));
                writer.Write(value); writer.Write(value);
            }
        }
        var entry = new CUE4Parse.FileProvider.Objects.OsGameFile(new FileInfo(tone), new VersionContainer(EGame.GAME_WutheringWaves));
        var trackType = assembly.GetType("FModel.StudioVideoExportTrack")!;
        var exporter = assembly.GetType("FModel.StudioVideoExport")!.GetMethod("SaveAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        void Save(string source, string target, double offset, double trim, bool noTracks = false)
        {
            var tracks = Array.CreateInstance(trackType, noTracks ? 0 : 1);
            if (!noTracks) tracks.SetValue(Activator.CreateInstance(trackType, [entry, "known tone", offset, trim]), 0);
            var task = (Task)exporter.Invoke(null, [source, target, tracks, 4d, true, CancellationToken.None, null])!;
            PumpUntil(() => task.IsCompleted, 15000);
            Require(task.IsCompleted, "Offset fixture export finishes"); task.GetAwaiter().GetResult();
        }
        double Mean(string file, double start)
        {
            var filter = $"atrim=start={start.ToString(System.Globalization.CultureInfo.InvariantCulture)}:duration=0.25,volumedetect";
            var text = RunMedia(ffmpeg, ["-hide_banner", "-i", file, "-map", "0:a:0", "-af", filter, "-vn", "-f", "null", "-"], true);
            var match = System.Text.RegularExpressions.Regex.Match(text, @"mean_volume:\s*(-inf|-?[\d.]+)");
            Require(match.Success, "Audio level window measured");
            return match.Groups[1].Value == "-inf" ? double.NegativeInfinity : double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        var positive = Path.Combine(root, "positive-offset.mp4"); Save(tinyVideo, positive, 1, 1);
        Require(Mean(positive, .2) < -60 && Mean(positive, 1.3) > -35, "Positive offset delays audio; source trim removes leading source silence");
        var negative = Path.Combine(root, "negative-offset.mp4"); Save(tinyVideo, negative, -1, 0);
        Require(Mean(negative, .2) > -35 && Mean(negative, 3.3) < -60, "Negative offset advances audio; shorter audio is padded to video duration");
        var passthrough = Path.Combine(root, "embedded-audio-copy.mp4"); Save(positive, passthrough, 0, 0, true);
        Require(SHA256.HashData(File.ReadAllBytes(positive)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(passthrough))), "Existing embedded audio is preserved byte-for-byte");
        Console.WriteLine("PASS export timing: positive/negative offsets, source trim, silence padding, embedded-audio passthrough");
    }

    private static string RunMedia(string executable, params string[] arguments) => RunMedia(executable, arguments, false);
    private static string RunMedia(string executable, string[] arguments, bool stderr)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        var text = output.GetAwaiter().GetResult(); var errors = error.GetAwaiter().GetResult();
        Require(process.ExitCode == 0, "Media check failed: " + errors);
        return stderr ? errors : text;
    }

    private static void CheckKeyMerge(Type bootstrap)
    {
        var first = new DynamicKey { Guid = new string('a', 32), Key = "0x" + new string('1', 64), Name = "existing" };
        var added = new DynamicKey { Guid = new string('b', 32), Key = "0x" + new string('2', 64), Name = "new" };
        var target = new GameSettings { AesKeys = new AesResponse { DynamicKeys = [first] } };
        var source = new GameSettings { AesKeys = new AesResponse { DynamicKeys = [
            new DynamicKey { Guid = first.Guid.ToUpperInvariant(), Key = "0x" + new string('3', 64) }, added] } };
        bootstrap.GetMethod("MergeMissingKeys", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [target, source]);
        Require(target.AesKeys.DynamicKeys.Count == 2, "Missing key merged without duplicate GUIDs");
        Require(target.AesKeys.DynamicKeys[0].Key == first.Key, "Existing key preserved");
        Require(!ReferenceEquals(target.AesKeys.DynamicKeys[1], added), "Imported key is copied");
        Console.WriteLine("PASS key migration: existing Hub profile receives missing Debug keys; existing GUID values preserved");
    }

    private static void Require(bool value, string message) { if (!value) throw new Exception(message); }
}
