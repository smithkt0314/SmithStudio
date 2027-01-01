using System;
using System.Collections.Generic;
using System.Linq;

namespace AnimeStudio
{
    /// <summary>Detached material inputs, including the original GPU source when available.</summary>
    public sealed class PreviewMaterial
    {
        public string Name, ShaderName = "Unknown", Profile = "Lit";
        public Color BaseColor = new(1, 1, 1, 1), ShadowColor = new(.72f, .72f, .78f, 1), EmissionColor = new(0, 0, 0, 1), RimColor = new(1, 1, 1, 1), SpecularColor = new(.5f, .5f, .5f, 1);
        public float Cutoff = -1, NormalScale = 1, ShadowThreshold = .5f, ShadowSmooth = .04f, EmissionStrength = 1, RimStrength, RimPower = 3;
        public float Metallic, Roughness = .7f;
        public float SpecularStrength, SpecularPower = 22;
        public int Cull = 2, SrcBlend = 1, DstBlend, RenderQueue = 2000;
        public bool DepthWrite = true, Transparent, Unlit, Toon, PgrMask;
        public bool UcToon;
        public PreviewTextureSlot Main, Normal, Mask, Emission, Pbr;
        public PreviewTextureSlot Ramp;
        public OriginalPreviewShader OriginalShader;
        public OriginalPreviewShader OriginalLightmapShader;
        public string OriginalShaderError;
        public readonly Dictionary<string, float> SourceFloats = new(StringComparer.Ordinal);
        public readonly Dictionary<string, Color> SourceColors = new(StringComparer.Ordinal);
        public readonly Dictionary<string, PreviewTextureSlot> SourceTextures = new(StringComparer.Ordinal);

        public static PreviewMaterial Read(string name, string shader, IReadOnlyList<KeyValuePair<string, Color>> colors,
            IReadOnlyList<KeyValuePair<string, float>> floats, IReadOnlyCollection<string> keywords, int queue = -1, string renderType = "")
        {
            float F(string key, float fallback) => floats.FirstOrDefault(p => p.Key == key) is var pair && pair.Key != null && float.IsFinite(pair.Value) ? pair.Value : fallback;
            Color C(Color fallback, params string[] keys)
            {
                foreach (var key in keys) foreach (var pair in colors) if (pair.Key == key) return pair.Value;
                return fallback;
            }
            var p = new PreviewMaterial { Name = name, ShaderName = shader ?? "Unknown" };
            p.Toon = floats.Any(f => f.Key == "_FirstShadow") || p.ShaderName.Contains("toon", StringComparison.OrdinalIgnoreCase);
            p.PgrMask = floats.Any(f => f.Key == "IF_MAIN_ALPHA_FOR_SHADOWMASK");
            p.Unlit = p.ShaderName.Contains("unlit", StringComparison.OrdinalIgnoreCase);
            p.Profile = p.Toon ? "PGR toon approximation" : p.Unlit ? "Unlit" : "Lit approximation";
            p.BaseColor = C(p.BaseColor, "_BaseColor", "_AlbedoColor", "_Color");
            var tint = C(new(1, 1, 1, 1), "_GlobalTint");
            var intensity = F("_AlbedoColorIntensity", 1);
            p.BaseColor = new(p.BaseColor.R * tint.R * intensity, p.BaseColor.G * tint.G * intensity, p.BaseColor.B * tint.B * intensity,
                p.BaseColor.A * F("_Alpha", 1));
            p.ShadowColor = C(p.ShadowColor, "_FirstShadowColor", "_ShadowColor");
            p.ShadowThreshold = F("_FirstShadow", .5f);
            p.ShadowSmooth = F("IF_SMOOTH_SHADOW", 0) > .5f ? Math.Max(.01f, F("_SmoothFactor", .04f)) : .01f;
            p.EmissionColor = C(p.EmissionColor, "_EmissionColor");
            p.EmissionStrength = F("_EmissionIntensity", 1);
            p.NormalScale = F("_BumpScale", 1);
            p.SpecularColor = C(p.SpecularColor, "_SpecularColor");
            p.SpecularStrength = F("_SpecularIntensity", 0);
            p.SpecularPower = Math.Max(1, F("_SpecularShiness", 22));
            p.Metallic = F("_PBRMode", 0) > 0 || !p.PgrMask ? F("_Metallic", 0) : 0;
            p.Roughness = F("_Roughness", 1 - F("_Glossiness", .3f));
            p.RimColor = C(p.RimColor, "_RimColor");
            p.RimStrength = F("IF_RIM", 0) > .5f ? F("_RimIntensity", 0) : 0;
            p.RimPower = Math.Max(1, F("_RimPower", 3));
            p.Cull = (int)F("_Cull", 2);
            p.SrcBlend = (int)F("_SrcBlend", 1); p.DstBlend = (int)F("_DstBlend", 0);
            var mode = F("_Mode", F("_Surface", 0) > .5f ? 3 : 0);
            p.Transparent = p.DstBlend != 0 || mode >= 2 || queue >= 3000 || renderType == "Transparent";
            if (p.Transparent && p.DstBlend == 0) { p.SrcBlend = 5; p.DstBlend = 10; }
            var cutout = keywords.Contains("_ALPHATEST_ON") || keywords.Contains("_ALPHATEST") || mode == 1 || renderType == "TransparentCutout"
                || p.ShaderName.Contains("cutout", StringComparison.OrdinalIgnoreCase);
            p.Cutoff = cutout ? F("_Cutoff", .5f) : -1;
            p.DepthWrite = F("_ZWrite", p.Transparent ? 0 : 1) > .5f;
            p.RenderQueue = queue >= 0 ? queue : p.Transparent ? 3000 : cutout ? 2450 : 2000;
            return p;
        }
    }

    public sealed class OriginalPreviewShader
    {
        public string Source, Hash, Pass;
        public string[] Keywords = Array.Empty<string>();
        public readonly Dictionary<string, string> TextureDefaults = new(StringComparer.Ordinal);
        // Only the stage wrapper/version changes; the extracted shader arithmetic is preserved.
        public string StageSource(bool vertex) => "#version 430 core\n#define " + (vertex ? "VERTEX" : "FRAGMENT") + "\n"
            + System.Text.RegularExpressions.Regex.Replace(Source, @"(?m)^\s*#version[^\r\n]*", "");
    }

    public sealed class PreviewTexture
    {
        public string Name;
        public int Width, Height, WrapMode, FilterMode;
        public int NormalPacking;
        public bool Srgb;
        public TextureFormat NativeFormat = TextureFormat.BGRA32;
        // Decoder output is BGRA in Unity row order. Upload directly, without a PNG/flip copy.
        public byte[] Pixels;
    }
    public sealed class PreviewTextureSlot
    {
        public PreviewTexture Texture;
        public Vector2 Scale = new(1, 1), Offset;
    }
}
