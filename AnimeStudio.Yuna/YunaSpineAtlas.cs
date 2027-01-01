using System.Text;
using System.Text.Json.Nodes;
using System.Buffers.Binary;
using Spine;

namespace AnimeStudio.Yuna;

public sealed record YunaAtlasSource(YunaEntry Entry, string Text, string[]? Notes = null);

public static class YunaSpineAtlas
{
    public static YunaAtlasSource Prepare(YunaPackage archive, YunaEntry skeleton, JsonNode root, CancellationToken token = default)
    {
        YunaAtlasSource source;
        if (archive.FindEntry(Path.ChangeExtension(skeleton.Path, ".atlas")) == null)
            source = Reconstruct(archive, skeleton, root, token);
        else source = Resolve(archive, skeleton, token);
        var atlas = new Atlas(new StringReader(source.Text), "", new MetadataLoader());
        var notes = source.Notes?.ToList() ?? [];
        string text = source.Text;
        if (atlas.Pages.Count == 1)
        {
            var page = atlas.Pages[0];
            string directory = Path.GetDirectoryName(source.Entry.Path)?.Replace('\\', '/') ?? "";
            string pagePath = YunaPackage.NormalizePath((directory + "/" + page.name).TrimStart('/'));
            if (archive.FindEntry(pagePath) == null)
            {
                // Some shipped atlases retain an obsolete page name. Only use the owning atlas's
                // exact sibling texture when its dimensions match or compiled UVs remain available.
                var candidate = archive.FindEntry(Path.ChangeExtension(source.Entry.Path, ".sct"))
                    ?? archive.FindEntry(Path.ChangeExtension(source.Entry.Path, ".sct2"));
                if (candidate != null)
                {
                    byte[] header = archive.ReadPrefix(candidate, 34, token);
                    int offset = header.AsSpan().StartsWith("SCT2"u8) ? 24 : header.AsSpan().StartsWith("SCT"u8) ? 5 : -1;
                    bool compiled = Attachments(root).All(a => a["type"]?.GetValue<string>() is not ("region" or "mesh" or "linkedmesh")
                        || a["_yunaUVs"] is JsonArray { Count: > 0 });
                    if (offset >= 0 && header.Length >= offset + 4 && (compiled || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(offset)) == page.width
                        && BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(offset + 2)) == page.height))
                    {
                        string name = Path.GetFileName(candidate.Path);
                        var lines = text.Replace("\r\n", "\n").Split('\n');
                        int first = Array.FindIndex(lines, line => !string.IsNullOrWhiteSpace(line)); lines[first] = name;
                        text = string.Join('\n', lines); notes.Add($"atlas 페이지 참조 보정: {page.name} → {name}");
                        if (compiled)
                            foreach (var attachment in Attachments(root))
                            {
                                if (attachment["type"]?.GetValue<string>() == "region" && attachment["_yunaVertices"] is JsonArray { Count: 8 })
                                {
                                    attachment["type"] = "mesh"; attachment["vertices"] = attachment["_yunaVertices"]!.DeepClone();
                                    attachment["triangles"] = new JsonArray(0, 1, 2, 2, 3, 0);
                                    attachment["uvs"] = attachment["_yunaUVs"]!.DeepClone();
                                }
                                if (attachment["type"]?.GetValue<string>() == "mesh" && attachment["_yunaUVs"] is JsonArray { Count: > 0 })
                                    attachment["path"] = "__yuna_uv_" + (attachment["path"]?.GetValue<string>() ?? "");
                            }
                    }
                }
            }
            foreach (var skin in root["skins"]!.AsArray())
                foreach (var slot in skin!["attachments"]!.AsObject())
                    foreach (var (name, value) in slot.Value!.AsObject())
                    {
                        if (value is not JsonObject attachment || attachment["type"]?.GetValue<string>() != "mesh"
                            || attachment["_yunaUVs"] is not JsonArray uv || uv.Count == 0) continue;
                        string path = attachment["path"]?.GetValue<string>() ?? name;
                        if (atlas.FindRegion(path) != null) continue;
                        if (path.IndexOfAny(['\r', '\n']) >= 0) throw new InvalidDataException("atlas 영역 이름이 올바르지 않습니다.");
                        // Compiled meshes retain authoritative page UVs even when their named region
                        // was removed from the atlas. A full-page region reproduces those UVs exactly.
                        if (page.width <= 0 || page.height <= 0) continue;
                        attachment["uvs"] = uv.DeepClone();
                        string regionName = "__yuna_compiled_" + path;
                        attachment["path"] = regionName;
                        if (atlas.FindRegion(regionName) != null) continue;
                        text = text.TrimEnd() + $"\n{regionName}\n  rotate: false\n  xy: 0, 0\n  size: {page.width}, {page.height}\n  orig: {page.width}, {page.height}\n  offset: 0, 0\n  index: -1\n";
                        atlas.Regions.Add(new AtlasRegion { name = regionName });
                        notes.Add($"컴파일 UV로 누락된 메시 영역 복구: {path}");
                    }
        }
        return new(source.Entry, text, notes.ToArray());
    }
    private static IEnumerable<JsonObject> Attachments(JsonNode root) => root["skins"]!.AsArray()
        .SelectMany(s => s!["attachments"]!.AsObject()).SelectMany(s => s.Value!.AsObject()).Select(a => a.Value!.AsObject());

    private static YunaAtlasSource Reconstruct(YunaPackage archive, YunaEntry skeleton, JsonNode root, CancellationToken token)
    {
        string atlasPath = Path.ChangeExtension(skeleton.Path, ".atlas");
        var texture = archive.FindEntry(Path.ChangeExtension(skeleton.Path, ".sct")) ?? archive.FindEntry(Path.ChangeExtension(skeleton.Path, ".sct2"));
        if (texture == null) throw new FileNotFoundException("대응하는 atlas와 동일 경로 텍스처가 없습니다: " + atlasPath);
        var attachments = Attachments(root).Where(a => (a["type"]?.GetValue<string>() ?? "region") is "region" or "mesh" or "linkedmesh").ToArray();
        if (attachments.Any(a => a["type"]?.GetValue<string>() == "linkedmesh" || a["_yunaUVs"] is not JsonArray { Count: > 0 }
            || a["type"]?.GetValue<string>() == "region" && a["_yunaVertices"] is not JsonArray { Count: 8 }))
            throw new FileNotFoundException("atlas가 없고 복구에 필요한 컴파일 좌표가 부족합니다: " + atlasPath);
        byte[] header = archive.ReadPrefix(texture, 34, token);
        int offset = header.AsSpan().StartsWith("SCT2"u8) ? 24 : header.AsSpan().StartsWith("SCT"u8) ? 5 : -1;
        if (offset < 0 || header.Length < offset + 4) throw new InvalidDataException("atlas 복구용 SCT 헤더가 올바르지 않습니다.");
        int width = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(offset)), height = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(offset + 2));
        if (width == 0 || height == 0) throw new InvalidDataException("atlas 복구용 SCT 크기가 올바르지 않습니다.");
        string text = $"{Path.GetFileName(texture.Path)}\nsize: {width},{height}\nformat: RGBA8888\nfilter: Linear,Linear\nrepeat: none\n";
        for (int i = 0; i < attachments.Length; i++)
        {
            var attachment = attachments[i]; string name = "__yuna_page_" + i;
            if (attachment["type"]?.GetValue<string>() == "region")
            {
                // Region offsets are already transformed into bone-local coordinates in the SCSP.
                attachment["vertices"] = attachment["_yunaVertices"]!.DeepClone();
                attachment["triangles"] = new JsonArray(0, 1, 2, 2, 3, 0);
                attachment["type"] = "mesh";
            }
            attachment["path"] = name; attachment["uvs"] = attachment["_yunaUVs"]!.DeepClone();
            text += $"{name}\n  rotate: false\n  xy: 0, 0\n  size: {width}, {height}\n  orig: {width}, {height}\n  offset: 0, 0\n  index: -1\n";
        }
        return new(new YunaEntry(atlasPath, 0, 0), text, ["원본 atlas 누락 · 동일 경로 SCT와 SCSP 컴파일 좌표로 복구"]);
    }
    private sealed class MetadataLoader : TextureLoader
    {
        public void Load(AtlasPage page, string path) { }
        public void Unload(object texture) { }
    }
    public static YunaAtlasSource Resolve(YunaPackage archive, YunaEntry skeleton, CancellationToken token = default)
    {
        string path = skeleton.Type == "ATLAS" ? skeleton.Path : Path.ChangeExtension(skeleton.Path, ".atlas");
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int depth = 0; depth < 16; depth++)
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(path)) throw new InvalidDataException("atlas 참조가 순환합니다: " + path);
            var entry = archive.FindEntry(path) ?? throw new FileNotFoundException("대응하는 atlas가 없습니다: " + path);
            string text = Encoding.UTF8.GetString(archive.Read(entry, 4 * 1024 * 1024, token)).TrimStart('\uFEFF');
            string[] lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 1 && lines[0].EndsWith(".atlas", StringComparison.OrdinalIgnoreCase))
            {
                string reference = YunaPackage.NormalizePath(lines[0]);
                path = YunaPackage.NormalizePath((Path.GetDirectoryName(path)?.Replace('\\', '/') + "/" + reference).TrimStart('/'));
                continue;
            }
            if (lines.Length < 5) throw new InvalidDataException("atlas 내용이 잘렸거나 지원하지 않는 참조 형식입니다: " + path);
            return new(entry, text);
        }
        throw new InvalidDataException("atlas 참조가 16단계를 초과합니다: " + path);
    }
}
