using AnimeStudio;
using System.Diagnostics;
using System.Text.Json;

internal static class PersistentBindingChecks
{
    internal static void Run(string fixture)
    {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        var root = Path.GetFullPath("artifacts/binding-cache-check-" + Guid.NewGuid().ToString("N"));
        var sourceFolder = Path.Combine(root, "sources");
        Directory.CreateDirectory(sourceFolder);
        using (var original = new FolderAssetCatalog(game))
        {
            UnityCN.SetKey("00000000000000000000000000000000"); // Simulate another operation switching shared parser state.
            original.Build(fixture, false, CancellationToken.None);
            var selected = original.FindAssets(a => a.Type == ClassIDType.AnimationClip && a.Name == "BoardAct1004", 1).First();
            File.Copy(selected.Source, Path.Combine(sourceFolder, Path.GetFileName(selected.Source)));
        }
        var cacheRoot = Path.Combine(root, "cache");
        FolderAssetCatalog Open()
        {
            var result = new FolderAssetCatalog(game);
            try { result.Build(sourceFolder, false, CancellationToken.None, cacheDirectory: cacheRoot); return result; }
            catch { result.Dispose(); throw; }
        }
        CatalogAsset entry;
        string signature;
        var clock = Stopwatch.StartNew();
        using (var cold = Open())
        using (var session = new CatalogAssetSession(cold))
        {
            entry = cold.FindAssets(a => a.Type == ClassIDType.AnimationClip && a.Name == "BoardAct1004", 1).First();
            var binding = session.ReadAnimationBindings(entry, CancellationToken.None, out var hit);
            Check(!hit && binding.Readable && binding.Hashes.Length + binding.Paths.Length > 0, "First real clip reads binding source");
            signature = JsonSerializer.Serialize(binding);
        }
        Console.WriteLine($"BINDING cold ms={clock.Elapsed.TotalMilliseconds:F2}");
        clock.Restart();
        using (var warm = Open())
        using (var session = new CatalogAssetSession(warm))
        using (var blocked = new FileStream(entry.Source, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var restored = session.ReadAnimationBindings(entry, CancellationToken.None, out var hit);
            Check(hit && JsonSerializer.Serialize(restored) == signature && session.Manager.assetsFileList.Count == 0,
                "Reopened catalog reuses bindings without opening even an exclusively locked bundle");
            var wrongRoot = new ImportedFrame { Name = "OtherModel", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
            var wrongSkeleton = new AnimationSkeleton(wrongRoot, "OtherModel", requireIdentity: true);
            var search = warm.FindCompatibleAnimations(wrongSkeleton,
                new[] { new CatalogAssetReference(entry.SerializedFileName, entry.PathID) }, CancellationToken.None, updateView: false);
            Check(search.Inspected == 1 && search.Cached == 1 && search.Failed == 0 && search.Matches == 0,
                "Persistent signature counts as cache hit while a different Animator is freshly rejected");
        }
        Console.WriteLine($"BINDING reopen-warm ms={clock.Elapsed.TotalMilliseconds:F2} signature={signature.Length} chars");
        var path = Directory.GetFiles(cacheRoot, "*.binding", SearchOption.AllDirectories).Single();
        using (var corrupt = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
        { var b = corrupt.ReadByte(); corrupt.Position = 0; corrupt.WriteByte((byte)(b ^ 255)); }
        using (var repaired = Open())
        using (var session = new CatalogAssetSession(repaired))
        {
            Check(JsonSerializer.Serialize(session.ReadAnimationBindings(entry, CancellationToken.None, out var hit)) == signature && !hit,
                "Damaged persistent binding re-reads source");
            session.ReadAnimationBindings(entry, CancellationToken.None, out hit);
            Check(hit, "Damaged binding replacement is reusable");
        }
        File.SetLastWriteTimeUtc(entry.Source, File.GetLastWriteTimeUtc(entry.Source).AddSeconds(2));
        using (var changed = Open())
        using (var session = new CatalogAssetSession(changed))
        {
            Check(JsonSerializer.Serialize(session.ReadAnimationBindings(entry, CancellationToken.None, out var hit)) == signature && !hit,
                "Source timestamp invalidates stale binding signature");
        }
        var blockedRoot = Path.Combine(root, "not-a-directory"); File.WriteAllText(blockedRoot, "blocked");
        using (var noCache = new FolderAssetCatalog(game))
        {
            noCache.Build(sourceFolder, false, CancellationToken.None, cacheDirectory: blockedRoot);
            using var session = new CatalogAssetSession(noCache);
            Check(JsonSerializer.Serialize(session.ReadAnimationBindings(entry, CancellationToken.None, out var hit)) == signature && !hit,
                "Unwritable binding cache does not block original scan");
        }
        Check(Directory.GetFiles(cacheRoot, "*.tmp", SearchOption.AllDirectories).Length == 0, "No binding write scratch files left");
        Console.WriteLine("PASS: real binding signatures persist across catalog lifetime without source opens, integrity repair, source invalidation and unwritable fallback");
    }
}
