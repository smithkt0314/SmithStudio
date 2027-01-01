using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    public sealed record AnimationSearchProgress(int Completed, int Total, int Matches, int Cached, int Failed);
    public sealed record AnimationSearchResult(int Inspected, int Matches, int Cached, int Failed, BitArray MatchingAssets,
        IReadOnlyList<CatalogAsset> Assets = null);

    public sealed partial class FolderAssetCatalog
    {
        private FileStream animationCandidates, animationBindingOffsets, animationBindings;
        private int animationCandidateCount;
        private long[] animationOffsets;

        // Session offsets also reuse persistent, source-stamped binding signatures.
        // Cancellation preserves completed cache entries but never publishes a partial result list.
        public AnimationSearchResult FindCompatibleAnimations(AnimationSkeleton skeleton,
            IReadOnlyCollection<CatalogAssetReference> controllerClips, CancellationToken token,
            IProgress<AnimationSearchProgress> progress = null, bool updateView = true)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (IsBuilding) throw new InvalidOperationException("Wait for folder scanning to finish before finding all compatible clips.");
                token.ThrowIfCancellationRequested();
                EnsureAnimationCandidates(token);
                var references = controllerClips?.GroupBy(r => r.SerializedFileName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Select(r => r.PathID).ToHashSet(), StringComparer.OrdinalIgnoreCase);
                var matching = CreateFile("compatible-" + Guid.NewGuid().ToString("N"));
                try
                {
                    using var session = new CatalogAssetSession(this);
                    // A bounded scan buffer avoids writing every small clip bundle to a temp file.
                    session.Manager.BundleMemoryBudget = 32L * 1024 * 1024;
                    using var candidates = new BinaryReader(animationCandidates, Encoding.UTF8, leaveOpen: true);
                    using var offsets = new BinaryReader(animationBindingOffsets, Encoding.UTF8, leaveOpen: true);
                    using var offsetWriter = new BinaryWriter(animationBindingOffsets, Encoding.UTF8, leaveOpen: true);
                    using var signatures = new BinaryReader(animationBindings, Encoding.UTF8, leaveOpen: true);
                    using var signatureWriter = new BinaryWriter(animationBindings, Encoding.UTF8, leaveOpen: true);
                    Span<byte> addressBytes = stackalloc byte[sizeof(long)];
                    var matchingIds = new BitArray(TotalCount);
                    var matchedAssets = updateView ? null : new List<CatalogAsset>();
                    animationCandidates.Position = 0;
                    int matches = 0, cached = 0, failed = 0, inspected = 0;
                    var lastReport = Environment.TickCount64;
                    progress?.Report(new(0, animationCandidateCount, 0, 0, 0));
                    for (int i = 0; i < animationCandidateCount; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var address = candidates.ReadInt64();
                        data.Position = address;
                        var asset = ReadRecord();
                        var linked = references != null && references.TryGetValue(asset.SerializedFileName, out var ids) && ids.Contains(asset.PathID);
                        if (skeleton.MayOwnClip(asset.Name, asset.Container, linked))
                        {
                            inspected++;
                            if (animationOffsets == null) animationBindingOffsets.Position = i * sizeof(long);
                            var cacheOffset = animationOffsets != null ? animationOffsets[i] : offsets.ReadInt64();
                            AnimationClipBindings binding;
                            if (cacheOffset != 0)
                            {
                                animationBindings.Position = cacheOffset - 1;
                                binding = ReadBindings(signatures);
                                cached++;
                            }
                            else
                            {
                                try
                                {
                                    binding = session.ReadAnimationBindings(asset, token, out var persistentHit);
                                    if (persistentHit) cached++;
                                    token.ThrowIfCancellationRequested();
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception e) when (e is not OutOfMemoryException)
                                {
                                    binding = new(Array.Empty<uint>(), Array.Empty<string>(), false);
                                    Logger.Warning($"Animation binding scan: {asset.Name}: {e.Message}");
                                }
                                finally { session.ReleaseParsedObjects(); }
                                if (animationBindings.Position != animationBindings.Length) animationBindings.Position = animationBindings.Length;
                                var start = animationBindings.Position;
                                WriteBindings(signatureWriter, binding);
                                if (animationOffsets != null) animationOffsets[i] = start + 1;
                                else
                                {
                                    animationBindingOffsets.Position = i * sizeof(long);
                                    offsetWriter.Write(start + 1); // Zero means not scanned yet.
                                }
                            }
                            if (!binding.Readable) failed++;
                            if (skeleton.Matches(binding, asset.Name, asset.Container, linked))
                            {
                                System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(addressBytes, address);
                                matching.Write(addressBytes);
                                matchingIds[asset.Index] = true;
                                matches++;
                                matchedAssets?.Add(asset);
                            }
                        }
                        if (i % 100 == 0 || i + 1 == animationCandidateCount || Environment.TickCount64 - lastReport >= 500)
                        {
                            progress?.Report(new(i + 1, animationCandidateCount, matches, cached, failed));
                            lastReport = Environment.TickCount64;
                        }
                    }
                    matching.Flush();
                    if (updateView && SortColumn.HasValue)
                    {
                        var sorted = SortAddresses(matching, matches, SortColumn.Value, SortDescending, token);
                        matching.Dispose();
                        matching = sorted;
                    }
                    token.ThrowIfCancellationRequested();
                    if (updateView)
                    {
                        if (!ReferenceEquals(view, index)) view.Dispose();
                        view = matching;
                        Count = matches;
                    }
                    else matching.Dispose();
                    return new(inspected, matches, cached, failed, matchingIds, matchedAssets);
                }
                catch { matching.Dispose(); throw; }
            }
        }

        private void EnsureAnimationCandidates(CancellationToken token)
        {
            if (animationBindingOffsets != null) return;
            var candidates = animationCandidates ?? CreateFile("animation-candidates");
            FileStream offsets = null, bindings = null;
            try
            {
                using var output = new BinaryWriter(candidates, Encoding.UTF8, leaveOpen: true);
                var count = animationCandidateCount;
                if (animationCandidates == null)
                {
                    data.Position = 0;
                    for (int i = 0; i < TotalCount; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var address = data.Position;
                        if (ReadRecord().Type != ClassIDType.AnimationClip) continue;
                        output.Write(address);
                        count++;
                    }
                }
                output.Flush();
                offsets = CreateFile("animation-binding-offsets");
                offsets.SetLength((long)count * sizeof(long));
                bindings = CreateFile("animation-bindings");
                animationCandidateCount = count;
                animationCandidates = candidates;
                animationBindingOffsets = offsets;
                animationBindings = bindings;
                // At most 16 MiB, independent of clip payload sizes. Signatures remain on disk.
                if (count <= 2 * 1024 * 1024) animationOffsets = new long[count];
            }
            catch { if (!ReferenceEquals(candidates, animationCandidates)) candidates.Dispose(); offsets?.Dispose(); bindings?.Dispose(); throw; }
        }

        private static void WriteBindings(BinaryWriter output, AnimationClipBindings bindings)
        {
            output.Write(bindings.Readable);
            output.Write(bindings.Hashes.Length);
            foreach (var hash in bindings.Hashes) output.Write(hash);
            output.Write(bindings.Paths.Length);
            foreach (var path in bindings.Paths) output.Write(path);
            output.Write(bindings.Morphs?.Length ?? 0);
            foreach (var morph in bindings.Morphs ?? Array.Empty<MorphClipBinding>())
            {
                output.Write(morph.PathHash); output.Write(morph.AttributeHash);
                output.Write(morph.Path != null);
                if (morph.Path != null) { output.Write(morph.Path); output.Write(morph.Channel); }
            }
        }

        private static AnimationClipBindings ReadBindings(BinaryReader input)
        {
            static int Count(BinaryReader reader, int minimumBytes)
            {
                var count = reader.ReadInt32();
                if (count < 0 || count > 1000000 || count > (reader.BaseStream.Length - reader.BaseStream.Position) / minimumBytes)
                    throw new InvalidDataException("Invalid animation binding count.");
                return count;
            }
            var readable = input.ReadBoolean();
            var hashes = new uint[Count(input, sizeof(uint))];
            for (int i = 0; i < hashes.Length; i++) hashes[i] = input.ReadUInt32();
            var paths = new string[Count(input, 1)];
            for (int i = 0; i < paths.Length; i++) paths[i] = input.ReadString();
            var morphs = new MorphClipBinding[Count(input, 9)];
            for (int i = 0; i < morphs.Length; i++)
            {
                var pathHash = input.ReadUInt32(); var attribute = input.ReadUInt32();
                morphs[i] = input.ReadBoolean() ? new(pathHash, attribute, input.ReadString(), input.ReadString()) : new(pathHash, attribute);
            }
            return new(hashes, paths, readable, morphs);
        }
    }
}
