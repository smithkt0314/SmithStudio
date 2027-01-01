using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AnimeStudio
{
    // Reads only a selected model's main color pass. No files, Unity objects or decompressed
    // segment buffers survive detachment; materials share the small extracted source object.
    internal sealed class OriginalPreviewShaderCache
    {
        private readonly Dictionary<(Shader, string), OriginalPreviewShader> cache = new();
        public void Detach() => cache.Clear();

        public OriginalPreviewShader Read(Shader shader, IReadOnlyCollection<string> materialKeywords)
        {
            if (shader?.Name?.StartsWith("Variant/XCharacter/Character-Variant", StringComparison.Ordinal) != true
                && shader?.Name?.StartsWith("Variant/XScene/", StringComparison.Ordinal) != true)
                return null;
            var keywords = string.Join(";", materialKeywords.OrderBy(k => k, StringComparer.Ordinal));
            if (cache.TryGetValue((shader, keywords), out var known)) return known;
            var platform = Array.IndexOf(shader.platforms ?? Array.Empty<ShaderCompilerPlatform>(), ShaderCompilerPlatform.GLES3Plus);
            if (platform < 0) throw new NotSupportedException("Original GLES shader is not present in this bundle.");
            var pass = shader.m_ParsedForm.m_SubShaders.SelectMany(s => s.m_Passes).FirstOrDefault(p =>
                p.m_State.m_Name.Equals("FORWARD", StringComparison.OrdinalIgnoreCase)
                || p.m_State.m_Tags.tags.Any(t => t.Key.Equals("LIGHTMODE", StringComparison.OrdinalIgnoreCase) && t.Value is "Vertex" or "ForwardBase"));
            if (pass == null) throw new NotSupportedException("Original character color pass was not found.");
            var result = ReadSelected(shader, pass, materialKeywords, platform, string.IsNullOrEmpty(pass.m_State.m_Name)?"Vertex":pass.m_State.m_Name);
            cache.Add((shader, keywords), result);
            return result;
        }

        public OriginalPreviewShader ReadPass(Shader shader, int passIndex, params string[] keywords)
        {
            var platform = Array.IndexOf(shader.platforms ?? Array.Empty<ShaderCompilerPlatform>(), ShaderCompilerPlatform.GLES3Plus);
            if (platform < 0) throw new NotSupportedException("Original GLES shader is not present.");
            var passes = shader.m_ParsedForm.m_SubShaders.SelectMany(s => s.m_Passes).ToArray();
            if ((uint)passIndex >= passes.Length) throw new ArgumentOutOfRangeException(nameof(passIndex));
            return ReadSelected(shader, passes[passIndex], keywords, platform, passIndex.ToString());
        }

        private static OriginalPreviewShader ReadSelected(Shader shader, SerializedPass pass, IReadOnlyCollection<string> materialKeywords, int platform, string passName)
        {
            var used = pass.progVertex.m_PlayerSubPrograms?.SelectMany(g => g)
                .Where(p => p.m_GpuProgramType is ShaderGpuProgramType.GLES3 or ShaderGpuProgramType.GLES31 or ShaderGpuProgramType.GLES31AEP)
                .Select(p => p.m_BlobIndex).ToHashSet();
            if (used == null || used.Count == 0) throw new NotSupportedException("Original GLES player programs are missing.");
            ShaderProgram table = null;
            OriginalPreviewShader best = null;
            var bestScore = int.MinValue;
            for (int segment = 0; segment < shader.offsets[platform].Length; segment++)
            {
                var length = shader.decompressedLengths[platform][segment];
                if (length > 64 * 1024 * 1024) throw new InvalidDataException("Selected shader segment exceeds the preview memory budget.");
                var bytes = new byte[length];
                var written = LZ4.Instance.Decompress(shader.compressedBlob.AsSpan((int)shader.offsets[platform][segment], (int)shader.compressedLengths[platform][segment]), bytes);
                if (written != bytes.Length) throw new InvalidDataException("Original shader LZ4 length mismatch.");
                using var reader = new EndianBinaryReader(new MemoryStream(bytes), EndianType.LittleEndian);
                table ??= new ShaderProgram(reader, shader);
                foreach (var index in used)
                {
                    if (index >= table.entries.Length) throw new InvalidDataException("Original shader program index is invalid.");
                    var entry = table.entries[index];
                    if (entry.Segment != segment) continue;
                    using var subReader = new EndianBinaryReader(new MemoryStream(bytes, entry.Offset, entry.Length, false), EndianType.LittleEndian);
                    var program = new ShaderSubProgram(subReader, false);
                    var active = program.m_Keywords.Concat(program.m_LocalKeywords ?? Array.Empty<string>()).ToArray();
                    if (active.Any(k => k != "_GPU_DQS_DISABLE" && !materialKeywords.Contains(k))) continue;
                    var source = Encoding.UTF8.GetString(program.m_ProgramCode).TrimEnd('\0');
                    if (!source.Contains("#ifdef VERTEX") || !source.Contains("#ifdef FRAGMENT") || source.Contains("_skinnedDualQuaternions")) continue;
                    var score = active.Length;
                    if (score <= bestScore) continue;
                    bestScore = score;
                    best = new() { Source = source, Hash = Convert.ToHexString(SHA256.HashData(program.m_ProgramCode)),
                        Pass = passName, Keywords = active };
                    foreach (var property in shader.m_ParsedForm.m_PropInfo.m_Props)
                        if (property.m_Type == SerializedPropertyType.Texture)
                            best.TextureDefaults[property.m_Name] = property.m_DefTexture.m_DefaultName;
                }
            }
            if (best == null) throw new NotSupportedException("No original color variant accepts CPU-skinned vertices.");
            return best;
        }

        public void Attach(PreviewMaterial preview, Material material, Shader shader, PreviewTextureCache textures)
        {
            preview.OriginalShader = Read(shader, material.ShaderKeywords);
            if (preview.OriginalShader == null) return;
            if (shader.Name.StartsWith("Variant/XScene/", StringComparison.Ordinal))
                preview.OriginalLightmapShader = Read(shader, material.ShaderKeywords.Append("_XLIGHTMAP_SHADOWMASK").Distinct().ToArray());
            foreach (var property in shader.m_ParsedForm.m_PropInfo.m_Props)
            {
                var d = property.m_DefValue;
                if (property.m_Type is SerializedPropertyType.Color or SerializedPropertyType.Vector)
                    preview.SourceColors[property.m_Name] = new(d[0], d[1], d[2], d[3]);
                else if (property.m_Type is SerializedPropertyType.Float or SerializedPropertyType.Range or SerializedPropertyType.Int)
                    preview.SourceFloats[property.m_Name] = d[0];
            }
            foreach (var pair in material.m_SavedProperties.m_Colors) preview.SourceColors[pair.Key] = pair.Value;
            foreach (var pair in material.m_SavedProperties.m_Floats) preview.SourceFloats[pair.Key] = pair.Value;
            foreach (var pair in material.m_SavedProperties.m_Ints ?? new()) preview.SourceFloats[pair.Key] = pair.Value;
            foreach (Match match in Regex.Matches(preview.OriginalShader.Source + preview.OriginalLightmapShader?.Source, @"uniform\s+(?:(?:lowp|mediump|highp)\s+)?sampler2D\s+(\w+)\s*;"))
            {
                var name = match.Groups[1].Value;
                if (preview.SourceTextures.ContainsKey(name)) continue;
                var slot = textures.Read(material, name);
                if (slot != null) preview.SourceTextures[name] = slot;
            }
        }
    }
}
