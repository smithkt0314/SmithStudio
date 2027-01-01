using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AnimeStudio
{
    public sealed record AnimatorExportProgress(int Completed, int Total, string Name);
    public sealed record AnimatorExportResult(int Written, int Skipped, IReadOnlyList<string> Errors);

    /// <summary>One model plus one decoded clip at a time, independent of the active preview.</summary>
    public sealed class CatalogAnimatorExporter : IDisposable
    {
        private readonly FolderAssetCatalog catalog;
        private readonly CatalogAsset entry;
        private readonly CatalogAssetSession modelSession;
        private readonly ModelConverter model;
        private readonly AnimationSkeleton skeleton;
        private readonly IReadOnlyCollection<CatalogAssetReference> references;

        public CatalogAnimatorExporter(FolderAssetCatalog catalog, CatalogAsset entry, ModelConverter.Options options, CancellationToken token)
        {
            if (entry.Type != ClassIDType.Animator) throw new ArgumentException("Select an Animator.", nameof(entry));
            this.catalog = catalog; this.entry = entry;
            modelSession = new(catalog);
            try
            {
                var animator = (Animator)modelSession.Load(entry, token);
                try { references = AnimatorClipReferences.Read(animator); }
                catch (Exception e) when(e is not OutOfMemoryException)
                {
                    references=Array.Empty<CatalogAssetReference>();
                    Logger.Warning("Animator Controller references: "+e.Message);
                }
                model = new(animator, options with { collectAnimations = false, previewMaterials = false }, Array.Empty<AnimationClip>());
                token.ThrowIfCancellationRequested();
                skeleton = model.CreatePreviewSkeleton(entry.Name);
                if (model.MeshList.Count == 0) throw new InvalidDataException("This Animator has no exportable meshes.");
            }
            catch { modelSession.Dispose(); throw; }
        }

        public AnimationSearchResult FindClips(CancellationToken token, IProgress<AnimationSearchProgress> progress = null)
            => catalog.FindCompatibleAnimations(skeleton, references, token, progress, updateView: false);

        public int TextureCount => model.TextureList.Count;
        public int MaterialCount => model.MaterialList.Count;
        public string OutputDirectory(string directory) => Path.Combine(Path.GetFullPath(directory), Safe(entry.Name) + "_" + entry.PathID);

        public AnimatorExportResult Export(string directory, IReadOnlyCollection<CatalogAsset> clips, Fbx.ExportOptions options,
            bool overwrite, CancellationToken token, IProgress<AnimatorExportProgress> progress = null, bool includeTextures = true)
        {
            var errors = new List<string>(); int written = 0, skipped = 0, completed = 0;
            var root = OutputDirectory(directory);
            var excludedTextures = includeTextures ? null : model.TextureList.ToArray();
            var linked = references.ToHashSet();
            void Write(string path, bool animation)
            {
                token.ThrowIfCancellationRequested();
                if (!overwrite && File.Exists(path)) { skipped++; return; }
                // Keep material assignments while allowing an explicit geometry/animation-only export.
                if (!includeTextures) model.TextureList.Clear();
                try { ModelExporter.ExportFbx(path, model, options with { exportAnimations = animation }); }
                finally { if (!includeTextures) model.TextureList.AddRange(excludedTextures); }
                written++;
            }
            Write(Path.Combine(root, Safe(entry.Name) + ".fbx"), false);
            progress?.Report(new(++completed, clips.Count + 1, entry.Name));
            using var session = new CatalogAssetSession(catalog);
            foreach (var clipEntry in clips)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var clipPath=Path.Combine(root, "Animations", Safe(clipEntry.Name) + "_" + clipEntry.PathID + ".fbx");
                    if(!overwrite && File.Exists(clipPath)) { skipped++; continue; }
                    if (clipEntry.Type != ClassIDType.AnimationClip || !skeleton.Matches(session.ReadAnimationBindings(clipEntry, token),
                        clipEntry.Name, clipEntry.Container, linked.Contains(new(clipEntry.SerializedFileName, clipEntry.PathID))))
                        throw new InvalidDataException("Animator ownership or bone bindings do not match.");
                    var animation = model.ConvertPreviewAnimation((AnimationClip)session.Load(clipEntry, token));
                    model.AnimationList.Add(animation);
                    // Include the same mesh/skeleton so FBX morph animation and bind poses stay self-contained.
                    Write(clipPath, true);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    errors.Add(clipEntry.Name + ": " + e.Message);
                    Logger.Error("Animator clip export: " + errors[^1]);
                }
                finally
                {
                    model.AnimationList.Clear(); session.ReleaseParsedObjects();
                    progress?.Report(new(++completed, clips.Count + 1, clipEntry.Name));
                }
            }
            return new(written, skipped, errors);
        }

        private static string Safe(string value)
        {
            var invalid = Path.GetInvalidFileNameChars().ToHashSet();
            var name = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
            return string.IsNullOrWhiteSpace(name) ? "Asset" : name;
        }
        public void Dispose()
        {
            model?.AnimationList.Clear();
            model?.MeshList.Clear(); model?.MorphList.Clear(); model?.MaterialList.Clear(); model?.TextureList.Clear();
            modelSession.Dispose();
        }
    }
}
