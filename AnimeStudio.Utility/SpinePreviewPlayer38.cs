extern alias Spine38;
using S = Spine38::Spine;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AnimeStudio;

// Keep the existing GPU batches and texture ownership; only posing is version-specific.
internal sealed class SpinePreviewPlayer38
{
    private readonly S.Skeleton skeleton;
    private readonly S.AnimationState state;
    private readonly S.SkeletonClipping clipping = new();
    private S.TrackEntry track;
    private float[] world = new float[1024], vertices = new float[4096];
    private readonly List<SpinePreviewBatch> batches = new();
    private static readonly int[] Quad = { 0, 1, 2, 2, 3, 0 };
    public float[] Vertices => vertices;
    public int VertexCount { get; private set; }
    public IReadOnlyList<SpinePreviewBatch> Batches => batches;
    public string AnimationName => track?.Animation.Name;
    public string SkinName => skeleton.Skin?.Name;
    public float Duration => track?.Animation.Duration ?? 0;
    public bool Loop { get => track?.Loop ?? true; set { if (track != null) track.Loop = value; } }
    public float Seconds => track == null ? 0 : Loop && Duration > 0 ? track.TrackTime % Duration : Math.Min(track.TrackTime, Duration);
    public bool Finished => track != null && !Loop && track.TrackTime >= Duration;
    public int BoneCount => skeleton.Data.Bones.Count;
    public string[] Animations => skeleton.Data.Animations.Select(a => a.Name).ToArray();
    public string[] Skins => skeleton.Data.Skins.Select(s => s.Name).ToArray();
    public SpinePreviewPlayer38(SpinePreviewAsset asset)
    {
        skeleton = new S.Skeleton(asset.Data38) { ScaleX = asset.FlipX ? -1 : 1, ScaleY = asset.FlipY ? -1 : 1 };
        state = new S.AnimationState(new S.AnimationStateData(asset.Data38) { DefaultMix = asset.DefaultMix });
        if (asset.Data38.FindSkin(asset.InitialSkin ?? "default") is { } skin) skeleton.SetSkin(skin);
        SetAnimation(asset.Data38.FindAnimation(asset.InitialAnimation ?? "idle")?.Name ?? Animations.FirstOrDefault());
    }
    public void SetAnimation(string name)
    {
        bool loop = Loop; state.ClearTracks(); skeleton.SetToSetupPose();
        track = name == null ? null : state.SetAnimation(0, name, loop);
        skeleton.Time = 0; state.Apply(skeleton); skeleton.UpdateWorldTransform(); BuildGeometry();
    }
    public void SetSkin(string name) { skeleton.SetSkin(name); skeleton.SetSlotsToSetupPose(); state.Apply(skeleton); skeleton.UpdateWorldTransform(); BuildGeometry(); }
    public void Seek(float seconds)
    {
        SetAnimation(AnimationName); if (track != null) track.TrackTime = Math.Clamp(seconds, 0, Duration);
        skeleton.Time = track?.TrackTime ?? 0; state.Apply(skeleton); skeleton.UpdateWorldTransform(); BuildGeometry();
    }
    public void Advance(float delta)
    {
        if (!float.IsFinite(delta) || delta < 0) return;
        skeleton.Update(delta); state.Update(delta); state.Apply(skeleton); skeleton.UpdateWorldTransform(); BuildGeometry();
    }
    private void BuildGeometry()
    {
        VertexCount = 0; batches.Clear(); clipping.ClipEnd();
        try
        {
            foreach (var slot in skeleton.DrawOrder)
            {
                if (!slot.Bone.Active) { clipping.ClipEnd(slot); continue; }
                if (slot.Attachment is S.ClippingAttachment clip) { clipping.ClipStart(slot, clip); continue; }
                int length; int[] triangles; float[] uv; S.AtlasRegion region; float r, g, b, a;
                if (slot.Attachment is S.RegionAttachment quad)
                {
                    length = 8; quad.ComputeWorldVertices(slot.Bone, world, 0); triangles = Quad; uv = quad.UVs;
                    region = quad.RendererObject as S.AtlasRegion; r = quad.R; g = quad.G; b = quad.B; a = quad.A;
                }
                else if (slot.Attachment is S.MeshAttachment mesh)
                {
                    length = mesh.WorldVerticesLength; if (length > 2_000_000) throw new InvalidOperationException("Spine mesh exceeds preview budget.");
                    if (world.Length < length) Array.Resize(ref world, length);
                    mesh.ComputeWorldVertices(slot, 0, length, world, 0, 2); triangles = mesh.Triangles; uv = mesh.UVs;
                    region = mesh.RendererObject as S.AtlasRegion; r = mesh.R; g = mesh.G; b = mesh.B; a = mesh.A;
                }
                else { clipping.ClipEnd(slot); continue; }
                if (region?.page.rendererObject is not SpinePreviewPage page) throw new InvalidOperationException("Spine region has no resolved texture page.");
                a *= slot.A * skeleton.A;
                if (a <= 0) { clipping.ClipEnd(slot); continue; }
                r *= slot.R * skeleton.R; g *= slot.G * skeleton.G; b *= slot.B * skeleton.B;
                float[] coordinates = world; int[] indices = triangles; int count = triangles.Length;
                if (clipping.IsClipping)
                {
                    clipping.ClipTriangles(world, length, triangles, count, uv); coordinates = clipping.ClippedVertices.Items;
                    indices = clipping.ClippedTriangles.Items; count = clipping.ClippedTriangles.Count; uv = clipping.ClippedUVs.Items;
                }
                if (VertexCount + count > 1_000_000) throw new InvalidOperationException("Spine preview geometry exceeds its vertex budget.");
                int required = checked((VertexCount + count) * SpinePreviewPlayer.Stride);
                if (vertices.Length < required) Array.Resize(ref vertices, Math.Max(required, vertices.Length * 2));
                int first = VertexCount;
                for (int i = 0; i < count; i++)
                {
                    int index = indices[i] * 2, offset = VertexCount++ * SpinePreviewPlayer.Stride;
                    vertices[offset] = coordinates[index]; vertices[offset + 1] = coordinates[index + 1];
                    vertices[offset + 2] = uv[index]; vertices[offset + 3] = uv[index + 1];
                    vertices[offset + 4] = r; vertices[offset + 5] = g; vertices[offset + 6] = b; vertices[offset + 7] = a;
                    vertices[offset + 8] = slot.HasSecondColor ? slot.R2 : 0; vertices[offset + 9] = slot.HasSecondColor ? slot.G2 : 0; vertices[offset + 10] = slot.HasSecondColor ? slot.B2 : 0;
                }
                if (count > 0)
                {
                    var blend = (Spine.BlendMode)(int)slot.Data.BlendMode;
                    if (batches.Count > 0 && batches[^1].Page == page && batches[^1].Blend == blend)
                    {
                        var previous = batches[^1]; batches[^1] = previous with { VertexCount = previous.VertexCount + count };
                    }
                    else batches.Add(new(page, blend, first, count));
                }
                clipping.ClipEnd(slot);
            }
        }
        finally { clipping.ClipEnd(); }
    }
}
