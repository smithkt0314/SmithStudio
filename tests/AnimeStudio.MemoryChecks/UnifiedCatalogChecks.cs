using AnimeStudio;
using MessagePack;
using Newtonsoft.Json;
using System.Text;

internal static class UnifiedCatalogChecks
{
    internal static void Smoke(GameType type, string[] sources)
    {
        var game = GameManager.GetGameByType(type) ?? throw new Exception("Unknown game parser " + type);
        using var token = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var catalog = new FolderAssetCatalog(game);
        catalog.BuildSources(sources, false, token.Token);
        if (catalog.TotalCount == 0) throw new Exception($"No catalog rows: loaded={catalog.LoadedFiles}, failed={catalog.FailedFiles}");
        var sample = catalog.FindAssets(e => e.Type == ClassIDType.TextAsset && e.SerializedSize < 1024 * 1024, 1, token.Token).FirstOrDefault()
            ?? catalog.FindAssets(e => e.Type == ClassIDType.Material && e.SerializedSize < 1024 * 1024, 1, token.Token).FirstOrDefault();
        if (sample != null)
        {
            using var session = new CatalogAssetSession(catalog);
            var asset = session.Load(sample, token.Token);
            if (asset.type != sample.Type || asset.m_PathID != sample.PathID) throw new Exception("Wrong lazy asset identity");
            Console.WriteLine($"PASS actual {type}: {catalog.TotalCount:N0} metadata rows, {catalog.FailedFiles} failed, selected {sample.Type}, parsed={session.Manager.assetsFileList.Sum(f => f.Objects.Count)}");
        }
        else Console.WriteLine($"PASS actual {type}: {catalog.TotalCount:N0} metadata rows, {catalog.FailedFiles} failed; no small text/material sample");
    }

    internal static void Run(string fixture, byte[] otherBundle)
    {
        void Check(bool yes, string name) { if (!yes) throw new Exception(name); Console.WriteLine("PASS unified: " + name); }
        var root = Path.GetFullPath("artifacts/unified-catalog-check/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var first = Path.Combine(root, "first.bundle"); var second = Path.Combine(root, "second.unity3d");
        File.Copy(fixture, first); File.WriteAllBytes(second, otherBundle);
        var game = new Game(GameType.Normal, "Unity");
        var cache = Path.Combine(root, "cache");
        var folder = Path.Combine(root, "folder"); Directory.CreateDirectory(folder);
        File.Copy(first, Path.Combine(folder, "first.bundle")); File.Copy(second, Path.Combine(folder, "second.unity3d"));
        using (var wholeFolder = new FolderAssetCatalog(game))
        {
            wholeFolder.Build(folder, false, CancellationToken.None);
            Check(wholeFolder.TotalCount == 2, "ordinary non-PGR folder scan");
        }
        var archiveTemps = Directory.GetFiles(Path.GetTempPath(), "AnimeStudio-archive-*").ToHashSet();
        var archive = Path.Combine(root, "assets.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var source in new[] { first, second })
            {
                using var output = zip.CreateEntry(Path.GetFileName(source)).Open();
                using var sourceStream = File.OpenRead(source); sourceStream.CopyTo(output);
            }
            using var resource = zip.CreateEntry("external.resS").Open(); resource.Write(new byte[1024]);
        }
        using (var zipped = new FolderAssetCatalog(game))
        {
            zipped.BuildSources(new[] { archive }, false, CancellationToken.None);
            Check(zipped.TotalCount == 2, "ZIP sources share the same catalog");
            using var session = new CatalogAssetSession(zipped);
            Check(session.Load(zipped.Read(0)) is TextAsset && session.Manager.ResourceFileCount > 0, "ZIP lazy payload and external resources");
        }
        Check(Directory.GetFiles(Path.GetTempPath(), "AnimeStudio-archive-*").All(archiveTemps.Contains), "ZIP backing files are released");
        using (var catalog = new FolderAssetCatalog(game))
        {
            catalog.BuildSources(new[] { first, second }, false, CancellationToken.None, cacheDirectory: cache);
            Check(catalog.Count == 2 && catalog.FailedFiles == 0, "non-PGR multi-file scan across .bundle / .unity3d");
            using var session = new CatalogAssetSession(catalog);
            var a = catalog.Read(0); var b = catalog.Read(1);
            Check(a.PathID == b.PathID && a.Source != b.Source, "equal PathIDs stay scoped to their source files");
            Check(((TextAsset)session.Load(a)).Name == "PortableFixture" && ((TextAsset)session.Load(b)).Name == "OtherFixture", "lazy payload reads use the correct source");
            Check(session.Manager.assetsFileList.Sum(f => f.Objects.Count) == 1, "switching preview releases the old payload");
        }
        using (var cached = new FolderAssetCatalog(game))
        {
            cached.BuildSources(new[] { first, second }, false, CancellationToken.None, cacheDirectory: cache);
            Check(cached.CachedFiles == 2 && cached.ScannedFiles == 0, "generic file-list metadata checkpoints");
        }
        var entries = Enumerable.Range(0, 1600).Select(i => new AssetEntry { Name = $"Map alias {i:D4}", Container = $"assets/test/{i:D4}.asset",
            Source = i % 2 == 0 ? first : second, PathID = 42, Type = ClassIDType.TextAsset, Offset = 0 }).ToList();
        var map = new AssetMap { GameType = GameType.Normal, AssetEntries = entries };
        var formats = new[] { MessagePackCompression.None, MessagePackCompression.Lz4BlockArray, MessagePackCompression.Lz4Block };
        var maps = new List<string>();
        foreach (var format in formats)
        {
            var path = Path.Combine(root, format + ".map"); maps.Add(path);
            File.WriteAllBytes(path, MessagePackSerializer.Serialize(map, MessagePackSerializerOptions.Standard.WithCompression(format)));
        }
        var jsonPath = Path.Combine(root, "assets.json"); maps.Add(jsonPath);
        File.WriteAllText(jsonPath, JsonConvert.SerializeObject(map));
        Check(AssetMapStream.IsAssetMapPath(jsonPath) && AssetMapStream.IsAssetMapPath(maps[0]) && !AssetMapStream.IsAssetMapPath(first),
            "Map auto-detection for Open files and drag/drop");
        var legacyPath = Path.Combine(root, "legacy.map");
        var legacyBytes = new System.Buffers.ArrayBufferWriter<byte>();
        var legacyWriter = new MessagePackWriter(legacyBytes);
        legacyWriter.WriteArrayHeader(2); legacyWriter.Write((int)GameType.Normal); legacyWriter.WriteArrayHeader(1);
        legacyWriter.WriteArrayHeader(6); legacyWriter.Write("유니코드 에셋 🎮"); legacyWriter.Write("assets/한글.asset"); legacyWriter.Write(first);
        legacyWriter.Write(42L); legacyWriter.Write((int)ClassIDType.TextAsset); legacyWriter.WriteNil(); legacyWriter.Flush();
        File.WriteAllBytes(legacyPath, legacyBytes.WrittenSpan.ToArray());
        using (var legacyReader = new AssetMapStream(legacyPath))
        using (var legacy = new FolderAssetCatalog(game))
        {
            legacy.BuildMap(legacyReader, CancellationToken.None);
            using var session = new CatalogAssetSession(legacy);
            Check(legacy.Read(0).Name == "유니코드 에셋 🎮" && legacy.Read(0).Offset == -1 && session.Load(legacy.Read(0)) is TextAsset,
                "legacy six-field Map, Unicode and missing offset");
        }
        var baselineTemps = Directory.GetFiles(Path.GetTempPath(), "AnimeStudio-map-*").ToHashSet();
        foreach (var path in maps)
        {
            using var reader = new AssetMapStream(path);
            Check(reader.GameType == GameType.Normal, Path.GetFileName(path) + " game header");
            using var catalog = new FolderAssetCatalog(game);
            catalog.BuildMap(reader, CancellationToken.None);
            Check(catalog.TotalCount == entries.Count && catalog.LoadedFiles == 2, Path.GetFileName(path) + " streamed rows and CAB index");
            var entry = catalog.Read(501);
            Check(entry.Name == entries[501].Name && entry.Container == entries[501].Container && !string.IsNullOrEmpty(entry.SerializedFileName), "Map names, containers, page identity and resolved CAB are preserved");
            using var session = new CatalogAssetSession(catalog);
            var asset = (TextAsset)session.Load(entry);
            Check(asset.Name == "OtherFixture" && Encoding.UTF8.GetString(asset.m_Script) == "catalog lazy text fixture", "Map lazy load retains original payload");
            catalog.Sort(CatalogSortColumn.Name, true, CancellationToken.None);
            Check(catalog.Read(0).Name == entries[^1].Name, "Map sort covers the full index");
            catalog.Filter("0004", ClassIDType.TextAsset, CancellationToken.None);
            Check(catalog.Count == 1 && catalog.Read(0).Index == 4 && catalog.Read(501, false).Index == 501, "search and persistent cross-page IDs");
        }
        Check(Directory.GetFiles(Path.GetTempPath(), "AnimeStudio-map-*").All(baselineTemps.Contains), "compressed Map temporary files are released");
        var bad = Path.Combine(root, "truncated.map");
        var compressed = File.ReadAllBytes(maps[1]); File.WriteAllBytes(bad, compressed[..^7]);
        try { using var broken = new AssetMapStream(bad); _ = broken.ReadEntries().Count(); throw new Exception("Truncated Map accepted"); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { Console.WriteLine("PASS unified: truncated compressed Map rejected"); }
        Check(Directory.GetFiles(Path.GetTempPath(), "AnimeStudio-map-*").All(baselineTemps.Contains), "failed Map decompression cleans up temporary files");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            try { using var ignored = new AssetMapStream(maps[0], canceled.Token); throw new Exception("Canceled import accepted"); }
            catch (OperationCanceledException) { Console.WriteLine("PASS unified: Map cancellation"); }
        }
        var relocateMap = new AssetMap { GameType = GameType.Normal, AssetEntries = new() { new() {
            Name = "Relocated alias", Source = Path.Combine(root, "old", "first.bundle"), PathID = 42, Type = ClassIDType.TextAsset, Offset = 0 } } };
        var relocatedPath = Path.Combine(root, "relocate.map"); File.WriteAllBytes(relocatedPath, MessagePackSerializer.Serialize(relocateMap));
        using (var reader = new AssetMapStream(relocatedPath))
        using (var relocated = new FolderAssetCatalog(game))
        {
            relocated.BuildMap(reader, CancellationToken.None, sourceRoot: folder);
            using var session = new CatalogAssetSession(relocated);
            Check(((TextAsset)session.Load(relocated.Read(0))).Name == "PortableFixture", "moved Map source relocation");
        }
        string firstCab, secondCab;
        using (var header = new AssetsManagerLease(game, second)) secondCab = header.Manager.assetsFileList.Single().fileName;
        using (var header = new AssetsManagerLease(game, first)) firstCab = header.Manager.assetsFileList.Single().fileName;
        var cabPath = Path.Combine(root, "dependencies.bin");
        using (var output = new BinaryWriter(File.Create(cabPath)))
        {
            output.Write(root); output.Write(2);
            foreach (var pair in new[] { (firstCab, "first.bundle"), (secondCab, "second.unity3d") })
            { output.Write(pair.Item1); output.Write(pair.Item2); output.Write(0L); output.Write(0); }
        }
        Check(AssetsHelper.LoadCABMap(cabPath) && AssetsHelper.GetCABSources().Length == 2, "CAB Map source list");
        using (var partial = new FolderAssetCatalog(game))
        {
            partial.BuildSources(new[] { first }, false, CancellationToken.None);
            using var session = new CatalogAssetSession(partial);
            _ = session.Load(partial.Read(0));
            Check(session.Manager.LoadDependency(secondCab), "external dependency resolves through the loaded CAB Map");
            Check(session.Manager.assetsFileList.Sum(f => f.Objects.Count) == 1, "loading a dependency does not eagerly parse its payloads");
        }
        Check(AssetsHelper.LoadCABMap(cabPath, GameType.SR), "CAB Map parser context is recorded");
        using (var otherGame = new FolderAssetCatalog(game))
            Check(!otherGame.TryGetSource(secondCab, out _, out _), "CAB dependencies from another game are isolated");
        AssetsHelper.Clear();
        Console.WriteLine("UNIFIED CATALOG CHECKS PASSED " + root);
    }

    private sealed class AssetsManagerLease : IDisposable
    {
        internal readonly AssetsManager Manager;
        internal AssetsManagerLease(Game game, string source) { Manager = new AssetsManager { Game = game, SkipProcess = true }; Manager.LoadFiles(new[] { source }, false); }
        public void Dispose() { Manager.Clear(); Manager.tokenSource.Dispose(); }
    }
}
