extern alias Spine38;
using S38 = Spine38::Spine;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AnimeStudio
{
    public sealed class SpinePreviewPage
    {
        public PreviewTexture Texture;
        public bool PremultipliedAlpha;
    }

    public sealed class SpinePreviewAsset : IDisposable
    {
        public string Name, Version, Source, ReaderVersion;
        public Spine.SkeletonData Data;
        public S38.SkeletonData Data38;
        public Spine.Atlas[] Atlases;
        public S38.Atlas[] Atlases38;
        public IReadOnlyList<SpinePreviewPage> Pages;
        public string InitialAnimation, InitialSkin;
        public bool FlipX, FlipY;
        public SpinePreviewScene[] Scenes;
        public SpinePreviewAsset[] SceneAssets;
        public float DefaultMix = .2f;
        public void Dispose()
        {
            foreach (var child in SceneAssets ?? Array.Empty<SpinePreviewAsset>()) child.Dispose();
            foreach (var atlas in Atlases ?? Array.Empty<Spine.Atlas>()) atlas.Dispose();
            foreach (var atlas in Atlases38 ?? Array.Empty<S38.Atlas>()) atlas.Dispose();
            foreach (var page in Pages ?? Array.Empty<SpinePreviewPage>()) page.Texture.Pixels = null;
        }
    }

    public static partial class SpinePreviewLoader
    {
        public static SmithStudio.SpineInputSettings Input { get; } = new(Environment.GetEnvironmentVariable("SMITHSTUDIO_SPINE_ENGINE") == "Unreal" ? "Unreal" : "Unity");
        public static bool IsCandidate(CatalogAsset entry) => entry.Type == ClassIDType.TextAsset
            || entry.Type == ClassIDType.MonoBehaviour && (entry.Name.Contains("Skeleton", StringComparison.OrdinalIgnoreCase)
                || entry.Name.EndsWith("_Atlas", StringComparison.OrdinalIgnoreCase) || entry.Container.Contains("/spine/", StringComparison.OrdinalIgnoreCase));

        public static SpinePreviewAsset TryLoad(AnimeStudio.Object selected, CatalogAsset entry,
            FolderAssetCatalog catalog, CatalogAssetSession session, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            MonoBehaviour dataAsset = null;
            JObject settings = null;
            string initialAnimation = null, initialSkin = null;
            var skeleton = selected as TextAsset;
            var atlasAssets = new List<MonoBehaviour>();
            var atlasTexts = new List<TextAsset>();
            if (selected is MonoBehaviour mono)
            {
                // Do not deserialize arbitrary MonoBehaviour payloads just for detection.
                var nodes = mono.serializedType?.m_Type?.m_Nodes;
                if (nodes?.Any(n => n.m_Name is "skeletonJSON" or "skeletonDataAsset" or "m_SkeletonDataAsset" or "atlasFile") != true) return null;
                settings = JObject.FromObject(mono.ToType());
                initialAnimation = (string)settings["startingAnimation"];
                initialSkin = (string)settings["initialSkinName"];
                dataAsset = Resolve<MonoBehaviour>(mono, settings["skeletonDataAsset"] ?? settings["m_SkeletonDataAsset"]);
                if (dataAsset == null && settings["skeletonJSON"] != null) dataAsset = mono;
                if (settings["atlasFile"] != null) atlasAssets.Add(mono);
            }
            else if (skeleton != null)
            {
                if (!TryGetVersion(skeleton.m_Script, skeleton.Name, out _)
                    && !skeleton.Name.EndsWith(".atlas", StringComparison.OrdinalIgnoreCase)
                    && !(Input.Version != "Auto" && LooksLikeSkeleton(skeleton.m_Script, skeleton.Name))) return null;
            }
            else return null;

            // Preload/container metadata names the owning SkeletonDataAsset. Prefer
            // that object's real pointers over global fuzzy basename matching.
            if (dataAsset == null && catalog != null && entry != null)
            {
                var candidates = catalog.FindAssets(e => e.Type == ClassIDType.MonoBehaviour
                    && e.Source == entry.Source && e.Container == entry.Container
                    && e.Name.Contains("SkeletonData", StringComparison.OrdinalIgnoreCase), 16, token);
                foreach (var candidate in candidates)
                {
                    var owner = session.Load(candidate, token) as MonoBehaviour;
                    var fields = owner?.ToType();
                    if (fields == null) continue;
                    var json = JObject.FromObject(fields);
                    var reference = Resolve<TextAsset>(owner, json["skeletonJSON"]);
                    if (reference == null) continue;
                    if (selected is TextAsset text && !text.Name.EndsWith(".atlas", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!SameAsset(reference, text)) continue;
                    }
                    else
                    {
                        var ownsAtlas = false;
                        foreach (var pointer in json["atlasAssets"] ?? new JArray())
                        {
                            var atlas = Resolve<MonoBehaviour>(owner, pointer);
                            if (atlas == null) continue;
                            if (SameAsset(atlas, selected)) { ownsAtlas = true; break; }
                            var atlasFields = JObject.FromObject(atlas.ToType());
                            if (SameAsset(Resolve<TextAsset>(atlas, atlasFields["atlasFile"]), selected)) { ownsAtlas = true; break; }
                        }
                        if (!ownsAtlas) continue;
                    }
                    if (dataAsset != null && !SameAsset(dataAsset, owner))
                        throw new InvalidDataException("Spine 데이터를 공유하는 SkeletonData가 둘 이상입니다. 원하는 SkeletonData 에셋을 선택하세요.");
                    dataAsset = owner;
                }
            }
            JObject dataFields = dataAsset == null ? null : JObject.FromObject(dataAsset.ToType());
            if (dataFields != null)
            {
                skeleton = Resolve<TextAsset>(dataAsset, dataFields["skeletonJSON"])
                    ?? throw new InvalidDataException("Spine 스켈레톤 참조를 읽지 못했습니다. 스캔 완료 후 다시 선택하세요.");
                foreach (var pointer in dataFields["atlasAssets"] ?? new JArray())
                {
                    var atlas = Resolve<MonoBehaviour>(dataAsset, pointer)
                        ?? throw new InvalidDataException("Spine atlas 참조가 아직 없습니다. 스캔 완료 후 다시 선택하세요.");
                    if (!atlasAssets.Contains(atlas)) atlasAssets.Add(atlas);
                }
            }
            if (skeleton == null) return null;
            if (!TryGetVersion(skeleton.m_Script, skeleton.Name, out var version))
            {
                if (Input.Version == "Auto" || dataAsset == null && !LooksLikeSkeleton(skeleton.m_Script, skeleton.Name)) return null;
                version = "감지 실패";
            }
            var runtime = Input.Resolve(version, "3.8", "4.3");
            var pages = new List<SpinePreviewPage>();
            var textures = new PreviewTextureCache();
            var textureAssets = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            foreach (var atlasAsset in atlasAssets)
            {
                token.ThrowIfCancellationRequested();
                var fields = JObject.FromObject(atlasAsset.ToType());
                var atlas = Resolve<TextAsset>(atlasAsset, fields["atlasFile"])
                    ?? throw new InvalidDataException("Spine atlas 텍스트를 읽지 못했습니다.");
                atlasTexts.Add(atlas);
                foreach (var pointer in fields["materials"] ?? new JArray())
                {
                    var material = Resolve<Material>(atlasAsset, pointer);
                    if (material == null) continue;
                    foreach (var tex in material.m_SavedProperties.m_TexEnvs.Where(t => t.Key == "_MainTex"))
                        if (tex.Value.m_Texture.TryGet<Texture2D>(out var texture)) textureAssets.TryAdd(texture.Name, texture);
                }
            }
            if (atlasTexts.Count == 0 && catalog != null && entry != null)
            {
                // Strict same-container lookup only. Refuse ambiguous atlas matches.
                var matches = catalog.FindAssets(e => e.Type == ClassIDType.TextAsset && e.Container == entry.Container
                    && e.Source == entry.Source && e.Name.EndsWith(".atlas", StringComparison.OrdinalIgnoreCase), 2, token);
                if (matches.Count != 1) throw new InvalidDataException("대응되는 Spine atlas를 찾지 못했거나 둘 이상입니다. SkeletonData 에셋을 선택하세요.");
                atlasTexts.Add((TextAsset)session.Load(matches[0], token));
            }
            if (atlasTexts.Count == 0) throw new InvalidDataException("Spine atlas 참조가 없습니다. SkeletonData 에셋을 선택하세요.");

            var loadedAtlases = new List<Spine.Atlas>();
            var loaded38 = new List<S38.Atlas>();
            try
            {
                (SpinePreviewPage Page, int Width, int Height) ResolvePage(string path)
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileNameWithoutExtension(path);
                    if (!textureAssets.TryGetValue(name, out var texture) && catalog != null && entry != null)
                    {
                        var matches = catalog.FindAssets(e => e.Type == ClassIDType.Texture2D && e.Container == entry.Container
                            && e.Source == entry.Source && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase), 2, token);
                        if (matches.Count == 1) texture = session.Load(matches[0], token) as Texture2D;
                    }
                    if (texture == null) throw new InvalidDataException("Spine atlas 페이지 텍스처가 없습니다: " + name);
                    var decoded = textures.Read(texture) ?? throw new InvalidDataException("Spine 텍스처를 디코딩하지 못했습니다: " + name);
                    var page = new SpinePreviewPage { Texture = decoded };
                    pages.Add(page);
                    return (page, texture.m_Width, texture.m_Height);
                }
                var scale = (float?)dataFields?["scale"] ?? 1;
                if (!float.IsFinite(scale) || scale <= 0) scale = 1;
                if (runtime == "3.8")
                {
                    foreach (var atlas in atlasTexts.Distinct()) loaded38.Add(new S38.Atlas(new StringReader(Encoding.UTF8.GetString(atlas.m_Script).TrimStart('\ufeff')), "", new PageLoader38(ResolvePage)));
                    var reader = new S38.AtlasAttachmentLoader(loaded38.ToArray());
                    var data38 = IsJson(skeleton.m_Script) ? new S38.SkeletonJson(reader) { Scale = scale }.ReadSkeletonData(new StringReader(JsonInput(skeleton.m_Script, "3.8.0")))
                        : new S38.SkeletonBinary(reader) { Scale = scale }.ReadSkeletonData(new MemoryStream(skeleton.m_Script, false));
                    token.ThrowIfCancellationRequested(); textures.Detach();
                    return new SpinePreviewAsset { Name = skeleton.Name, Version = version, ReaderVersion = runtime, Source = entry?.Container ?? skeleton.Name, Data38 = data38,
                        Atlases38 = loaded38.ToArray(), Pages = pages, InitialAnimation = initialAnimation, InitialSkin = initialSkin,
                        FlipX = (int?)settings?["initialFlipX"] == 1, FlipY = (int?)settings?["initialFlipY"] == 1, DefaultMix = (float?)dataFields?["defaultMix"] ?? .2f };
                }
                var loader = new PageLoader(ResolvePage);
                foreach (var atlas in atlasTexts.Distinct())
                    loadedAtlases.Add(new Spine.Atlas(new StringReader(Encoding.UTF8.GetString(atlas.m_Script).TrimStart('\ufeff')), "", loader));
                var attachmentLoader = new Spine.AtlasAttachmentLoader(loadedAtlases.ToArray());
                Spine.SkeletonData data;
                if (IsJson(skeleton.m_Script))
                    data = new Spine.SkeletonJson(attachmentLoader) { Scale = scale }.ReadSkeletonData(new StringReader(JsonInput(skeleton.m_Script, "4.3.0")));
                else
                    data = new Spine.SkeletonBinary(attachmentLoader) { Scale = scale }.ReadSkeletonData(new MemoryStream(skeleton.m_Script, writable: false));
                token.ThrowIfCancellationRequested();
                textures.Detach();
                return new SpinePreviewAsset { Name = skeleton.Name, Version = version, ReaderVersion = runtime, Source = entry?.Container ?? skeleton.Name,
                    Data = data, Atlases = loadedAtlases.ToArray(), Pages = pages, InitialAnimation = initialAnimation, InitialSkin = initialSkin,
                    FlipX = (int?)settings?["initialFlipX"] == 1, FlipY = (int?)settings?["initialFlipY"] == 1,
                    DefaultMix = (float?)dataFields?["defaultMix"] ?? .2f };
            }
            catch { foreach (var atlas in loadedAtlases) atlas.Dispose(); foreach (var atlas in loaded38) atlas.Dispose(); throw; }
        }
        private static string JsonInput(byte[] input, string version)
        {
            var root = JObject.Parse(Encoding.UTF8.GetString(input).TrimStart('\ufeff'));
            root["skeleton"] ??= new JObject(); root["skeleton"]!["hash"] ??= ""; root["skeleton"]!["spine"] ??= version;
            return root.ToString(Newtonsoft.Json.Formatting.None);
        }
        private static bool LooksLikeSkeleton(byte[] input, string name)
        {
            if (input == null || input.Length < 10 || input.Length > 64 * 1024 * 1024) return false;
            if (!IsJson(input)) return name.EndsWith(".skel", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".skel.bytes", StringComparison.OrdinalIgnoreCase);
            string head = Encoding.UTF8.GetString(input, 0, Math.Min(4096, input.Length)); return head.Contains("\"skeleton\"") && head.Contains("\"bones\"");
        }
        private sealed class PageLoader38(Func<string, (SpinePreviewPage Page, int Width, int Height)> resolve) : S38.TextureLoader
        {
            public void Load(S38.AtlasPage page, string path) { var data = resolve(path); page.rendererObject = data.Page; if (page.width <= 0 || page.height <= 0) { page.width = data.Width; page.height = data.Height; } }
            public void Unload(object texture) { }
        }

        public static bool TryGetVersion(byte[] bytes, string name, out string version)
        {
            version = null;
            if (bytes == null || bytes.Length < 10 || bytes.Length > 64 * 1024 * 1024) return false;
            try
            {
                if (IsJson(bytes))
                {
                    var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(4096, bytes.Length));
                    var match = System.Text.RegularExpressions.Regex.Match(head, "\\\"spine\\\"\\s*:\\s*\\\"([0-9]+\\.[0-9]+[^\\\"]*)\\\"");
                    if (!head.Contains("\"skeleton\"") || !match.Success) return false;
                    version = match.Groups[1].Value;
                }
                else
                {
                    using var header = new MemoryStream(bytes, 0, Math.Min(128, bytes.Length), writable: false);
                    version = Spine.SkeletonBinary.GetVersionString(header);
                }
                return version != null && System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+");
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }
        private static bool IsJson(byte[] bytes) => Encoding.UTF8.GetString(bytes, 0, Math.Min(32, bytes.Length)).TrimStart('\ufeff', ' ', '\r', '\n', '\t').StartsWith('{');
        private static bool SameAsset(AnimeStudio.Object a, AnimeStudio.Object b) => a != null && b != null
            && a.m_PathID == b.m_PathID && ReferenceEquals(a.assetsFile, b.assetsFile);
        private static T Resolve<T>(AnimeStudio.Object owner, JToken pointer) where T : AnimeStudio.Object
        {
            if (pointer?["m_FileID"] == null || pointer["m_PathID"] == null || (long)pointer["m_PathID"] == 0) return null;
            return new PPtr<T>((int)pointer["m_FileID"], (long)pointer["m_PathID"], owner.assetsFile).TryGet(out var value) ? value : null;
        }
        private sealed class PageLoader(Func<string, (SpinePreviewPage Page, int Width, int Height)> resolve) : Spine.TextureLoader
        {
            public void Load(Spine.AtlasPage page, string path)
            {
                var resolved = resolve(path);
                page.rendererObject = resolved.Page; page.width = resolved.Width; page.height = resolved.Height;
                resolved.Page.PremultipliedAlpha = page.pma;
            }
            public void Unload(object texture) { }
        }
    }
}
