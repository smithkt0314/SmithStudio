using OpenTK.Graphics.OpenGL;
using System;
using System.Collections.Generic;

namespace AnimeStudio.GUI
{
    internal sealed class SpinePreviewRenderer : IDisposable
    {
        private int program, vao, buffer, capacity, centerLocation, scaleLocation, pmaLocation;
        private readonly Dictionary<PreviewTexture, int> textures = new();
        private const string Vertex = """
            #version 330 core
            layout(location=0) in vec2 position;
            layout(location=1) in vec2 uv;
            layout(location=2) in vec4 light;
            layout(location=3) in vec3 dark;
            uniform vec2 center;
            uniform vec2 scale;
            out vec2 texCoord;
            out vec4 lightColor;
            out vec3 darkColor;
            void main() {
                gl_Position=vec4((position-center)*scale,0,1);
                texCoord=vec2(uv.x,1.0-uv.y);
                lightColor=light; darkColor=dark;
            }
            """;
        private const string Fragment = """
            #version 330 core
            uniform sampler2D image;
            uniform bool pma;
            in vec2 texCoord;
            in vec4 lightColor;
            in vec3 darkColor;
            out vec4 outputColor;
            void main() {
                vec4 t=texture(image,texCoord);
                vec3 rgb=t.rgb*lightColor.rgb+((pma?t.a:1.0)-t.rgb)*darkColor;
                outputColor=vec4(rgb*lightColor.a*(pma?1.0:t.a),t.a*lightColor.a);
            }
            """;

        public SpinePreviewRenderer(SpinePreviewAsset asset)
        {
            try
            {
                int vertex = 0, fragment = 0;
                try
                {
                    vertex = Compile(ShaderType.VertexShader, Vertex); fragment = Compile(ShaderType.FragmentShader, Fragment);
                    program = GL.CreateProgram(); GL.AttachShader(program, vertex); GL.AttachShader(program, fragment); GL.LinkProgram(program);
                    GL.GetProgram(program, GetProgramParameterName.LinkStatus, out var success);
                    if (success == 0) throw new InvalidOperationException(GL.GetProgramInfoLog(program));
                }
                finally { if (vertex != 0) GL.DeleteShader(vertex); if (fragment != 0) GL.DeleteShader(fragment); }
                centerLocation = GL.GetUniformLocation(program, "center"); scaleLocation = GL.GetUniformLocation(program, "scale");
                pmaLocation = GL.GetUniformLocation(program, "pma");
                GL.UseProgram(program); GL.Uniform1(GL.GetUniformLocation(program, "image"), 0);
                vao = GL.GenVertexArray(); buffer = GL.GenBuffer(); GL.BindVertexArray(vao); GL.BindBuffer(BufferTarget.ArrayBuffer, buffer);
                foreach (var (location, count, offset) in new[] { (0, 2, 0), (1, 2, 2), (2, 4, 4), (3, 3, 8) })
                {
                    GL.EnableVertexAttribArray(location);
                    GL.VertexAttribPointer(location, count, VertexAttribPointerType.Float, false, SpinePreviewPlayer.Stride * sizeof(float), offset * sizeof(float));
                }
                foreach (var page in asset.Pages)
                {
                    var texture = page.Texture;
                    if (textures.ContainsKey(texture)) continue;
                    var handle = GL.GenTexture(); textures.Add(texture, handle);
                    GL.BindTexture(TextureTarget.Texture2D, handle);
                    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, texture.Width, texture.Height, 0,
                        PixelFormat.Bgra, PixelType.UnsignedByte, texture.Pixels);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
                    GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
                }
                // Upload before releasing CPU pixels; model/animation changes reuse GPU pages.
                foreach (var texture in textures.Keys) texture.Pixels = null;
            }
            catch { Dispose(); throw; }
        }
        private static int Compile(ShaderType type, string source)
        {
            var handle = GL.CreateShader(type);
            GL.ShaderSource(handle, source); GL.CompileShader(handle); GL.GetShader(handle, ShaderParameter.CompileStatus, out var success);
            if (success != 0) return handle;
            var error = GL.GetShaderInfoLog(handle); GL.DeleteShader(handle); throw new InvalidOperationException(error);
        }
        public void Draw(SpinePreviewPlayer player, int width, int height, float centerX, float centerY, float pixelsPerUnit)
        {
            GL.Viewport(0, 0, width, height); GL.Disable(EnableCap.DepthTest); GL.Disable(EnableCap.CullFace);
            GL.Disable(EnableCap.ScissorTest); GL.Disable(EnableCap.FramebufferSrgb);
            GL.ClearColor(.18f, .20f, .23f, 1); GL.Clear(ClearBufferMask.ColorBufferBit);
            GL.UseProgram(program); GL.Uniform2(centerLocation, centerX, centerY);
            GL.Uniform2(scaleLocation, 2 * pixelsPerUnit / Math.Max(1, width), 2 * pixelsPerUnit / Math.Max(1, height));
            GL.BindVertexArray(vao); GL.BindBuffer(BufferTarget.ArrayBuffer, buffer);
            var size = player.VertexCount * SpinePreviewPlayer.Stride * sizeof(float);
            if (size > capacity)
            {
                capacity = Math.Max(size, Math.Max(16384, capacity * 2));
                GL.BufferData(BufferTarget.ArrayBuffer, capacity, IntPtr.Zero, BufferUsageHint.DynamicDraw);
            }
            if (size > 0) GL.BufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, size, player.Vertices);
            GL.Enable(EnableCap.Blend); GL.BlendEquation(BlendEquationMode.FuncAdd); GL.ActiveTexture(TextureUnit.Texture0);
            foreach (var batch in player.Batches)
            {
                GL.BindTexture(TextureTarget.Texture2D, textures[batch.Page.Texture]);
                GL.Uniform1(pmaLocation, batch.Page.PremultipliedAlpha ? 1 : 0);
                var source = BlendingFactor.One;
                var destination = BlendingFactor.OneMinusSrcAlpha;
                switch (batch.Blend)
                {
                    case Spine.BlendMode.Additive: destination = BlendingFactor.One; break;
                    case Spine.BlendMode.Multiply: source = BlendingFactor.DstColor; break;
                    case Spine.BlendMode.Screen: destination = BlendingFactor.OneMinusSrcColor; break;
                }
                GL.BlendFunc(source, destination);
                GL.DrawArrays(PrimitiveType.Triangles, batch.FirstVertex, batch.VertexCount);
            }
            GL.Disable(EnableCap.Blend); GL.BindVertexArray(0);
        }
        public void Dispose()
        {
            foreach (var handle in textures.Values) GL.DeleteTexture(handle);
            textures.Clear();
            if (buffer != 0) GL.DeleteBuffer(buffer); if (vao != 0) GL.DeleteVertexArray(vao); if (program != 0) GL.DeleteProgram(program);
            buffer = vao = program = 0;
        }
    }
}
