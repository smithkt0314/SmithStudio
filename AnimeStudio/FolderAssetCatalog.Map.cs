using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;

namespace AnimeStudio
{
    public sealed partial class FolderAssetCatalog
    {
        private readonly Dictionary<(string Source, long Offset), string> mapCabNames = new();
        public void BuildMap(AssetMapStream map, CancellationToken token, IProgress<CatalogProgress> progress = null, string sourceRoot = null, string cacheDirectory = null)
        {
            if (map.GameType != Game.Type) throw new InvalidDataException("Asset Map game type does not match the selected parser.");
            BuildEntries(map.ReadEntries(), Path.GetDirectoryName(map.PathName), token, progress, sourceRoot, cacheDirectory);
        }

        public void BuildEntries(IEnumerable<AssetEntry> entries, string baseDirectory, CancellationToken token,
            IProgress<CatalogProgress> progress = null, string sourceRoot = null, string cacheDirectory = null)
        {
            lock (sync)
            {
                if (IsBuilding || IsComplete || TotalCount != 0) throw new InvalidOperationException("The catalog has already been built.");
                IsBuilding = true;
                bindingCacheDirectory = cacheDirectory;
            }
            try
            {
                using var batch = new FolderAssetCatalog(Game) { UnityVersion = UnityVersion };
                var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var externalSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, string> relocated = null;
                if (!string.IsNullOrEmpty(sourceRoot))
                {
                    relocated = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
                    {
                        token.ThrowIfCancellationRequested();
                        var name = Path.GetFileName(file);
                        // Reject ambiguous basenames instead of binding another game's bundle.
                        if (!relocated.TryAdd(name, file)) relocated[name] = null;
                    }
                }
                using (var import = AcquireScanAccess(token))
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(entry.Source)) throw new InvalidDataException("Asset Map entry has no source file.");
                    var source = Path.IsPathRooted(entry.Source) ? entry.Source : Path.Combine(baseDirectory, entry.Source);
                    if (relocated != null && relocated.TryGetValue(Path.GetFileName(entry.Source), out var replacement))
                        source = replacement ?? throw new InvalidDataException("More than one source file has this name: " + Path.GetFileName(entry.Source));
                    source = Path.GetFullPath(source);
                    if (entry.Offset == AudioFileFormats.ExternalMapOffset)
                    {
                        entry.SerializedFileName = "@external";
                        entry.SerializedSize = File.Exists(source) ? new FileInfo(source).Length : -1;
                    }
                    if (sources.TryGetValue(source, out var canonical)) source = canonical; else sources.Add(source);
                    entry.Source = source;
                    if (entry.SerializedFileName == "@external") externalSources.Add(source); else entry.SerializedSize = -1;
                    batch.Append(entry);
                    if (batch.TotalCount >= 256) PublishBatch(batch, token);
                }
                PublishBatch(batch, token);
                // Resolve external CAB/resource pointers without parsing any asset payloads.
                // Imported names and containers remain exactly those supplied by the Map.
                var manager = new AssetsManager { Game = Game, SpecifyUnityVersion = UnityVersion, SkipProcess = true,
                    BundleMemoryBudget = 32L * 1024 * 1024, Silent = true };
                int completed = 0;
                try
                {
                    foreach (var source in sources)
                    {
                        token.ThrowIfCancellationRequested();
                        if (externalSources.Contains(source))
                        {
                            if (File.Exists(source)) LoadedFiles++; else FailedFiles++;
                            ScannedFiles++;
                            progress?.Report(new(++completed, sources.Count, TotalCount, FailedFiles));
                            continue;
                        }
                        using var access = AcquireScanAccess(token);
                        if (Game is UnityCNGame unityCN) UnityCN.SetKey(unityCN.Key);
                        var found = false;
                        manager.AfterBundleLoaded = () =>
                        {
                            token.ThrowIfCancellationRequested();
                            lock (sync)
                            {
                                foreach (var file in manager.assetsFileList)
                                {
                                    cabs.TryAdd(file.fileName, (source, file.offset)); found = true;
                                    var key = (source, file.offset);
                                    if (!mapCabNames.TryAdd(key, file.fileName) && mapCabNames[key] != file.fileName) mapCabNames[key] = null;
                                    var legacyKey = (source, -1L);
                                    if (!mapCabNames.TryAdd(legacyKey, file.fileName) && mapCabNames[legacyKey] != file.fileName) mapCabNames[legacyKey] = null;
                                }
                                foreach (var resource in manager.resourceFileReaders.Keys) { cabs.TryAdd(resource, (source, 0)); found = true; }
                            }
                            manager.ClearLoadedAssets();
                        };
                        try
                        {
                            using var cancel = token.Register(manager.tokenSource.Cancel);
                            if (File.Exists(source))
                            {
                                manager.LoadFiles(new[] { source }, mergeSplitAssets: false);
                                if (manager.assetsFileList.Count > 0 || manager.ResourceFileCount > 0) manager.AfterBundleLoaded();
                            }
                            if (found) LoadedFiles++; else FailedFiles++;
                            ScannedFiles++;
                        }
                        finally { manager.AfterBundleLoaded = null; manager.Clear(); StringCache.Clear(); }
                        if (++completed % 25 == 0 || completed == sources.Count)
                            progress?.Report(new(completed, sources.Count, TotalCount, FailedFiles));
                    }
                }
                finally
                {
                    using var access = AcquireScanAccess(CancellationToken.None);
                    manager.Clear(); manager.tokenSource.Dispose();
                }
                token.ThrowIfCancellationRequested();
                IsComplete = true;
            }
            finally { IsBuilding = false; }
        }
    }
}
