using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace AnimeStudio
{
    public static class PgrPreviewEnvironment
    {
        private static readonly ConditionalWeakTable<FolderAssetCatalog, PreviewEnvironment> cache = new();
        public static PreviewEnvironment Load(FolderAssetCatalog catalog, CancellationToken token = default)
        {
            if (catalog.Game.Type is not (GameType.PGR_CN_JP_TW or GameType.PGR_GLB_KR)) return null;
            if (cache.TryGetValue(catalog, out var known)) return known;
            var assets = catalog.FindAssets(e =>
                e.Type == ClassIDType.MonoBehaviour && (e.Container.Equals("assets/product/postprocessso/uicharacterpostprocessso.asset", StringComparison.OrdinalIgnoreCase)
                    || e.Container.Contains("/uimain", StringComparison.OrdinalIgnoreCase) && e.Container.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                || e.Container==PgrLobbyScene.DefaultPath
                || e.Type == ClassIDType.Shader && (e.Container.Equals("assets/product/shader/xpostuber.shader", StringComparison.OrdinalIgnoreCase)
                    || e.Container.Equals("assets/product/shader/xbloom.shader", StringComparison.OrdinalIgnoreCase)), 2048, token);
            var result = new PreviewEnvironment();
            using var session = new CatalogAssetSession(catalog);
            var textures = new PreviewTextureCache();
            var shaders = new OriginalPreviewShaderCache();
            var cubemaps = new PreviewCubemapCache();
            try
            {
                var profile = assets.FirstOrDefault(e => e.Container.EndsWith("/uicharacterpostprocessso.asset", StringComparison.OrdinalIgnoreCase));
                if (profile != null)
                {
                    var obj = session.Load(profile, token);
                    var data = JObject.FromObject(obj.ToType());
                    var bloom = data["bloomModel"]?["m_Settings"]?["bloom"];
                    var fxaa = data["antialiasing"]?["m_Settings"]?["fxaaSettings"];
                    var lut = data["lutModel"]?["m_Settings"]?["lut"];
                    result.ProfilePath = profile.Container;
                    result.Bloom = (int?)data["bloomModel"]?["m_Enabled"] == 1;
                    result.Fxaa = (int?)data["antialiasing"]?["m_Enabled"] == 1;
                    result.Exposure = F(bloom, "Exposure", 1); result.Contrast = F(bloom, "Contrast", 1);
                    result.FilterThreshold = F(bloom, "FilterThreshold"); result.FilterScaler = F(bloom, "FilterScaler", 1);
                    result.Blend = new(F(bloom?["BloomBlendFactor"], "x", 1), F(bloom?["BloomBlendFactor"], "y"));
                    result.BloomCombine = V(bloom?["BloomCombineCoeff"]); result.LowBloomBlend = V(bloom?["LowBloomBlendCoeff"]);
                    result.FxaaConsole = new(F(fxaa, "consoleSubpixelSpreadAmount", .5f), F(fxaa, "consoleEdgeSharpnessAmount", 2),
                        F(fxaa, "consoleEdgeDetectionThreshold", .125f), F(fxaa, "consoleMinimumRequiredLuminance", .04f));
                    if ((int?)data["lutModel"]?["m_Enabled"] == 1 && lut?["LutTex"] is { } pointer)
                    {
                        var reference = new PPtr<Texture2D>((int)pointer["m_FileID"], (long)pointer["m_PathID"], obj.assetsFile);
                        if (reference.TryGet(out var texture))
                        {
                            result.Lut = textures.Read(texture);
                            result.LutContribution = F(lut, "LutContribute");
                        }
                    }
                }
                foreach(var path in session.LoadedSources)result.SourceBundles.Add(path);
                foreach (var asset in assets.Where(e => e.Type == ClassIDType.MonoBehaviour && e != profile && e.Container.EndsWith(".asset",StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Name != "UiMain3d01"))
                {
                    token.ThrowIfCancellationRequested();
                    var obj = session.Load(asset, token);
                    if (obj.serializedType?.m_Type?.m_Nodes?.Any(n => n.m_Name == "XGlobalCharacterLightColor") != true) continue;
                    var data = JObject.FromObject(obj.ToType());
                    var info = data["Info"];
                    if (info == null) continue;
                    var light = new PreviewLighting { Name = asset.Name, Source = asset.Container,
                        Yaw = F(info, "XGlobalCharacterLightDir"), Pitch = F(info, "XGlobalXCharacterLightDir", 30),
                        Intensity = F(info, "XGlobalCharacterLightIntensity", 1), FixedDirection = F(info, "XFixedCharacterLightDir") > .5f,
                        ShadowBias = F(info, "XRuntimeShadowBias", .01f), Shadows = F(info, "DisableCharShadowMap") < .5f && F(info, "DisableCharShadow") < .5f };
                    foreach (var property in ((JObject)info).Properties())
                    {
                        if (property.Value is JObject c && c["r"] != null)
                            light.Colors["_" + property.Name] = new(F(c, "r"), F(c, "g"), F(c, "b"), F(c, "a", 1));
                        else if (property.Value.Type is JTokenType.Integer or JTokenType.Float)
                            light.Floats["_" + property.Name] = (float)property.Value;
                    }
                    try
                    {
                        var pointer=info["XGlobalCubeMap"];
                        if(pointer!=null && new PPtr<Object>((int)pointer["m_FileID"],(long)pointer["m_PathID"],obj.assetsFile).TryGet(out var cube))
                            light.Cubemap=cubemaps.Read(cube);
                    }
                    catch(Exception e)when(e is not OutOfMemoryException){light.ReflectionError=e.Message;}
                    if (!result.Lighting.Any(l => l.Source == light.Source)) result.Lighting.Add(light);
                    foreach(var path in session.LoadedSources)result.SourceBundles.Add(path);
                    session.ReleaseParsedObjects();
                }
                var uber = assets.FirstOrDefault(e => e.Type == ClassIDType.Shader && e.Container.EndsWith("/xpostuber.shader", StringComparison.OrdinalIgnoreCase));
                if (uber != null && profile != null)
                {
                    var keywords = new[] { result.Bloom ? "_BLOOM" : null, result.Fxaa ? "_FXAA" : null, result.Lut != null ? "_LUT" : null }.Where(k => k != null).ToArray();
                    result.Uber = shaders.ReadPass((Shader)session.Load(uber, token), 0, keywords);
                }
                var bloomAsset = assets.FirstOrDefault(e => e.Type == ClassIDType.Shader && e.Container.EndsWith("/xbloom.shader", StringComparison.OrdinalIgnoreCase));
                if (bloomAsset != null)
                {
                    var shader = (Shader)session.Load(bloomAsset, token);
                    result.BloomPasses = Enumerable.Range(0, shader.m_ParsedForm.m_SubShaders[0].m_Passes.Count).Select(i => shaders.ReadPass(shader, i)).ToArray();
                }
                result.Lighting.Sort((a,b) => (a.Name == "UiMain3d01" ? -1 : b.Name == "UiMain3d01" ? 1 : string.Compare(a.Name,b.Name,StringComparison.OrdinalIgnoreCase)));
                result.Scene=PgrLobbyScene.Load(catalog,token,assets.FirstOrDefault(e=>e.Container==PgrLobbyScene.DefaultPath));
                result.SourceBundles.UnionWith(result.Scene.SourceBundles);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (e is not OutOfMemoryException) { result.Error = e.Message; Logger.Warning("PGR lobby profile: " + e.Message); }
            token.ThrowIfCancellationRequested();
            cache.Add(catalog, result);
            return result;
        }
        private static float F(JToken data, string name, float fallback = 0) => (float?)data?[name] ?? fallback;
        private static Vector4 V(JToken data) => new(F(data,"x"),F(data,"y"),F(data,"z"),F(data,"w"));
    }
}
