using AnimeStudio;
using System.Diagnostics;

internal static class ZzzAudioChecks
{
    internal static void Inspect(string root, string only = null)
    {
        int matched = 0, resolved = 0, partial = 0, failed = 0;
        foreach (var video in Directory.EnumerateFiles(Path.Combine(root, "Video"), "*.usm", SearchOption.AllDirectories).DistinctBy(Path.GetFileNameWithoutExtension))
        {
            if (only != null && !Path.GetFileName(video).Equals(only, StringComparison.OrdinalIgnoreCase)) continue;
            if (FolderAssetCatalog.FindCachedTimelineSources(root, Path.GetFileNameWithoutExtension(video) + "_Timeline").Length == 0) continue;
            matched++;
            try
            {
                var cues = ZzzTimelineAudio.Read(video, null, ZzzVideoAudio.Language(video));
                var plan = ZzzVideoAudio.Find(video, cues: cues?.Length > 0 ? cues : null);
                if (plan == null) throw new Exception("No original audio cues/media");
                if (plan.Warning == null) resolved++; else partial++;
                Console.WriteLine($"{(plan.Warning == null ? "PASS" : "PARTIAL")} {Path.GetFileName(video)}: {cues.Length} cues / {plan.Media.Length} media {plan.Warning}");
            }
            catch (Exception e) { failed++; Console.WriteLine($"FAIL {Path.GetFileName(video)}: {e}"); }
        }
        Console.WriteLine($"INSTALLED AUDIT matched={matched}, resolved={resolved}, partial={partial}, failed={failed}");
    }
    internal static void Run(string root, string timelineSource)
    {
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS ZZZ audio: " + message); }
        string video = Path.Combine(root, "Video/HD/Procedure/C025_EP010.usm");
        using var catalog = new FolderAssetCatalog(GameManager.GetGameByType(GameType.ZZZ));
        catalog.BuildSources(new[] { timelineSource }, false, CancellationToken.None);
        var cues = ZzzTimelineAudio.Read(video, catalog, "KR");
        Check(cues.Length == 13 && cues.Count(c => c.Event.StartsWith("Play_vo_")) == 11, "original timeline selects the Korean voice/SFX tracks only");
        Check(Math.Abs(cues.First(c => c.Event == "Play_vo_C025_EP010_Belle_01").Start - 4.6333333333) < 1e-6, "voice start is read from the serialized timeline, including language-specific timing");
        var cachedSources = FolderAssetCatalog.FindCachedTimelineSources(root, "C025_EP010_Timeline");
        Check(cachedSources.Contains(timelineSource, StringComparer.OrdinalIgnoreCase), "existing folder metadata locates the original timeline without reopening the workspace");
        var automatic = ZzzTimelineAudio.Read(video, null, "KR");
        Check(automatic != null && automatic.SequenceEqual(cues), "opening a video alone restores the same verified Korean audio cues");
        Check(FolderAssetCatalog.FindCachedTimelineSources(Path.Combine(root, "../OtherGame"), "C025_EP010_Timeline").Length == 0, "cached timeline hints cannot cross game folders");
        var plan = ZzzVideoAudio.Find(video, cues: cues);
        Check(plan.Media.Length == 15 && plan.Media.Count(m => m.Localized) == 12, "all 15 original event layers resolve, including 11 spoken lines and the localized SFX track");
        var incomplete = ZzzVideoAudio.Find(video, cues: cues.Append(new("Play_SmithStudio_Regression_Missing", 0, 0, 1)).ToArray());
        Check(incomplete.Media.SequenceEqual(plan.Media) && incomplete.Warning?.Contains("Play_SmithStudio_Regression_Missing") == true,
            "one unavailable event preserves verified audio and explicitly reports the incomplete connection");
        Check(plan.Media.Any(m => Path.GetFileName(m.Path) == "SoundBank_Kr_0.pck") && plan.Media.Any(m => Path.GetFileName(m.Path) == "Streamed_Kr_0.pck"), "voices in BNK DATA and complete streamed media are both resolved");
        Check(plan.Media.Where(m => m.Delay == 0).All(m => m.Duration > 1), "one-second event trigger clips do not truncate long sounds");
        var before = Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-VideoAudio-*").ToHashSet();
        using (var source = UsmVideoSource.Prepare(video))
        using (var decoder = new VideoDecoder(source.VideoPath))
        using (var audio = VideoAudioSource.OpenZzzCompanion(video, decoder.Info.Duration, catalog: catalog))
        {
            Check(audio.Decoder.Info.Channels == 2 && audio.Decoder.Info.SampleRate == 48000 && Math.Abs(audio.Decoder.Info.Duration - decoder.Info.Duration) < .01, "mixed PCM has the full video duration, 48 kHz stereo");
            byte[] first = new byte[16384], again = new byte[16384];
            audio.Decoder.Seek(5 * 48000); Check(audio.Decoder.Read(first) > 0 && first.Any(b => b != 0), "original mix decodes to nonzero PCM after the first voice cue");
            audio.Decoder.Seek(5 * 48000); audio.Decoder.Read(again);
            Check(first.SequenceEqual(again), "seeking the mixed track is deterministic");
            audio.Decoder.Seek(2 * 48000); Array.Clear(again); audio.Decoder.Read(again);
            Check(again.Any(b => b != 0), "BGM/SFX continues after the one-second event trigger");
        }
        Check(!Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-VideoAudio-*").Except(before).Any(), "decoded stems and mixed audio are removed on close");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        bool stopped = false; try { VideoAudioSource.OpenZzzCompanion(video, 45, cancelled.Token, catalog); } catch (OperationCanceledException) { stopped = true; }
        Check(stopped && !Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-VideoAudio-*").Except(before).Any(), "cancelled selections do not leave temporary audio");
        Check(ZzzVideoAudio.FindRoot(Path.Combine(root, "../OtherGame/video.usm")) == null, "other games are not connected to ZZZ audio");
    }
}
