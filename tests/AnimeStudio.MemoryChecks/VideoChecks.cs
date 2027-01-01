using AnimeStudio;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

internal static class VideoChecks
{
    internal static void Run(string[] samples)
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS video: " + message); }
        ulong? key = null;
        if (samples.Length >= 2 && samples[0] == "--key")
        { key = Convert.ToUInt64(samples[1], 16); samples = samples[2..]; }
        Check(VideoFileFormats.IsVideoPath("movie.usm") && VideoFileFormats.IsVideoPath("movie.sfd") && !VideoFileFormats.IsVideoPath("asset.bin"), "video classification includes CRI containers without hijacking generic assets");
        foreach (string sample in samples)
        {
            string temp;
            byte[] first;
            using (var source = UsmVideoSource.Prepare(sample, key))
            {
                temp = source.VideoPath;
                Console.WriteLine($"Source {sample}\nVideo {temp} / audio {source.AudioPath}");
                var process = Process.GetCurrentProcess(); process.Refresh(); long before = process.PrivateMemorySize64;
                using var decoder = new VideoDecoder(source.VideoPath);
                var info = decoder.Info;
                Console.WriteLine($"Format {info.Width}x{info.Height} {info.FrameRate} fps duration={info.Duration}");
                Check(decoder.Read() && info.Width > 0 && info.Height > 0 && info.FrameRate > 0, "first BGRA frame decodes");
                first = SHA256.HashData(decoder.Pixels);
                double previous = decoder.Position; int frames = 1; bool changed = false;
                while (frames < 120 && decoder.Read())
                {
                    if (decoder.Position + 0.001 < previous) throw new Exception("Non-monotonic frame timestamp " + frames);
                    changed |= !SHA256.HashData(decoder.Pixels).SequenceEqual(first);
                    previous = decoder.Position; frames++;
                }
                Check(frames > 1 && changed, "successive frames change during playback");
                Check(decoder.RejectedDataCount == 0, "playback contains no rejected packets or corrupt frames");
                decoder.Seek(0); Check(decoder.Read() && SHA256.HashData(decoder.Pixels).SequenceEqual(first), "seek/replay restores the first frame");
                if (info.Duration > 1)
                { double target = Math.Min(info.Duration / 2, 2); decoder.Seek(target); Check(decoder.Read() && decoder.Position >= target - 1 / info.FrameRate, "seek decodes from a preceding keyframe to requested time"); }
                process.Refresh(); long growth = process.PrivateMemorySize64 - before;
                Check(growth < 300L * 1024 * 1024, "120 frames use bounded memory: growth=" + growth / 1024 + " KiB");
                if (source.AudioPath != null)
                {
                    try
                    {
                        using var audio = new VgmAudioDecoder(source.AudioPath);
                        Check(audio.Read(new byte[8192]) > 0, "video audio stream decodes");
                    }
                    catch (NotSupportedException) when (source.AudioPath == sample)
                    { Console.WriteLine("Silent / unsupported audio container is optional for video preview"); }
                }
            }
            if (!string.Equals(temp, sample, StringComparison.OrdinalIgnoreCase)) Check(!File.Exists(temp), "temporary compressed tracks removed after closing video");
            using var catalog = new FolderAssetCatalog(new Game(GameType.Normal, "Unity"));
            catalog.BuildSources(new[] { sample }, false, CancellationToken.None);
            Check(catalog.Count == 1 && catalog.Read(0).Type == ClassIDType.VideoClip, "shared catalog exposes loose video as VideoClip");
        }
        var root = Path.GetFullPath("artifacts/video-check"); Directory.CreateDirectory(root);
        string broken = Path.Combine(root, "broken.usm");
        var bytes = new byte[32]; "CRID"u8.CopyTo(bytes); BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 1000); bytes[9] = 24;
        File.WriteAllBytes(broken, bytes);
        var oldTemps = Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-Video-*").ToHashSet();
        try { using var bad = UsmVideoSource.Prepare(broken); throw new Exception("expected malformed chunk failure"); }
        catch (InvalidDataException) { }
        Check(!Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-Video-*").Except(oldTemps).Any(), "malformed USM cleans staged files");
        try { using var canceled = UsmVideoSource.Prepare(broken, token: new CancellationToken(true)); throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { }
        Check(!Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-Video-*").Except(oldTemps).Any(), "canceled USM demux cleans staged files");
    }
}
