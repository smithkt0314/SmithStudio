using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    /// <summary>Exports original runtime data and full-resolution atlas pages, without posing or rescaling.</summary>
    public static class SpineSkeletonExporter
    {
        public static bool IsSkeletonData(MonoBehaviour asset) => asset.serializedType?.m_Type?.m_Nodes
            ?.Any(n => n.m_Name == "skeletonJSON") == true;

        public static MonoBehaviour ResolveSkeletonData(AnimeStudio.Object selected, CancellationToken token = default)
        {
            if (selected is MonoBehaviour direct && IsSkeletonData(direct)) return direct;
            if (selected is MonoBehaviour mono)
            {
                var nodes = mono.serializedType?.m_Type?.m_Nodes;
                if (nodes?.Any(n => n.m_Name is "atlasFile" or "skeletonDataAsset" or "m_SkeletonDataAsset") != true) return null;
                var fields = JObject.FromObject(mono.ToType());
                var data = Resolve<MonoBehaviour>(mono, fields["skeletonDataAsset"] ?? fields["m_SkeletonDataAsset"]);
                if (data != null && IsSkeletonData(data)) return data;
            }
            else if (selected is TextAsset text)
            {
                if (!text.Name.EndsWith(".atlas", StringComparison.OrdinalIgnoreCase)
                    && !SpinePreviewLoader.TryGetVersion(text.m_Script, text.Name + ".skel", out _)) return null;
            }
            else return null;
            MonoBehaviour match = null;
            // Reverse references within loaded serialized files, without parsing unrelated MonoBehaviours.
            foreach (var file in selected.assetsFile.assetsManager.assetsFileList.ToArray())
                foreach (var info in file.m_Objects)
                {
                    token.ThrowIfCancellationRequested();
                    if (info.classID != (int)ClassIDType.MonoBehaviour || info.serializedType?.m_Type?.m_Nodes?.Any(n => n.m_Name == "skeletonJSON") != true) continue;
                    if (!file.TryGetObject(info.m_PathID, out var obj) || obj is not MonoBehaviour owner) continue;
                    var fields = JObject.FromObject(owner.ToType());
                    var skeleton = Resolve<TextAsset>(owner, fields["skeletonJSON"]);
                    var owns = skeleton != null && Same(skeleton, selected);
                    foreach (var pointer in fields["atlasAssets"] ?? new JArray())
                    {
                        var atlas = Resolve<MonoBehaviour>(owner, pointer);
                        if (atlas == null) continue;
                        if (Same(atlas, selected)) { owns = true; break; }
                        var atlasFields = JObject.FromObject(atlas.ToType());
                        var atlasText = Resolve<TextAsset>(atlas, atlasFields["atlasFile"]);
                        if (atlasText != null && Same(atlasText, selected)) { owns = true; break; }
                    }
                    if (!owns) continue;
                    if (match != null && !Same(match, owner)) throw new InvalidDataException("이 atlas를 공유하는 SkeletonData가 둘 이상입니다. 원하는 SkeletonData를 선택하세요.");
                    match = owner;
                }
            return match ?? throw new InvalidDataException("대응되는 SkeletonData를 찾지 못했습니다. *_SkeletonData 에셋을 선택해서 내보내세요.");
        }

        public static void Export(MonoBehaviour asset, string directory, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (!IsSkeletonData(asset)) throw new ArgumentException("Select a Spine SkeletonData asset.", nameof(asset));
            var fields = JObject.FromObject(asset.ToType());
            var skeleton = Resolve<TextAsset>(asset, fields["skeletonJSON"])
                ?? throw new InvalidDataException("Spine skeletonJSON 참조를 읽지 못했습니다.");
            // Unity may strip the .bytes/.skel suffix from a binary TextAsset name.
            if (!SpinePreviewLoader.TryGetVersion(skeleton.m_Script, skeleton.Name + ".skel", out var version))
                throw new InvalidDataException("유효한 Spine 스켈레톤 데이터를 찾지 못했습니다.");
            var json = Encoding.UTF8.GetString(skeleton.m_Script, 0, Math.Min(32, skeleton.m_Script.Length))
                .TrimStart('\ufeff', ' ', '\r', '\n', '\t').StartsWith('{');
            var skeletonFile = SafeStem(skeleton.Name, ".bytes", ".json", ".skel") + (json ? ".json" : ".skel");
            var atlases = new List<(string File, byte[] Bytes)>();
            var pages = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            var pageInfo = new List<object>();
            foreach (var pointer in fields["atlasAssets"] ?? new JArray())
            {
                token.ThrowIfCancellationRequested();
                var atlasAsset = Resolve<MonoBehaviour>(asset, pointer)
                    ?? throw new InvalidDataException("Spine atlasAssets 참조를 읽지 못했습니다.");
                var atlasFields = JObject.FromObject(atlasAsset.ToType());
                var atlasText = Resolve<TextAsset>(atlasAsset, atlasFields["atlasFile"])
                    ?? throw new InvalidDataException("Spine atlasFile 참조를 읽지 못했습니다.");
                var textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
                foreach (var materialPointer in atlasFields["materials"] ?? new JArray())
                {
                    var material = Resolve<Material>(atlasAsset, materialPointer)
                        ?? throw new InvalidDataException("Spine atlas 머티리얼 참조를 읽지 못했습니다.");
                    foreach (var textureProperty in material.m_SavedProperties.m_TexEnvs.Where(t => t.Key == "_MainTex"))
                    {
                        if (!textureProperty.Value.m_Texture.TryGet<Texture2D>(out var texture))
                            throw new InvalidDataException("Spine atlas _MainTex 참조를 읽지 못했습니다.");
                        if (textures.TryGetValue(texture.Name, out var previous) && !Same(previous, texture))
                            throw new InvalidDataException("같은 이름을 가진 Spine 텍스처가 둘 이상입니다: " + texture.Name);
                        textures[texture.Name] = texture;
                    }
                }
                var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
                var loader = new AtlasPages((page, path) =>
                {
                    token.ThrowIfCancellationRequested();
                    var pageName = SafePagePath(page.name);
                    var textureName = Path.GetFileNameWithoutExtension(pageName);
                    if (!textures.TryGetValue(textureName, out var texture))
                        throw new InvalidDataException("Spine atlas 페이지와 연결된 텍스처가 없습니다: " + page.name);
                    var outputName = Path.ChangeExtension(pageName, ".png").Replace('\\', '/');
                    if (pages.TryGetValue(outputName, out var previous) && !Same(previous, texture))
                        throw new InvalidDataException("서로 다른 Spine 텍스처의 출력 경로가 같습니다: " + outputName);
                    pages[outputName] = texture;
                    renamed.Add(page.name, outputName);
                    pageInfo.Add(new { File = outputName, Texture = texture.Name, Width = texture.m_Width, Height = texture.m_Height, PremultipliedAlpha = page.pma });
                });
                var originalText = Encoding.UTF8.GetString(atlasText.m_Script).TrimStart('\ufeff');
                var atlas = new Spine.Atlas(new StringReader(originalText), "", loader);
                try { if (atlas.Pages.Count == 0) throw new InvalidDataException("Spine atlas에 텍스처 페이지가 없습니다."); }
                finally { atlas.Dispose(); }
                var stem = SafeStem(atlasText.Name, ".bytes", ".txt", ".atlas");
                var atlasFile = stem + ".atlas";
                for (int suffix = 2; atlases.Any(a => a.File.Equals(atlasFile, StringComparison.OrdinalIgnoreCase)); suffix++)
                    atlasFile = stem + "_" + suffix + ".atlas";
                atlases.Add((atlasFile, RewritePages(atlasText.m_Script, originalText, renamed)));
            }
            if (atlases.Count == 0) throw new InvalidDataException("Spine SkeletonData에 atlasAssets 참조가 없습니다.");

            var destination = Path.GetFullPath(directory);
            if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("이미 존재하는 출력 경로입니다: " + destination);
            var parent = Path.GetDirectoryName(destination);
            Directory.CreateDirectory(parent);
            var staging = Path.Combine(parent, ".spine-export-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                File.WriteAllBytes(Path.Combine(staging, skeletonFile), skeleton.m_Script);
                foreach (var atlas in atlases) File.WriteAllBytes(Path.Combine(staging, atlas.File), atlas.Bytes);
                foreach (var page in pages)
                {
                    token.ThrowIfCancellationRequested();
                    var path = Path.Combine(staging, page.Key.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    WritePng(page.Value, path, token);
                }
                File.WriteAllText(Path.Combine(staging, "spine-export.json"), JsonConvert.SerializeObject(new
                {
                    SkeletonData = asset.Name, SpineVersion = version, Skeleton = skeletonFile,
                    Atlases = atlases.Select(a => a.File).ToArray(), Pages = pageInfo,
                    UnityScale = (float?)fields["scale"] ?? 1, OriginalSkeletonBytes = true,
                    Notes = "Runtime data export; not a .spine editor project. No preview scaling or texture downsampling."
                }, Formatting.Indented), new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(staging, "README-Spine.txt"),
                    $"Spine {version}\nSkeleton: {skeletonFile}\n\n" +
                    "원본 스켈레톤 데이터와 atlas, 원본 해상도 텍스처를 내보냈습니다.\n" +
                    "Unity SkeletonData의 참조 JSON 덤프나 .spine 편집 프로젝트가 아닙니다.\n" +
                    "스켈레톤의 원본 바이트/좌표/스케일은 그대로 유지했습니다. PNG는 Unity 텍스처를 디코딩한 결과입니다.\n\n" +
                    "Spine Editor에서 편집하기:\n" +
                    "1. 데이터와 동일한 Spine 버전을 사용합니다.\n" +
                    "2. Texture Unpacker로 각 .atlas와 PNG 페이지를 images 폴더에 풀어냅니다.\n" +
                    "3. Import Data에서 .json 또는 .skel을 가져옵니다.\n" +
                    "4. 스켈레톤의 Images 경로를 풀어낸 이미지 폴더로 지정한 뒤 .spine으로 저장합니다.\n" +
                    "런타임 데이터에 포함되지 않은 원본 편집 정보는 복원되지 않을 수 있습니다.\n" +
                    "https://esotericsoftware.com/blog/Importing-skeleton-data\n", new UTF8Encoding(false));
                token.ThrowIfCancellationRequested();
                Directory.Move(staging, destination);
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        }

        private static void WritePng(Texture2D texture, string path, CancellationToken token)
        {
            var size = (long)texture.m_Width * texture.m_Height * 4;
            if (texture.m_Width <= 0 || texture.m_Height <= 0 || size > 256L * 1024 * 1024)
                throw new InvalidDataException("Spine PNG 페이지의 디코딩 크기 한도(256 MiB)를 넘었습니다: " + texture.Name);
            // One full-resolution page at a time, with an in-place Unity-to-image row flip.
            var pixels = new byte[checked((int)size)];
            if (!new Texture2DConverter(texture).DecodeTexture2D(pixels)) throw new InvalidDataException("Spine 텍스처 디코딩 실패: " + texture.Name);
            var rowSize = checked(texture.m_Width * 4);
            var row = new byte[rowSize];
            for (int y = 0; y < texture.m_Height / 2; y++)
            {
                token.ThrowIfCancellationRequested();
                var top = y * rowSize; var bottom = (texture.m_Height - y - 1) * rowSize;
                Buffer.BlockCopy(pixels, top, row, 0, rowSize);
                Buffer.BlockCopy(pixels, bottom, pixels, top, rowSize);
                Buffer.BlockCopy(row, 0, pixels, bottom, rowSize);
            }
            token.ThrowIfCancellationRequested();
            using var image = ImageExtensions.CreateBitmapFromBgra(pixels, texture.m_Width, texture.m_Height);
            using var stream = File.Create(path);
            image.WriteToStream(stream, ImageFormat.Png);
        }

        private static byte[] RewritePages(byte[] original, string text, Dictionary<string, string> renamed)
        {
            if (renamed.All(p => p.Key == p.Value)) return original;
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            bool page = true;
            for (int i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.Length == 0) { page = true; continue; }
                if (page && !trimmed.Contains(':'))
                {
                    if (!renamed.TryGetValue(trimmed, out var name)) throw new InvalidDataException("Spine atlas 페이지 경로를 변환하지 못했습니다.");
                    lines[i] = name; page = false;
                }
            }
            return Encoding.UTF8.GetBytes(string.Join('\n', lines));
        }

        private static string SafePagePath(string path)
        {
            var parts = path.Replace('\\', '/').Split('/');
            if (Path.IsPathRooted(path) || parts.Any(p => p.Length == 0 || p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ')
                || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Reserved(p)))
                throw new InvalidDataException("안전하지 않은 Spine atlas 페이지 경로입니다: " + path);
            return string.Join('/', parts);
        }
        private static bool Reserved(string name) => System.Text.RegularExpressions.Regex.IsMatch(name,
            @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static string SafeStem(string name, params string[] suffixes)
        {
            foreach (var suffix in suffixes) if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
            name = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
            return string.IsNullOrEmpty(name) ? "Skeleton" : Reserved(name) ? "_" + name : name;
        }
        private static bool Same(AnimeStudio.Object a, AnimeStudio.Object b) => a.m_PathID == b.m_PathID && ReferenceEquals(a.assetsFile, b.assetsFile);
        private static T Resolve<T>(AnimeStudio.Object owner, JToken pointer) where T : AnimeStudio.Object => pointer?["m_FileID"] != null && pointer["m_PathID"] != null
            && new PPtr<T>((int)pointer["m_FileID"], (long)pointer["m_PathID"], owner.assetsFile).TryGet(out var value) ? value : null;
        private sealed class AtlasPages(Action<Spine.AtlasPage, string> load) : Spine.TextureLoader
        {
            public void Load(Spine.AtlasPage page, string path) => load(page, path);
            public void Unload(object texture) { }
        }
    }
}
