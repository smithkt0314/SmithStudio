using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using TKVector2 = OpenTK.Mathematics.Vector2;
using TKVector3 = OpenTK.Mathematics.Vector3;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private int materialProgram;
        private readonly Dictionary<string, int> materialUniforms = new();
        private readonly Dictionary<string, (int Sampler, int Enabled, int ST)> textureUniforms = new();
        private readonly Dictionary<(PreviewTexture, bool), int> materialTextures = new();
        private TKVector2[] materialUVs;
        private OpenTK.Mathematics.Vector4[] materialTangents;
        private OpenTK.Mathematics.Vector4[][] extraMaterialUVs;
        private readonly OriginalPreviewRenderer originalRenderer = new();
        private readonly NumericUpDown previewLight = new() { Minimum = 0, Maximum = 4, DecimalPlaces = 1, Increment = .1m, Value = 1, Width = 55 };
        private readonly Label originalShaderStatus = new() { AutoSize = true };
        private MaterialDraw[] materialDraws = Array.Empty<MaterialDraw>();
        private readonly ComboBox materialMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145 };
        private readonly System.Windows.Forms.Button materialDetails = new() { Text = "Materials", AutoSize = true };
        private readonly ComboBox morphChannel = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175 };
        private readonly NumericUpDown morphWeight = new() { Minimum = -200, Maximum = 200, DecimalPlaces = 1, Increment = 5, Width = 65 };
        private readonly CheckBox morphOverride = new() { Text = "Override", AutoSize = true };
        private readonly System.Windows.Forms.Button morphReset = new() { Text = "Reset morphs", AutoSize = true };
        private bool updatingMorphControls;

        private sealed class MaterialDraw
        {
            public int Start, Count, MeshOffset, VertexCount, Order;
            public bool HasUV;
            public float Depth;
            public PreviewMaterial Material;
            public OriginalPreviewRenderer.Binding Original;
        }

        private void InitializeMaterialControls()
        {
            materialMode.Items.AddRange(new object[] { "Original shader", "Approx material", "Unlit textures", "Normals" });
            materialMode.SelectedIndex = 0;
            materialMode.SelectedIndexChanged += (_, _) => glControl.Invalidate();
            materialDetails.Click += (_, _) =>
            {
                using var dialog = new Form { Text = "Preview materials and shaders", Width = 820, Height = 430, StartPosition = FormStartPosition.CenterParent };
                var text = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false };
                text.Text = string.Join(Environment.NewLine + Environment.NewLine, materialDraws.Select(d => d.Material).Distinct().Select(m =>
                    $"{m.Name}\r\nShader: {m.ShaderName}\r\nPreview: {(materialDraws.Any(d => d.Material == m && d.Original != null) ? "Original GLES shader / " + m.OriginalShader.Pass : m.Profile)}\r\nKeywords: {string.Join(", ", m.OriginalShader?.Keywords ?? Array.Empty<string>())}\r\nSHA256: {m.OriginalShader?.Hash ?? "none"}\r\nOriginal shader status: {m.OriginalShaderError ?? (m.OriginalShader != null ? "ready" : "not available")}\r\nMain: {m.Main?.Texture.Name ?? "none"}; normal: {m.Normal?.Texture.Name ?? "none"}; mask: {m.Mask?.Texture.Name ?? "none"}\r\nOriginal textures: {string.Join(", ", m.SourceTextures.Select(t => t.Key + "=" + t.Value.Texture.Name))}\r\nPreview texture defaults: {string.Join(", ", materialDraws.First(d => d.Material == m).Original?.MissingTextures ?? Array.Empty<string>())}\r\nCull: {m.Cull}; blend: {m.SrcBlend}/{m.DstBlend}; ZWrite: {m.DepthWrite}"))
                    + "\r\n\r\nOriginal shader executes the extracted GLES color pass, with a desktop GLSL version header. Animation/morph skinning runs on the CPU using the original _GPU_DQS_DISABLE variant.\r\n" + LobbyDiagnostics();
                dialog.Controls.Add(text); dialog.ShowDialog(this);
            };
            morphChannel.SelectedIndexChanged += (_, _) => UpdateMorphControls();
            morphOverride.CheckedChanged += (_, _) => ApplyMorphControl();
            morphWeight.ValueChanged += (_, _) => ApplyMorphControl();
            morphReset.Click += (_, _) => { animationPlayer?.ResetMorphWeights(); UpdateMorphControls(); UpdateAnimationFrame(); };
            animationPanel.SetFlowBreak(animationTimeLabel, true);
            animationPanel.Controls.AddRange(new Control[] { materialMode, materialDetails, new Label { Text = "Morph", AutoSize = true }, morphChannel, morphWeight, morphOverride, morphReset });
            previewLight.ValueChanged += (_, _) => glControl.Invalidate();
            animationPanel.Controls.AddRange(new Control[] { new Label { Text = "Preview light", AutoSize = true }, previewLight, originalShaderStatus });
            InitializeLobbyControls();
        }

        private void UpdateMorphControls()
        {
            updatingMorphControls = true;
            try
            {
                var index = morphChannel.SelectedIndex;
                var valid = animationPlayer != null && index >= 0 && index < animationPlayer.MorphChannels.Count;
                morphWeight.Enabled = morphOverride.Enabled = valid;
                morphReset.Enabled = animationPlayer?.MorphChannels.Count > 0;
                morphOverride.Checked = valid && animationPlayer.HasMorphOverride(index);
                morphWeight.Value = valid ? (decimal)Math.Clamp(animationPlayer.GetMorphWeight(index), (float)morphWeight.Minimum, (float)morphWeight.Maximum) : 0;
            }
            finally { updatingMorphControls = false; }
        }

        private void ApplyMorphControl()
        {
            if (updatingMorphControls || animationPlayer == null || morphChannel.SelectedIndex < 0) return;
            animationPlayer.SetMorphWeight(morphChannel.SelectedIndex, morphOverride.Checked ? (float)morphWeight.Value : null);
            UpdateAnimationFrame();
        }

        private void PrepareModelMaterials(ModelConverter model)
        {
            ReleasePreviewMaterials();
            materialUVs = new TKVector2[vertexData.Length];
            materialTangents = new OpenTK.Mathematics.Vector4[vertexData.Length];
            extraMaterialUVs = new OpenTK.Mathematics.Vector4[7][];
            var draws = new List<MaterialDraw>();
            var meshOffset = 0; var indexOffset = 0;
            foreach (var mesh in model.MeshList)
            {
                var hasUV = mesh.hasUV?[0] == true;
                if (hasUV) for (int i = 0; i < mesh.VertexList.Count; i++)
                {
                    var uv = mesh.VertexList[i].UV?[0];
                    if (uv?.Length >= 2) materialUVs[meshOffset + i] = new(uv[0], uv[1]);
                }
                for (int i = 0; i < mesh.VertexList.Count; i++)
                {
                    var t = mesh.VertexList[i].Tangent;
                    if (ReferenceEquals(model, animationModel) && animationPlayer.Tangents != null)
                    {
                        var animated = animationPlayer.Tangents[meshOffset + i];
                        materialTangents[meshOffset + i] = new(animated.X, animated.Y, animated.Z, animated.W);
                    }
                    else materialTangents[meshOffset + i] = mesh.hasTangent ? new(t.X, t.Y, t.Z, t.W) : new(1, 0, 0, 1);
                }
                for (int uvIndex = 1; uvIndex < 8; uvIndex++)
                {
                    if (mesh.hasUV?[uvIndex] != true) continue;
                    extraMaterialUVs[uvIndex - 1] ??= new OpenTK.Mathematics.Vector4[vertexData.Length];
                    for (int i = 0; i < mesh.VertexList.Count; i++)
                    {
                        var uv = mesh.VertexList[i].UV?[uvIndex];
                        if (uv != null) extraMaterialUVs[uvIndex - 1][meshOffset + i] = new(uv.ElementAtOrDefault(0), uv.ElementAtOrDefault(1), uv.ElementAtOrDefault(2), uv.ElementAtOrDefault(3));
                    }
                }
                foreach (var submesh in mesh.SubmeshList)
                {
                    var material = model.MaterialList.FirstOrDefault(m => m.Name == submesh.Material)?.Preview
                        ?? new PreviewMaterial { Name = submesh.Material ?? "No material" };
                    draws.Add(new() { Start = indexOffset, Count = submesh.FaceList.Count * 3, MeshOffset = meshOffset, VertexCount = mesh.VertexList.Count,
                        Material = material, HasUV = hasUV, Order = draws.Count });
                    indexOffset += submesh.FaceList.Count * 3;
                }
                meshOffset += mesh.VertexList.Count;
            }
            materialDraws = draws.ToArray();
            glControl.MakeCurrent();
            if (materialProgram == 0) InitializeMaterialShader();
            foreach (var draw in materialDraws)
            {
                var m = draw.Material;
                UploadMaterialTexture(m.Main, true); UploadMaterialTexture(m.Emission, true);
                UploadMaterialTexture(m.Normal, false); UploadMaterialTexture(m.Mask, false); UploadMaterialTexture(m.Pbr, false);
                UploadMaterialTexture(m.Ramp, true);
                if (m.OriginalShader != null)
                    try
                    {
                        draw.Original = originalRenderer.Prepare(m, (texture, srgb) =>
                        {
                            UploadMaterialTexture(new PreviewTextureSlot { Texture = texture }, srgb);
                            return materialTextures[(texture, srgb)];
                        });
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    { m.OriginalShaderError = e.Message; Logger.Warning($"Original shader {m.Name}: {e.Message}"); }
            }
            // All GPU uploads have completed; retain handles and metadata, not decoded CPU copies.
            foreach (var key in materialTextures.Keys) key.Item1.Pixels = null;
            materialDetails.Text = $"Materials ({materialDraws.Select(d => d.Material).Distinct().Count()})";
            originalShaderStatus.Text = $"Original: {materialDraws.Count(d => d.Original != null)}/{materialDraws.Length}";
            Logger.Info($"Preview original shaders: {originalShaderStatus.Text}, programs={originalRenderer.ProgramCount}");
            PrepareLobbyPreview();
        }

        private void ReleasePreviewMaterials()
        {
            lobbyCamera.Items.Clear();
            lobbyLighting.Items.Clear();
            if (glControlLoaded && materialTextures.Count > 0)
            {
                glControl.MakeCurrent();
                foreach (var handle in materialTextures.Values) GL.DeleteTexture(handle);
            }
            materialTextures.Clear();
            if (glControlLoaded) { lobbyRenderer?.Dispose(); lobbyRenderer = null; }
            if (glControlLoaded) { lobbySceneRenderer?.Dispose(); lobbySceneRenderer = null; }
            if (glControlLoaded) { glControl.MakeCurrent(); originalRenderer.Dispose(); }
            materialDraws = Array.Empty<MaterialDraw>(); materialUVs = null; materialTangents = null; extraMaterialUVs = null;
        }

        private void UploadMaterialTexture(PreviewTextureSlot slot, bool srgb)
        {
            if (slot?.Texture is not { } t || materialTextures.ContainsKey((t, srgb)) || t.Pixels == null) return;
            var handle = GL.GenTexture();
            materialTextures.Add((t, srgb), handle);
            GL.BindTexture(TextureTarget.Texture2D, handle);
            GL.TexImage2D(TextureTarget.Texture2D, 0, srgb ? PixelInternalFormat.Srgb8Alpha8 : PixelInternalFormat.Rgba8,
                t.Width, t.Height, 0, PixelFormat.Bgra, PixelType.UnsignedByte, t.Pixels);
            var wrap = t.WrapMode == 1 ? TextureWrapMode.ClampToEdge : t.WrapMode == 2 ? TextureWrapMode.MirroredRepeat : TextureWrapMode.Repeat;
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)wrap);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)wrap);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)(t.FilterMode == 0 ? TextureMinFilter.Nearest : TextureMinFilter.LinearMipmapLinear));
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)(t.FilterMode == 0 ? TextureMagFilter.Nearest : TextureMagFilter.Linear));
            GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
            GL.BindTexture(TextureTarget.Texture2D, 0);
        }

        private void AttachMaterialUVs()
        {
            if (materialUVs == null) return;
            var buffer = GL.GenBuffer(); previewBuffers.Add(buffer);
            GL.BindBuffer(BufferTarget.ArrayBuffer, buffer);
            GL.BufferData(BufferTarget.ArrayBuffer, materialUVs.Length * TKVector2.SizeInBytes, materialUVs, BufferUsageHint.StaticDraw);
            GL.VertexAttribPointer(3, 2, VertexAttribPointerType.Float, false, 0, 0);
            GL.EnableVertexAttribArray(3);
            if (materialTangents != null) CreateVBO(out previewTangentBuffer, materialTangents, 4);
            if (extraMaterialUVs != null)
                for (int i = 0; i < extraMaterialUVs.Length; i++)
                    if (extraMaterialUVs[i] != null) CreateVBO(out _, extraMaterialUVs[i], 5 + i);
        }

        private int MU(string name) => materialUniforms[name];
        private void ColorUniform(string name, Color c) => GL.Uniform4(MU(name), c.R, c.G, c.B, c.A);
        private void BindMaterialTexture(string name, PreviewTextureSlot slot, int unit, bool srgb, bool hasUV)
        {
            var handle = slot != null && hasUV && materialTextures.TryGetValue((slot.Texture, srgb), out var texture) ? texture : 0;
            GL.ActiveTexture(TextureUnit.Texture0 + unit);
            GL.BindTexture(TextureTarget.Texture2D, handle);
            var uniforms = textureUniforms[name];
            GL.Uniform1(uniforms.Sampler, unit); GL.Uniform1(uniforms.Enabled, handle == 0 ? 0 : 1);
            GL.Uniform4(uniforms.ST, slot?.Scale.X ?? 1, slot?.Scale.Y ?? 1, slot?.Offset.X ?? 0, slot?.Offset.Y ?? 0);
        }

        private static BlendingFactor BlendFactor(int value) => value switch
        {
            0 => BlendingFactor.Zero, 1 => BlendingFactor.One, 2 => BlendingFactor.DstColor, 3 => BlendingFactor.SrcColor,
            4 => BlendingFactor.OneMinusDstColor, 5 => BlendingFactor.SrcAlpha, 6 => BlendingFactor.OneMinusSrcColor,
            7 => BlendingFactor.DstAlpha, 8 => BlendingFactor.OneMinusDstAlpha, 9 => BlendingFactor.SrcAlphaSaturate,
            10 => BlendingFactor.OneMinusSrcAlpha, _ => BlendingFactor.One
        };

        private static int CompareMaterialDraws(MaterialDraw a, MaterialDraw b)
        {
            var result = a.Material.RenderQueue.CompareTo(b.Material.RenderQueue);
            if (result == 0 && a.Material.Transparent && b.Material.Transparent) result = b.Depth.CompareTo(a.Depth);
            return result != 0 ? result : a.Order.CompareTo(b.Order);
        }

        private void DrawMaterialModel()
        {
            GL.UseProgram(materialProgram);
            GL.UniformMatrix4(MU("modelMatrix"), false, ref modelMatrixData);
            GL.UniformMatrix4(MU("viewMatrix"), false, ref viewMatrixData);
            GL.UniformMatrix4(MU("projMatrix"), false, ref projMatrixData);
            GL.Uniform1(MU("displayMode"), Math.Max(0, materialMode.SelectedIndex - 1));
            var modelView = modelMatrixData * viewMatrixData;
            foreach (var draw in materialDraws)
            {
                if (!draw.Material.Transparent) continue;
                var center = TKVector3.Zero; var samples = 0;
                for (int i = 0; i < draw.VertexCount; i += Math.Max(1, draw.VertexCount / 32)) { center += vertexData[draw.MeshOffset + i]; samples++; }
                draw.Depth = samples == 0 ? 0 : TKVector3.TransformPosition(center / samples, modelView).Z;
            }
            Array.Sort(materialDraws, CompareMaterialDraws);
            GL.PolygonMode(MaterialFace.FrontAndBack, PolygonMode.Fill);
            foreach (var draw in materialDraws)
            {
                var m = draw.Material;
                if (m.Cull == 0) GL.Disable(EnableCap.CullFace);
                else { GL.Enable(EnableCap.CullFace); GL.CullFace(m.Cull == 1 ? CullFaceMode.Front : CullFaceMode.Back); }
                if (m.Transparent) { GL.Enable(EnableCap.Blend); GL.BlendFunc(BlendFactor(m.SrcBlend), BlendFactor(m.DstBlend)); }
                else GL.Disable(EnableCap.Blend);
                GL.DepthMask(m.DepthWrite);
                if (materialMode.SelectedIndex == 0 && draw.Original != null)
                {
                    if (!drawingLobbyFrame) GL.Enable(EnableCap.FramebufferSrgb);
                    originalRenderer.Bind(draw.Original, modelMatrixData, viewMatrixData, projMatrixData, (float)previewLight.Value, animationSeconds);
                    GL.DrawElements(PrimitiveType.Triangles, draw.Count, DrawElementsType.UnsignedInt, (IntPtr)(draw.Start * sizeof(int)));
                    GL.Disable(EnableCap.FramebufferSrgb);
                    continue;
                }
                GL.UseProgram(materialProgram);
                ColorUniform("baseColor", m.BaseColor); ColorUniform("shadowColor", m.ShadowColor);
                ColorUniform("emissionColor", m.EmissionColor); ColorUniform("rimColor", m.RimColor);
                ColorUniform("specularColor", m.SpecularColor);
                GL.Uniform1(MU("cutoff"), m.Cutoff); GL.Uniform1(MU("transparent"), m.Transparent ? 1 : 0);
                GL.Uniform1(MU("premultiply"), m.SrcBlend == 1 && m.DstBlend == 10 ? 1 : 0);
                GL.Uniform1(MU("unlit"), m.Unlit ? 1 : 0); GL.Uniform1(MU("toon"), m.Toon ? 1 : 0);
                GL.Uniform1(MU("ucToon"), m.UcToon ? 1 : 0);
                GL.Uniform1(MU("pgrMask"), m.PgrMask ? 1 : 0); GL.Uniform1(MU("normalScale"), m.NormalScale);
                GL.Uniform1(MU("normalPacking"), m.Normal?.Texture.NormalPacking ?? 0);
                GL.Uniform1(MU("shadowThreshold"), m.ShadowThreshold); GL.Uniform1(MU("shadowSmooth"), m.ShadowSmooth);
                GL.Uniform1(MU("emissionStrength"), m.EmissionStrength); GL.Uniform1(MU("rimStrength"), m.RimStrength);
                GL.Uniform1(MU("rimPower"), m.RimPower); GL.Uniform1(MU("metallic"), m.Metallic); GL.Uniform1(MU("roughness"), m.Roughness);
                GL.Uniform1(MU("specularStrength"), m.SpecularStrength); GL.Uniform1(MU("specularPower"), m.SpecularPower);
                BindMaterialTexture("mainTex", m.Main, 0, true, draw.HasUV); BindMaterialTexture("normalTex", m.Normal, 1, false, draw.HasUV);
                BindMaterialTexture("maskTex", m.Mask, 2, false, draw.HasUV); BindMaterialTexture("emissionTex", m.Emission, 3, true, draw.HasUV);
                BindMaterialTexture("pbrTex", m.Pbr, 4, false, draw.HasUV);
                BindMaterialTexture("rampTex", m.Ramp, 5, true, true);
                GL.DrawElements(PrimitiveType.Triangles, draw.Count, DrawElementsType.UnsignedInt, (IntPtr)(draw.Start * sizeof(int)));
            }
            GL.DepthMask(true); GL.Disable(EnableCap.Blend); GL.Disable(EnableCap.CullFace);
            originalRenderer.Unbind();
            for (int i = 0; i < 6; i++) { GL.ActiveTexture(TextureUnit.Texture0 + i); GL.BindTexture(TextureTarget.Texture2D, 0); }
            GL.ActiveTexture(TextureUnit.Texture0);
        }

        private void InitializeMaterialShader()
        {
            materialProgram = GL.CreateProgram();
            void Compile(ShaderType type, string source)
            {
                var shader = GL.CreateShader(type);
                try
                {
                    GL.ShaderSource(shader, source); GL.CompileShader(shader);
                    GL.GetShader(shader, ShaderParameter.CompileStatus, out var ok);
                    if (ok == 0) throw new InvalidOperationException(GL.GetShaderInfoLog(shader));
                    GL.AttachShader(materialProgram, shader);
                }
                finally { GL.DeleteShader(shader); }
            }
            Compile(ShaderType.VertexShader, MaterialVertexShader); Compile(ShaderType.FragmentShader, MaterialFragmentShader);
            GL.BindAttribLocation(materialProgram, 0, "vertexPosition"); GL.BindAttribLocation(materialProgram, 2, "vertexColor"); GL.BindAttribLocation(materialProgram, 1, "normalDirection"); GL.BindAttribLocation(materialProgram, 3, "vertexUV");
            GL.LinkProgram(materialProgram); GL.GetProgram(materialProgram, GetProgramParameterName.LinkStatus, out var linked);
            if (linked == 0) throw new InvalidOperationException(GL.GetProgramInfoLog(materialProgram));
            foreach (var name in new[] { "modelMatrix", "viewMatrix", "projMatrix", "displayMode", "baseColor", "shadowColor", "emissionColor", "rimColor", "specularColor", "specularStrength", "specularPower", "cutoff", "transparent", "premultiply", "unlit", "toon", "ucToon", "pgrMask", "normalScale", "normalPacking", "shadowThreshold", "shadowSmooth", "emissionStrength", "rimStrength", "rimPower", "metallic", "roughness" })
                materialUniforms[name] = GL.GetUniformLocation(materialProgram, name);
            foreach (var name in new[] { "mainTex", "normalTex", "maskTex", "emissionTex", "pbrTex", "rampTex" })
                textureUniforms[name] = (GL.GetUniformLocation(materialProgram, name), GL.GetUniformLocation(materialProgram, name + "Enabled"), GL.GetUniformLocation(materialProgram, name + "ST"));
        }

        private const string MaterialVertexShader = """
            #version 330 core
            in vec3 vertexPosition;
            in vec3 normalDirection;
            in vec2 vertexUV;
            in vec4 vertexColor;
            uniform mat4 modelMatrix, viewMatrix, projMatrix;
            out vec3 viewPosition, viewNormal;
            out vec2 uv;
            out vec4 vColor;
            void main() {
                mat4 mv = viewMatrix * modelMatrix;
                vec4 position = mv * vec4(vertexPosition, 1.0);
                gl_Position = projMatrix * position;
                viewPosition = position.xyz;
                viewNormal = transpose(inverse(mat3(mv))) * normalDirection;
                uv = vertexUV;
                vColor = vertexColor;
            }
            """;
        private const string MaterialFragmentShader = """
            #version 330 core
            in vec3 viewPosition, viewNormal;
            in vec2 uv;
            in vec4 vColor;
            out vec4 outputColor;
            uniform sampler2D mainTex, normalTex, maskTex, emissionTex, pbrTex, rampTex;
            uniform bool mainTexEnabled, normalTexEnabled, maskTexEnabled, emissionTexEnabled, pbrTexEnabled, rampTexEnabled;
            uniform vec4 mainTexST, normalTexST, maskTexST, emissionTexST, pbrTexST, rampTexST;
            uniform vec4 baseColor, shadowColor, emissionColor, rimColor, specularColor;
            uniform float cutoff, normalScale, shadowThreshold, shadowSmooth, emissionStrength, rimStrength, rimPower, metallic, roughness, specularStrength, specularPower;
            uniform bool transparent, premultiply, unlit, toon, ucToon, pgrMask;
            uniform int normalPacking, displayMode;
            vec2 texUV(vec4 st) { return uv * st.xy + st.zw; }
            void main() {
                vec3 n = normalize(viewNormal);
                if (!gl_FrontFacing) n = -n;
                vec3 light = normalize(vec3(0.4, 0.65, 0.7));
                float halfLambert = dot(n, light) * 0.5 + 0.5;
                vec4 albedo;
                if (ucToon) {
                    float row = floor(clamp(vColor.r, 0.0, 0.9999) * 16.0);
                    vec2 rampUV = vec2(clamp(halfLambert * 0.5, 0.0, 1.0), (row + 0.5) / 16.0);
                    vec3 ramp = rampTexEnabled ? texture(rampTex, rampUV).rgb : vec3(1.0);
                    vec3 base = ramp * baseColor.rgb;
                    if (mainTexEnabled) {
                        vec4 pattern = texture(mainTex, texUV(mainTexST));
                        albedo = vec4(mix(base, base * pattern.rgb, clamp(pattern.a, 0.0, 1.0)), baseColor.a);
                    } else albedo = vec4(base, baseColor.a);
                } else {
                    albedo = baseColor * (mainTexEnabled ? texture(mainTex, texUV(mainTexST)) : vec4(1.0));
                }
                if (cutoff >= 0.0 && albedo.a < cutoff) discard;
                if (normalTexEnabled) {
                    vec2 tuv = texUV(normalTexST);
                    vec3 dp1 = dFdx(viewPosition), dp2 = dFdy(viewPosition);
                    vec2 du1 = dFdx(tuv), du2 = dFdy(tuv);
                    float determinant = du1.x * du2.y - du1.y * du2.x;
                    if (abs(determinant) > 0.00000001) {
                        vec3 t = normalize((dp1 * du2.y - dp2 * du1.y) / determinant);
                        t = normalize(t - n * dot(n, t));
                        vec3 b = normalize(cross(n, t)) * sign(dot(cross(n, t), (-dp1 * du2.x + dp2 * du1.x) / determinant));
                        vec4 normalSample = texture(normalTex, tuv);
                        vec2 xy = vec2(normalPacking == 1 ? normalSample.a : normalSample.r, normalSample.g) * 2.0 - 1.0;
                        xy *= normalScale;
                        n = normalize(mat3(t, b, n) * vec3(xy, sqrt(max(0.0, 1.0 - dot(xy, xy)))));
                    }
                }
                vec4 mask = maskTexEnabled ? texture(maskTex, texUV(maskTexST)) : vec4(1.0, 0.0, 1.0, 1.0);
                // XCharacter's serialized _MaskTex description specifies R: specular range,
                // G: shadow, B: specular intensity/emission gradient, A: emission mask.
                float ao = maskTexEnabled ? mix(0.65, 1.0, pgrMask ? mask.g : mask.r) : 1.0;
                float band = smoothstep(shadowThreshold - max(shadowSmooth, 0.005), shadowThreshold + max(shadowSmooth, 0.005), halfLambert);
                vec3 lit = albedo.rgb * (toon ? mix(shadowColor.rgb, vec3(1.0), band) : vec3(0.55 + 0.45 * max(dot(n, light), 0.0))) * ao;
                vec4 pbr = pbrTexEnabled ? texture(pbrTex, texUV(pbrTexST)) : vec4(1.0);
                float metal = clamp(metallic * pbr.r, 0.0, 1.0);
                float rough = clamp(roughness * pbr.g, 0.05, 1.0);
                vec3 h = normalize(light + vec3(0.0, 0.0, 1.0));
                lit += mix(vec3(0.04), albedo.rgb, metal) * pow(max(dot(n, h), 0.0), mix(128.0, 4.0, rough)) * (1.0 - rough);
                if (pgrMask) lit += specularColor.rgb * specularStrength * mask.b * pow(max(dot(n, h), 0.0), max(1.0, specularPower * max(mask.r, 0.05)));
                lit += rimColor.rgb * rimStrength * pow(1.0 - abs(n.z), rimPower) * 0.25;
                vec3 emission = emissionColor.rgb;
                if (emissionTexEnabled) emission *= texture(emissionTex, texUV(emissionTexST)).rgb;
                else if (pgrMask && maskTexEnabled) emission *= mask.a;
                lit += emission * emissionStrength;
                if (unlit || displayMode == 1) lit = albedo.rgb;
                if (displayMode == 2) lit = n * 0.5 + 0.5;
                vec3 color = pow(max(lit, vec3(0.0)), vec3(1.0 / 2.2));
                float alpha = transparent ? clamp(albedo.a, 0.0, 1.0) : 1.0;
                outputColor = vec4(premultiply ? color * alpha : color, alpha);
            }
            """;
    }
}
