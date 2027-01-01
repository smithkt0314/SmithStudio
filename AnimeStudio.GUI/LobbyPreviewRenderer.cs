using System;
using System.Collections.Generic;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using V3 = OpenTK.Mathematics.Vector3;
using V4 = OpenTK.Mathematics.Vector4;
using P = AnimeStudio.GUI.OriginalPreviewRenderer.ProgramInfo;

namespace AnimeStudio.GUI
{
    // Bounded GPU targets, reused across frames. No readback or per-frame texture upload.
    internal sealed class LobbyPreviewRenderer : IDisposable
    {
        private sealed class Target : IDisposable
        {
            public int Fbo, Texture, Depth, Width, Height;
            public Target(int width, int height, bool depth = false)
            {
                Width = width; Height = height;
                Fbo = GL.GenFramebuffer(); Texture = GL.GenTexture();
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, Fbo);
                GL.BindTexture(TextureTarget.Texture2D, Texture);
                GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba16f,width,height,0,PixelFormat.Rgba,PixelType.Float,IntPtr.Zero);
                Parameters();
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,Texture,0);
                if (depth)
                {
                    Depth = GL.GenRenderbuffer(); GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,Depth);
                    GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.Depth24Stencil8,width,height);
                    GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthStencilAttachment,RenderbufferTarget.Renderbuffer,Depth);
                }
                Complete();
            }
            public void Bind() { GL.BindFramebuffer(FramebufferTarget.Framebuffer,Fbo); GL.Viewport(0,0,Width,Height); }
            public void Dispose() { GL.DeleteFramebuffer(Fbo); GL.DeleteTexture(Texture); if(Depth!=0)GL.DeleteRenderbuffer(Depth); }
        }
        private readonly PreviewEnvironment environment;
        private P uber;
        private P[] bloom;
        private int quadVao, quadBuffer, shadowFbo, shadowTexture, shadowProgram;
        private Target scene, combined;
        private readonly Target[] levels = new Target[4], scratch = new Target[4];
        private int lut;
        public Matrix4 ShadowMatrix { get; private set; }
        public int ShadowTexture => shadowTexture;
        public int TargetWidth => scene?.Width ?? 0;
        public int TargetHeight => scene?.Height ?? 0;
        public bool HasPost => uber != null;
        public LobbyPreviewRenderer(PreviewEnvironment environment)
        {
            this.environment = environment;
            try
            {
                if(environment?.Uber!=null)uber=OriginalPreviewRenderer.Compile(environment.Uber);
                bloom=new P[environment?.BloomPasses.Length??0];
                for(int i=0;i<bloom.Length;i++)bloom[i]=OriginalPreviewRenderer.Compile(environment.BloomPasses[i]);
                quadVao=GL.GenVertexArray();quadBuffer=GL.GenBuffer();
                GL.BindVertexArray(quadVao);GL.BindBuffer(BufferTarget.ArrayBuffer,quadBuffer);
                float[] data={-1,-1,0,0, 1,-1,1,0, -1,1,0,1, 1,1,1,1};
                GL.BufferData(BufferTarget.ArrayBuffer,data.Length*4,data,BufferUsageHint.StaticDraw);
                GL.VertexAttribPointer(0,2,VertexAttribPointerType.Float,false,16,0);GL.EnableVertexAttribArray(0);
                GL.VertexAttribPointer(3,2,VertexAttribPointerType.Float,false,16,8);GL.EnableVertexAttribArray(3);
                if(environment?.Lut is {} t)
                {
                    lut=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,lut);
                    // The original LUT samples gamma-coded values and performs its own conversion.
                    GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,t.Width,t.Height,0,PixelFormat.Bgra,PixelType.UnsignedByte,t.Pixels);
                    Parameters();
                }
                shadowProgram=DepthProgram();
                shadowFbo=GL.GenFramebuffer();shadowTexture=GL.GenTexture();
                GL.BindFramebuffer(FramebufferTarget.Framebuffer,shadowFbo);GL.BindTexture(TextureTarget.Texture2D,shadowTexture);
                GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.DepthComponent24,2048,2048,0,PixelFormat.DepthComponent,PixelType.Float,IntPtr.Zero);
                Parameters();
                GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,TextureTarget.Texture2D,shadowTexture,0);
                GL.DrawBuffer(DrawBufferMode.None);GL.ReadBuffer(ReadBufferMode.None);Complete();
            }
            catch { Dispose();throw; }
            finally { GL.BindFramebuffer(FramebufferTarget.Framebuffer,0);GL.BindVertexArray(0); }
        }
        private static void Parameters()
        {
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.ClampToEdge);
        }
        private static void Complete()
        {
            var status=GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
            if(status!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Lobby framebuffer: "+status);
        }
        private void Resize(int width,int height)
        {
            // Cap pixel count for large/high-DPI windows, preserving aspect ratio.
            var scale=Math.Min(1.0,2048.0/Math.Max(width,height));
            width=Math.Max(1,(int)(width*scale));height=Math.Max(1,(int)(height*scale));
            if(scene?.Width==width && scene.Height==height)return;
            ReleaseTargets();scene=new Target(width,height,true);
            for(int i=0;i<4;i++)
            {
                var w=Math.Max(1,width>>(i+2));var h=Math.Max(1,height>>(i+2));
                levels[i]=new Target(w,h);scratch[i]=new Target(w,h);
            }
            combined=new Target(Math.Max(1,width/4),Math.Max(1,height/4));
        }
        public void BeginScene(int width,int height,V4 background)
        {
            Resize(width,height);scene.Bind();GL.Disable(EnableCap.FramebufferSrgb);
            GL.DepthMask(true);GL.ClearColor(background.X,background.Y,background.Z,0);
            GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit|ClearBufferMask.StencilBufferBit);
            GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);
        }
        public void BeginShadow(V3[] positions,V3 light,float bias)
        {
            var min=new V3(float.PositiveInfinity);var max=new V3(float.NegativeInfinity);
            foreach(var p in positions){var unity=new V3(-p.X,p.Y,p.Z);min=V3.ComponentMin(min,unity);max=V3.ComponentMax(max,unity);}
            var center=(min+max)/2;var radius=Math.Max(.01f,(max-min).Length*.55f);
            var up=Math.Abs(V3.Dot(light,V3.UnitY))>.98f?V3.UnitZ:V3.UnitY;
            var view=Matrix4.LookAt(center+light*radius*2,center,up);
            var proj=Matrix4.CreateOrthographic(radius*2,radius*2,.01f,radius*4);
            var vp=view*proj;var cpu=Matrix4.CreateScale(-1,1,1)*vp;
            ShadowMatrix=vp*Matrix4.CreateScale(.5f)*Matrix4.CreateTranslation(.5f,.5f,.5f-Math.Clamp(bias/radius,0,.01f));
            GL.BindFramebuffer(FramebufferTarget.Framebuffer,shadowFbo);GL.Viewport(0,0,2048,2048);
            GL.Disable(EnableCap.FramebufferSrgb);GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.CullFace);
            GL.Enable(EnableCap.DepthTest);GL.DepthMask(true);GL.ClearDepth(1);GL.Clear(ClearBufferMask.DepthBufferBit);
            GL.UseProgram(shadowProgram);GL.UniformMatrix4(GL.GetUniformLocation(shadowProgram,"mvp"),false,ref cpu);
            GL.Uniform1(GL.GetUniformLocation(shadowProgram,"mainTex"),0);
        }
        public void DrawShadow(PreviewMaterial material,int albedo,int start,int count)
        {
            if(material.Transparent)return;
            GL.ActiveTexture(TextureUnit.Texture0);GL.BindSampler(0,0);GL.BindTexture(TextureTarget.Texture2D,albedo);
            GL.Uniform1(GL.GetUniformLocation(shadowProgram,"cutoff"),albedo==0?-1:material.Cutoff);
            var st=material.Main;GL.Uniform4(GL.GetUniformLocation(shadowProgram,"st"),st?.Scale.X??1,st?.Scale.Y??1,st?.Offset.X??0,st?.Offset.Y??0);
            GL.DrawElements(PrimitiveType.Triangles,count,DrawElementsType.UnsignedInt,(IntPtr)(start*4));
        }
        private static int DepthProgram()
        {
            var source=new OriginalPreviewShader { Source="""
                #ifdef VERTEX
                uniform mat4 mvp; in vec3 in_POSITION0; in vec2 in_TEXCOORD0; out vec2 uv;
                void main(){ gl_Position=mvp*vec4(in_POSITION0,1);uv=in_TEXCOORD0; }
                #endif
                #ifdef FRAGMENT
                uniform sampler2D mainTex; uniform float cutoff; uniform vec4 st; in vec2 uv;
                void main(){if(cutoff>=0 && texture(mainTex,uv*st.xy+st.zw).a<cutoff)discard;}
                #endif
                """ };
            return OriginalPreviewRenderer.Compile(source).Handle;
        }
        private void Pass(P program,int source,int sourceWidth,int sourceHeight)
        {
            GL.UseProgram(program.Handle);GL.BindVertexArray(quadVao);
            OriginalPreviewRenderer.Matrix(program,"hlslcc_mtx4x4unity_ObjectToWorld",Matrix4.Identity);
            OriginalPreviewRenderer.Matrix(program,"hlslcc_mtx4x4unity_MatrixVP",Matrix4.Identity);
            OriginalPreviewRenderer.Vector(program,"_MainTex_TexelSize",new(1f/sourceWidth,1f/sourceHeight,sourceWidth,sourceHeight));
            OriginalPreviewRenderer.Vector(program,"_TexelSize",new(1f/sourceWidth,1f/sourceHeight,sourceWidth,sourceHeight));
            OriginalPreviewRenderer.Vector(program,"_MainTex_ST",new(1,1,0,0));
            Texture(program,"_MainTex",0,source);
        }
        private static void Texture(P program,string name,int unit,int handle)
        {
            if(!program.Uniforms.TryGetValue(name,out var u))return;
            GL.ActiveTexture(TextureUnit.Texture0+unit);GL.BindSampler(unit,0);GL.BindTexture(TextureTarget.Texture2D,handle);GL.Uniform1(u.Location,unit);
        }
        private static void Draw() => GL.DrawArrays(PrimitiveType.TriangleStrip,0,4);
        public void Present(int target,int width,int height,bool post)
        {
            GL.Disable(EnableCap.DepthTest);GL.Disable(EnableCap.CullFace);GL.Disable(EnableCap.Blend);GL.DepthMask(false);
            GL.PolygonMode(MaterialFace.FrontAndBack,PolygonMode.Fill);GL.Disable(EnableCap.FramebufferSrgb);
            if(post && uber!=null)
            {
                if(environment.Bloom && bloom.Length>=7)
                {
                    scratch[0].Bind();Pass(bloom[0],scene.Texture,scene.Width,scene.Height);Draw();
                    levels[0].Bind();Pass(bloom[1],scratch[0].Texture,scratch[0].Width,scratch[0].Height);
                    OriginalPreviewRenderer.Vector(bloom[1],"_FilterThreshold",new(environment.FilterThreshold));
                    OriginalPreviewRenderer.Vector(bloom[1],"_FilterScaler",new(environment.FilterScaler));Draw();
                    for(int i=0;i<4;i++)
                    {
                        if(i>0){levels[i].Bind();Pass(bloom[0],levels[i-1].Texture,levels[i-1].Width,levels[i-1].Height);Draw();}
                        var blur=bloom[Math.Min(3+i,5)];
                        scratch[i].Bind();Pass(blur,levels[i].Texture,levels[i].Width,levels[i].Height);
                        OriginalPreviewRenderer.Vector(blur,"_BlurDir",new(1f/levels[i].Width,0,0,0));Draw();
                        levels[i].Bind();Pass(blur,scratch[i].Texture,scratch[i].Width,scratch[i].Height);
                        OriginalPreviewRenderer.Vector(blur,"_BlurDir",new(0,1f/levels[i].Height,0,0));Draw();
                    }
                    combined.Bind();Pass(bloom[6],levels[0].Texture,levels[0].Width,levels[0].Height);
                    for(int i=0;i<4;i++)Texture(bloom[6],"_BloomTex"+i,i,levels[i].Texture);
                    var c=environment.BloomCombine;OriginalPreviewRenderer.Vector(bloom[6],"_BloomCombineCoeff",new(c.X,c.Y,c.Z,c.W));Draw();
                }
                GL.BindFramebuffer(FramebufferTarget.Framebuffer,target);GL.Viewport(0,0,width,height);
                GL.Enable(EnableCap.FramebufferSrgb);
                Pass(uber,scene.Texture,scene.Width,scene.Height);
                Texture(uber,"_BloomTex",1,combined.Texture);Texture(uber,"_UserLut",2,lut);
                OriginalPreviewRenderer.Vector(uber,"_FinalBlendFactor",new(environment.Blend.X,environment.Blend.Y,0,0));
                OriginalPreviewRenderer.Vector(uber,"_Exposure",new(environment.Exposure));OriginalPreviewRenderer.Vector(uber,"_Contrast",new(environment.Contrast));
                var f=environment.FxaaConsole;OriginalPreviewRenderer.Vector(uber,"_ConsoleSettings",new(f.X,f.Y,f.Z,f.W));
                if(environment.Lut is {} t)OriginalPreviewRenderer.Vector(uber,"_UserLut_Params",new(1f/t.Width,1f/t.Height,t.Height-1,environment.LutContribution));
                Draw();GL.Disable(EnableCap.FramebufferSrgb);
            }
            else
            {
                // Convert the linear HDR scene to the destination's sRGB encoding.
                GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,scene.Fbo);
                GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,target);GL.Enable(EnableCap.FramebufferSrgb);
                GL.BlitFramebuffer(0,0,scene.Width,scene.Height,0,0,width,height,ClearBufferMask.ColorBufferBit,BlitFramebufferFilter.Linear);
                GL.Disable(EnableCap.FramebufferSrgb);GL.BindFramebuffer(FramebufferTarget.Framebuffer,target);
            }
            GL.DepthMask(true);
            for(int i=0;i<4;i++){GL.ActiveTexture(TextureUnit.Texture0+i);GL.BindTexture(TextureTarget.Texture2D,0);}
            GL.ActiveTexture(TextureUnit.Texture0);GL.BindVertexArray(0);
        }
        private void ReleaseTargets()
        {
            scene?.Dispose();combined?.Dispose();scene=combined=null;
            for(int i=0;i<4;i++){levels[i]?.Dispose();scratch[i]?.Dispose();levels[i]=scratch[i]=null;}
        }
        public void Dispose()
        {
            ReleaseTargets();
            if(uber!=null)GL.DeleteProgram(uber.Handle);uber=null;
            foreach(var p in bloom??Array.Empty<P>())if(p!=null)GL.DeleteProgram(p.Handle);bloom=Array.Empty<P>();
            GL.DeleteTexture(lut);GL.DeleteTexture(shadowTexture);GL.DeleteFramebuffer(shadowFbo);GL.DeleteProgram(shadowProgram);
            GL.DeleteVertexArray(quadVao);GL.DeleteBuffer(quadBuffer);
            lut=shadowTexture=shadowFbo=shadowProgram=quadVao=quadBuffer=0;
        }
    }
}
