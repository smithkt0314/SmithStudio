using AnimeStudio;
using System.Diagnostics;
using System.Security.Cryptography;

internal static class ZzzVideoChecks
{
    internal static void Run(string root)
    {
        static void Check(bool ok, string message)
        { if (!ok) throw new Exception(message); Console.WriteLine("PASS ZZZ video: " + message); }
        string sample = Path.Combine(root, "Video", "HD", "Activity", "ActivityNewMecha_MoveTutorial1.usm");
        Check(UsmKnownKeys.TryGet(sample, null, out var key) && key == 0x00C9FB12E917000D,
            "file-specific VP9 mask key is selected automatically from the ZZZ folder");
        Check(UsmKnownKeys.TryGet("ActivityNewMecha_MoveTutorial1.usm", "ZZZ", out var profileKey) && profileKey == key,
            "selected ZZZ profile also resolves resource names without an absolute game path");
        Check(!UsmKnownKeys.TryGet("ActivityNewMecha_MoveTutorial1.usm", "SR", out _) &&
            !UsmKnownKeys.TryGet("ActivityNewMecha_MoveTutorial1.usm", "PGR_GLB_KR", out _), "keys remain scoped to their game");
        Check(UsmKnownKeys.TryGet(Path.Combine(root, "Video", "HD", "Hollow", "Test01.usm"), null, out var hollow) && hollow == 0x00BE07E2629A61F4 &&
            UsmKnownKeys.TryGet(Path.Combine(root, "Video", "HD", "CoverMap", "Metro", "Test01.usm"), null, out var metro) && metro == 0x000C49A5449B2150,
            "identically named videos use their distinct path-specific keys");
        var oldTemps = Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-Video-*").ToHashSet();
        string staged;
        using (var source = UsmVideoSource.Prepare(sample))
        using (var decoder = new VideoDecoder(source.VideoPath))
        {
            staged = source.VideoPath;
            Check(decoder.Info.Width == 568 && decoder.Info.Height == 320 && Math.Abs(decoder.Info.Duration - 4.25) < .01,
                "reported movie dimensions and duration are preserved");
            int frames = 0; byte[] first = null; bool changed = false;
            while (decoder.Read())
            {
                var hash = SHA256.HashData(decoder.Pixels);
                first ??= hash; changed |= !hash.SequenceEqual(first);
                if (++frames > 102) throw new Exception("Unexpected extra VP9 frames");
            }
            Check(frames == 102 && changed && decoder.RejectedDataCount == 0, "all 102 VP9 frames decode without rejected data");
            decoder.Seek(0);
            Check(decoder.Read() && SHA256.HashData(decoder.Pixels).SequenceEqual(first), "replay restores the original first frame");
            decoder.Seek(2);
            Check(decoder.Read() && decoder.Position >= 2 - 1.0 / 24, "seeking reaches the requested time");
            var output = Path.GetFullPath("artifacts/usm-zzz/preview.png"); Directory.CreateDirectory(Path.GetDirectoryName(output));
            var tool = Path.Combine(AppContext.BaseDirectory, "media", "ffmpeg.exe");
            using var process = new Process { StartInfo = new(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true } };
            foreach (var argument in new[] { "-hide_banner", "-v", "error", "-y", "-ss", "1", "-i", staged, "-frames:v", "1", output }) process.StartInfo.ArgumentList.Add(argument);
            process.Start(); string error = process.StandardError.ReadToEnd(); process.WaitForExit();
            Check(process.ExitCode == 0 && File.Exists(output) && error.Length == 0, "independent FFmpeg decode produces an error-free preview image");
        }
        Check(!File.Exists(staged), "temporary video is removed after closing");
        bool invalid = false;
        try
        {
            using var source = UsmVideoSource.Prepare(sample, 0);
            using var decoder = new VideoDecoder(source.VideoPath);
            while (decoder.Read()) { }
            invalid = decoder.RejectedDataCount != 0;
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException) { invalid = true; }
        Check(invalid, "explicit zero remains an override rather than silently replacing a user-supplied key");
        var result = UsmKeyFinder.Find(sample);
        Check(result.Key == key && result.FramesChecked >= 24, "Recover key validates the published key before statistical guesses");
        Check(!Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-Video-*").Except(oldTemps).Any(), "successful and rejected key checks leave no temporary streams");
    }
}
