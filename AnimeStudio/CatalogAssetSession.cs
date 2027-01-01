using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AnimeStudio
{
    /// <summary>One active bundle and only the objects/dependencies actually requested by the caller.</summary>
    public sealed class CatalogAssetSession : IDisposable
    {
        private readonly FolderAssetCatalog catalog;
        private readonly bool ownsManager;
        private readonly HashSet<string> loadedSources = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> unresolvedDependencies = new(StringComparer.OrdinalIgnoreCase);
        private string source;
        private long sourceOffset = long.MinValue;
        private bool disposed;
        public AssetsManager Manager { get; }
        public IReadOnlyCollection<string> LoadedSources => loadedSources;
        public IReadOnlyCollection<string> UnresolvedDependencies => unresolvedDependencies;

        public CatalogAssetSession(FolderAssetCatalog catalog, AssetsManager manager = null)
        {
            this.catalog = catalog;
            ownsManager = manager == null;
            Manager = manager ?? new AssetsManager();
            Manager.Game = catalog.Game;
            Manager.SpecifyUnityVersion = catalog.UnityVersion;
            if (catalog.Game is UnityCNGame unityCN) UnityCN.SetKey(unityCN.Key);
            Manager.LazyLoadObjects = true;
            Manager.ResolveDependencies = false;
            Manager.BundleMemoryBudget = 0;
            Manager.LoadDependency = LoadDependency;
        }

        private bool LoadDependency(string name)
        {
            if (unresolvedDependencies.Contains(name)) return false;
            if (!catalog.TryGetSource(name, out var path, out _)) { unresolvedDependencies.Add(name); return false; }
            unresolvedDependencies.Remove(name);
            // A block can contain many CABs. Loading one range of a source
            // does not mean every CAB in that source has been loaded.
            if (loadedSources.Add(path) || !Manager.assetsFileList.Any(f => f.fileName.Equals(name, StringComparison.OrdinalIgnoreCase))
                && !Manager.resourceFileReaders.ContainsKey(name))
            {
                if (catalog.TryGetSource(name, out _, out var offset))
                {
                    AssetsHelper.AddCABOffset(name, path, offset);
                    if (catalog.Game.Type.IsArknightsEndfieldGroup())
                    {
                        Manager.FilterData.Items.Clear();
                        Manager.FilterData.Items.Add(new AssetsManager.AssetFilterDataItem { Source = path, Offset = offset });
                    }
                }
                Manager.LoadFiles(new[] { path }, mergeSplitAssets: false);
            }
            var found = Manager.assetsFileList.Any(f => f.fileName.Equals(name, StringComparison.OrdinalIgnoreCase))
                || Manager.resourceFileReaders.ContainsKey(name);
            if (!found) unresolvedDependencies.Add(name);
            return found;
        }

        public Object Load(CatalogAsset asset, CancellationToken cancellationToken = default)
        {
            var file = OpenFile(asset, cancellationToken);
            using var reading = cancellationToken.Register(Manager.tokenSource.Cancel);
            if (!file.TryGetObject(asset.PathID, out var result))
                throw new InvalidDataException($"Cannot read {asset.Type} {asset.PathID} from {asset.Source}");
            if (result.type != asset.Type) throw new InvalidDataException("The source asset type differs from this Map. Rebuild the Map with the current game files.");
            cancellationToken.ThrowIfCancellationRequested();
            if (result is Animator animator && catalog.Game.Type.IsZZZGroup()) ResolveAnimatorMeshes(animator, cancellationToken);
            return result;
        }

        // ZZZ keeps render meshes outside the prefab. NapLodController stores the
        // original mesh path even when the renderer PPtr is null. Resolve that exact
        // mesh name from catalog metadata without loading every mesh in the folder.
        private void ResolveAnimatorMeshes(Animator animator, CancellationToken token)
        {
            if (!animator.m_GameObject.TryGet(out var root) || root.m_Transform == null) return;
            var targets = new List<(GameObject Object, string Mesh)>();
            var visited = new HashSet<Transform>();
            void Visit(Transform transform)
            {
                token.ThrowIfCancellationRequested();
                if (!visited.Add(transform) || !transform.m_GameObject.TryGet(out var go)) return;
                if (go.m_SkinnedMeshRenderer?.m_Mesh.IsNull == true || go.m_MeshFilter?.m_Mesh.IsNull == true)
                foreach (var pointer in go.m_Components)
                {
                    if (!pointer.TryGet<MonoBehaviour>(out var component) || component.Name != "NapLodController") continue;
                    var raw = System.Text.Encoding.UTF8.GetString(component.GetRawData());
                    var start = raw.IndexOf("Assets", StringComparison.OrdinalIgnoreCase);
                    var end = start < 0 ? -1 : raw.IndexOf(".mesh", start, StringComparison.OrdinalIgnoreCase);
                    if (end <= start) continue;
                    var path = raw.Substring(start, end - start).Replace('\\', '/');
                    var name = path[(path.LastIndexOf('/') + 1)..];
                    if (!string.IsNullOrWhiteSpace(name)) targets.Add((go, name));
                }
                foreach (var child in transform.m_Children) if (child.TryGet(out var next)) Visit(next);
            }
            Visit(root.m_Transform);
            if (targets.Count == 0) return;
            var names = targets.Select(t => t.Mesh).ToHashSet(StringComparer.Ordinal);
            var meshes = catalog.FindAssets(a => a.Type == ClassIDType.Mesh && names.Contains(a.Name), int.MaxValue, token)
                .GroupBy(a => a.Name, StringComparer.Ordinal).ToDictionary(g => g.Key,
                    g => g.DistinctBy(a => (a.SerializedFileName, a.PathID)).ToArray(), StringComparer.Ordinal);
            foreach (var (go, name) in targets)
            {
                token.ThrowIfCancellationRequested();
                if (!meshes.TryGetValue(name, out var candidates) || candidates.Length != 1) continue;
                var asset = candidates[0];
                if (!LoadDependency(asset.SerializedFileName)) continue;
                var file = Manager.assetsFileList.First(f => f.fileName.Equals(asset.SerializedFileName, StringComparison.OrdinalIgnoreCase));
                if (!file.TryGetObject(asset.PathID, out var value) || value is not Mesh mesh) continue;
                if (go.m_SkinnedMeshRenderer?.m_Mesh.IsNull == true) go.m_SkinnedMeshRenderer.m_Mesh.Set(mesh);
                if (go.m_MeshFilter?.m_Mesh.IsNull == true) go.m_MeshFilter.m_Mesh.Set(mesh);
            }
        }

        internal ObjectReader OpenReader(CatalogAsset asset, CancellationToken token)
            => OpenFile(asset, token).OpenObjectReader(asset.PathID)
                ?? throw new InvalidDataException($"Cannot find {asset.Type} {asset.PathID} in {asset.Source}");

        public AnimationClipBindings ReadAnimationBindings(CatalogAsset asset, CancellationToken token = default)
            => ReadAnimationBindings(asset, token, out _);

        public AnimationClipBindings ReadAnimationBindings(CatalogAsset asset, CancellationToken token, out bool cached)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return catalog.ReadAnimationBindings(this, asset, token, out cached);
        }

        internal AnimationClipBindings ReadAnimationBindingsUncached(CatalogAsset asset, CancellationToken token)
        {
            var reader = OpenReader(asset, token);
            token.ThrowIfCancellationRequested();
            return AnimationBindingReader.TryRead(reader, out var bindings) ? bindings
                : AnimationClipBindings.Read((AnimationClip)Load(asset, token));
        }

        private SerializedFile OpenFile(CatalogAsset asset, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(source, asset.Source, StringComparison.OrdinalIgnoreCase)
                || catalog.Game.Type.IsArknightsEndfieldGroup() && sourceOffset != asset.Offset)
            {
                Manager.Clear();
                loadedSources.Clear();
                unresolvedDependencies.Clear();
                source = asset.Source;
                sourceOffset = asset.Offset;
                loadedSources.Add(source);
                using var loading = cancellationToken.Register(Manager.tokenSource.Cancel);
                Manager.FilterData.Items.Clear();
                if (asset.Offset >= 0) Manager.FilterData.Items.Add(new AssetsManager.AssetFilterDataItem { Source = source, Offset = asset.Offset });
                Manager.LoadFiles(new[] { source }, mergeSplitAssets: false);
            }
            using var reading = cancellationToken.Register(Manager.tokenSource.Cancel);
            cancellationToken.ThrowIfCancellationRequested();
            var file = Manager.assetsFileList.FirstOrDefault(f =>
                !string.IsNullOrEmpty(asset.SerializedFileName) && f.fileName.Equals(asset.SerializedFileName, StringComparison.OrdinalIgnoreCase));
            if (file == null && string.IsNullOrEmpty(asset.SerializedFileName))
            {
                var matches = Manager.assetsFileList.Where(f => (asset.Offset < 0 || f.offset == asset.Offset)
                    && f.m_Objects.Any(o => o.m_PathID == asset.PathID && o.classID == (int)asset.Type)).ToArray();
                if (matches.Length != 1) throw new InvalidDataException($"Asset Map identity is missing or ambiguous: {asset.Name}, PathID={asset.PathID}, offset={asset.Offset}. Rebuild the Map with the current game files.");
                file = matches[0];
            }
            if (file == null)
                throw new InvalidDataException($"Cannot read {asset.Type} {asset.PathID} from {asset.Source}");
            cancellationToken.ThrowIfCancellationRequested();
            return file;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Manager.LoadDependency = null;
            Manager.LazyLoadObjects = false;
            Manager.FilterData.Items.Clear();
            Manager.Clear();
            if (ownsManager) Manager.tokenSource.Dispose();
            loadedSources.Clear();
            source = null;
        }

        /// <summary>Scanner use only: release parsed payloads while retaining this bundle's descriptors.</summary>
        public void ReleaseParsedObjects()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            foreach (var file in Manager.assetsFileList)
            {
                file.Objects.Clear();
                file.ObjectsDic.Clear();
            }
        }
    }
}
