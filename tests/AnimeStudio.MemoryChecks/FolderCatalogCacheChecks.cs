using AnimeStudio;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

internal static class FolderCatalogCacheChecks
{
    internal static void Benchmark(string folder)
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        var cache = Path.GetFullPath("artifacts/folder-cache-benchmark-" + Guid.NewGuid().ToString("N"));
        string expected = null;
        foreach (var mode in new[] { "uncached", "cold", "warm" })
        {
            GC.Collect(); GC.WaitForPendingFinalizers();
            using var catalog = new FolderAssetCatalog(game);
            long peak = 0;
            var allocated = GC.GetTotalAllocatedBytes();
            var watch = Stopwatch.StartNew();
            catalog.Build(folder, false, CancellationToken.None,
                new Reporter(p => peak = Math.Max(peak, Process.GetCurrentProcess().PrivateMemorySize64)),
                mode == "uncached" ? null : cache);
            watch.Stop();
            var allocationMiB = (GC.GetTotalAllocatedBytes() - allocated) / 1048576.0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int i = 0; i < catalog.Count; i++)
            {
                var row = catalog.Read(i);
                hash.AppendData(Encoding.UTF8.GetBytes(row.ToString()));
                if (!catalog.TryGetSource(row.SerializedFileName, out var source, out var offset))
                    throw new Exception("Cached CAB source mismatch: " + row.SerializedFileName);
                // Duplicate CABs keep the first source, just as uncached indexing does.
                hash.AppendData(Encoding.UTF8.GetBytes(source + "|" + offset));
            }
            var digest = Convert.ToHexString(hash.GetHashAndReset());
            expected ??= digest;
            if (digest != expected || catalog.FailedFiles != 0 || catalog.Count == 0) throw new Exception("Catalog benchmark metadata mismatch");
            if (mode == "warm" && (catalog.ScannedFiles != 0 || catalog.CachedFiles == 0)) throw new Exception("Warm cache missed sources");
            if (mode == "warm")
            {
                var mesh = catalog.FindAssets(a => a.Type == ClassIDType.Mesh, 1).First();
                using var session = new CatalogAssetSession(catalog);
                if (session.Load(mesh) is not Mesh loaded || loaded.m_VertexCount == 0) throw new Exception("Cached real mesh unavailable");
            }
            Console.WriteLine($"CACHE {mode} seconds={watch.Elapsed.TotalSeconds:F3} assets={catalog.Count} scanned={catalog.ScannedFiles} cached={catalog.CachedFiles} failed={catalog.FailedFiles} peakPrivateMiB={peak / 1048576.0:F1} allocatedMiB={allocationMiB:F1} metadataSHA256={digest}");
        }
        Console.WriteLine("PASS: real PGR cold/warm metadata and CAB identity, cached lazy mesh payload");
    }

    private sealed class Reporter(Action<CatalogProgress> callback) : IProgress<CatalogProgress>
    {
        public void Report(CatalogProgress value) => callback(value);
    }
}
