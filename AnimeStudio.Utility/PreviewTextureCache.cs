using System;
using System.Collections.Generic;
using System.Linq;

namespace AnimeStudio
{
    // One selected model only. No image encoding, and at most one full-resolution decode at a time.
    internal sealed class PreviewTextureCache
    {
        private const long Budget = 96L * 1024 * 1024;
        private readonly Dictionary<Texture2D, PreviewTexture> textures = new();
        private long bytes;
        public void Detach() => textures.Clear();
        public PreviewTexture Read(Texture2D texture)
        {
            if (!textures.TryGetValue(texture, out var decoded))
            {
                decoded = Decode(texture);
                textures.Add(texture, decoded);
            }
            return decoded;
        }

        public PreviewTextureSlot Read(Material material, params string[] names)
        {
            foreach (var name in names)
            {
                var pair = material.m_SavedProperties.m_TexEnvs.FirstOrDefault(t => t.Key == name);
                if (pair.Key == null) continue;
                try
                {
                    if (!pair.Value.m_Texture.TryGet<Texture2D>(out var texture)) continue;
                    if (!textures.TryGetValue(texture, out var decoded))
                    {
                        decoded = Decode(texture);
                        textures.Add(texture, decoded);
                    }
                    if (decoded != null) return new() { Texture = decoded, Scale = pair.Value.m_Scale, Offset = pair.Value.m_Offset };
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                { Logger.Warning($"Preview texture {material.m_Name}/{name}: {e.Message}"); }
            }
            return null;
        }

        private PreviewTexture Decode(Texture2D texture)
        {
            var w = texture.m_Width; var h = texture.m_Height;
            var fullSize = (long)w * h * 4;
            if (w <= 0 || h <= 0 || fullSize > 256L * 1024 * 1024) { Logger.Warning($"Preview texture too large: {texture.m_Name}"); return null; }
            var scale = Math.Min(1.0, 2048.0 / Math.Max(w, h));
            var width = Math.Max(1, (int)(w * scale)); var height = Math.Max(1, (int)(h * scale));
            while ((long)width * height * 4 > Budget - bytes && Math.Max(width, height) > 128)
            { width = Math.Max(1, width / 2); height = Math.Max(1, height / 2); }
            if ((long)width * height * 4 > Budget - bytes) { Logger.Warning("Preview texture memory budget reached."); return null; }
            var pixels = new byte[checked((int)fullSize)];
            if (!new Texture2DConverter(texture).DecodeTexture2D(pixels)) { Logger.Warning($"Cannot decode preview texture: {texture.m_Name}"); return null; }
            if (width != w || height != h)
            {
                var reduced = new byte[width * height * 4];
                for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
                    Buffer.BlockCopy(pixels, ((int)((long)y * h / height) * w + (int)((long)x * w / width)) * 4, reduced, (y * width + x) * 4, 4);
                pixels = reduced;
            }
            bytes += pixels.Length;
            return new() { Name = texture.m_Name, Width = width, Height = height, Pixels = pixels,
                Srgb = texture.m_ColorSpace == 1,
                NormalPacking = texture.m_TextureFormat is TextureFormat.DXT5 or TextureFormat.DXT5Crunched ? 1 : 0,
                WrapMode = texture.m_TextureSettings.m_WrapMode, FilterMode = texture.m_TextureSettings.m_FilterMode };
        }
    }
}
