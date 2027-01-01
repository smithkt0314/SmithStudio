using AnimeStudio;
using AnimeStudio.GUI;
using Newtonsoft.Json;
using System.Collections;
using System.Reflection;

internal static class Program
{
    static readonly TextWriter Output = Console.Out, Diagnostic = Console.Error;
    static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
    static Program() { }
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (_, name) =>
            {
                var path = Path.Combine(AppContext.BaseDirectory, name.Name + ".dll");
                if (!File.Exists(path)) path = Path.GetFullPath(Path.Combine("dist/StudioHub/Unity", name.Name + ".dll"));
                return File.Exists(path) ? System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
            };
            var assembly = typeof(AssetItem).Assembly;
            var profiles = GameProfileCatalog.GetProfiles();
            Require(profiles.Any(p => p.Name == "Zenless Zone Zero" && p.Variants.Select(v => v.Type).SequenceEqual(new[] { "ZZZ", "ZZZ_CB1", "ZZZ_CB2" })), "Unity profile catalog retains all HoYo variants");
            Require(profiles.Any(p => p.Variants.Any(v => v.Type == "PGR_GLB_KR")), "Unity profile catalog includes region-specific profiles");
            var consume = assembly.GetType("AnimeStudio.GUI.UnityLaunchProfile")!.GetMethod("Consume", BindingFlags.Static | BindingFlags.NonPublic)!;
            Game? SelectStartup(string type, string name, string? key = null)
            {
                Environment.SetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_TYPE", type);
                Environment.SetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_NAME", name);
                Environment.SetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_KEY", key);
                var selected = (Game?)consume.Invoke(null, null);
                Require(Environment.GetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_TYPE") == null &&
                    Environment.GetEnvironmentVariable("SMITHSTUDIO_UNITY_PROFILE_KEY") == null, "Startup profile and key are consumed once");
                return selected;
            }
            Require(SelectStartup("ZZZ_CB1", "CBT 1")?.Type == GameType.ZZZ_CB1, "Startup game version is resolved by stable identity");
            Require(SelectStartup("PGR_GLB_KR", "Punishing Gray Raven - Global/Korea")?.Type == GameType.PGR_GLB_KR, "Startup regional key profile resolves correctly");
            Require(SelectStartup("ZZZ", "CBT 1") == null && SelectStartup("obsolete", "Live") == null, "Stale or mismatched startup identities do not select another game");
            var custom = SelectStartup("UnityCNCustomKey", "UnityCN Custom Key", new string('a', 32));
            Require(custom is UnityCNGame cn && cn.Key.Key == new string('a', 32), "Custom startup key reaches the selected parser profile");
            Require(SelectStartup("UnityCNCustomKey", "UnityCN Custom Key", "invalid") == null, "Malformed custom startup key rejected");
            using (var about = new AboutForm()) Require(about.Text.Contains("SmithStudio"), "Unity About window uses SmithStudio branding");
            Output.WriteLine("PASS startup profile: shared game/version/region catalog, stable identity, transient key, stale selection fallback, SmithStudio branding");
            var videoType = assembly.GetType("AnimeStudio.GUI.VideoPreviewControl")!;
            using (var video = (Control)Activator.CreateInstance(videoType, true)!)
            using (var damagedFrame = new System.Drawing.Bitmap(8, 8))
            {
                var picture = (PictureBox)videoType.GetField("picture", Hidden)!.GetValue(video)!;
                picture.Image = damagedFrame;
                videoType.GetField("pendingFrame", Hidden)!.SetValue(video, true);
                string? reported = null;
                videoType.GetEvent("PreviewError")!.AddEventHandler(video, (Action<string>)(message => reported = message));
                videoType.GetMethod("FailPlayback", Hidden)!.Invoke(video, new object[] { "Invalid video data" });
                Require(picture.Image == null && reported == "Invalid video data" &&
                    !(bool)videoType.GetField("pendingFrame", Hidden)!.GetValue(video)! &&
                    !(bool)videoType.GetField("playing", Hidden)!.GetValue(video)!, "Video decode failure pauses playback and removes the damaged frame");
            }
            Output.WriteLine("PASS video failure: damaged image removed, playback stopped, error remains available");
            var summaryType = assembly.GetType("AnimeStudio.GUI.ExportReviewSummary")!;
            var summary = Activator.CreateInstance(summaryType, true)!;
            var add = summaryType.GetMethod("Add", Hidden)!;
            for (int i = 0; i < 100000; i++) add.Invoke(summary, new object[] { "Texture_" + i, ClassIDType.Texture2D, 2048L });
            add.Invoke(summary, new object[] { "Animation_idle", ClassIDType.AnimationClip, -1L });
            Require((int)summaryType.GetProperty("Count", Hidden)!.GetValue(summary)! == 100001, "export asset count");
            Require((long)summaryType.GetProperty("KnownBytes", Hidden)!.GetValue(summary)! == 204800000, "known serialized bytes");
            Require(((ICollection)summaryType.GetProperty("Samples", Hidden)!.GetValue(summary)!).Count == 40, "bounded sample memory for large exports");
            Require((int)summaryType.GetProperty("UnknownSizes", Hidden)!.GetValue(summary)! == 1, "unknown size is separate");
            Output.WriteLine("PASS export summary: 100,001 rows, accurate counts, only 40 sample rows retained");

            var root = Path.GetFullPath("artifacts/workspace-check/" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var statePath = Path.Combine(root, "workspace.json");
            var animator = new CatalogAsset("Animator_A", "assets/A", Path.Combine(root, "source"), "CAB_A", 1234,
                ClassIDType.Animator, 44, 0, 999);
            var state = new WorkspaceState { SplitRatio = .6, ClipWidth = 280, ShowLog = true, LogHeight = 180,
                Bounds = new System.Drawing.Rectangle(80, 100, 1400, 850), Maximized = true, ExportDirectory = root };
            state.Save(statePath);
            var loaded = WorkspaceState.Read(statePath)!;
            Require(loaded.SplitRatio == .6 && loaded.ClipWidth == 280 && loaded.ShowLog && loaded.LogHeight == 180
                && loaded.Bounds == state.Bounds && loaded.Maximized, "window layout roundtrip");
            var legacy = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(statePath));
            legacy["Browser"] = Newtonsoft.Json.Linq.JObject.Parse("{\"Input\":{\"Paths\":[\"Z:/unavailable/game\"]},\"Game\":999999,\"Animator\":\"obsolete asset reference\"}");
            File.WriteAllText(statePath, legacy.ToString());
            loaded = WorkspaceState.Read(statePath)!;
            Require(loaded.SplitRatio == .6 && loaded.Bounds == state.Bounds, "legacy source state ignored without losing layout");
            loaded.Save(statePath);
            Require(Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(statePath))["Browser"] == null, "resaved layout excludes folders, maps and Animator references");
            var corruptPath = Path.Combine(root, "corrupt.json"); File.WriteAllText(corruptPath, "{");
            RequireThrows<JsonException>(() => WorkspaceState.Read(corruptPath));
            File.WriteAllText(corruptPath, "{\"Version\":99}");
            RequireThrows<InvalidDataException>(() => WorkspaceState.Read(corruptPath));
            Output.WriteLine("PASS workspace: layout preserved; legacy folder/Animator state ignored and removed on save; corrupt/unsupported state handled");

            var method = typeof(AssetItem).Assembly.GetType("AnimeStudio.GUI.WorkspaceErrorGuide")!.GetMethod("For", BindingFlags.Static | BindingFlags.NonPublic)!;
            var missing = (string)method.Invoke(null, new object[] { new FileNotFoundException() })!;
            var eof = (string)method.Invoke(null, new object[] { new EndOfStreamException() })!;
            var dll = (string)method.Invoke(null, new object[] { new DllNotFoundException() })!;
            Require(missing.Contains("원본") && eof.Contains("Unity") && dll.Contains("x64"), "specific recovery guidance");
            Output.WriteLine("PASS error guidance: missing source, parse failure and native decoder have different actions");

            var dialogType = assembly.GetType("AnimeStudio.GUI.ExportReviewDialog")!;
            var enumType = dialogType.GetConstructors(Hidden).Single().GetParameters()[2].ParameterType;
            var animatorSummary = Activator.CreateInstance(summaryType, true)!;
            add.Invoke(animatorSummary, new object[] { "Animator_A", ClassIDType.Animator, 128L });
            var directReview = summaryType.GetMethod("IsAnimatorOnlyConvert", Hidden)!;
            Require((bool)directReview.Invoke(animatorSummary, new[] { Enum.Parse(enumType, "Convert") })!, "Animator Convert must go directly to clip review");
            Require(!(bool)directReview.Invoke(animatorSummary, new[] { Enum.Parse(enumType, "Raw") })!, "Raw export must keep ordinary review");
            add.Invoke(animatorSummary, new object[] { "Texture_A", ClassIDType.Texture2D, 1024L });
            Require(!(bool)directReview.Invoke(animatorSummary, new[] { Enum.Parse(enumType, "Convert") })!, "mixed export must retain source summary");
            var animatorDialogType = assembly.GetType("AnimeStudio.GUI.AnimatorExportDialog")!;
            using (var animatorDialog = (Form)Activator.CreateInstance(animatorDialogType, Hidden, null,
                new object[] { null!, animator, root, CancellationToken.None }, null)!)
            {
                var clipEntries = Enumerable.Range(0, 250).Select(i => new CatalogAsset("Clip_" + (i % 10), "assets/clips", "fixture", "CAB_Clips",
                    i + 1, ClassIDType.AnimationClip, 32, 0, i)).ToArray();
                animatorDialogType.GetMethod("PopulateClips", Hidden)!.Invoke(animatorDialog, new object[] { clipEntries });
                CatalogAsset[] Selected() => (CatalogAsset[])animatorDialogType.GetMethod("SelectedClips", Hidden)!.Invoke(animatorDialog, null)!;
                Require(Selected().Length == 0, "wait for explicit clip selection by default");
                var list = (ListView)animatorDialogType.GetField("clips", Hidden)!.GetValue(animatorDialog)!;
                _ = list.Handle; // Native ListView sends ItemChecked notifications only after handle creation.
                Require(list.Items.Count == 250, "all compatible clips are displayed, including duplicate names");
                list.Items[5].Checked = true; list.Items[249].Checked = true;
                var chosenIds = new[] { ((CatalogAsset)list.Items[5].Tag!).PathID, ((CatalogAsset)list.Items[249].Tag!).PathID };
                Require(Selected().Length == 2 && Selected().All(c => chosenIds.Contains(c.PathID)), "only explicitly checked clips go to exporter");
                animatorDialogType.GetMethod("SetClipsChecked", Hidden)!.Invoke(animatorDialog, new object[] { false });
                Require(Selected().Length == 0, "explicit model-only selection");
                animatorDialogType.GetMethod("SetClipsChecked", Hidden)!.Invoke(animatorDialog, new object[] { true });
                Require(Selected().Length == 250 && Selected().Select(c => c.PathID).Distinct().Count() == 250, "check all includes every compatible clip");
                list.Items[5].Checked = false;
                Require(Selected().Length == 249 && !Selected().Any(c => c.PathID == ((CatalogAsset)list.Items[5].Tag!).PathID), "only explicitly unchecked clip excluded");
                var count = (Label)animatorDialogType.GetField("fileCount", Hidden)!.GetValue(animatorDialog)!;
                Require(count.Text.Contains("249") && count.Text.Contains("250"), "review includes model plus selected clip FBX count: " + count.Text);
                ((CancellationTokenSource)animatorDialogType.GetField("cancel", Hidden)!.GetValue(animatorDialog)!).Dispose();
            }
            Output.WriteLine("PASS Animator export: direct clip picker; all 250 candidates visible; only checked clips exported; check-all and FBX counts");
            var destination = Path.Combine(root, "unconfirmed-export");
            using var dialog = (Form)Activator.CreateInstance(dialogType, Hidden, null,
                new object[] { summary, destination, Enum.Parse(enumType, "Convert"), "Selected across pages" }, null)!;
            if (args.Contains("--review")) Application.Run(dialog);
            else
            {
                var timer = new System.Windows.Forms.Timer { Interval = 200 };
                timer.Tick += (_, _) => { timer.Stop(); dialog.DialogResult = DialogResult.Cancel; dialog.Close(); };
                dialog.Shown += (_, _) => timer.Start();
                Require(dialog.ShowDialog() == DialogResult.Cancel, "cancel review"); timer.Dispose();
            }
            Require(!Directory.Exists(destination), "canceling review creates no output directory or files");
            Output.WriteLine("PASS export review cancellation: no destination created");
            Output.WriteLine("OUTPUT " + root);
            return 0;
        }
        catch (Exception error) { File.AppendAllText(Path.GetFullPath("artifacts/workspace-test-errors.log", RepoRoot), error.ToString() + Environment.NewLine); Diagnostic.WriteLine(error); return 1; }
    }
    static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    static void RequireThrows<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
}
