using System;
using System.Collections;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    public sealed record CatalogAsset(string Name, string Container, string Source, string SerializedFileName,
        long PathID, ClassIDType Type, long SerializedSize, long Offset, int Index = -1)
    {
        public bool IsExternal => SerializedFileName == "@external";
    }

    public sealed record CatalogProgress(int CompletedFiles, int TotalFiles, int Assets, int FailedFiles, int CachedFiles = 0);
    public sealed record CatalogAssetReference(string SerializedFileName, long PathID);

    /// <summary>
    /// Disk-backed folder index. Neither parsed Unity objects nor one UI object per
    /// asset survive a bundle scan. Row addresses and filtered addresses also live on disk.
    /// </summary>
    public sealed partial class FolderAssetCatalog : IDisposable
    {
        private readonly string directory;
        private readonly FileStream data;
        private readonly FileStream index;
        private FileStream view;
        private readonly BinaryWriter writer;
        private readonly BinaryWriter indexWriter;
        private readonly BinaryReader reader;
        private readonly Dictionary<string, (string Source, long Offset)> cabs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<ClassIDType> types = new();
        private readonly object sync = new();
        private bool disposed;

        public Game Game { get; }
        public string UnityVersion { get; set; } = string.Empty;
        public int TotalCount { get; private set; }
        public int Count { get; private set; }
        public int LoadedFiles { get; private set; }
        public int FailedFiles { get; private set; }
        public int SkippedFiles { get; private set; }
        public int CachedFiles { get; private set; }
        public int ScannedFiles { get; private set; }
        public IReadOnlyCollection<ClassIDType> Types { get { lock (sync) return types.ToArray(); } }
        public bool IsBuilding { get; private set; }
        public bool IsComplete { get; private set; }
        public (int Total, int Visible) GetCounts() { lock (sync) return (TotalCount, Count); }
        private string bindingCacheDirectory;
        public CatalogSortColumn? SortColumn { get; private set; }
        public bool SortDescending { get; private set; }

        public FolderAssetCatalog(Game game)
        {
            Game = game ?? throw new ArgumentNullException(nameof(game));
            directory = Path.Combine(Path.GetTempPath(), "AnimeStudio-catalog-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            data = CreateFile("assets");
            index = CreateFile("index");
            view = index;
            writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
            indexWriter = new BinaryWriter(index, Encoding.UTF8, leaveOpen: true);
            reader = new BinaryReader(data, Encoding.UTF8, leaveOpen: true);
        }

        private FileStream CreateFile(string name) => new(Path.Combine(directory, name), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose);

        public void Build(string folder, bool includeHidden, CancellationToken cancellationToken,
            IProgress<CatalogProgress> progress = null, string cacheDirectory = null)
            => BuildSources(new[] { folder }, includeHidden, cancellationToken, progress, cacheDirectory);

        public void BuildSources(string[] paths, bool includeHidden, CancellationToken cancellationToken,
            IProgress<CatalogProgress> progress = null, string cacheDirectory = null)
            => BuildSources(paths, includeHidden, cancellationToken, progress, cacheDirectory, resolveBundleReferences: true);

        public void BuildSources(string[] paths, bool includeHidden, CancellationToken cancellationToken,
            IProgress<CatalogProgress> progress, string cacheDirectory, bool resolveBundleReferences)
        {
            if (paths == null || paths.Length == 0) throw new ArgumentException("No asset sources were selected.", nameof(paths));
            var folders = paths.Where(Directory.Exists).ToArray();
            foreach (var folder in folders) ImportHelper.MergeSplitAssets(folder, allDirectories: true);
            var files = ImportHelper.ProcessingSplitFiles(paths.SelectMany(p => Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories) : new[] { Path.GetFullPath(p) }).Distinct(StringComparer.OrdinalIgnoreCase).ToList()).ToArray();
            if (resolveBundleReferences && Game.Type == GameType.YiRenZhiXia && folders.Length == 0)
                files = YiRenBundleReferences.Expand(files, cancellationToken);
            var identity = paths.Length == 1 && folders.Length == 1 ? paths[0]
                : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(paths[0])), "@sources-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    Encoding.UTF8.GetBytes(string.Join("\n", files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))))));
            lock (sync)
            {
                if (IsBuilding || IsComplete || TotalCount != 0 || LoadedFiles != 0)
                    throw new InvalidOperationException("The catalog has already been built.");
                IsBuilding = true;
                bindingCacheDirectory = cacheDirectory;
            }
            try
            {
                // The scanner owns a separate set of file cursors. Publish only
                // complete files so UI reads never see partially written rows/CABs.
                using var batch = new FolderAssetCatalog(Game) { UnityVersion = UnityVersion };
                batch.BuildFiles(identity, files, includeHidden, cancellationToken, progress, cacheDirectory, this);
                IsComplete = true;
            }
            finally { IsBuilding = false; }
        }

        private void BuildFiles(string folder, string[] files, bool includeHidden, CancellationToken cancellationToken,
            IProgress<CatalogProgress> progress, string cacheDirectory, FolderAssetCatalog published)
        {
            if (TotalCount != 0 || LoadedFiles != 0)
                throw new InvalidOperationException("The catalog has already been built.");

            using var cache = ScanCache.Open(cacheDirectory, folder, Game, includeHidden, cancellationToken, UnityVersion);
            var previousLoggerSilent = Logger.Silent;
            var previousProgressSilent = Progress.Silent;
            // Only the current bundle survives a scan callback. Small bundles avoid
            // the decompressed-temp-file round trip; large bundles still spill to disk.
            var manager = new AssetsManager { Game = Game, SpecifyUnityVersion = UnityVersion, SkipProcess = true, BundleMemoryBudget = 32L * 1024 * 1024, Silent = true };
            var entries = new List<AssetEntry>();
            var fileCabs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var yiRen = Game.Type == GameType.YiRenZhiXia ? new YiRenCatalog() : null;
            try
            {
                for (int i = 0; i < files.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var access = AcquireScanAccess(cancellationToken);
                    if (Game is UnityCNGame unityCN) UnityCN.SetKey(unityCN.Key.Key);
                    var source = files[i];
                    bool yiRenPackage = false;
                    if (yiRen != null)
                    {
                        try
                        {
                            if (yiRen.Read(source, cancellationToken) is AssetEntry package)
                            {
                                Append(package);
                                // Keep the original row for Raw export. Cache only the parsed children.
                                yiRenPackage = package.Type == ClassIDType.AssetBundle;
                                if (!yiRenPackage)
                                {
                                    LoadedFiles++; ScannedFiles++;
                                    published.PublishBatch(this, cancellationToken);
                                    if (i % 50 == 0 || i == files.Length - 1)
                                        progress?.Report(new(i + 1, files.Length, published.TotalCount, FailedFiles, CachedFiles));
                                    continue;
                                }
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            FailedFiles++; ScannedFiles++;
                            Logger.Error($"YiRenZhiXia: {source}: {ex.Message}");
                            published.PublishBatch(this, cancellationToken);
                            continue;
                        }
                    }
                    var expectedAsset = Path.GetExtension(source).ToLowerInvariant() is ".uab" or ".ab" or ".bundle" or ".unity3d"
                        or ".assets" or ".block" or ".blk" or ".zip" or ".apk" or ".obb" or ".lpak";
                    if (VideoFileFormats.IsVideoPath(source) || AudioFileFormats.IsAudioPath(source) || Game.Type == GameType.AFKJourney && AFKJourneyUtils.IsPreviewableSpecialFile(source))
                    {
                        Append(new AssetEntry { Source = source, SerializedFileName = "@external", Name = Path.GetFileName(source),
                            Container = Path.GetDirectoryName(source), SerializedSize = new FileInfo(source).Length,
                            Type = VideoFileFormats.IsVideoPath(source) ? ClassIDType.VideoClip : AudioFileFormats.IsAudioPath(source) ? ClassIDType.AudioClip :
                                Path.GetExtension(source).Equals(".jsone", StringComparison.OrdinalIgnoreCase) ? ClassIDType.TextAsset : ClassIDType.Texture2D });
                        LoadedFiles++; ScannedFiles++; published.PublishBatch(this, cancellationToken);
                        progress?.Report(new(i + 1, files.Length, published.TotalCount, FailedFiles, CachedFiles));
                        continue;
                    }
                    var stamp = ScanCache.Stamp(source);
                    if (stamp.HasValue && cache?.TryRestore(this, source, stamp.Value, cancellationToken) == true)
                    {
                        CachedFiles++;
                        published.PublishBatch(this, cancellationToken);
                        if (i % 50 == 0 || i == files.Length - 1)
                            progress?.Report(new CatalogProgress(i + 1, files.Length, published.TotalCount, FailedFiles, CachedFiles));
                        continue;
                    }
                    ScannedFiles++;
                    var firstAsset = TotalCount;
                    var firstByte = data.Position;
                    fileCabs.Clear();
                    var loaded = yiRenPackage;
                    manager.AfterBundleLoaded = () =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        loaded |= manager.ResourceFileCount > 0;
                        foreach (var resource in manager.resourceFileReaders.Keys)
                        {
                            cabs.TryAdd(resource, (source, 0));
                            fileCabs.TryAdd(resource, 0);
                        }
                        if (manager.assetsFileList.Count > 0)
                        {
                            loaded = true;
                            foreach (var cab in manager.assetsFileList)
                            {
                                cabs.TryAdd(cab.fileName, (source, cab.offset));
                                fileCabs.TryAdd(cab.fileName, cab.offset);
                            }
                            entries.Clear();
                            AssetsHelper.ReadCatalogEntries(manager, source, entries, includeHidden, cancellationToken);
                            foreach (var entry in entries)
                                Append(entry);
                            entries.Clear();
                        }
                        manager.ClearLoadedAssets();
                        StringCache.Clear();
                    };

                    try
                    {
                        using var registration = cancellationToken.Register(manager.tokenSource.Cancel);
                        manager.LoadFiles(new[] { source }, mergeSplitAssets: false);
                        if (manager.assetsFileList.Count > 0 || manager.ResourceFileCount > 0)
                            manager.AfterBundleLoaded(); // loose serialized files
                        if (loaded)
                            LoadedFiles++;
                        else if (expectedAsset)
                            FailedFiles++;
                        else
                            SkippedFiles++;
                        // Never preserve failed or concurrently modified source files.
                        if (loaded && stamp.HasValue && stamp == ScanCache.Stamp(source))
                        {
                            writer.Flush();
                            cache?.Save(source, stamp.Value, loaded, fileCabs, data, firstByte, TotalCount - firstAsset, cancellationToken);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception e)
                    {
                        FailedFiles++;
                        Logger.Error($"Unable to index {source}: {e.Message}");
                    }
                    finally
                    {
                        manager.AfterBundleLoaded = null;
                        manager.Clear();
                        StringCache.Clear();
                    }
                    // At most one UI report per 50 files; no per-object message queue.
                    published.PublishBatch(this, cancellationToken);
                    if (i % 50 == 0 || i == files.Length - 1)
                        progress?.Report(new CatalogProgress(i + 1, files.Length, published.TotalCount, FailedFiles, CachedFiles));
                }
                writer.Flush();
                indexWriter.Flush();
                Count = TotalCount;
                cache?.Compact(files, cancellationToken);
            }
            finally
            {
                using var access = AcquireScanAccess(CancellationToken.None);
                manager.Clear();
                manager.tokenSource.Dispose();
                entries.Clear();
                StringCache.Clear();
                Logger.Silent = previousLoggerSilent;
                Progress.Silent = previousProgressSilent;
            }
        }

        private void Append(AssetEntry asset)
        {
            if (TotalCount == int.MaxValue)
                throw new InvalidDataException("Too many assets for the list view.");
            var address = data.Position;
            indexWriter.Write(address);
            writer.Write(asset.Name ?? string.Empty);
            writer.Write(asset.Container ?? string.Empty);
            writer.Write(asset.Source ?? string.Empty);
            writer.Write(asset.SerializedFileName ?? string.Empty);
            writer.Write(asset.PathID);
            writer.Write((int)asset.Type);
            writer.Write(asset.SerializedSize);
            writer.Write(asset.Offset);
            writer.Write(TotalCount);
            types.Add(asset.Type);
            if (asset.Type == ClassIDType.AnimationClip)
            {
                animationCandidates ??= CreateFile("animation-candidates");
                Span<byte> candidate = stackalloc byte[sizeof(long)];
                BinaryPrimitives.WriteInt64LittleEndian(candidate, address);
                animationCandidates.Write(candidate);
                animationCandidateCount++;
            }
            TotalCount++;
        }

        public bool TryGetSource(string cabName, out string source, out long offset)
        {
            lock (sync)
            {
                if (cabs.TryGetValue(cabName, out var location))
                {
                    source = location.Source;
                    offset = location.Offset;
                    return true;
                }
                if (!AssetsHelper.CABGameType.HasValue || AssetsHelper.CABGameType == Game.Type)
                    return AssetsHelper.TryGetCABLocation(cabName, out source, out offset);
                source = null; offset = 0; return false;
            }
        }

        /// <summary>Read matching metadata without changing the user's filter, selection or sort.</summary>
        public IReadOnlyList<CatalogAsset> FindAssets(Func<CatalogAsset, bool> predicate, int limit, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(predicate);
            if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                writer.Flush();
                var result = new List<CatalogAsset>();
                data.Position = 0;
                for (int i = 0; i < TotalCount; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var asset = ReadRecord();
                    if (predicate(asset)) result.Add(asset);
                    if (result.Count == limit) break;
                }
                return result;
            }
        }

        public CatalogAsset Read(int row, bool filtered = true)
        {
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if ((uint)row >= (filtered ? Count : TotalCount))
                    throw new ArgumentOutOfRangeException(nameof(row));
                var addresses = filtered ? view : index;
                addresses.Position = row * sizeof(long);
                Span<byte> offset = stackalloc byte[sizeof(long)];
                addresses.ReadExactly(offset);
                data.Position = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(offset);
                return ReadRecord();
            }
        }

        private CatalogAsset ReadRecord()
        {
            var name = reader.ReadString(); var container = reader.ReadString(); var source = reader.ReadString();
            var serialized = reader.ReadString(); var pathID = reader.ReadInt64(); var type = (ClassIDType)reader.ReadInt32();
            var size = reader.ReadInt64(); var offset = reader.ReadInt64(); var index = reader.ReadInt32();
            if (serialized.Length == 0 && mapCabNames.TryGetValue((source, offset), out var cab) && cab != null) serialized = cab;
            return new(name, container, source, serialized, pathID, type, size, offset, index);
        }

        /// <summary>Build a new disk address list, then atomically replace the current filter.</summary>
        public void Filter(string search, ClassIDType? type, CancellationToken cancellationToken)
            => FilterTypes(search, type.HasValue ? new[] { type.Value } : null, cancellationToken);

        // A metadata-only convenience filter for Unity's usual SkeletonData asset names.
        public static bool IsSpineSkeletonData(CatalogAsset asset) => asset.Type == ClassIDType.MonoBehaviour
            && (asset.Name.EndsWith("SkeletonData", StringComparison.OrdinalIgnoreCase)
                || asset.Name.EndsWith("SkeletonDataAsset", StringComparison.OrdinalIgnoreCase));

        /// <summary>Selected types and Spine are combined with OR; no selection means all types.</summary>
        public void FilterTypes(string search, IReadOnlyCollection<ClassIDType> selectedTypes, CancellationToken cancellationToken,
            IReadOnlyCollection<CatalogAssetReference> references = null, BitArray assetMask = null, bool includeSpineSkeletons = false)
        {
            search ??= string.Empty;
            var acceptedTypes = selectedTypes?.ToHashSet();
            var allTypes = !includeSpineSkeletons && (acceptedTypes == null || acceptedTypes.Count == 0);
            var acceptedReferences = references?.GroupBy(r => r.SerializedFileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(r => r.PathID).ToHashSet(), StringComparer.OrdinalIgnoreCase);
            cancellationToken.ThrowIfCancellationRequested();
            if (assetMask != null && assetMask.Length != TotalCount) throw new ArgumentException("Catalog mask length does not match the folder.", nameof(assetMask));
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var filtered = index;
                try
                {
                    var count = TotalCount;
                    if (search.Length != 0 || !allTypes || acceptedReferences != null || assetMask != null)
                    {
                        filtered = CreateFile("filter-" + Guid.NewGuid().ToString("N"));
                        using var output = new BinaryWriter(filtered, Encoding.UTF8, leaveOpen: true);
                        count = 0;
                        data.Position = 0;
                        for (int i = 0; i < TotalCount; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var offset = data.Position;
                            var asset = ReadRecord();
                            if ((allTypes || acceptedTypes?.Contains(asset.Type) == true || includeSpineSkeletons && IsSpineSkeletonData(asset))
                                && (assetMask == null || assetMask[asset.Index])
                                && (acceptedReferences == null || (acceptedReferences.TryGetValue(asset.SerializedFileName, out var ids) && ids.Contains(asset.PathID)))
                                && (search.Length == 0 || asset.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                                    || asset.Container.Contains(search, StringComparison.OrdinalIgnoreCase)
                                    || asset.Source.Contains(search, StringComparison.OrdinalIgnoreCase)
                                    || asset.PathID.ToString().Contains(search, StringComparison.OrdinalIgnoreCase)))
                            {
                                output.Write(offset);
                                count++;
                            }
                        }
                        output.Flush();
                    }
                    // Filtering and the active sort commit together. Cancellation
                    // leaves both the previous result and its sort order intact.
                    if (SortColumn.HasValue)
                    {
                        var sorted = SortAddresses(filtered, count, SortColumn.Value, SortDescending, cancellationToken);
                        if (!ReferenceEquals(filtered, index)) filtered.Dispose();
                        filtered = sorted;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(view, index)) view.Dispose();
                    view = filtered;
                    Count = count;
                }
                catch
                {
                    if (!ReferenceEquals(filtered, index)) filtered.Dispose();
                    throw;
                }
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                if (!ReferenceEquals(view, index)) view.Dispose();
                reader.Dispose();
                writer.Dispose();
                indexWriter.Dispose();
                data.Dispose();
                index.Dispose();
                animationCandidates?.Dispose();
                animationBindingOffsets?.Dispose();
                animationBindings?.Dispose();
                animationOffsets = null;
                cabs.Clear();
                mapCabNames.Clear();
                types.Clear();
                Directory.Delete(directory); // empty private directory; never recursive
            }
        }
    }
}
