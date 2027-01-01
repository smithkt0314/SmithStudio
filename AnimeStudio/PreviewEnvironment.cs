using System;
using System.Collections.Generic;

namespace AnimeStudio
{
    // Detached scene inputs only. The catalog cache never retains a parsed Unity scene.
    public sealed class PreviewEnvironment
    {
        public string ProfilePath, Error;
        public bool Bloom, Fxaa;
        public float Exposure = 1, Contrast = 1, FilterThreshold, FilterScaler = 1, LutContribution;
        public Vector2 Blend = new(1, 0);
        public Vector4 BloomCombine, LowBloomBlend, FxaaConsole = new(.5f, 2, .125f, .04f);
        public PreviewTexture Lut;
        public OriginalPreviewShader Uber;
        public OriginalPreviewShader[] BloomPasses = Array.Empty<OriginalPreviewShader>();
        public readonly List<PreviewLighting> Lighting = new();
        public PreviewLobbyScene Scene;
        public readonly HashSet<string> SourceBundles = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class PreviewLighting
    {
        public string Name, Source;
        public float Yaw, Pitch, Intensity = 1, ShadowBias = .01f;
        public bool FixedDirection, Shadows = true;
        public PreviewCubemap Cubemap;
        public string ReflectionError;
        public readonly Dictionary<string, Color> Colors = new(StringComparer.Ordinal);
        public readonly Dictionary<string, float> Floats = new(StringComparer.Ordinal);
        public override string ToString() => Name;
    }

    public sealed class PreviewCubemap
    {
        public string Name, Source;
        public int Size, MipCount;
        public TextureFormat Format;
        public bool Srgb;
        public byte[] Data;
        public int LevelBytes(int level)
        {
            var size = Math.Max(1, Size >> level);
            return Format switch
            {
                TextureFormat.DXT1 => checked(Math.Max(1,(size+3)/4)*Math.Max(1,(size+3)/4)*8),
                TextureFormat.DXT5 or TextureFormat.BC6H or TextureFormat.BC7 => checked(Math.Max(1,(size+3)/4)*Math.Max(1,(size+3)/4)*16),
                TextureFormat.RGB24 => checked(size*size*3),
                TextureFormat.RGBAHalf => checked(size*size*8),
                TextureFormat.RGBAFloat => checked(size*size*16),
                TextureFormat.RGBA32 or TextureFormat.BGRA32 => checked(size*size*4),
                _ => throw new NotSupportedException("Lobby cubemap format: " + Format)
            };
        }
    }

    public sealed class PreviewLobbyScene
    {
        public string Name, Source, Error;
        [Newtonsoft.Json.JsonIgnore] public IImported Model;
        public readonly HashSet<string> SourceBundles = new(StringComparer.OrdinalIgnoreCase);
        public Vector3 CharacterPosition;
        public string CharacterPositionSource;
        public Quaternion CharacterRotation = new(0,0,0,1);
        public readonly List<PreviewLobbyCamera> Cameras = new();
        public readonly Dictionary<string, PreviewLightmapBinding> Lightmaps = new(StringComparer.Ordinal);
    }
    public sealed class PreviewLobbyCamera
    {
        public string Name, Source;
        public Vector3 Position;
        public Quaternion Rotation;
        public float FieldOfView, Near = .3f, Far = 100;
        public Vector2 LensShift;
        public bool Active;
        public override string ToString() => Name;
    }
    public sealed class PreviewLightmapBinding
    {
        public PreviewTexture Color, Shadowmask;
        public Vector4 ScaleOffset = new(1,1,0,0);
    }
}
