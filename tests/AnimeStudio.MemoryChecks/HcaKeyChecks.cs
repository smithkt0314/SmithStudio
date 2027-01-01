using AnimeStudio;
using System.Diagnostics;

internal static class HcaKeyChecks
{
    internal static void Run(string[] paths)
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS HCA finder: " + message); }
        string source = paths[0];
        const ulong key = 0x00DF4ED46995B1BC;
        using (var probe = new HcaKeyProbe(source, 1))
        {
            Check(probe.Info.Encrypted != 0 && probe.Info.Subkey == 0, "selected ACB HCA and subkey inspected");
            Check(probe.Test(key) > 0 && probe.Test(0x005AB197E2034D68) < 0, "actual decoder accepts correct key and rejects incorrect key");
            string extracted = Path.GetFullPath("artifacts/hca-key-fixtures/source.hca"); Directory.CreateDirectory(Path.GetDirectoryName(extracted)!);
            probe.CopyTo(extracted, CancellationToken.None);
            Check(File.Exists(extracted) && new FileInfo(extracted).Length > 1000, "HCA extracted from ACB without a PCM allocation");
        }
        var progress = new Progress<string>(Console.WriteLine);
        var clock = Stopwatch.StartNew();
        var found = HcaKeyFinder.Find(source, 1, progress, CancellationToken.None);
        Check(found.Candidates.Any(c => c.Key == key && c.CanApply && c.Passed >= 2 && c.Failed == 0), "known key is validated across sampled bank tracks");
        Console.WriteLine($"Known scan {clock.Elapsed.TotalSeconds:0.00}s / tracks={found.TracksTested}");
        using (var automatic = new VgmAudioDecoder(source, 1))
        using (var chosen = new VgmAudioDecoder(source, 1, key))
        {
            var a = new byte[16384]; var b = new byte[16384]; int na = automatic.Read(a), nb = chosen.Read(b);
            Check(na == nb && a.SequenceEqual(b), "explicit selected key produces the same PCM as automatic decode");
        }
        try { HcaKeyFinder.Find(source, 1, progress, new CancellationToken(true)); throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { Check(true, "pre-canceled search does not start native scanning"); }
        var tempBefore = Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-HcaKeys-*").ToHashSet();
        clock.Restart();
        var recovered = HcaKeyFinder.Find(source, 1, progress, CancellationToken.None, deep: true);
        foreach (var candidate in recovered.Candidates) Console.WriteLine($"Recovered {candidate.Key:X16} decode={candidate.DecodeScore} validation={candidate.Validation} statistic={candidate.RecoveryScore}");
        Check(recovered.Candidates.Any(c => c.CanApply && (c.Key & 0x00FFFFFFFFFFFFFF) == key), "CriCodecs recovers the actual low-56 key and passes independent decoder checks");
        Check(!Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-HcaKeys-*").Except(tempBefore).Any(), "deep recovery releases mapped HCA files and temporary staging");
        Console.WriteLine($"Recovery {clock.Elapsed.TotalSeconds:0.00}s");
        using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20)))
        {
            clock.Restart();
            try { HcaKeyFinder.Find(source, 1, progress, cancellation.Token, deep: true); throw new Exception("expected in-flight cancellation"); }
            catch (OperationCanceledException) { Check(clock.Elapsed.TotalSeconds < 5, "in-flight recovery cancels cooperatively"); }
        }
        Check(!Directory.GetDirectories(Path.GetTempPath(), "AnimeStudio-HcaKeys-*").Except(tempBefore).Any(), "cancellation removes temporary staging");
        foreach (string path in paths[1..])
        {
            ulong expected = 0x005AB197E2034D68;
            using var probe = new HcaKeyProbe(path);
            if (Path.GetExtension(path) == ".awb") Check(probe.Info.Subkey == 0x1234, "AWB subkey is read from the container");
            Check(probe.Test(expected) > 0 && probe.Test(key) < 0, "fixture with unknown key rejects PGR and validates its own key");
            var candidate = HcaKeyFinder.Find(path, 1, progress, CancellationToken.None);
            Check(candidate.Candidates.Any(c => c.CanApply && c.Key == expected), "unknown key falls through known list to recovery: " + Path.GetFileName(path));
            using var decoded = new VgmAudioDecoder(path, 1, expected);
            Check(decoded.Read(new byte[8192]) > 0, "recovered key applies to preview/export stream with its AWB subkey");
        }
    }
}
