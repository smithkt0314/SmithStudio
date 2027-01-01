using AnimeStudio;
using AnimeStudio.GUI;
using System.Diagnostics;
using System.Reflection;

internal static class Program
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly Type VideoType = typeof(AssetItem).Assembly.GetType("AnimeStudio.GUI.VideoPreviewControl")!;
    static SynchronizationContext UiContext;
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS video UI: " + message); }
    static object Get(object target, string name) => target.GetType().GetField(name, Hidden)!.GetValue(target)!;
    static object Call(object target, string name, params object[] arguments)
    { SynchronizationContext.SetSynchronizationContext(UiContext); if (name == "OpenAsync" && arguments.Length == 5) arguments = arguments.Concat(new object[] { null! }).ToArray(); return target.GetType().GetMethod(name, Hidden)!.Invoke(target, arguments)!; }
    static void Wait(Task task)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(2); if (watch.Elapsed.TotalSeconds > 30) throw new TimeoutException("UI operation stalled"); }
        task.GetAwaiter().GetResult(); SynchronizationContext.SetSynchronizationContext(UiContext);
    }
    static void Pump(int milliseconds)
    { var watch = Stopwatch.StartNew(); while (watch.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(2); } }
    static double Offset(object video) => (double)Get(video, "offset");
    static Task Seek(object video, double seconds) => (Task)Call(video, "SeekAsync", seconds);
    static void Tool(params string[] arguments)
    {
        using var process = new Process { StartInfo = new(Path.Combine(AppContext.BaseDirectory, "media/ffmpeg.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true } };
        foreach (var arg in new[] { "-hide_banner", "-v", "error", "-y" }.Concat(arguments)) process.StartInfo.ArgumentList.Add(arg);
        process.Start(); string error = process.StandardError.ReadToEnd(); process.WaitForExit();
        Check(process.ExitCode == 0, "fixture generation: " + error);
    }
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            using var video = (Control)Activator.CreateInstance(VideoType, true)!;
            video.Size = new(900, 650); video.CreateControl();
            UiContext = new WindowsFormsSynchronizationContext(); SynchronizationContext.SetSynchronizationContext(UiContext);
            string root = Path.GetFullPath("artifacts/video-playback-check"); Directory.CreateDirectory(root);
            var linksType = typeof(AssetItem).Assembly.GetType("AnimeStudio.GUI.VideoAudioLinks")!;
            string linksPath = Path.Combine(root, "test-audio-links.json"); File.Delete(linksPath);
            VideoType.GetField("audioLinks", Hidden)!.SetValue(video, Activator.CreateInstance(linksType, Hidden, null, new object[] { linksPath }, null));
            string movie = Path.Combine(root, "aac.mp4"), silent = Path.Combine(root, "silent.mp4"), wave = Path.Combine(root, "external.wav");
            Tool("-f", "lavfi", "-i", "testsrc2=size=160x90:rate=24", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", "4", "-c:v", "mpeg4", "-g", "24", "-c:a", "aac", movie);
            Tool("-i", movie, "-an", "-c:v", "copy", silent);
            Tool("-f", "lavfi", "-i", "sine=frequency=660:sample_rate=48000", "-t", "6", "-c:a", "pcm_s16le", wave);
            string guardMovie = Path.Combine(root, "guard.mp4");
            Tool("-f", "lavfi", "-i", "testsrc2=size=568x90:rate=24", "-t", "0.25", "-c:v", "mpeg4", "-an", guardMovie);
            using (var decoder = new VideoDecoder(guardMovie))
            {
                var guarded = Enumerable.Repeat((byte)0xA5, decoder.Pixels.Length + 256).ToArray();
                var handle = typeof(VideoDecoder).GetField("handle", Hidden)!.GetValue(decoder);
                var read = typeof(VideoDecoder).GetMethod("as_video_read", BindingFlags.Static | BindingFlags.NonPublic)!;
                var arguments = new object[] { handle!, guarded, decoder.Info.Width * 4, 0.0, new byte[1024], 1024 };
                Check((int)read.Invoke(null, arguments)! == 1 && guarded.Skip(decoder.Pixels.Length).All(b => b == 0xA5), "native frame conversion never writes past the managed pixel buffer");
            }
            var temps = Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-VideoAudio-*").ToHashSet();
            using (var audio = VideoAudioSource.Open(movie))
            {
                Check(audio.Decoder != null && audio.Decoder.Info.Duration > 3.9, "MP4 AAC is decoded through the FFmpeg fallback");
                byte[] pcm = new byte[16384]; Check(audio.Decoder!.Read(pcm) > 0 && pcm.Any(b => b != 0), "embedded audio produces nonzero PCM");
            }
            using (var audio = VideoAudioSource.Open(silent)) Check(audio.Decoder == null && audio.Note.Contains("오디오 트랙"), "silent movies are identified explicitly");
            Check(FMOD.Factory.System_Create(out var system) == FMOD.RESULT.OK, "FMOD creation");
            try
            {
                system.setOutput(FMOD.OUTPUTTYPE.NOSOUND_NRT);
                Check(system.init(16, FMOD.INITFLAGS.STREAM_FROM_UPDATE, IntPtr.Zero) == FMOD.RESULT.OK, "silent test output initialized");
                string failure = null; VideoType.GetEvent("PreviewError")!.AddEventHandler(video, (Action<string>)(error => failure = error));
                Wait((Task)Call(video, "OpenAsync", AudioInput.FromFile(movie), system, 0UL, CancellationToken.None, null!)); Call(video, "Pause");
                Check(Get(video, "session") != null && failure == null, "real preview opens embedded video and sound");
                var session = Get(video, "session");
                Check(Get(session, "Audio") != null && Get(session, "Channel") != null, "audio is connected to FMOD");
                Wait(Seek(video, 2.5));
                var channel = (FMOD.Channel)Get(session, "Channel");
                channel.getPosition(out var ms, FMOD.TIMEUNIT.MS);
                Check(Math.Abs(Offset(video) - 2.5) < .06 && Math.Abs(ms / 1000.0 - Offset(video)) < .05, "seek positions video and audio on the same timestamp");
                using (var image = new System.Drawing.Bitmap(video.Width, video.Height))
                { video.DrawToBitmap(image, video.ClientRectangle); image.Save(Path.Combine(root, "preview-ui.png")); }
                var seeks = new[] { Seek(video, .4), Seek(video, 3), Seek(video, 1.2) }; Wait(Task.WhenAll(seeks));
                Check(Math.Abs(Offset(video) - 1.2) < .06, "rapid seeks keep only the latest requested position");
                ((FMOD.Channel)Get(session, "Channel")).stop();
                Wait(Seek(video, .7)); channel = (FMOD.Channel)Get(session, "Channel");
                Check(channel.isPlaying(out var alive) == FMOD.RESULT.OK && alive, "seeking after audio stopped recreates its playback channel");
                Call(video, "Start"); Wait(Seek(video, 1.8));
                Check((bool)Get(video, "playing"), "seeking during playback resumes automatically"); Call(video, "Pause");
                var bar = (Control)Get(video, "seek"); bar.Dock = DockStyle.None; bar.Width = 800;
                double duration = ((VideoDecoder)Get(session, "Video")).Info.Duration;
                Call(bar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 600, 15, 0));
                Call(bar, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 600, 15, 0));
                Pump(180);
                Check(Math.Abs(Offset(video) / duration - .75) < .03, $"one timeline click seeks to its absolute location (position={Offset(video):F3}, duration={duration:F3}, width={bar.Width})");
                Call(bar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 600, 15, 0));
                Call(bar, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, 205, 15, 0));
                Call(bar, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 205, 15, 0)); Pump(180);
                Check(Math.Abs(Offset(video) / duration - .25) < .03 && !(bool)Get(video, "playing"), "dragging to an earlier point preserves the paused state");
                Wait(Seek(video, 2)); Wait((Task)Call(video, "ConnectAudioAsync", wave, 0));
                channel = (FMOD.Channel)Get(session, "Channel"); channel.getPosition(out ms, FMOD.TIMEUNIT.MS);
                Check(Math.Abs(ms / 1000.0 - Offset(video)) < .05 && ((VgmAudioDecoder)Get(session, "Audio")).Info.Duration > 5.9, "external audio connects at the current video time");
                Check(File.Exists(linksPath), "explicit audio and track selection are remembered as metadata");
                int ticks = 0; var playbackTimer = (System.Windows.Forms.Timer)Get(video, "timer"); playbackTimer.Tick += (_, _) => ticks++;
                ((CheckBox)Get(video, "loop")).Checked = true;
                Wait(Seek(video, duration)); Call(video, "Start"); Pump(1000);
                Check(failure == null && (bool)Get(video, "playing") && Offset(video) < duration - .5, $"looping restarts video and audio without deadlocking (error={failure}, playing={Get(video, "playing")}, seeking={Get(video, "seeking")}, decoding={Get(video, "decoding")}, pending={Get(video, "pendingFrame")}, position={Offset(video):F3}, ticks={ticks}, timer={playbackTimer.Enabled})");
                Call(video, "Pause"); Call(video, "Clear");
                VideoType.GetField("audioLinks", Hidden)!.SetValue(video, Activator.CreateInstance(linksType, Hidden, null, new object[] { linksPath }, null));
                Wait((Task)Call(video, "OpenAsync", AudioInput.FromFile(movie), system, 0UL, CancellationToken.None, null!)); Call(video, "Pause");
                Check(((VgmAudioDecoder)Get(Get(video, "session"), "Audio")).Info.Duration > 5.9 && ((Label)Get(video, "audioStatus")).Text.Contains("Auto-connected"), "reopening the movie automatically reconnects the explicitly chosen audio");
                var links = Get(video, "audioLinks"); Call(links, "Forget", movie); Call(video, "Clear");
                Check(Call(links, "Find", movie) == null, "forget link removes automatic pairing");
                File.WriteAllText(linksPath, "{invalid json");
                Wait((Task)Call(video, "OpenAsync", AudioInput.FromFile(movie), system, 0UL, CancellationToken.None, null!)); Call(video, "Pause");
                Check(Get(Get(video, "session"), "Audio") != null, "corrupt optional pairing metadata does not prevent embedded audio playback"); Call(video, "Clear");
                File.Delete(linksPath);
                if (args.Length > 0)
                {
                    string zzz = args[0]; Check(UsmKnownKeys.TryGet(zzz, null, out var key), "ZZZ file key resolved");
                    Wait((Task)Call(video, "OpenAsync", AudioInput.FromFile(zzz), system, key, CancellationToken.None, null!)); Call(video, "Pause");
                    Check(Get(Get(video, "session"), "Audio") == null && ((Label)Get(video, "audioStatus")).Text.Contains("별도"), "actual ZZZ USM reports its missing embedded audio");
                    Wait(Seek(video, 2)); Check(Math.Abs(Offset(video) - 2) < .06, "actual ZZZ IVF seeks correctly through the UI");
                    Wait((Task)Call(video, "ConnectAudioAsync", wave, 0));
                    Check(Get(Get(video, "session"), "Channel") != null, "separate audio can be attached to a silent ZZZ movie"); Call(video, "Clear");
                    Wait((Task)Call(video, "OpenAsync", AudioInput.FromFile(zzz), system, key, CancellationToken.None, null!)); Call(video, "Pause");
                    Check(Get(Get(video, "session"), "Channel") != null && ((Label)Get(video, "audioStatus")).Text.Contains("Auto-connected"), "actual ZZZ movie automatically restores its saved audio link"); Call(video, "Clear");
                }
                if (args.Length > 2)
                {
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    using var catalog = new FolderAssetCatalog(GameManager.GetGameByType(GameType.ZZZ));
                    catalog.BuildSources(new[] { args[1] }, false, CancellationToken.None);
                    Check(catalog.FailedFiles == 0 && catalog.TotalCount > 0, "cutscene timeline bundle loads with native decompression available");
                    string cutscene = args[2]; Check(UsmKnownKeys.TryGet(cutscene, null, out var cutsceneKey), "cutscene video key resolves");
                    Wait((Task)Call(video, "OpenAsync", AudioInput.FromFile(cutscene), system, cutsceneKey, CancellationToken.None, null!, catalog)); Call(video, "Pause");
                    var cutsceneSession = Get(video, "session");
                    Check(cutsceneSession != null && Get(cutsceneSession, "Channel") != null && ((Label)Get(video, "audioStatus")).Text.Contains("original timeline"), "ZZZ movie automatically connects its Korean voice/SFX timeline without a saved link: " + ((Label)Get(video,"audioStatus")).Text + "; error=" + failure);
                    Wait(Seek(video, 15.5)); var cutsceneChannel = (FMOD.Channel)Get(cutsceneSession, "Channel");
                    cutsceneChannel.getPosition(out var position, FMOD.TIMEUNIT.MS);
                    Check(Math.Abs(position / 1000.0 - Offset(video)) < .05, "original ZZZ mix and movie seek to the same timestamp");
                    Call(video, "Clear");
                    Wait((Task)Call(video, "OpenAsync", AudioInput.FromFile(cutscene), system, cutsceneKey, CancellationToken.None, null!, null!)); Call(video, "Pause");
                    Check(Get(Get(video, "session"), "Channel") != null && ((Label)Get(video, "audioStatus")).Text.Contains("original timeline"), "opening only the USM also auto-connects original Korean audio from existing metadata");
                    Call(video, "Clear");
                }
                Check(!Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-VideoAudio-*").Except(temps).Any(), "audio fallback temporary files are released");
            }
            finally { Call(video, "Clear"); system.release(); }
            LayoutChecks(video, root);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    static void LayoutChecks(Control video, string root)
    {
        var ui = typeof(AssetItem).Assembly.GetType("AnimeStudio.GUI.StudioUi")!;
        ui.GetProperty("Dark", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, true);
        ui.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { video });
        var toolbar = (ScrollableControl)video.Controls.Cast<Control>().Single(c => c.AccessibleName == "Video controls");
        foreach (float scale in new[] { 1f, 1.5f, 2f })
        {
            using var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            actions.Controls.AddRange(new Control[] { new Button { Text = "Open folder", AutoSize = true }, new Button { Text = "Open files", AutoSize = true }, new Button { Text = "Animator Library", AutoSize = true } });
            using var identity = new Panel(); identity.Controls.Add(new Label { Text = "SmithStudio · Unity", AutoSize = true });
            using var header = (Control)ui.GetMethod("WorkspaceHeader", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { identity, actions })!;
            using var host = new Panel { Size = new(1200, 400) }; host.Controls.Add(header);
            var fonts = new List<System.Drawing.Font>();
            void ScaleFonts(Control c)
            {
                var font = new System.Drawing.Font("Segoe UI", 9 * scale); fonts.Add(font); c.Font = font;
                foreach (Control child in c.Controls) ScaleFonts(child);
            }
            ui.GetMethod("Apply", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { header });
            ScaleFonts(header); header.PerformLayout(); host.PerformLayout();
            foreach (Control button in actions.Controls)
                Check(button.Bottom <= actions.ClientSize.Height && button.RectangleToScreen(button.ClientRectangle).Bottom <= header.RectangleToScreen(header.ClientRectangle).Bottom,
                    $"workspace header button fits at {scale * 100:F0}% font scaling: {button.Text}");
            using (var image = new System.Drawing.Bitmap(host.Width, header.Height))
            { header.DrawToBitmap(image, new System.Drawing.Rectangle(0, 0, host.Width, header.Height)); image.Save(Path.Combine(root, $"header-{scale * 100:F0}.png")); }
            foreach (var font in fonts) font.Dispose();
        }
        foreach (var size in new[] { new System.Drawing.Size(900, 650), new System.Drawing.Size(430, 420) })
        {
            video.Size = size; video.Visible = true; video.PerformLayout();
            foreach (string name in new[] { "play", "attachAudio", "forgetAudio", "apply" })
            {
                var button = (Control)Get(video, name); toolbar.ScrollControlIntoView(button); toolbar.PerformLayout();
                var bounds = button.RectangleToScreen(button.ClientRectangle); var visible = toolbar.RectangleToScreen(toolbar.ClientRectangle);
                Check(bounds.Top >= visible.Top && bounds.Bottom <= visible.Bottom && bounds.Right <= visible.Right,
                    $"video toolbar keeps {name} reachable at {size.Width}x{size.Height}");
            }
            toolbar.AutoScrollPosition = System.Drawing.Point.Empty;
            using var image = new System.Drawing.Bitmap(video.Width, video.Height); video.DrawToBitmap(image, video.ClientRectangle);
            image.Save(Path.Combine(root, $"toolbar-{size.Width}.png"));
        }
    }
}
