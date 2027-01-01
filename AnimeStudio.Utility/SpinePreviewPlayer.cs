using System;
using System.Collections.Generic;
using System.Linq;

namespace AnimeStudio
{
    public readonly record struct SpinePreviewBatch(SpinePreviewPage Page, Spine.BlendMode Blend, int FirstVertex, int VertexCount);

    /// <summary>Official Spine posing/clipping; reusable detached geometry for the GL preview.</summary>
    public sealed class SpinePreviewPlayer
    {
        public const int Stride = 11; // xy, uv, light rgba, dark rgb.
        private static readonly int[] Quad = { 0, 1, 2, 2, 3, 0 };
        private readonly Spine.Skeleton skeleton;
        private readonly Spine.AnimationState state;
        private readonly SpinePreviewPlayer38 player38;
        private readonly Spine.SkeletonClipping clipper = new();
        private Spine.TrackEntry track;
        private float[] world = new float[8];
        private float[] vertices = new float[4096];
        private readonly List<SpinePreviewBatch> batches = new();
        private SpinePreviewPlayer[] layerPlayers;
        private SpinePreviewLayer[] sceneLayers;
        private float sceneSeconds;
        private bool sceneLoop = true;
        private string sceneAnimation, sceneSkin;
        public int SceneIndex { get; private set; }
        public int LayerCount => layerPlayers?.Length ?? 1;
        public SpinePreviewAsset Asset { get; }
        public float[] Vertices => player38?.Vertices ?? vertices;
        private int vertexCount;
        public int VertexCount { get => player38?.VertexCount ?? vertexCount; private set => vertexCount = value; }
        public IReadOnlyList<SpinePreviewBatch> Batches => player38?.Batches ?? batches;
        public string AnimationName => player38 != null ? player38.AnimationName : layerPlayers != null ? sceneAnimation : track?.Animation.Name;
        public string SkinName => player38 != null ? player38.SkinName : layerPlayers != null ? sceneSkin : skeleton.Skin?.Name;
        public float Duration { get { if (player38 != null) return player38.Duration; if (layerPlayers == null) return track?.Animation.Duration ?? 0; float max = 0; foreach (var p in layerPlayers) max = Math.Max(max, p.Duration); return max; } }
        public float Seconds => player38 != null ? player38.Seconds : layerPlayers != null ? Loop && Duration > 0 ? sceneSeconds % Duration : Math.Min(sceneSeconds, Duration)
            : track == null ? 0 : Loop && Duration > 0 ? track.TrackTime % Duration : Math.Min(track.TrackTime, Duration);
        public bool Loop { get => player38 != null ? player38.Loop : layerPlayers != null ? sceneLoop : track?.Loop ?? true; set { sceneLoop = value; if (player38 != null) player38.Loop = value; else if (layerPlayers != null) foreach (var p in layerPlayers) p.Loop = value; else if (track != null) track.Loop = value; } }
        public bool Finished => player38 != null ? player38.Finished : layerPlayers != null ? sceneAnimation != null && !Loop && sceneSeconds >= Duration : track != null && !Loop && track.TrackTime >= Duration;
        public int BoneCount => player38 != null ? player38.BoneCount : layerPlayers != null ? layerPlayers.Sum(p => p.BoneCount) : Asset.Data.Bones.Count;
        public string[] Animations => player38 != null ? player38.Animations : layerPlayers != null ? layerPlayers.SelectMany(p => p.Animations).Distinct().ToArray() : Asset.Data.Animations.Select(a => a.Name).ToArray();
        public string[] Skins => player38 != null ? player38.Skins : layerPlayers != null ? layerPlayers.SelectMany(p => p.Skins).Distinct().ToArray() : Asset.Data.Skins.Select(s => s.Name).ToArray();

        public SpinePreviewPlayer(SpinePreviewAsset asset)
        {
            Asset = asset;
            if (asset.Scenes?.Length > 0) { SetScene(0); return; }
            if (asset.Data38 != null) { player38 = new SpinePreviewPlayer38(asset); return; }
            skeleton = new Spine.Skeleton(asset.Data) { ScaleX = asset.FlipX ? -1 : 1, ScaleY = asset.FlipY ? -1 : 1 };
            state = new Spine.AnimationState(new Spine.AnimationStateData(asset.Data) { DefaultMix = asset.DefaultMix });
            if (asset.Data.FindSkin(asset.InitialSkin ?? "default") is { } skin) skeleton.SetSkin(skin);
            var initial = asset.Data.FindAnimation(asset.InitialAnimation ?? "idle") ?? asset.Data.Animations.FirstOrDefault();
            SetAnimation(initial?.Name);
        }

        public void SetAnimation(string name)
        {
            if (player38 != null) { player38.SetAnimation(name); return; }
            if (layerPlayers != null)
            {
                for (int i = 0; i < layerPlayers.Length; i++)
                {
                    var child = layerPlayers[i];
                    child.SetAnimation(name == null || child.Animations.Contains(name) ? name
                        : child.Animations.FirstOrDefault(n => n == (sceneLayers[i].Animation ?? "idle")) ?? child.Animations.FirstOrDefault());
                    child.Loop = sceneLoop;
                }
                sceneAnimation = name; sceneSeconds = 0; BuildSceneGeometry(); return;
            }
            var loop = Loop;
            state.ClearTracks(); skeleton.SetupPose();
            track = name == null ? null : state.SetAnimation(0, name, loop);
            skeleton.Time = 0;
            state.Apply(skeleton); skeleton.UpdateWorldTransform(Spine.Physics.Reset);
            BuildGeometry();
        }
        public void SetSkin(string name)
        {
            if (player38 != null) { player38.SetSkin(name); return; }
            if (layerPlayers != null)
            {
                foreach (var child in layerPlayers) if (child.Skins.Contains(name)) child.SetSkin(name);
                sceneSkin = name; BuildSceneGeometry(); return;
            }
            skeleton.SetSkin(name); skeleton.SetupPose();
            state.Apply(skeleton); skeleton.UpdateWorldTransform(Spine.Physics.Reset);
            BuildGeometry();
        }
        public void Seek(float seconds)
        {
            if (player38 != null) { player38.Seek(seconds); return; }
            if (layerPlayers != null)
            {
                sceneSeconds = Math.Clamp(seconds, 0, Duration);
                foreach (var child in layerPlayers) child.Seek(Loop && child.Duration > 0 ? sceneSeconds % child.Duration : sceneSeconds);
                BuildSceneGeometry(); return;
            }
            var name = AnimationName; var loop = Loop;
            SetAnimation(name); Loop = loop;
            if (track != null) track.TrackTime = Math.Clamp(seconds, 0, Duration);
            skeleton.Time = track?.TrackTime ?? 0;
            state.Apply(skeleton); skeleton.UpdateWorldTransform(Spine.Physics.Reset);
            BuildGeometry();
        }
        public void Advance(float seconds)
        {
            if (player38 != null) { player38.Advance(seconds); return; }
            if (!float.IsFinite(seconds) || seconds < 0) return;
            if (layerPlayers != null)
            {
                sceneSeconds += seconds;
                foreach (var child in layerPlayers) child.Advance(seconds);
                BuildSceneGeometry(); return;
            }
            state.Update(seconds); skeleton.Update(seconds); state.Apply(skeleton);
            skeleton.UpdateWorldTransform(Spine.Physics.Update);
            BuildGeometry();
        }

        public void SetScene(int index)
        {
            if (Asset.Scenes == null || (uint)index >= Asset.Scenes.Length) throw new ArgumentOutOfRangeException(nameof(index));
            SceneIndex = index; sceneLayers = Asset.Scenes[index].Layers;
            layerPlayers = new SpinePreviewPlayer[sceneLayers.Length]; sceneSeconds = 0;
            for (int i = 0; i < layerPlayers.Length; i++)
            {
                var layer = sceneLayers[i]; var child = layerPlayers[i] = new SpinePreviewPlayer(layer.Asset);
                if (!string.IsNullOrEmpty(layer.Skin) && child.Skins.Contains(layer.Skin)) child.SetSkin(layer.Skin);
                if (!string.IsNullOrEmpty(layer.Animation) && child.Animations.Contains(layer.Animation)) child.SetAnimation(layer.Animation);
                child.Loop = sceneLoop;
            }
            sceneAnimation = layerPlayers.FirstOrDefault(p => p.AnimationName != null)?.AnimationName;
            sceneSkin = layerPlayers.FirstOrDefault(p => p.SkinName != null)?.SkinName;
            BuildSceneGeometry();
        }

        private void BuildSceneGeometry()
        {
            var total = 0;
            foreach (var child in layerPlayers) total = checked(total + child.VertexCount);
            if (total > 1000000) throw new InvalidOperationException("Spine scene exceeds its vertex budget.");
            var required = checked(total * Stride);
            if (vertices.Length < required) Array.Resize(ref vertices, Math.Max(required, vertices.Length * 2));
            VertexCount = 0; batches.Clear();
            for (int i = 0; i < layerPlayers.Length; i++)
            {
                var child = layerPlayers[i]; var layer = sceneLayers[i]; var start = VertexCount;
                child.Vertices.AsSpan(0, child.VertexCount * Stride).CopyTo(vertices.AsSpan(start * Stride));
                for (int n = 0; n < child.VertexCount; n++)
                {
                    var offset = (start + n) * Stride;
                    var transformed = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(vertices[offset], vertices[offset + 1], 0), layer.Transform);
                    vertices[offset] = transformed.X; vertices[offset + 1] = transformed.Y;
                    vertices[offset + 4] *= layer.Color.X; vertices[offset + 5] *= layer.Color.Y; vertices[offset + 6] *= layer.Color.Z; vertices[offset + 7] *= layer.Color.W;
                    vertices[offset + 8] *= layer.Color.X; vertices[offset + 9] *= layer.Color.Y; vertices[offset + 10] *= layer.Color.Z;
                }
                for (int b = 0; b < child.Batches.Count; b++)
                {
                    var batch = child.Batches[b]; batches.Add(batch with { FirstVertex = start + batch.FirstVertex });
                }
                VertexCount += child.VertexCount;
            }
        }

        private void BuildGeometry()
        {
            VertexCount = 0; batches.Clear(); clipper.ClipEnd();
            try
            {
                var order = skeleton.DrawOrder.AppliedPose;
                for (int i = 0; i < order.Count; i++)
                {
                    var slot = order.Items[i];
                    if (!slot.Bone.Active) { clipper.ClipEnd(slot); continue; }
                    var pose = slot.AppliedPose;
                    if (pose.Attachment is Spine.ClippingAttachment clipping)
                    {
                        clipper.ClipEnd(slot); clipper.ClipStart(skeleton, slot, clipping); continue;
                    }
                    Spine.Sequence sequence;
                    Spine.Color32F color;
                    int[] triangles; int worldLength;
                    if (pose.Attachment is Spine.RegionAttachment region)
                    {
                        worldLength = 8; sequence = region.Sequence; color = region.GetColor(); triangles = Quad;
                        if (world.Length < worldLength) Array.Resize(ref world, worldLength);
                        region.ComputeWorldVertices(slot, region.GetOffsets(pose), world, 0);
                    }
                    else if (pose.Attachment is Spine.MeshAttachment mesh)
                    {
                        worldLength = mesh.WorldVerticesLength; sequence = mesh.Sequence; color = mesh.GetColor(); triangles = mesh.Triangles;
                        if (world.Length < worldLength) Array.Resize(ref world, worldLength);
                        mesh.ComputeWorldVertices(skeleton, slot, 0, worldLength, world, 0, 2);
                    }
                    else { clipper.ClipEnd(slot); continue; }
                    var sequenceIndex = sequence.ResolveIndex(pose);
                    var atlasRegion = sequence.GetRegion(sequenceIndex) as Spine.AtlasRegion;
                    var page = atlasRegion?.page.rendererObject as SpinePreviewPage;
                    if (page == null) throw new InvalidOperationException("Spine region has no resolved texture page.");
                    color *= pose.GetColor() * skeleton.GetColor();
                    if (color.a <= 0) { clipper.ClipEnd(slot); continue; }
                    var uv = sequence.GetUVs(sequenceIndex);
                    var coordinates = world; var indices = triangles; int count = triangles.Length;
                    if (clipper.IsClipping && clipper.ClipTriangles(world, triangles, triangles.Length, uv))
                    {
                        coordinates = clipper.ClippedVertices.Items; indices = clipper.ClippedTriangles.Items;
                        uv = clipper.ClippedUVs.Items; count = clipper.ClippedTriangles.Count;
                    }
                    var dark = pose.GetDarkColor() ?? new Spine.Color32F();
                    if (VertexCount + count > 1000000) throw new InvalidOperationException("Spine preview geometry exceeds its vertex budget.");
                    var required = checked((VertexCount + count) * Stride);
                    if (vertices.Length < required) Array.Resize(ref vertices, Math.Max(required, vertices.Length * 2));
                    var first = VertexCount;
                    for (int n = 0; n < count; n++)
                    {
                        var index = indices[n] * 2;
                        var offset = VertexCount++ * Stride;
                        vertices[offset] = coordinates[index]; vertices[offset + 1] = coordinates[index + 1];
                        vertices[offset + 2] = uv[index]; vertices[offset + 3] = uv[index + 1];
                        vertices[offset + 4] = color.r; vertices[offset + 5] = color.g; vertices[offset + 6] = color.b; vertices[offset + 7] = color.a;
                        vertices[offset + 8] = dark.r; vertices[offset + 9] = dark.g; vertices[offset + 10] = dark.b;
                    }
                    if (count > 0)
                    {
                        var blend = slot.Data.BlendMode;
                        if (batches.Count > 0 && batches[^1].Page == page && batches[^1].Blend == blend)
                        {
                            var previous = batches[^1]; batches[^1] = previous with { VertexCount = previous.VertexCount + count };
                        }
                        else batches.Add(new(page, blend, first, count));
                    }
                    clipper.ClipEnd(slot);
                }
            }
            finally { clipper.ClipEnd(); }
        }

        public (float X, float Y, float Width, float Height) Bounds()
        {
            if (VertexCount == 0) return (-1, -1, 2, 2);
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity, maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < VertexCount; i++)
            {
                var x = Vertices[i * Stride]; var y = Vertices[i * Stride + 1];
                if (!float.IsFinite(x) || !float.IsFinite(y)) throw new InvalidOperationException("Spine produced non-finite vertex coordinates.");
                minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
            return (minX, minY, Math.Max(.001f, maxX - minX), Math.Max(.001f, maxY - minY));
        }
    }
}
