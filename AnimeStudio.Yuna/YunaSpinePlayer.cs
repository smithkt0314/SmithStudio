using Spine;
using System.Text;
using System.Text.Json.Nodes;

namespace AnimeStudio.Yuna;

/// <summary>Detached Spine 3.8 pose and texture data. All playback/render calls use one worker at a time.</summary>
public sealed class YunaSpinePlayer
{
    private readonly Atlas atlas;
    private readonly Skeleton skeleton;
    private readonly AnimationState state;
    private readonly Skin? baseSkin;
    private readonly SkeletonClipping clipping = new();
    private static readonly int[] Quad = [0, 1, 2, 2, 3, 0];
    private float[] world = new float[1024];
    private TrackEntry? track;
    private float centerX, centerY, modelWidth = 1, modelHeight = 1;
    private bool waitingForBounds;
    private byte[] pixels = [];
    public SkeletonData Data { get; }
    public string[] Animations { get; }
    public string[] Skins { get; }
    public string? Animation => track?.Animation.Name;
    public string? Skin => skeleton.Skin?.Name;
    public float Duration => track?.Animation.Duration ?? 0;
    public bool Loop { get => track?.Loop ?? true; set { if (track != null) track.Loop = value; } }
    public float Seconds => track == null ? 0 : Loop && Duration > 0 ? track.TrackTime % Duration : Math.Min(track.TrackTime, Duration);
    public int PageCount => atlas.Pages.Count;
    public bool IsNodeAnimation => atlas.Pages.Count == 0;
    public string NodePose => IsNodeAnimation ? "이미지 없는 카메라·노드 애니메이션 · 본/축 표시\n" + string.Join('\n', skeleton.Bones.Take(8)
        .Select(b => $"{b.Data.Name}: X {b.WorldX:0.##}  Y {b.WorldY:0.##}  회전 {b.WorldRotationX:0.##}°")) : "";
    public string[] TextureNotes { get; private set; } = [];
    public int TriangleCount { get; private set; }

    private YunaSpinePlayer(Atlas atlas, SkeletonData data)
    {
        this.atlas = atlas; Data = data; skeleton = new Skeleton(data); state = new AnimationState(new AnimationStateData(data));
        Animations = data.Animations.Select(a => a.Name).ToArray(); Skins = data.Skins.Select(s => s.Name).ToArray();
        if (Skins.Length > 0)
        {
            // Yuna portraits often split the base body and expression into different skins.
            // Select the skin that resolves the most setup attachments, without relying on game-specific names.
            var initial = data.Skins.OrderByDescending(skin => data.Slots.Count(slot => slot.AttachmentName != null
                && (skin.GetAttachment(slot.Index, slot.AttachmentName) ?? data.DefaultSkin?.GetAttachment(slot.Index, slot.AttachmentName)) != null)).First();
            baseSkin = initial; skeleton.SetSkin(initial);
        }
        SetAnimation(Animations.FirstOrDefault(n => n.Equals("idle", StringComparison.OrdinalIgnoreCase)) ?? Animations.FirstOrDefault());
        Fit();
    }

    public static async Task<YunaSpinePlayer> LoadAsync(YunaPackage archive, YunaEntry entry, CancellationToken token = default, string inputVersion = "Auto")
    {
        string json = await YunaSpine.ConvertToJsonAsync(archive.Read(entry, token: token), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var root = JsonNode.Parse(json)!.AsObject(); var header = root["skeleton"]!.AsObject();
        if (inputVersion is not ("Auto" or "3.8")) throw new NotSupportedException("이 Yuna SCSP 리더는 Spine 3.8 형식을 지원합니다. 자동 감지 또는 3.8을 선택하세요.");
        if (inputVersion == "Auto" && !(header["spine"]?.GetValue<string>().StartsWith("3.8.", StringComparison.Ordinal) ?? false)) throw new NotSupportedException("감지한 Spine 버전은 현재 Yuna 리더와 다릅니다. 3.8 레이아웃인 것이 확인된 파일은 Spine 입력에서 3.8을 선택해 읽을 수 있습니다.");
        header["hash"] ??= ""; // Official 3.8 JSON reader requires this optional exporter field.
        var loader = new PageLoader(archive, token);
        Atlas atlas;
        if (YunaSpine.RequiresAtlas(root))
        {
            var atlasSource = YunaSpineAtlas.Prepare(archive, entry, root, token);
            if (atlasSource.Notes != null) loader.Notes.AddRange(atlasSource.Notes);
            atlas = new Atlas(new StringReader(atlasSource.Text), Path.GetDirectoryName(atlasSource.Entry.Path) ?? "", loader);
        }
        else atlas = new Atlas([], []);
        try
        {
            // The official 3.8 atlas reader treats 270° page dimensions as unrotated.
            foreach (var region in atlas.Regions)
                if (region.degrees == 270) { region.u2 = (region.x + region.height) / (float)region.page.width; region.v2 = (region.y + region.width) / (float)region.page.height; }
            var data = new SkeletonJson(atlas).ReadSkeletonData(new StringReader(root.ToJsonString()));
            foreach (var skinNode in root["skins"]!.AsArray())
            {
                var skin = data.FindSkin(skinNode!["name"]!.GetValue<string>());
                if (skinNode["attachments"] is not JsonObject slots) continue;
                foreach (var (slotName, attachments) in slots)
                    foreach (var (attachmentName, values) in attachments!.AsObject())
                        if (values?["_yunaUVs"] is JsonArray uv && skin.GetAttachment(data.FindSlotIndex(slotName), attachmentName) is MeshAttachment mesh && uv.Count == mesh.UVs.Length)
                            mesh.UVs = uv.Select(n => n!.GetValue<float>()).ToArray();
            }
            foreach (var animation in data.Animations)
                if (root["animations"]?[animation.Name]?["duration"] is JsonValue duration) animation.Duration = Math.Max(animation.Duration, duration.GetValue<float>());
            var fixedRegions = new HashSet<RegionAttachment>();
            foreach (var skin in data.Skins)
                foreach (var attachment in skin.GetAttachments())
                    if (attachment.Attachment is RegionAttachment region && fixedRegions.Add(region) && region.RendererObject is AtlasRegion ar && ar.degrees is 180 or 270)
                    {
                        region.SetUVs(ar.u, ar.v, ar.u2, ar.v2, ar.degrees == 270);
                        for (int i = 0; i < 8; i += 2) { region.UVs[i] = ar.u + ar.u2 - region.UVs[i]; region.UVs[i + 1] = ar.v + ar.v2 - region.UVs[i + 1]; }
                    }
            token.ThrowIfCancellationRequested(); return new(atlas, data) { TextureNotes = loader.Notes.ToArray() };
        }
        catch { atlas.Dispose(); throw; }
    }

    private sealed class PageLoader(YunaPackage archive, CancellationToken token) : TextureLoader
    {
        private long decodedBytes;
        public List<string> Notes { get; } = [];
        public void Load(AtlasPage page, string path)
        {
            token.ThrowIfCancellationRequested(); path = YunaPackage.NormalizePath(path.Replace('\\', '/'));
            var entry = archive.FindEntry(path) ?? throw new FileNotFoundException("atlas 텍스처가 없습니다: " + path);
            if (entry.Type is not ("SCT" or "SCT2")) throw new NotSupportedException("atlas 텍스처 형식: " + entry.Type);
            var image = YunaTexture.Decode(archive.Read(entry, token: token));
            decodedBytes += image.Bgra.Length;
            if (decodedBytes > 128 * 1024 * 1024) throw new InvalidDataException("프리뷰 텍스처 합계가 128 MiB를 초과합니다.");
            // Atlas coordinates are logical pixels; replacement SCT images can have another resolution.
            // Keep the declared dimensions so both reconstructed and compiled UVs retain their normalized mapping.
            if (page.width <= 0 || page.height <= 0) { page.width = image.Width; page.height = image.Height; }
            else if (page.width != image.Width || page.height != image.Height)
                Notes.Add($"{path}: atlas {page.width} × {page.height} / SCT {image.Width} × {image.Height} · 정규화 UV 유지");
            page.rendererObject = image;
        }
        public void Unload(object texture) { } // Managed pixels: no persistent file handles or GPU resources.
    }

    public void SetAnimation(string? name)
    {
        state.ClearTracks(); skeleton.SetToSetupPose();
        track = name == null ? null : state.SetAnimation(0, name, true);
        skeleton.Time = 0; state.Apply(skeleton); skeleton.UpdateWorldTransform();
    }
    public void SetSkin(string name)
    {
        var skin = Data.FindSkin(name) ?? throw new ArgumentException("스킨이 없습니다: " + name);
        // Expression skins may only replace an eyebrow or mouth. Keep the base body/face.
        var combined = new Skin(name);
        if (Data.DefaultSkin != null) combined.AddSkin(Data.DefaultSkin);
        if (baseSkin != null) combined.AddSkin(baseSkin);
        combined.AddSkin(skin);
        float time = Seconds; skeleton.SetSkin(combined); skeleton.SetSlotsToSetupPose(); Seek(time);
    }
    public void Seek(float seconds)
    {
        if (!float.IsFinite(seconds)) return;
        skeleton.SetToSetupPose(); if (track != null) track.TrackTime = Math.Clamp(seconds, 0, Math.Max(Duration, 0));
        skeleton.Time = seconds; state.Apply(skeleton); skeleton.UpdateWorldTransform();
    }
    public void Advance(float delta)
    {
        delta = Math.Clamp(delta, 0, .25f); skeleton.Update(delta); state.Update(delta); state.Apply(skeleton); skeleton.UpdateWorldTransform();
    }
    public void Fit()
    {
        float minX = float.PositiveInfinity, minY = minX, maxX = float.NegativeInfinity, maxY = maxX;
        if (IsNodeAnimation)
        {
            // Keep a fixed frame over the whole animation so camera shake remains visible.
            float time = Seconds;
            for (int sample = 0; sample <= 32; sample++)
            {
                Seek(Duration * sample / 32);
                foreach (var bone in skeleton.Bones)
                {
                    float endX = bone.WorldX + bone.A * bone.Data.Length, endY = bone.WorldY + bone.C * bone.Data.Length;
                    minX = Math.Min(minX, Math.Min(bone.WorldX, endX)); maxX = Math.Max(maxX, Math.Max(bone.WorldX, endX));
                    minY = Math.Min(minY, Math.Min(bone.WorldY, endY)); maxY = Math.Max(maxY, Math.Max(bone.WorldY, endY));
                }
            }
            Seek(time); waitingForBounds = false;
            modelWidth = Math.Max(maxX - minX, 20); modelHeight = Math.Max(maxY - minY, 20);
            centerX = (minX + maxX) * .5f; centerY = (minY + maxY) * .5f; return;
        }
        foreach (var slot in skeleton.DrawOrder)
        {
            if (!Geometry(slot, out int count, out _, out _, out _, out _)) continue;
            for (int i = 0; i < count; i += 2) { minX = Math.Min(minX, world[i]); minY = Math.Min(minY, world[i + 1]); maxX = Math.Max(maxX, world[i]); maxY = Math.Max(maxY, world[i + 1]); }
        }
        waitingForBounds = !float.IsFinite(minX) || maxX <= minX || maxY <= minY;
        if (waitingForBounds) { minX = Data.X; minY = Data.Y; maxX = minX + Math.Max(Data.Width, 1); maxY = minY + Math.Max(Data.Height, 1); }
        centerX = (minX + maxX) * .5f; centerY = (minY + maxY) * .5f; modelWidth = maxX - minX; modelHeight = maxY - minY;
    }

    private bool Geometry(Slot slot, out int count, out int[] triangles, out float[] uvs, out YunaImage? image, out Tint tint)
    {
        count = 0; triangles = []; uvs = []; image = null; tint = default;
        if (!slot.Bone.Active || slot.A <= 0) return false;
        AtlasRegion? atlasRegion; float r, g, b, a;
        if (slot.Attachment is RegionAttachment region)
        {
            count = 8; region.ComputeWorldVertices(slot.Bone, world, 0); triangles = Quad; uvs = region.UVs;
            atlasRegion = region.RendererObject as AtlasRegion; r = region.R; g = region.G; b = region.B; a = region.A;
        }
        else if (slot.Attachment is MeshAttachment mesh)
        {
            count = mesh.WorldVerticesLength;
            if (count > 262144) throw new InvalidDataException("Spine 메시가 프리뷰 한도를 초과합니다.");
            if (world.Length < count) Array.Resize(ref world, count);
            mesh.ComputeWorldVertices(slot, 0, count, world, 0, 2); triangles = mesh.Triangles; uvs = mesh.UVs;
            atlasRegion = mesh.RendererObject as AtlasRegion; r = mesh.R; g = mesh.G; b = mesh.B; a = mesh.A;
        }
        else return false;
        image = atlasRegion?.page.rendererObject as YunaImage;
        tint = new(r * slot.R * skeleton.R, g * slot.G * skeleton.G, b * slot.B * skeleton.B, a * slot.A * skeleton.A,
            slot.HasSecondColor ? slot.R2 : 0, slot.HasSecondColor ? slot.G2 : 0, slot.HasSecondColor ? slot.B2 : 0);
        return image != null && tint.A > 0;
    }

    public byte[] Render(int width, int height, float zoom = 1, float panX = 0, float panY = 0, CancellationToken token = default)
    {
        if (width < 1 || height < 1 || width > 1280 || height > 1280 || (long)width * height > 1_000_000) throw new ArgumentOutOfRangeException(nameof(width));
        if (waitingForBounds) Fit(); // Effects can start transparent with no authored bounds; fit their first visible pose once.
        int size = width * height * 4; if (pixels.Length != size) pixels = new byte[size];
        for (int i = 0; i < size; i += 4) { pixels[i] = 31; pixels[i + 1] = 25; pixels[i + 2] = 25; pixels[i + 3] = 255; }
        float scale = Math.Min(width / modelWidth, height / modelHeight) * .9f * Math.Clamp(zoom, .05f, 20);
        float tx = width * .5f - centerX * scale + panX, ty = height * .5f + centerY * scale + panY;
        TriangleCount = 0; clipping.ClipEnd();
        if (IsNodeAnimation)
        {
            DrawLine(0, ty, width - 1, ty, 65, 65, 75);
            DrawLine(tx, 0, tx, height - 1, 65, 65, 75);
            foreach (var bone in skeleton.Bones)
            {
                token.ThrowIfCancellationRequested();
                float x = bone.WorldX * scale + tx, y = ty - bone.WorldY * scale;
                if (bone.Parent is { } parent) DrawLine(parent.WorldX * scale + tx, ty - parent.WorldY * scale, x, y, 175, 145, 220);
                float length = Math.Max(bone.Data.Length * scale, 14);
                float axisScale = length / Math.Max(.001f, MathF.Sqrt(bone.A * bone.A + bone.C * bone.C));
                DrawLine(x, y, x + bone.A * axisScale, y - bone.C * axisScale, 100, 130, 245);
                DrawLine(x - 3, y, x + 3, y, 245, 210, 130); DrawLine(x, y - 3, x, y + 3, 245, 210, 130);
            }
            return pixels;
        }
        try
        {
            foreach (var slot in skeleton.DrawOrder)
            {
                token.ThrowIfCancellationRequested();
                if (slot.Bone.Active && slot.Attachment is ClippingAttachment clip) { clipping.ClipStart(slot, clip); continue; }
                if (Geometry(slot, out int count, out var triangles, out var uvs, out var image, out var tint))
                {
                    float[] vertices = world; int triangleLength = triangles.Length;
                    if (clipping.IsClipping)
                    {
                        clipping.ClipTriangles(world, count, triangles, triangleLength, uvs);
                        vertices = clipping.ClippedVertices.Items; count = clipping.ClippedVertices.Count; triangles = clipping.ClippedTriangles.Items;
                        triangleLength = clipping.ClippedTriangles.Count; uvs = clipping.ClippedUVs.Items;
                    }
                    for (int i = 0; i < count; i += 2) { vertices[i] = vertices[i] * scale + tx; vertices[i + 1] = ty - vertices[i + 1] * scale; }
                    for (int i = 0; i < triangleLength; i += 3)
                    {
                        if (++TriangleCount > 100000) throw new InvalidDataException("Spine 삼각형 수가 프리뷰 한도를 초과합니다.");
                        YunaSpineRasterizer.Triangle(pixels, width, height, vertices, uvs, triangles[i], triangles[i + 1], triangles[i + 2], image!, tint, slot.Data.BlendMode);
                    }
                }
                clipping.ClipEnd(slot);
            }
        }
        finally { clipping.ClipEnd(); }
        return pixels;

        void DrawLine(float x0, float y0, float x1, float y1, byte b, byte g, byte r)
        {
            if (!float.IsFinite(x0 + y0 + x1 + y1)) return;
            // Clip before stepping: large world coordinates and zoom must not cause huge loops.
            float dx = x1 - x0, dy = y1 - y0, start = 0, end = 1;
            if (!Clip(-dx, x0) || !Clip(dx, width - 1 - x0) || !Clip(-dy, y0) || !Clip(dy, height - 1 - y0)) return;
            float ax = x0 + start * dx, ay = y0 + start * dy, bx = x0 + end * dx, by = y0 + end * dy;
            int steps = Math.Max(1, (int)MathF.Ceiling(Math.Max(Math.Abs(bx - ax), Math.Abs(by - ay))));
            for (int step = 0; step <= steps; step++)
            {
                int x = Math.Clamp((int)MathF.Round(ax + (bx - ax) * step / steps), 0, width - 1);
                int y = Math.Clamp((int)MathF.Round(ay + (by - ay) * step / steps), 0, height - 1);
                int at = (y * width + x) * 4; pixels[at] = b; pixels[at + 1] = g; pixels[at + 2] = r;
            }
            bool Clip(float p, float q)
            {
                if (p == 0) return q >= 0;
                float t = q / p;
                if (p < 0) { if (t > end) return false; start = Math.Max(start, t); }
                else { if (t < start) return false; end = Math.Min(end, t); }
                return true;
            }
        }
    }
    internal readonly record struct Tint(float R, float G, float B, float A, float R2, float G2, float B2);
}
