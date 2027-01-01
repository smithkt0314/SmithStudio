using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Linq;
using TKVector3 = OpenTK.Mathematics.Vector3;
using TKVector4 = OpenTK.Mathematics.Vector4;

namespace AnimeStudio.GUI
{
    // Also used by the offscreen real-data checks. It executes the extracted shader;
    // only scene inputs (lights, absent shadow maps, environment) belong to the viewer.
    internal sealed class OriginalPreviewRenderer : IDisposable
    {
        internal sealed class ProgramInfo
        {
            public int Handle;
            public readonly Dictionary<string, UniformInfo> Uniforms = new(StringComparer.Ordinal);
        }
        internal sealed record UniformInfo(int Location, ActiveUniformType Type, int Count);
        internal sealed record ValueBinding(UniformInfo Uniform, TKVector4 Value);
        internal sealed record TextureBinding(int Location, int Unit, int Handle, TextureTarget Target, string Name, bool Comparison);
        internal sealed class Binding
        {
            public ProgramInfo Program;
            public ValueBinding[] Values;
            public TextureBinding[] Textures;
            public string[] MissingTextures;
        }

        private readonly Dictionary<string, ProgramInfo> programs = new(StringComparer.Ordinal);
        private readonly Dictionary<(TextureTarget, string), int> defaults = new();
        private int usedTextureUnits;
        private int comparisonSampler;
        public PreviewLighting Lighting { get; set; }
        public int ShadowTexture { get; set; }
        public int EnvironmentCubemap { get; set; }
        public bool CameraAtViewOrigin { get; set; }
        public Matrix4 ShadowMatrix { get; set; }
        public TKVector3 LightDirection { get; private set; }
        public int ProgramCount => programs.Count;

        public Binding Prepare(PreviewMaterial material, Func<PreviewTexture, bool, int> upload)
        {
            var original = material.OriginalShader;
            if (original == null) return null;
            if (!programs.TryGetValue(original.Hash, out var program))
            {
                program = Compile(original);
                programs.Add(original.Hash, program);
            }
            var values = new List<ValueBinding>();
            var textures = new List<TextureBinding>();
            var missing = new List<string>();
            foreach (var (name, uniform) in program.Uniforms)
            {
                if (uniform.Type is ActiveUniformType.Sampler2D or ActiveUniformType.Sampler2DShadow or ActiveUniformType.SamplerCube)
                {
                    var target = uniform.Type == ActiveUniformType.SamplerCube ? TextureTarget.TextureCubeMap : TextureTarget.Texture2D;
                    int handle;
                    if (uniform.Type == ActiveUniformType.Sampler2D && material.SourceTextures.TryGetValue(name, out var slot))
                        handle = upload(slot.Texture, slot.Texture.Srgb);
                    else
                    {
                        var fallback = original.TextureDefaults.GetValueOrDefault(name, "white");
                        if (uniform.Type == ActiveUniformType.Sampler2DShadow || name.Contains("Shadow", StringComparison.OrdinalIgnoreCase)) fallback = "depth";
                        if (target == TextureTarget.TextureCubeMap) fallback = "environment";
                        handle = DefaultTexture(target, fallback);
                        // Scene render targets are intentionally supplied by the preview.
                        if (!name.Contains("Shadow", StringComparison.OrdinalIgnoreCase)) missing.Add(name + "=" + fallback);
                    }
                    textures.Add(new(uniform.Location, textures.Count, handle, target, name, uniform.Type == ActiveUniformType.Sampler2DShadow));
                    continue;
                }
                if (material.SourceFloats.TryGetValue(name, out var f)) values.Add(new(uniform, new(f)));
                else if (material.SourceColors.TryGetValue(name, out var c)) values.Add(new(uniform, new(c.R, c.G, c.B, c.A)));
                else if (name.EndsWith("_ST", StringComparison.Ordinal))
                {
                    material.SourceTextures.TryGetValue(name[..^3], out var slot);
                    values.Add(new(uniform, new(slot?.Scale.X ?? 1, slot?.Scale.Y ?? 1, slot?.Offset.X ?? 0, slot?.Offset.Y ?? 0)));
                }
            }
            GL.GetInteger(GetPName.MaxTextureImageUnits, out var maxUnits);
            if (textures.Count > maxUnits) throw new NotSupportedException("Original shader exceeds this GPU's texture unit limit.");
            usedTextureUnits = Math.Max(usedTextureUnits, textures.Count);
            return new() { Program = program, Values = values.ToArray(), Textures = textures.ToArray(), MissingTextures = missing.ToArray() };
        }

        public void Bind(Binding binding, Matrix4 model, Matrix4 view, Matrix4 projection, float lightIntensity, float seconds)
        {
            var program = binding.Program;
            GL.UseProgram(program.Handle);
            foreach (var value in binding.Values) Set(value.Uniform, value.Value);
            foreach (var texture in binding.Textures)
            {
                GL.ActiveTexture(TextureUnit.Texture0 + texture.Unit);
                var shadow = ShadowTexture != 0 && texture.Name.Contains("CameraForwardShadowMap", StringComparison.Ordinal);
                var reflection = texture.Target == TextureTarget.TextureCubeMap && EnvironmentCubemap != 0;
                GL.BindTexture(texture.Target, shadow ? ShadowTexture : reflection ? EnvironmentCubemap : texture.Handle);
                if (shadow && texture.Comparison)
                {
                    if (comparisonSampler == 0)
                    {
                        comparisonSampler = GL.GenSampler();
                        GL.SamplerParameter(comparisonSampler, SamplerParameterName.TextureCompareMode, (int)TextureCompareMode.CompareRefToTexture);
                        GL.SamplerParameter(comparisonSampler, SamplerParameterName.TextureCompareFunc, (int)DepthFunction.Lequal);
                        GL.SamplerParameter(comparisonSampler, SamplerParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                        GL.SamplerParameter(comparisonSampler, SamplerParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                        GL.SamplerParameter(comparisonSampler, SamplerParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
                        GL.SamplerParameter(comparisonSampler, SamplerParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
                    }
                    GL.BindSampler(texture.Unit, comparisonSampler);
                }
                else GL.BindSampler(texture.Unit, 0);
                GL.Uniform1(texture.Location, texture.Unit);
            }
            // Imported geometry mirrors Unity X. Restore Unity world coordinates for the
            // original lighting/TBN code, and cancel the mirror only in the camera matrix.
            var mirror = Matrix4.CreateScale(-1, 1, 1);
            var worldView = mirror * model * view;
            var vp = worldView * projection;
            Matrix(program, "hlslcc_mtx4x4unity_ObjectToWorld", mirror);
            Matrix(program, "hlslcc_mtx4x4unity_WorldToObject", mirror);
            Matrix(program, "hlslcc_mtx4x4unity_MatrixVP", vp);
            Matrix(program, "hlslcc_mtx4x4unity_MatrixV", worldView);
            Matrix(program, "hlslcc_mtx4x4_XCubemapRot", Matrix4.Identity);
            var camera = TKVector3.TransformPosition(CameraAtViewOrigin ? TKVector3.Zero : new(0, 0, -5), worldView.Inverted());
            Vector(program, "_WorldSpaceCameraPos", new(camera, 1));
            var light = GetLightDirection(model, view);
            LightDirection = light;
            Vector(program, "_XGlobalCharacterLightDir", new(light, 0));
            Vector(program, "_GlobalRimLightDir", new(light, 0));
            Vector(program, "_XGlobalCharacterLightColor", new(lightIntensity, lightIntensity, lightIntensity, 1));
            Vector(program, "_XGlobalCharacterAmbientColor", TKVector4.One);
            Vector(program, "_XGlobalCharSpecularColor", TKVector4.One);
            Vector(program, "_XGlobalCharacterNoShadowColor", TKVector4.One);
            Vector(program, "_XGlobalCharacterOneShadowColor", new(.65f, .68f, .75f, 1));
            Vector(program, "_XGlobalCharacterTwoShadowColor", new(.4f, .43f, .5f, 1));
            Vector(program, "_XGlobalCharacterSkinNoShadowColor", TKVector4.One);
            Vector(program, "_XGlobalCharacterSkinOneShadowColor", new(.85f, .73f, .7f, 1));
            Vector(program, "_XGlobalCharacterSkinTwoShadowColor", new(.65f, .5f, .48f, 1));
            Vector(program, "_XGlobalCharacterRimColor", TKVector4.One);
            Vector(program, "_XGlobalCharacterSkinRimColor", TKVector4.One);
            Vector(program, "_XGlobalCharacterShadowIntensity", TKVector4.One);
            Vector(program, "_XGlobalCharacterSkinShadowIntensity", TKVector4.One);
            Vector(program, "SHADEROPTIONS_CAMERA_RELATIVE_RENDERING", TKVector4.Zero);
            Vector(program, "_XActiveLightCount", TKVector4.Zero);
            Vector(program, "_CameraForwardShadowEnable", TKVector4.Zero);
            Vector(program, "_CharacterColorGrading_Enabled", TKVector4.Zero);
            Vector(program, "_MainLightShadowParams", TKVector4.Zero);
            Vector(program, "_CharDistanceFogIntensity", TKVector4.Zero);
            Vector(program, "_LinearFogParams", TKVector4.Zero);
            Vector(program, "_XPostBloom", TKVector4.Zero);
            Vector(program, "_Time", new(seconds / 20, seconds, seconds * 2, seconds * 3));
            Vector(program, "_SinTime", new(MathF.Sin(seconds / 8), MathF.Sin(seconds / 4), MathF.Sin(seconds / 2), MathF.Sin(seconds)));
            Vector(program, "_CosTime", new(MathF.Cos(seconds / 8), MathF.Cos(seconds / 4), MathF.Cos(seconds / 2), MathF.Cos(seconds)));
            if (Lighting != null)
            {
                foreach (var (name, color) in Lighting.Colors) Vector(program, name, new(color.R,color.G,color.B,color.A));
                foreach (var (name, f) in Lighting.Floats) Vector(program, name, new(f));
                var globals = Lighting.Floats;
                var elevation = globals.GetValueOrDefault("_XGlobalLightDirVertical", .25f) * MathF.PI;
                var azimuth = globals.GetValueOrDefault("_XGlobalLightDirHorizontal", .5f) * MathF.Tau;
                Vector(program, "_XGlobalLightDir", new(-MathF.Sin(azimuth)*MathF.Cos(elevation),MathF.Sin(elevation),-MathF.Cos(azimuth)*MathF.Cos(elevation),0));
                void SceneColor(string name, string intensity, float alpha = -1)
                {
                    if (!Lighting.Colors.TryGetValue(name, out var color)) return;
                    var strength = globals.GetValueOrDefault(intensity, 1);
                    Vector(program,name,new(color.R*strength,color.G*strength,color.B*strength,alpha<0?color.A:alpha));
                }
                SceneColor("_XGlobalLightColor", "_XGlobalLightIntensity");
                SceneColor("_XGlobalAmbientColor", "_XGlobalAmbientIntensity",globals.GetValueOrDefault("_XGlobalAmbientBlend"));
                SceneColor("_XGlobalSpecularColor", "_XGlobalSpecularIntensity");
                // Empty serialized fog ranges are common in lobby presets. Passing the
                // enabled scalar alone makes the shader replace the entire scene with black.
                var fogStart=globals.GetValueOrDefault("_FogStartDistance");var fogEnd=globals.GetValueOrDefault("_FogEndDistance");
                if(globals.GetValueOrDefault("_Fog")>.5f && fogEnd>fogStart+.001f)
                {
                    Vector(program,"_SceneLinearFogParams",new(-1/(fogEnd-fogStart),fogEnd/(fogEnd-fogStart),0,0));
                    if(Lighting.Colors.TryGetValue("_FogFarColor",out var fog))Vector(program,"_SceneLinearFogColor",new(fog.R,fog.G,fog.B,fog.A));
                }
                else Vector(program,"_DistanceFogIntensity",TKVector4.Zero);
                Vector(program,"_SceneLinearHeightFogIntensity",TKVector4.Zero);
                // The serialized field is a yaw angle; the shader uniform with
                // the same name is a direction vector, calculated above.
                Vector(program, "_XGlobalCharacterLightDir", new(light, 0));
                Vector(program, "_GlobalRimLightDir", new(light, 0));
                if (Lighting.Colors.TryGetValue("_XGlobalCharacterLightColor", out var c))
                    Vector(program, "_XGlobalCharacterLightColor", new(c.R * Lighting.Intensity * lightIntensity, c.G * Lighting.Intensity * lightIntensity, c.B * Lighting.Intensity * lightIntensity, c.A));
                if (Lighting.Colors.TryGetValue("_XGlobalCharSpecularColor", out var spec))
                {
                    var strength = Lighting.Floats.GetValueOrDefault("_XGlobalCharSpecularIntensity", 1);
                    Vector(program,"_XGlobalCharSpecularColor",new(spec.R*strength,spec.G*strength,spec.B*strength,spec.A));
                }
            }
            if (ShadowTexture != 0)
            {
                Vector(program, "_CameraForwardShadowEnable", TKVector4.One);
                Vector(program, "_CharacterColorGrading_CameraForwardShadowStrength", TKVector4.Zero);
                Matrix(program, "hlslcc_mtx4x4_CameraForwardShadowMatrix", ShadowMatrix);
            }
        }

        public void Unbind()
        {
            for (int i = 0; i < usedTextureUnits; i++)
            {
                GL.ActiveTexture(TextureUnit.Texture0 + i);
                GL.BindTexture(TextureTarget.Texture2D, 0); GL.BindTexture(TextureTarget.TextureCubeMap, 0);
                GL.BindSampler(i, 0);
            }
            GL.ActiveTexture(TextureUnit.Texture0);
        }

        public TKVector3 GetLightDirection(Matrix4 model, Matrix4 view)
        {
            var worldView = Matrix4.CreateScale(-1,1,1) * model * view;
            if (Lighting == null) return TKVector3.TransformNormal(new TKVector3(-.35f,.65f,-.7f).Normalized(),worldView.Inverted()).Normalized();
            var yaw = MathHelper.DegreesToRadians(Lighting.Yaw); var pitch = MathHelper.DegreesToRadians(Lighting.Pitch);
            var light = new TKVector3(MathF.Sin(yaw)*MathF.Cos(pitch),MathF.Sin(pitch),MathF.Cos(yaw)*MathF.Cos(pitch));
            return Lighting.FixedDirection ? light : TKVector3.TransformNormal(light,worldView.Inverted()).Normalized();
        }

        private static void Set(UniformInfo uniform, TKVector4 value)
        {
            switch (uniform.Type)
            {
                case ActiveUniformType.Float: GL.Uniform1(uniform.Location, value.X); break;
                case ActiveUniformType.Int: case ActiveUniformType.Bool: GL.Uniform1(uniform.Location, (int)value.X); break;
                case ActiveUniformType.FloatVec2: GL.Uniform2(uniform.Location, value.X, value.Y); break;
                case ActiveUniformType.FloatVec3: GL.Uniform3(uniform.Location, value.X, value.Y, value.Z); break;
                case ActiveUniformType.FloatVec4: GL.Uniform4(uniform.Location, value); break;
            }
        }
        internal static void Vector(ProgramInfo program, string name, TKVector4 value)
        { if (program.Uniforms.TryGetValue(name, out var uniform)) Set(uniform, value); }
        internal static void Matrix(ProgramInfo program, string name, Matrix4 value)
        {
            if (!program.Uniforms.TryGetValue(name, out var uniform)) return;
            GL.Uniform4(uniform.Location, value.Row0); GL.Uniform4(uniform.Location + 1, value.Row1);
            GL.Uniform4(uniform.Location + 2, value.Row2); GL.Uniform4(uniform.Location + 3, value.Row3);
        }

        internal static ProgramInfo Compile(OriginalPreviewShader source)
        {
            var program = GL.CreateProgram();
            try
            {
                void Stage(ShaderType type, bool vertex)
                {
                    var shader = GL.CreateShader(type);
                    try
                    {
                        GL.ShaderSource(shader, source.StageSource(vertex)); GL.CompileShader(shader);
                        GL.GetShader(shader, ShaderParameter.CompileStatus, out var compiled);
                        if (compiled == 0) throw new InvalidOperationException(type + ": " + GL.GetShaderInfoLog(shader));
                        GL.AttachShader(program, shader);
                    }
                    finally { GL.DeleteShader(shader); }
                }
                Stage(ShaderType.VertexShader, true); Stage(ShaderType.FragmentShader, false);
                GL.BindAttribLocation(program, 0, "in_POSITION0"); GL.BindAttribLocation(program, 1, "in_NORMAL0");
                GL.BindAttribLocation(program, 2, "in_COLOR0"); GL.BindAttribLocation(program, 3, "in_TEXCOORD0");
                GL.BindAttribLocation(program, 4, "in_TANGENT0");
                for (int uv = 1; uv < 8; uv++) GL.BindAttribLocation(program, 4 + uv, "in_TEXCOORD" + uv);
                GL.LinkProgram(program); GL.GetProgram(program, GetProgramParameterName.LinkStatus, out var linked);
                if (linked == 0) throw new InvalidOperationException(GL.GetProgramInfoLog(program));
                var result = new ProgramInfo { Handle = program };
                GL.GetProgram(program, GetProgramParameterName.ActiveUniforms, out var count);
                for (int i = 0; i < count; i++)
                {
                    var name = GL.GetActiveUniform(program, i, out var size, out var type);
                    var location = GL.GetUniformLocation(program, name);
                    if (name.EndsWith("[0]", StringComparison.Ordinal)) name = name[..^3];
                    if (location >= 0) result.Uniforms[name] = new(location, type, size);
                }
                return result;
            }
            catch { GL.DeleteProgram(program); throw; }
        }

        private int DefaultTexture(TextureTarget target, string name)
        {
            if (defaults.TryGetValue((target, name), out var known)) return known;
            var handle = GL.GenTexture();
            GL.BindTexture(target, handle);
            if (name == "depth")
            {
                GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.DepthComponent32f, 1, 1, 0, PixelFormat.DepthComponent, PixelType.Float, new[] { 1f });
                GL.TexParameter(target, TextureParameterName.TextureCompareMode, (int)TextureCompareMode.CompareRefToTexture);
                GL.TexParameter(target, TextureParameterName.TextureCompareFunc, (int)DepthFunction.Lequal);
            }
            else
            {
                byte[] pixel = name switch { "black" => new byte[] { 0, 0, 0, 255 }, "gray" or "grey" => new byte[] { 128, 128, 128, 255 },
                    "bump" => new byte[] { 128, 128, 255, 255 }, "environment" => new byte[] { 46, 46, 46, 255 }, _ => new byte[] { 255, 255, 255, 255 } };
                if (target == TextureTarget.TextureCubeMap)
                    for (int face = 0; face < 6; face++) GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX + face, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
                else GL.TexImage2D(target, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
            }
            GL.TexParameter(target, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(target, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(target, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(target, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            defaults.Add((target, name), handle);
            return handle;
        }

        public void Dispose()
        {
            foreach (var program in programs.Values) GL.DeleteProgram(program.Handle);
            foreach (var texture in defaults.Values) GL.DeleteTexture(texture);
            if (comparisonSampler != 0) GL.DeleteSampler(comparisonSampler);
            comparisonSampler = 0; Lighting = null; ShadowTexture = EnvironmentCubemap = 0;
            programs.Clear(); defaults.Clear(); usedTextureUnits = 0;
        }
    }
}
