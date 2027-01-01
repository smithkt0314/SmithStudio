using AnimeStudio.Yuna;
using System.Diagnostics;
using System.IO;

internal static class FullPreviewAudit
{
    public static async Task<int> Run(string source, bool retry)
    {
        string root = Path.GetFullPath("artifacts/YunaChecks");
        using var archive = YunaPackage.Open(source, cacheDirectory: Path.Combine(root, "real-cache"));
        string report = Path.Combine(root, "full-preview-audit.tsv");
        var previous = retry ? File.ReadAllLines(report).Where(s => !s.StartsWith("PASS\t")).Select(s => s.Split('\t')[1]).ToHashSet() : null;
        var entries = archive.Entries.Where(e => e.Type == "SCSP" && (previous == null || previous.Contains(e.Path))).ToArray();
        using var writer = new StreamWriter(retry ? Path.Combine(root, "full-preview-retry.tsv") : report) { AutoFlush = true };
        int done = 0, failed = 0; object gate = new(); var clock = Stopwatch.StartNew();
        await Parallel.ForEachAsync(entries, new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (entry, token) =>
        {
            string result;
            try
            {
                var player = await YunaSpinePlayer.LoadAsync(archive, entry, token);
                foreach (string animation in player.Animations)
                {
                    player.SetAnimation(animation); player.Loop = false;
                    foreach (float fraction in new[] { 0f, .5f, 1f })
                    {
                        player.Seek(player.Duration * fraction); player.Render(32, 32, token: token);
                    }
                }
                if (player.Animations.Length == 0) player.Render(32, 32, token: token);
                result = $"PASS\t{entry.Path}\t{player.Animations.Length} animations; {player.PageCount} pages";
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                result = $"FAIL\t{entry.Path}\t{ex.GetType().Name}: {ex.Message.Replace('\n', ' ').Replace('\r', ' ')}";
            }
            lock (gate)
            {
                writer.WriteLine(result); done++;
                if (done % 250 == 0 || done == entries.Length) Console.WriteLine($"{done}/{entries.Length}: {failed} failed, {clock.Elapsed}");
            }
        });
        Console.WriteLine($"AUDIT {entries.Length} files; {failed} failed; {clock.Elapsed}");
        return failed == 0 ? 0 : 1;
    }
}
