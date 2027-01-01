using AnimeStudio;
using System.Diagnostics;

internal static class UsmKeyChecks
{
    internal static void Run(string path)
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS USM recovery: " + message); }
        var temps = Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-Video-*").ToHashSet();
        var watch = Stopwatch.StartNew();
        var found = UsmKeyFinder.Find(path);
        Check(found.Key == 0x00DF4ED46995B1BC && found.FramesChecked >= 24, "upstream recover-key finds PGR key and validates beginning/middle/end frames");
        Console.WriteLine($"Recovery + decode validation: {watch.Elapsed.TotalSeconds:0.00}s / {found.FramesChecked} frames");
        using (var source = UsmVideoSource.Prepare(path, found.Key))
        using (var decoder = new VideoDecoder(source.VideoPath))
        {
            int frames = 0; double previous = 0;
            while (decoder.Read()) { if (frames == 0) Check(decoder.Position < 0.05, "initial nonfatal packet no longer drops the opening frames"); CheckTimestamp(decoder.Position, ref previous); if (++frames > 10000) throw new Exception("unbounded decode"); }
            Check(frames == 2284 && previous > 95 && decoder.RejectedDataCount == 0, $"reported 95-second movie decodes through EOF without damaged frames: {frames} frames, {previous:0.00}s");
            decoder.Seek(0); Check(decoder.Read(), "replay survives initial rejected packet");
        }
        bool rejected = false;
        try {
            using var source = UsmVideoSource.Prepare(path, 0x005AB197E2034D68); using var decoder = new VideoDecoder(source.VideoPath);
            for (int i = 0; i < 16; i++) if (!decoder.Read()) { rejected = true; break; }
            decoder.Seek(decoder.Info.Duration / 2);
            for (int i = 0; i < 8; i++) if (!decoder.Read()) { rejected = true; break; }
            rejected |= decoder.RejectedDataCount != 0;
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException) { rejected = true; }
        Check(rejected, "bounded packet recovery still rejects an incorrect key");
        try { UsmKeyFinder.Find(path, new CancellationToken(true)); throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { Check(true, "pre-canceled recovery does not start"); }
        Check(!Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-Video-*").Except(temps).Any(), "candidate validation removes temporary streams");
    }
    private static void CheckTimestamp(double current, ref double previous)
    { if (current + 0.001 < previous) throw new Exception("timestamp regressed"); previous = current; }
}
