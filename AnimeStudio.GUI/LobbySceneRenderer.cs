using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using V3 = OpenTK.Mathematics.Vector3;
using V4 = OpenTK.Mathematics.Vector4;
using P = AnimeStudio.GUI.OriginalPreviewRenderer.ProgramInfo;

namespace AnimeStudio.GUI
{
    internal sealed class LobbySceneRenderer : IDisposable
    {
        private sealed record Draw(int Start,int Count,PreviewMaterial Material,int Texture,PreviewLightmapBinding Map,int Lightmap,OriginalPreviewRenderer.Binding Original);
        private readonly Dictionary<PreviewTexture,int> textures=new();
        private readonly List<int> buffers=new();
        private readonly List<Draw> draws=new();
        private readonly OriginalPreviewRenderer originals=new();
        private readonly P fallback,floor;
        private int vao,floorVao,floorBuffer,cube;
        private PreviewCubemap currentCube;
        public int Cubemap => cube;
        public int OriginalDraws => draws.Count(d=>d.Original!=null);
        public int DrawCount => draws.Count;
        public LobbySceneRenderer(PreviewLobbyScene scene)
        {
            try
            {
                fallback=OriginalPreviewRenderer.Compile(new(){Source=BackgroundShader});floor=OriginalPreviewRenderer.Compile(new(){Source=FloorShader});
                floorVao=GL.GenVertexArray();floorBuffer=GL.GenBuffer();GL.BindVertexArray(floorVao);GL.BindBuffer(BufferTarget.ArrayBuffer,floorBuffer);
                float[] plane={-4,-4,4,-4,-4,4,4,4};GL.BufferData(BufferTarget.ArrayBuffer,plane.Length*4,plane,BufferUsageHint.StaticDraw);
                GL.VertexAttribPointer(0,2,VertexAttribPointerType.Float,false,8,0);GL.EnableVertexAttribArray(0);
                if(scene?.Model is not {} model)return;
                var sampler=new ModelAnimationPlayer(model);vao=GL.GenVertexArray();GL.BindVertexArray(vao);
                var vertices=model.MeshList.SelectMany(m=>m.VertexList).ToArray();
                Buffer(sampler.Positions.Select(p=>new V3(p.X,p.Y,p.Z)).ToArray(),0,3,12);
                Buffer(sampler.Normals.Select(p=>new V3(p.X,p.Y,p.Z)).ToArray(),1,3,12);
                Buffer(vertices.Select(v=>new V4(v.Color.R,v.Color.G,v.Color.B,v.Color.A)).ToArray(),2,4,16);
                for(int uv=0;uv<8;uv++)Buffer(vertices.Select(v=>{var t=v.UV?[uv];return new V4(t?.ElementAtOrDefault(0)??0,t?.ElementAtOrDefault(1)??0,t?.ElementAtOrDefault(2)??0,t?.ElementAtOrDefault(3)??0);}).ToArray(),uv==0?3:uv+4,4,16);
                Buffer(sampler.Tangents?.Select(t=>new V4(t.X,t.Y,t.Z,t.W)).ToArray()??Enumerable.Repeat(new V4(1,0,0,1),vertices.Length).ToArray(),4,4,16);
                var indices=new List<int>();int offset=0;
                foreach(var mesh in model.MeshList)
                {
                    scene.Lightmaps.TryGetValue(mesh.Path,out var map);
                    foreach(var sub in mesh.SubmeshList)
                    {
                        var material=model.MaterialList.FirstOrDefault(m=>m.Name==sub.Material)?.Preview??new PreviewMaterial();
                        var original=material.OriginalShader!=null?PrepareOriginal(material,map):null;
                        draws.Add(new(indices.Count,sub.FaceList.Count*3,material,Upload(material.Main?.Texture),map,Upload(map?.Color),original));
                        indices.AddRange(sub.FaceList.SelectMany(f=>f.VertexIndices).Select(i=>i+offset+sub.BaseVertex));
                    }
                    offset+=mesh.VertexList.Count;
                }
                var ebo=GL.GenBuffer();buffers.Add(ebo);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);GL.BufferData(BufferTarget.ElementArrayBuffer,indices.Count*4,indices.ToArray(),BufferUsageHint.StaticDraw);
                draws.Sort((a,b)=>a.Material.RenderQueue.CompareTo(b.Material.RenderQueue));
            }
            catch{Dispose();throw;}
            finally{GL.BindVertexArray(0);}
        }
        private OriginalPreviewRenderer.Binding PrepareOriginal(PreviewMaterial material,PreviewLightmapBinding map)
        {
            try
            {
                var copy=new PreviewMaterial {OriginalShader=map!=null?material.OriginalLightmapShader??material.OriginalShader:material.OriginalShader};
                foreach(var p in material.SourceFloats)copy.SourceFloats[p.Key]=p.Value;
                foreach(var p in material.SourceColors)copy.SourceColors[p.Key]=p.Value;
                foreach(var p in material.SourceTextures)copy.SourceTextures[p.Key]=p.Value;
                if(map!=null)
                {
                    copy.SourceTextures["_XLightmap"]=copy.SourceTextures["unity_Lightmap"]=new(){Texture=map.Color};
                    if(map.Shadowmask!=null)copy.SourceTextures["_XLightmapShadowmask"]=new(){Texture=map.Shadowmask};
                    var st=map.ScaleOffset;copy.SourceColors["unity_LightmapST"]=new(st.X,st.Y,st.Z,st.W);
                    copy.SourceColors["unity_Lightmap_HDR"]=map.Color.NativeFormat is TextureFormat.RGBAHalf or TextureFormat.RGBAFloat?new(1,1,0,0):new(8,1,0,0);
                }
                return originals.Prepare(copy,(t,_)=>Upload(t));
            }
            catch(Exception e){Logger.Warning("Lobby material "+material.Name+": "+e.Message);return null;}
        }
        private void Buffer<T>(T[] data,int attribute,int count,int stride)where T:struct
        {
            var handle=GL.GenBuffer();buffers.Add(handle);GL.BindBuffer(BufferTarget.ArrayBuffer,handle);GL.BufferData(BufferTarget.ArrayBuffer,data.Length*stride,data,BufferUsageHint.StaticDraw);
            GL.VertexAttribPointer(attribute,count,VertexAttribPointerType.Float,false,stride,0);GL.EnableVertexAttribArray(attribute);
        }
        private int Upload(PreviewTexture texture)
        {
            if(texture?.Pixels==null)return 0;if(textures.TryGetValue(texture,out var known))return known;
            var handle=GL.GenTexture();textures.Add(texture,handle);GL.BindTexture(TextureTarget.Texture2D,handle);
            var half=texture.NativeFormat==TextureFormat.RGBAHalf;var full=texture.NativeFormat==TextureFormat.RGBAFloat;
            GL.TexImage2D(TextureTarget.Texture2D,0,half||full?PixelInternalFormat.Rgba16f:texture.Srgb?PixelInternalFormat.Srgb8Alpha8:PixelInternalFormat.Rgba8,
                texture.Width,texture.Height,0,half||full?PixelFormat.Rgba:PixelFormat.Bgra,half?PixelType.HalfFloat:full?PixelType.Float:PixelType.UnsignedByte,texture.Pixels);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);return handle;
        }
        public void SetReflection(PreviewCubemap source)
        {
            if(ReferenceEquals(source,currentCube))return;
            if(cube!=0)GL.DeleteTexture(cube);cube=0;currentCube=source;if(source?.Data==null)return;
            cube=GL.GenTexture();GL.BindTexture(TextureTarget.TextureCubeMap,cube);int faceBytes=Enumerable.Range(0,source.MipCount).Sum(source.LevelBytes);
            var pinned=GCHandle.Alloc(source.Data,GCHandleType.Pinned);
            try
            {
                for(int face=0;face<6;face++)
                {
                    int offset=face*faceBytes;
                    for(int level=0;level<source.MipCount;level++)
                    {
                        var size=Math.Max(1,source.Size>>level);var bytes=source.LevelBytes(level);var pointer=IntPtr.Add(pinned.AddrOfPinnedObject(),offset);
                        if(source.Format is TextureFormat.DXT1 or TextureFormat.DXT5 or TextureFormat.BC6H or TextureFormat.BC7)
                        {
                            var format=source.Format switch{TextureFormat.DXT1=>InternalFormat.CompressedRgbaS3tcDxt1Ext,TextureFormat.DXT5=>InternalFormat.CompressedRgbaS3tcDxt5Ext,TextureFormat.BC6H=>InternalFormat.CompressedRgbBptcUnsignedFloat,_=>InternalFormat.CompressedRgbaBptcUnorm};
                            GL.CompressedTexImage2D(TextureTarget.TextureCubeMapPositiveX+face,level,format,size,size,0,bytes,pointer);
                        }
                        else
                        {
                            var half=source.Format==TextureFormat.RGBAHalf;var full=source.Format==TextureFormat.RGBAFloat;
                            var format=source.Format==TextureFormat.RGB24?PixelFormat.Rgb:source.Format==TextureFormat.BGRA32?PixelFormat.Bgra:PixelFormat.Rgba;
                            GL.TexImage2D(TextureTarget.TextureCubeMapPositiveX+face,level,half||full?PixelInternalFormat.Rgba16f:source.Srgb?PixelInternalFormat.Srgb8Alpha8:PixelInternalFormat.Rgba8,size,size,0,format,half?PixelType.HalfFloat:full?PixelType.Float:PixelType.UnsignedByte,pointer);
                        }
                        offset+=bytes;
                    }
                }
            }
            finally{pinned.Free();}
            GL.TexParameter(TextureTarget.TextureCubeMap,TextureParameterName.TextureMaxLevel,source.MipCount-1);
            GL.TexParameter(TextureTarget.TextureCubeMap,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);GL.TexParameter(TextureTarget.TextureCubeMap,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
            foreach(var axis in new[]{TextureParameterName.TextureWrapS,TextureParameterName.TextureWrapT,TextureParameterName.TextureWrapR})GL.TexParameter(TextureTarget.TextureCubeMap,axis,(int)TextureWrapMode.ClampToEdge);
            GL.Enable(EnableCap.TextureCubeMapSeamless);
        }
        private static void Value(P p,string name,V4 value)=>OriginalPreviewRenderer.Vector(p,name,value);
        private static void Texture(P p,string name,int unit,int handle,TextureTarget target=TextureTarget.Texture2D)
        {var location=GL.GetUniformLocation(p.Handle,name);if(location<0)return;GL.ActiveTexture(TextureUnit.Texture0+unit);GL.BindSampler(unit,0);GL.BindTexture(target,handle);GL.Uniform1(location,unit);}
        private static void Matrix(P p,string name,Matrix4 value){GL.UniformMatrix4(GL.GetUniformLocation(p.Handle,name),false,ref value);}
        public void DrawBackground(Matrix4 model,Matrix4 view,Matrix4 projection,PreviewLighting light,float seconds,bool gameCamera)
        {
            if(vao==0)return;GL.BindVertexArray(vao);GL.Enable(EnableCap.DepthTest);GL.DepthMask(true);GL.Disable(EnableCap.FramebufferSrgb);
            originals.Lighting=light;originals.EnvironmentCubemap=cube;originals.CameraAtViewOrigin=gameCamera;
            foreach(var draw in draws)
            {
                var m=draw.Material;if(m.Cull==0)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(m.Cull==1?CullFaceMode.Front:CullFaceMode.Back);}
                if(m.Transparent){GL.Enable(EnableCap.Blend);GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);}else GL.Disable(EnableCap.Blend);GL.DepthMask(m.DepthWrite);
                if(draw.Original!=null)originals.Bind(draw.Original,model,view,projection,1,seconds);
                else
                {
                    GL.UseProgram(fallback.Handle);Matrix(fallback,"mvp",model*view*projection);
                    Texture(fallback,"albedo",0,draw.Texture);Texture(fallback,"lightmap",1,draw.Lightmap);
                    Value(fallback,"hasAlbedo",new(draw.Texture!=0?1:0));Value(fallback,"hasLightmap",new(draw.Lightmap!=0?1:0));
                    Value(fallback,"rgbm",new(draw.Map?.Color.NativeFormat is TextureFormat.RGBAHalf or TextureFormat.RGBAFloat?0:1));
                    var c=m.BaseColor;Value(fallback,"tint",new(c.R,c.G,c.B,c.A));Value(fallback,"cutoff",new(m.Cutoff));
                    var s=m.Main;Value(fallback,"st",new(s?.Scale.X??1,s?.Scale.Y??1,s?.Offset.X??0,s?.Offset.Y??0));var lm=draw.Map?.ScaleOffset??new Vector4(1,1,0,0);Value(fallback,"lightmapST",new(lm.X,lm.Y,lm.Z,lm.W));
                }
                GL.DrawElements(PrimitiveType.Triangles,draw.Count,DrawElementsType.UnsignedInt,(IntPtr)(draw.Start*4));
            }
            originals.Unbind();GL.DepthMask(true);GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.CullFace);
        }
        public void DrawFloor(Matrix4 model,Matrix4 view,Matrix4 projection,float height,int shadowTexture,Matrix4 shadowMatrix,bool shadowOnly)
        {
            GL.UseProgram(floor.Handle);GL.BindVertexArray(floorVao);GL.Enable(EnableCap.DepthTest);GL.Disable(EnableCap.CullFace);GL.Enable(EnableCap.Blend);GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);GL.DepthMask(!shadowOnly);
            Matrix(floor,"mvp",model*view*projection);Matrix(floor,"shadowMatrix",Matrix4.CreateScale(-1,1,1)*shadowMatrix);
            Value(floor,"height",new(height));Value(floor,"shadowOnly",new(shadowOnly?1:0));Value(floor,"hasShadow",new(shadowTexture!=0?1:0));
            Texture(floor,"shadowDepth",0,shadowTexture);Texture(floor,"environment",1,cube,TextureTarget.TextureCubeMap);Value(floor,"hasEnvironment",new(cube!=0?1:0));
            GL.DrawArrays(PrimitiveType.TriangleStrip,0,4);GL.DepthMask(true);GL.Disable(EnableCap.Blend);
            for(int i=0;i<2;i++){GL.ActiveTexture(TextureUnit.Texture0+i);GL.BindTexture(TextureTarget.Texture2D,0);GL.BindTexture(TextureTarget.TextureCubeMap,0);}GL.ActiveTexture(TextureUnit.Texture0);
        }
        public void Dispose()
        {foreach(var t in textures.Values)GL.DeleteTexture(t);textures.Clear();foreach(var b in buffers)GL.DeleteBuffer(b);buffers.Clear();GL.DeleteVertexArray(vao);GL.DeleteVertexArray(floorVao);GL.DeleteBuffer(floorBuffer);GL.DeleteTexture(cube);if(fallback!=null)GL.DeleteProgram(fallback.Handle);if(floor!=null)GL.DeleteProgram(floor.Handle);originals.Dispose();}
        private const string BackgroundShader="""
            #ifdef VERTEX
            in vec3 in_POSITION0;in vec2 in_TEXCOORD0;in vec2 in_TEXCOORD1;uniform mat4 mvp;out vec2 uv;out vec2 lm;
            void main(){gl_Position=mvp*vec4(in_POSITION0,1);uv=in_TEXCOORD0;lm=in_TEXCOORD1;}
            #endif
            #ifdef FRAGMENT
            in vec2 uv;in vec2 lm;uniform sampler2D albedo,lightmap;uniform vec4 st,lightmapST,tint;uniform float hasAlbedo,hasLightmap,cutoff,rgbm;out vec4 color;
            void main(){vec4 c=hasAlbedo>.5?texture(albedo,uv*st.xy+st.zw):vec4(.5,.5,.5,1);c*=tint;if(cutoff>=0&&c.a<cutoff)discard;
            vec4 lighting=hasLightmap>.5?texture(lightmap,lm*lightmapST.xy+lightmapST.zw):vec4(.7,.7,.7,1);vec3 radiance=lighting.rgb*(rgbm>.5&&hasLightmap>.5?lighting.a*8.:1.);color=vec4(c.rgb*radiance,c.a);}
            #endif
            """;
        private const string FloorShader="""
            #ifdef VERTEX
            in vec2 in_POSITION0;uniform mat4 mvp,shadowMatrix;uniform float height;out vec3 shadow;out vec2 grid;
            void main(){vec4 p=vec4(in_POSITION0.x,height,in_POSITION0.y,1);gl_Position=mvp*p;shadow=(shadowMatrix*p).xyz;grid=in_POSITION0;}
            #endif
            #ifdef FRAGMENT
            in vec3 shadow;in vec2 grid;uniform sampler2D shadowDepth;uniform samplerCube environment;uniform float hasShadow,shadowOnly,hasEnvironment;out vec4 color;
            void main(){float visibility=1.;if(hasShadow>.5&&all(greaterThanEqual(shadow,vec3(0)))&&all(lessThanEqual(shadow,vec3(1)))){visibility=0.;vec2 texel=1./vec2(textureSize(shadowDepth,0));for(int x=-1;x<=1;x++)for(int y=-1;y<=1;y++)visibility+=shadow.z<=texture(shadowDepth,shadow.xy+vec2(x,y)*texel).r+.0008?1.:0.;visibility/=9.;}
            if(shadowOnly>.5){color=vec4(0,0,0,(1.-visibility)*.6);return;}
            float tile=mod(floor(grid.x*2.)+floor(grid.y*2.),2.);vec3 base=mix(vec3(.11),vec3(.14),tile);if(hasEnvironment>.5){vec4 cube=textureLod(environment,vec3(0,1,0),6.);base+=cube.rgb*cube.a*.15;}color=vec4(base*mix(.35,1.,visibility),1);}
            #endif
            """;
    }
}
