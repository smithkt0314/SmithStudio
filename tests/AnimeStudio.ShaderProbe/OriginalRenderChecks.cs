using AnimeStudio;
using AnimeStudio.GUI;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System.Security.Cryptography;
using V3 = OpenTK.Mathematics.Vector3;
using V4 = OpenTK.Mathematics.Vector4;

static class OriginalRenderChecks
{
    internal static void Run()
    {
        void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        TypeFlags.SetTypes(Enum.GetValues<ClassIDType>().Distinct().ToDictionary(t=>t,t=>(true,t!=ClassIDType.GameObject))); // GUI default: roots are not exportable catalog rows.
        using var catalog = new FolderAssetCatalog(game);
        catalog.Build(Path.GetFullPath("artifacts/animation-material-fixture/PGR_Data/StreamingAssets"), false, CancellationToken.None);
        catalog.Filter("R3KalieninaMd010031", ClassIDType.Animator, CancellationToken.None);
        using var session = new CatalogAssetSession(catalog);
        var animator = (Animator)session.Load(catalog.Read(0));
        var model = new ModelConverter(animator, new ModelConverter.Options { game = game, previewMaterials = true,
            materials = new(), texs = new(), uvs = Enumerable.Range(0,8).ToDictionary(i => "UV"+i,i => (true,0)) }, Array.Empty<AnimationClip>());
        model.DetachPreviewSources();
        var player = new ModelAnimationPlayer(model);
        var textures = new Dictionary<(PreviewTexture,bool), int>();
        using var renderer = new OriginalPreviewRenderer();
        int Upload(PreviewTexture texture, bool srgb)
        {
            if (textures.TryGetValue((texture,srgb),out var known)) return known;
            var handle = GL.GenTexture(); textures.Add((texture,srgb),handle);
            GL.BindTexture(TextureTarget.Texture2D,handle);
            GL.TexImage2D(TextureTarget.Texture2D,0,srgb?PixelInternalFormat.Srgb8Alpha8:PixelInternalFormat.Rgba8,texture.Width,texture.Height,0,PixelFormat.Bgra,PixelType.UnsignedByte,texture.Pixels);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.LinearMipmapLinear);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapS,(int)TextureWrapMode.Repeat);
            GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureWrapT,(int)TextureWrapMode.Repeat);
            GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
            return handle;
        }
        var bindings = new Dictionary<string, OriginalPreviewRenderer.Binding>();
        foreach (var material in model.MaterialList)
        {
            Check(material.Preview.OriginalShader != null,"Original extraction failed: " + material.Preview.OriginalShaderError);
            var binding = renderer.Prepare(material.Preview,Upload);
            bindings.Add(material.Name,binding);
            Console.WriteLine($"ORIGINAL {material.Name} hash={material.Preview.OriginalShader.Hash} keywords={string.Join(',',material.Preview.OriginalShader.Keywords)} textures={material.Preview.SourceTextures.Count} defaults={string.Join(',',binding.MissingTextures)}");
            foreach (var texture in material.Preview.SourceTextures) Console.WriteLine($" MAP {texture.Key}={texture.Value.Texture.Name} srgb={texture.Value.Texture.Srgb}");
        }
        Check(renderer.ProgramCount == 5,"Expected five shared original programs");
        var originalHashes = model.MaterialList.Select(m=>m.Preview.OriginalShader.Hash).Distinct().ToArray();
        var buffers = new List<int>();
        var vao = GL.GenVertexArray(); GL.BindVertexArray(vao);
        int Buffer<T>(T[] values,int attribute,int components,int stride) where T:struct
        {
            var handle=GL.GenBuffer();buffers.Add(handle);GL.BindBuffer(BufferTarget.ArrayBuffer,handle);
            GL.BufferData(BufferTarget.ArrayBuffer,values.Length*stride,values,BufferUsageHint.DynamicDraw);
            GL.VertexAttribPointer(attribute,components,VertexAttribPointerType.Float,false,0,0);GL.EnableVertexAttribArray(attribute);return handle;
        }
        var positions = player.Positions.Select(v=>new V3(v.X,v.Y,v.Z)).ToArray();
        var normals = player.Normals.Select(v=>new V3(v.X,v.Y,v.Z)).ToArray();
        var tangents = player.Tangents.Select(v=>new V4(v.X,v.Y,v.Z,v.W)).ToArray();
        var vertices = model.MeshList.SelectMany(m=>m.VertexList).ToArray();
        var positionBuffer=Buffer(positions,0,3,12);var normalBuffer=Buffer(normals,1,3,12);var tangentBuffer=Buffer(tangents,4,4,16);
        Buffer(vertices.Select(v=>new V4(v.Color.R,v.Color.G,v.Color.B,v.Color.A)).ToArray(),2,4,16);
        Buffer(vertices.Select(v=>new V4(v.UV[0]?.ElementAtOrDefault(0)??0,v.UV[0]?.ElementAtOrDefault(1)??0,0,0)).ToArray(),3,4,16);
        for(int uv=1;uv<8;uv++)
            Buffer(vertices.Select(v=>new V4(v.UV[uv]?.ElementAtOrDefault(0)??0,v.UV[uv]?.ElementAtOrDefault(1)??0,0,0)).ToArray(),4+uv,4,16);
        var indices = new List<int>();var draws = new List<(int Offset,int Count,PreviewMaterial Material)>();int offset=0;
        foreach(var mesh in model.MeshList)
        {
            foreach(var sub in mesh.SubmeshList)
            {
                draws.Add((indices.Count,sub.FaceList.Count*3,model.MaterialList.First(m=>m.Name==sub.Material).Preview));
                indices.AddRange(sub.FaceList.SelectMany(f=>f.VertexIndices).Select(i=>i+sub.BaseVertex+offset));
            }
            offset+=mesh.VertexList.Count;
        }
        var ebo=GL.GenBuffer();buffers.Add(ebo);GL.BindBuffer(BufferTarget.ElementArrayBuffer,ebo);GL.BufferData(BufferTarget.ElementArrayBuffer,indices.Count*4,indices.ToArray(),BufferUsageHint.StaticDraw);
        const int width=640,height=800;
        var fbo=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,fbo);
        var color=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,color);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Srgb8Alpha8,width,height,0,PixelFormat.Rgba,PixelType.UnsignedByte,IntPtr.Zero);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,color,0);
        var depth=GL.GenRenderbuffer();GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,depth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.Depth24Stencil8,width,height);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthStencilAttachment,RenderbufferTarget.Renderbuffer,depth);
        Check(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)==FramebufferErrorCode.FramebufferComplete,"Offscreen framebuffer incomplete");
        GL.Viewport(0,0,width,height);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);
        var min=positions.Aggregate(V3.ComponentMin);var max=positions.Aggregate(V3.ComponentMax);
        var modelMatrix=Matrix4.CreateTranslation(-(min+max)/2)*Matrix4.CreateScale(1.85f/Math.Max(.0001f,(max-min).Y));
        var view=Matrix4.CreateRotationY(MathF.PI);var projection=Matrix4.CreateScale((float)height/width,1,.3f);
        catalog.Filter("BoardAct1004",ClassIDType.AnimationClip,CancellationToken.None);
        var clipEntry=Enumerable.Range(0,catalog.Count).Select(i=>catalog.Read(i)).First(e=>e.Container.Contains("r3kalieninamdcommon"));
        var animation=model.ConvertPreviewAnimation((AnimationClip)session.Load(clipEntry));player.SetAnimation(animation);
        Check(player.MatchedTracks==95 && player.MatchedMorphTracks==9,"Original renderer lost animation/morph bindings");
        var imageHashes=new List<string>();
        Directory.CreateDirectory("artifacts/original-preview");
        for(int frame=0;frame<3;frame++)
        {
            var time=player.Duration*frame/4;player.Sample(time);
            for(int i=0;i<positions.Length;i++)
            {
                var p=player.Positions[i];var n=player.Normals[i];var t=player.Tangents[i];
                positions[i]=new(p.X,p.Y,p.Z);normals[i]=new(n.X,n.Y,n.Z);tangents[i]=new(t.X,t.Y,t.Z,t.W);
                Check(float.IsFinite(t.X+t.Y+t.Z+t.W),"Animated tangent is not finite");
            }
            void Update<T>(int buffer,T[] data,int stride)where T:struct{GL.BindBuffer(BufferTarget.ArrayBuffer,buffer);GL.BufferSubData(BufferTarget.ArrayBuffer,IntPtr.Zero,(IntPtr)(data.Length*stride),data);}
            Update(positionBuffer,positions,12);Update(normalBuffer,normals,12);Update(tangentBuffer,tangents,16);
            GL.Enable(EnableCap.FramebufferSrgb);GL.DepthMask(true);GL.ClearColor(.025f,.035f,.05f,1);GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit|ClearBufferMask.StencilBufferBit);
            foreach(var draw in draws.OrderBy(d=>d.Material.RenderQueue))
            {
                var m=draw.Material;
                if(m.Cull==0)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(m.Cull==1?CullFaceMode.Front:CullFaceMode.Back);}
                if(m.Transparent){GL.Enable(EnableCap.Blend);GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);}else GL.Disable(EnableCap.Blend);
                GL.DepthMask(m.DepthWrite);renderer.Bind(bindings[model.MaterialList.First(x=>x.Preview==m).Name],modelMatrix,view,projection,1,time);
                GL.DrawElements(PrimitiveType.Triangles,draw.Count,DrawElementsType.UnsignedInt,(IntPtr)(draw.Offset*4));
            }
            GL.DepthMask(true);GL.Disable(EnableCap.FramebufferSrgb);renderer.Unbind();GL.Finish();
            Check(GL.GetError()==ErrorCode.NoError,"Original shader draw produced a GL error");
            var pixels=new byte[width*height*4];GL.ReadPixels(0,0,width,height,PixelFormat.Bgra,PixelType.UnsignedByte,pixels);
            int covered=0;for(int i=0;i<pixels.Length;i+=4)if(pixels[i+2]>100 || pixels[i+1]>100 || pixels[i]>100)covered++;
            Check(covered>5000,"Original shaders did not produce visible character pixels");
            imageHashes.Add(Convert.ToHexString(SHA256.HashData(pixels)));
            var flipped=new byte[pixels.Length];for(int y=0;y<height;y++)System.Buffer.BlockCopy(pixels,y*width*4,flipped,(height-y-1)*width*4,width*4);
            using var bitmap=ImageExtensions.CreateBitmapFromBgra(flipped,width,height);using var output=File.Create($"artifacts/original-preview/frame-{frame}.png");bitmap.WriteToStream(output,ImageFormat.Png);
            Console.WriteLine($"FRAME {frame} t={time:F3} visiblePixels={covered} sha={imageHashes[^1]}");
        }
        Check(imageHashes.Distinct().Count()==3,"Animated original-shader frames must differ");
        Check(renderer.ProgramCount==5 && model.MaterialList.Select(m=>m.Preview.OriginalShader.Hash).Distinct().SequenceEqual(originalHashes),"Clip playback recreated original shader programs");
        var environment=PgrPreviewEnvironment.Load(catalog);
        var sceneSampler=new ModelAnimationPlayer(environment.Scene.Model);int sceneVertexOffset=0;
        foreach(var mesh in environment.Scene.Model.MeshList)
        {
            if(mesh.Path.Contains("dimian",StringComparison.OrdinalIgnoreCase))Console.WriteLine($"FLOOR {mesh.Path} y={sceneSampler.Positions.Skip(sceneVertexOffset).Take(mesh.VertexList.Count).Min(v=>v.Y)}..{sceneSampler.Positions.Skip(sceneVertexOffset).Take(mesh.VertexList.Count).Max(v=>v.Y)}");
            sceneVertexOffset+=mesh.VertexList.Count;
        }
        File.WriteAllLines("artifacts/original-preview/lobby-maps.tsv",environment.Scene.Model.MeshList.Select(m=>m.Path+"\t"+environment.Scene.Lightmaps.ContainsKey(m.Path)).Concat(environment.Scene.Lightmaps.Select(m=>"MAP\t"+m.Key+"\t"+m.Value.Color.Name+"\t"+m.Value.Color.NativeFormat)));
        int sceneMaterialIndex=0;
        foreach(var material in environment.Scene.Model.MaterialList)
        {
            var p=material.Preview;
            File.WriteAllText($"artifacts/original-preview/scene-material-{sceneMaterialIndex}.json",Newtonsoft.Json.JsonConvert.SerializeObject(new {material.Name,p.ShaderName,p.SourceFloats,p.SourceColors,Textures=p.SourceTextures.ToDictionary(t=>t.Key,t=>t.Value.Texture.Name),p.OriginalShaderError,Keywords=p.OriginalShader?.Keywords,LightmapKeywords=p.OriginalLightmapShader?.Keywords},Newtonsoft.Json.Formatting.Indented));
            if(p.OriginalShader!=null)File.WriteAllText($"artifacts/original-preview/scene-material-{sceneMaterialIndex}.glsl",p.OriginalShader.Source);
            sceneMaterialIndex++;
        }
        Check(environment.Lighting.Count>0 && environment.Uber!=null && environment.Lut.Pixels.Length>0,"Original lobby profile did not roundtrip");
        using(var lobby=new LobbyPreviewRenderer(environment))
        {
            using var scenery=new LobbySceneRenderer(environment.Scene);
            scenery.SetReflection(environment.Lighting[0].Cubemap);
            var hashes=new List<string>();
            for(int variant=0;variant<5;variant++)
            {
                renderer.Lighting=variant==0?null:environment.Lighting[0];renderer.ShadowTexture=0;
                if(variant>=2)
                {
                    GL.BindVertexArray(vao);lobby.BeginShadow(positions,renderer.GetLightDirection(modelMatrix,view),renderer.Lighting.ShadowBias);
                    foreach(var draw in draws)lobby.DrawShadow(draw.Material,draw.Material.Main!=null?textures[(draw.Material.Main.Texture,true)]:0,draw.Offset,draw.Count);
                    renderer.ShadowTexture=lobby.ShadowTexture;renderer.ShadowMatrix=lobby.ShadowMatrix;
                    if(variant==2)
                    {
                        var shadow=new float[2048*2048];GL.ReadPixels(0,0,2048,2048,PixelFormat.DepthComponent,PixelType.Float,shadow);
                        Check(shadow.Count(d=>d<.999f)>5000,"Animated geometry did not write a usable shadow map");
                    }
                }
                lobby.BeginScene(width,height,new(.025f,.035f,.05f,0));GL.BindVertexArray(vao);
                foreach(var draw in draws.OrderBy(d=>d.Material.RenderQueue))
                {
                    var m=draw.Material;if(m.Cull==0)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(m.Cull==1?CullFaceMode.Front:CullFaceMode.Back);}
                    if(m.Transparent){GL.Enable(EnableCap.Blend);GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);}else GL.Disable(EnableCap.Blend);
                    GL.DepthMask(m.DepthWrite);renderer.Bind(bindings[model.MaterialList.First(x=>x.Preview==m).Name],modelMatrix,view,projection,1,player.Duration/2);
                    GL.DrawElements(PrimitiveType.Triangles,draw.Count,DrawElementsType.UnsignedInt,(IntPtr)(draw.Offset*4));
                }
                renderer.Unbind();lobby.Present(fbo,width,height,variant>=3);GL.Finish();
                Check(GL.GetError()==ErrorCode.NoError,"Lobby draw produced a GL error at variant "+variant);
                var pixels=new byte[width*height*4];GL.ReadPixels(0,0,width,height,PixelFormat.Bgra,PixelType.UnsignedByte,pixels);
                hashes.Add(Convert.ToHexString(SHA256.HashData(pixels)));
                var flipped=new byte[pixels.Length];for(int y=0;y<height;y++)System.Buffer.BlockCopy(pixels,y*width*4,flipped,(height-y-1)*width*4,width*4);
                using var bitmap=ImageExtensions.CreateBitmapFromBgra(flipped,width,height);using var file=File.Create($"artifacts/original-preview/lobby-{variant}.png");bitmap.WriteToStream(file,ImageFormat.Png);
                Console.WriteLine($"LOBBY {variant} sha={hashes[^1]} light={renderer.Lighting?.Name??"preview"} shadows={variant>=2} post={variant>=3}");
            }
            Check(hashes[0]!=hashes[1],"Original lobby globals were not applied");
            Check(hashes[1]!=hashes[2],"Original shadow receiver did not sample the new depth map");
            Check(hashes[2]!=hashes[3],"Original Bloom/FXAA/LUT post chain was not applied");
            Check(hashes[3]==hashes[4],"Identical frames are unstable or leaking GPU state");
            Check(lobby.TargetWidth==width && lobby.TargetHeight==height,"Lobby render target dimensions changed unexpectedly");
            Check(environment.Scene?.Model!=null && environment.Scene.Cameras.Count==6 && scenery.Cubemap!=0,"Original lobby/camera/reflection inputs missing");
            var camera=environment.Scene.Cameras[0];var q=new System.Numerics.Quaternion(camera.Rotation.X,camera.Rotation.Y,camera.Rotation.Z,camera.Rotation.W);
            var forward=System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ,q);var up=System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY,q);var pos=new V3(-camera.Position.X,camera.Position.Y,camera.Position.Z);
            var cameraView=Matrix4.LookAt(pos,pos+new V3(-forward.X,forward.Y,forward.Z),new V3(-up.X,up.Y,up.Z));
            var cameraProjection=Matrix4.CreatePerspectiveFieldOfView(MathHelper.DegreesToRadians(camera.FieldOfView),(float)width/height,camera.Near,camera.Far);
            var spawn=environment.Scene.CharacterPosition;var actorMatrix=Matrix4.CreateTranslation(-spawn.X,spawn.Y,spawn.Z);
            var projected=V4.TransformRow(new V4(0,1,0,1),actorMatrix*cameraView*cameraProjection);Console.WriteLine($"GAME CAMERA {camera.Name} characterNDC={projected.X/projected.W},{projected.Y/projected.W},{projected.Z/projected.W} sceneDraws={scenery.OriginalDraws}/{scenery.DrawCount}");
            Check(projected.W>0 && Math.Abs(projected.X/projected.W)<.8f && Math.Abs(projected.Y/projected.W)<.8f,"Character is outside the original lobby camera");
            Check(scenery.OriginalDraws>0,"Original lobby shader passes were not connected");
            player.Sample(0);for(int i=0;i<positions.Length;i++){var p=player.Positions[i];positions[i]=new(p.X,p.Y,p.Z);}
            GL.BindBuffer(BufferTarget.ArrayBuffer,positionBuffer);GL.BufferSubData(BufferTarget.ArrayBuffer,IntPtr.Zero,(IntPtr)(positions.Length*12),positions);
            renderer.Lighting=environment.Lighting[0];renderer.CameraAtViewOrigin=true;renderer.EnvironmentCubemap=scenery.Cubemap;
            GL.BindVertexArray(vao);lobby.BeginShadow(positions,renderer.GetLightDirection(actorMatrix,cameraView),.01f);
            foreach(var draw in draws)lobby.DrawShadow(draw.Material,draw.Material.Main!=null?textures[(draw.Material.Main.Texture,true)]:0,draw.Offset,draw.Count);
            renderer.ShadowTexture=lobby.ShadowTexture;renderer.ShadowMatrix=lobby.ShadowMatrix;
            lobby.BeginScene(width,height,new(.025f,.035f,.05f,0));
            scenery.DrawBackground(Matrix4.Identity,cameraView,cameraProjection,renderer.Lighting,0,true);
            scenery.DrawFloor(actorMatrix,cameraView,cameraProjection,.01f-spawn.Y,renderer.ShadowTexture,renderer.ShadowMatrix,true);
            GL.BindVertexArray(vao);
            foreach(var draw in draws.OrderBy(d=>d.Material.RenderQueue))
            {
                var m=draw.Material;if(m.Cull==0)GL.Disable(EnableCap.CullFace);else{GL.Enable(EnableCap.CullFace);GL.CullFace(m.Cull==1?CullFaceMode.Front:CullFaceMode.Back);}
                if(m.Transparent){GL.Enable(EnableCap.Blend);GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);}else GL.Disable(EnableCap.Blend);GL.DepthMask(m.DepthWrite);
                renderer.Bind(bindings[model.MaterialList.First(x=>x.Preview==m).Name],actorMatrix,cameraView,cameraProjection,1,0);GL.DrawElements(PrimitiveType.Triangles,draw.Count,DrawElementsType.UnsignedInt,(IntPtr)(draw.Offset*4));
            }
            renderer.Unbind();lobby.Present(fbo,width,height,true);GL.Finish();Check(GL.GetError()==ErrorCode.NoError,"Original lobby scene GL error");
            var scenePixels=new byte[width*height*4];GL.ReadPixels(0,0,width,height,PixelFormat.Bgra,PixelType.UnsignedByte,scenePixels);
            var sceneFlipped=new byte[scenePixels.Length];for(int y=0;y<height;y++)System.Buffer.BlockCopy(scenePixels,y*width*4,sceneFlipped,(height-y-1)*width*4,width*4);
            using var sceneBitmap=ImageExtensions.CreateBitmapFromBgra(sceneFlipped,width,height);using var sceneFile=File.Create("artifacts/original-preview/original-lobby-scene.png");sceneBitmap.WriteToStream(sceneFile,ImageFormat.Png);
            Console.WriteLine($"PASS ORIGINAL LOBBY SCENE cameras={environment.Scene.Cameras.Count} meshes={environment.Scene.Model.MeshList.Count} lightmaps={environment.Scene.Lightmaps.Count} cube={environment.Lighting[0].Cubemap.Name}");
        }
        foreach(var handle in textures.Values)GL.DeleteTexture(handle);foreach(var buffer in buffers)GL.DeleteBuffer(buffer);
        GL.DeleteVertexArray(vao);GL.DeleteTexture(color);GL.DeleteRenderbuffer(depth);GL.DeleteFramebuffer(fbo);
        Console.WriteLine($"PASS ORIGINAL DRAW: materials=6 programs={renderer.ProgramCount} textures={textures.Count} bones={player.MatchedTracks} morphCurves={player.MatchedMorphTracks} frames=3");
    }
}
