using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using NM = System.Numerics.Matrix4x4;
using NQ = System.Numerics.Quaternion;

namespace AnimeStudio
{
    internal static class PgrLobbyScene
    {
        internal const string DefaultPath="assets/product/ui/scene3dprefab/uimain3d.prefab";
        internal static PreviewLobbyScene Load(FolderAssetCatalog catalog,CancellationToken token,CatalogAsset entry)
        {
            var result=new PreviewLobbyScene {Name="UiMain3d",Source=DefaultPath};
            if(entry==null){result.Error="Original lobby prefab is not present in this folder.";return result;}
            using var session=new CatalogAssetSession(catalog);var textures=new PreviewTextureCache();
            try
            {
                var source=session.Load(entry,token);
                var root=source as GameObject;
                if(root?.m_Name!="UiMain3d")
                {
                    // GameObject export is disabled in the GUI by default. Locate the
                    // prefab root inside its bundle instead of depending on visible rows.
                    root=null;
                    foreach(var loaded in session.Manager.assetsFileList.ToArray())
                    {
                        foreach(var descriptor in loaded.m_Objects.Where(o=>o.classID==(int)ClassIDType.GameObject))
                        {
                            token.ThrowIfCancellationRequested();
                            if(loaded.TryGetObject(descriptor.m_PathID,out var obj) && obj is GameObject go && go.m_Name=="UiMain3d") {root=go;break;}
                        }
                        if(root!=null)break;
                    }
                }
                if(root==null)throw new InvalidOperationException("Original lobby prefab root could not be read.");
                var file=root.assetsFile;
                Object settings=null;JObject settingsData=null;
                foreach(var descriptor in file.m_Objects.Where(o=>o.classID==(int)ClassIDType.MonoBehaviour).ToArray())
                {
                    token.ThrowIfCancellationRequested();if(!file.TryGetObject(descriptor.m_PathID,out var obj))continue;
                    var nodes=obj.serializedType?.m_Type?.m_Nodes;
                    if(nodes?.Any(n=>n.m_Name=="m_Lens")==true)
                    {
                        var data=JObject.FromObject(obj.ToType());var go=Resolve<GameObject>(data["m_GameObject"],obj.assetsFile);
                        if(go?.m_Transform==null || (long?)data["m_Follow"]?["m_PathID"]!=0 || (long?)data["m_LookAt"]?["m_PathID"]!=0)continue;
                        NM.Decompose(World(go.m_Transform),out _,out var q,out var p);var lens=data["m_Lens"];
                        result.Cameras.Add(new() {Name=go.m_Name,Source=entry.Container+":"+obj.m_PathID,Position=new(p.X,p.Y,p.Z),Rotation=new(q.X,q.Y,q.Z,q.W),
                            FieldOfView=F(lens,"FieldOfView",45),Near=F(lens,"NearClipPlane",.3f),Far=F(lens,"FarClipPlane",100),
                            LensShift=new(F(lens?["LensShift"],"x"),F(lens?["LensShift"],"y")),Active=go.ToType()?["m_IsActive"] is not false});
                    }
                    else if(nodes?.Any(n=>n.m_Name=="CustomLightmap")==true){settings=obj;settingsData=JObject.FromObject(obj.ToType());}
                }
                result.Cameras.Sort((a,b)=>a.Name=="CamFarMain"?-1:b.Name=="CamFarMain"?1:string.Compare(a.Name,b.Name,StringComparison.Ordinal));
                // Characters are instantiated by Lua, outside the scene prefab. Keep
                // that placement explicit instead of presenting it as a serialized anchor.
                if(result.Cameras.Count>0){result.CharacterPosition=new(result.Cameras[0].Position.X,0,0);result.CharacterPositionSource="Preview placement on the lobby camera's X column; no serialized character spawn anchor.";}
                var model=new ModelConverter(root,new ModelConverter.Options {game=catalog.Game,previewMaterials=true,previewActiveOnly=true,
                    exportMaterials=false,convertTextures=false,materials=new(),uvs=Enumerable.Range(0,8).ToDictionary(i=>"UV"+i,i=>(true,0))},Array.Empty<AnimationClip>());
                if(model.MeshList.Sum(m=>(long)m.VertexList.Count)>500000)throw new InvalidOperationException("Lobby exceeds the 500,000-vertex preview budget.");
                if(settings!=null)
                {
                    var maps=Resolve<Object>(settingsData["CustomLightmap"],settings.assetsFile);
                    if(maps!=null)
                    {
                        var data=JObject.FromObject(maps.ToType());var sets=data["AllLightmaps"] as JArray;int index=(int?)settingsData["DefaultCustomLightmapIndex"]??0;
                        if(sets!=null && (uint)index<sets.Count)
                        {
                            var selected=sets[index];var lightmaps=new List<PreviewTexture>();
                            var shadowmasks=(selected["Shadowmask"]??new JArray()).Select(p=>Resolve<Texture2D>(p,maps.assetsFile)).Select(t=>t==null?null:textures.Read(t)).ToArray();
                            foreach(var pointer in selected["Lightmaps"]??new JArray())
                            {
                                var tex=Resolve<Texture2D>(pointer,maps.assetsFile);
                                lightmaps.Add(tex==null?null:tex.m_TextureFormat is TextureFormat.RGBAHalf or TextureFormat.RGBAFloat && tex.m_Width<=2048 && tex.m_Height<=2048 && tex.image_data.Size<=64*1024*1024
                                    ?new PreviewTexture {Name=tex.m_Name,Width=tex.m_Width,Height=tex.m_Height,NativeFormat=tex.m_TextureFormat,Pixels=tex.image_data.GetData()}:textures.Read(tex));
                            }
                            foreach(var renderer in selected["AllRendererInfos"]??new JArray())
                            {
                                var owner=Resolve<Renderer>(renderer["Renderer"],maps.assetsFile);var map=(int?)renderer["LightmapIndex"]??-1;
                                if(owner==null || map<0 || map>=lightmaps.Count || lightmaps[map]==null || !owner.m_GameObject.TryGet(out var go))continue;
                                var st=renderer["LightmapScaleAndOffset"];result.Lightmaps[Path(go.m_Transform)]=new() {Color=lightmaps[map],Shadowmask=shadowmasks.ElementAtOrDefault(map),ScaleOffset=new(F(st,"x",1),F(st,"y",1),F(st,"z"),F(st,"w"))};
                            }
                        }
                    }
                }
                model.DetachPreviewSources();result.Model=model;
                foreach(var loaded in session.Manager.assetsFileList)if(System.IO.File.Exists(loaded.originalPath))result.SourceBundles.Add(loaded.originalPath);
                foreach(var path in session.LoadedSources)result.SourceBundles.Add(path);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception e)when(e is not OutOfMemoryException){result.Error=e.Message;Logger.Warning("Original lobby scene: "+e.Message);}
            return result;
        }
        private static T Resolve<T>(JToken ptr,SerializedFile file)where T:Object=>ptr!=null && new PPtr<T>((int)ptr["m_FileID"],(long)ptr["m_PathID"],file).TryGet(out var value)?value:null;
        private static float F(JToken token,string name,float fallback=0)=>(float?)token?[name]??fallback;
        private static NM World(Transform t)
        {
            var seen=new HashSet<Transform>();var world=NM.Identity;
            while(t!=null && seen.Add(t)){var p=t.m_LocalPosition;var r=t.m_LocalRotation;var s=t.m_LocalScale;
                world*=NM.CreateScale(s.X,s.Y,s.Z)*NM.CreateFromQuaternion(new NQ(r.X,r.Y,r.Z,r.W))*NM.CreateTranslation(p.X,p.Y,p.Z);if(!t.m_Father.TryGet(out t))break;}
            return world;
        }
        private static string Path(Transform t)
        {
            var names=new List<string>();var seen=new HashSet<Transform>();
            while(t!=null && seen.Add(t)){if(t.m_GameObject.TryGet(out var go))names.Add(go.m_Name);if(!t.m_Father.TryGet(out t))break;}
            names.Reverse();return string.Join('/',names);
        }
    }
}
