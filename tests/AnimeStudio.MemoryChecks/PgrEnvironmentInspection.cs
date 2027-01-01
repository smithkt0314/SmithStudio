using AnimeStudio;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

static class PgrEnvironmentInspection
{
    internal static void Run(FolderAssetCatalog catalog, string[] queries)
    {
        var output=Path.GetFullPath("artifacts/pgr-lobby");Directory.CreateDirectory(output);
        var keywords=new Regex(@"lighting|renderpipeline|render_pipeline|renderprofile|render_profile|globalshader|global_shader|postprocess|post_process|skinramp|cubemap|colorgrading|lobby|mainui|main_ui|displayroom|display_room",RegexOptions.IgnoreCase|RegexOptions.Compiled);
        if(queries.Length==0)
        {
            using var inventory=new StreamWriter(Path.Combine(output,"environment-inventory.tsv"));inventory.WriteLine("Index\tType\tName\tContainer\tSource\tCAB\tPathID\tBytes");
            int matches=0;
            for(int i=0;i<catalog.TotalCount;i++)
            {
                var e=catalog.Read(i,false);
                if(e.Type is not (ClassIDType.MonoBehaviour or ClassIDType.MonoScript or ClassIDType.TextAsset or ClassIDType.Texture2D or ClassIDType.Material or ClassIDType.Light or ClassIDType.Camera))continue;
                if(!keywords.IsMatch(e.Name+" "+e.Container))continue;
                inventory.WriteLine($"{e.Index}\t{e.Type}\t{e.Name}\t{e.Container}\t{e.Source}\t{e.SerializedFileName}\t{e.PathID}\t{e.SerializedSize}");matches++;
            }
            Console.WriteLine($"ENVIRONMENT INVENTORY matches={matches}");
            return;
        }
        using var session=new CatalogAssetSession(catalog);
        if(queries[0]=="inspect-animator")
        {
            foreach(var entry in catalog.FindAssets(e=>e.Type==ClassIDType.Animator && e.Name.Contains(queries[1],StringComparison.OrdinalIgnoreCase),8))
            {
                var animator=(Animator)session.Load(entry);var model=new ModelConverter(animator,new ModelConverter.Options {game=catalog.Game,convertTextures=false,materials=new(),uvs=Enumerable.Range(0,8).ToDictionary(i=>"UV"+i,i=>(true,0))},Array.Empty<AnimationClip>());
                Console.WriteLine($"ANIMATOR {entry.Name} meshes={model.MeshList.Count} vertices={model.MeshList.Sum(m=>m.VertexList.Count)} source={entry.Source} CAB={entry.SerializedFileName} PathID={entry.PathID} container={entry.Container}");
                if(animator.m_GameObject.TryGet(out var go))Console.WriteLine("ROOT "+go.m_Name+" children="+go.m_Transform.m_Children.Count+" hierarchy="+animator.m_HasTransformHierarchy);
            }
            return;
        }
        if(queries[0]=="export-clips")
        {
            var animator=catalog.FindAssets(e=>e.Type==ClassIDType.Animator && e.Name=="R3KalieninaMd010031",1)[0];
            var count=catalog.Count;var first=catalog.Read(0);
            using var exporter=new CatalogAnimatorExporter(catalog,animator,new ModelConverter.Options {
                game=catalog.Game,imageFormat=ImageFormat.Png,convertTextures=false,materials=new(),
                uvs=Enumerable.Range(0,8).ToDictionary(i=>"UV"+i,i=>(true,0))},CancellationToken.None);
            var found=exporter.FindClips(CancellationToken.None);
            if(catalog.Count!=count || catalog.Read(0)!=first)throw new Exception("Export clip lookup changed browser filters/selection indices");
            var selected=found.Assets.Where(e=>e.Name.Contains("BoardAct1004") || e.Name.Contains("Stand01")).Take(2).ToArray();
            if(selected.Length<2)selected=found.Assets.Take(2).ToArray();
            if(selected.Length!=2 || found.Matches<selected.Length)throw new Exception("Compatible clip list missing");
            var target=Path.Combine(output,"separate-clip-export");
            var options=new Fbx.ExportOptions {exportAllNodes=true,exportSkins=true,exportAnimations=true,exportBlendShape=true,scaleFactor=1,fbxFormat=0,fbxVersion=3,boneSize=1};
            var result=exporter.Export(target,selected,options,true,CancellationToken.None);
            if(result.Written!=3 || result.Errors.Count!=0)throw new Exception("Separate clip export failed: "+string.Join(";",result.Errors));
            var skip=exporter.Export(target,selected,options,false,CancellationToken.None);
            if(skip.Written!=0 || skip.Skipped!=3)throw new Exception("Existing file policy failed");
            Console.WriteLine($"PASS SEPARATE EXPORT compatible={found.Matches} selected={string.Join(',',selected.Select(e=>e.Name))} written={result.Written} skippedExisting={skip.Skipped} unchangedCatalog={count}");
            return;
        }
        if(queries[0]=="scene-detail")
        {
            var illumination=catalog.FindAssets(e=>e.Name=="UiMain3d01" && e.Type==ClassIDType.MonoBehaviour,1)[0];
            var illuminationObject=session.Load(illumination);var info=Newtonsoft.Json.Linq.JObject.FromObject(illuminationObject.ToType())["Info"];
            var ptr=info["XGlobalCubeMap"];
            var cubePointer=new PPtr<AnimeStudio.Object>((int)ptr["m_FileID"],(long)ptr["m_PathID"],illuminationObject.assetsFile);
            if(cubePointer.TryGet(out var cube))
            {
                Console.WriteLine($"CUBE type={cube.type} bytes={cube.byteSize}");
                File.WriteAllText(Path.Combine(output,"lobby-cube.json"),JsonConvert.SerializeObject(cube.ToType(),Formatting.Indented));
                File.WriteAllLines(Path.Combine(output,"lobby-cube.tree.txt"),cube.serializedType.m_Type.m_Nodes.Select(n=>new string(' ',n.m_Level)+n.m_Type+" "+n.m_Name));
            }
            var roots=catalog.FindAssets(e=>e.Type==ClassIDType.GameObject && e.Container.Contains("/ui/scene3dprefab/")
                && e.Name.Equals(Path.GetFileNameWithoutExtension(e.Container),StringComparison.OrdinalIgnoreCase),200);
            File.WriteAllLines(Path.Combine(output,"lobby-roots.tsv"),roots.Select(e=>$"{e.Index}\t{e.Name}\t{e.Container}"));
            foreach(var entry in roots.Where(e=>e.Name.Equals("UiMain3d",StringComparison.OrdinalIgnoreCase) || e.Name.Equals("UiSceneMain02",StringComparison.OrdinalIgnoreCase) || e.Name.Equals("UiMain3dKalie",StringComparison.OrdinalIgnoreCase)))
            {
                var go=(GameObject)session.Load(entry);
                Console.WriteLine($"SCENE ROOT {entry.Index} {entry.Name} {entry.Container}");
                var originalFile=go.assetsFile;
                foreach(var descriptor in originalFile.m_Objects.Where(o=>o.classID==(int)ClassIDType.MonoBehaviour))
                {
                    if(!originalFile.TryGetObject(descriptor.m_PathID,out var component))continue;
                    if(component.serializedType?.m_Type?.m_Nodes?.Any(n=>Regex.IsMatch(n.m_Name,"Camera|CamPos|FieldOfView|RolePos|CharacterPos|LookAt|Fov",RegexOptions.IgnoreCase))!=true)continue;
                    File.WriteAllText(Path.Combine(output,entry.Name+"-component-"+component.m_PathID+".json"),JsonConvert.SerializeObject(component.ToType(),Formatting.Indented));
                    Console.WriteLine($"SCENE COMPONENT {entry.Name} {component.Name} {component.m_PathID}");
                    var componentData=Newtonsoft.Json.Linq.JObject.FromObject(component.ToType());
                    var owner=componentData["m_GameObject"];
                    if(owner!=null && new PPtr<GameObject>((int)owner["m_FileID"],(long)owner["m_PathID"],component.assetsFile).TryGet(out var ownerGo))
                    {
                        var tr=ownerGo.m_Transform;Console.WriteLine($" OWNER {ownerGo.m_Name} pos={tr.m_LocalPosition.X},{tr.m_LocalPosition.Y},{tr.m_LocalPosition.Z} rot={tr.m_LocalRotation.X},{tr.m_LocalRotation.Y},{tr.m_LocalRotation.Z},{tr.m_LocalRotation.W}");
                    }
                    var maps=componentData["CustomLightmap"];
                    if(maps!=null && new PPtr<AnimeStudio.Object>((int)maps["m_FileID"],(long)maps["m_PathID"],component.assetsFile).TryGet(out var lightmaps))
                        File.WriteAllText(Path.Combine(output,entry.Name+"-lightmaps.json"),JsonConvert.SerializeObject(lightmaps.ToType(),Formatting.Indented));
                }
                foreach(var descriptor in originalFile.m_Objects.Where(o=>o.classID==(int)ClassIDType.GameObject))
                    if(originalFile.TryGetObject(descriptor.m_PathID,out var candidateGo) && Regex.IsMatch(candidateGo.Name,"Role|Player|Character|Model|Camera",RegexOptions.IgnoreCase))
                    { var tr=((GameObject)candidateGo).m_Transform;Console.WriteLine($" SCENE NODE {candidateGo.Name} pos={tr.m_LocalPosition.X},{tr.m_LocalPosition.Y},{tr.m_LocalPosition.Z}"); }
                foreach(var file in session.Manager.assetsFileList.ToArray())foreach(var descriptor in file.m_Objects.Where(o=>o.classID==(int)ClassIDType.Camera))
                    if(file.TryGetObject(descriptor.m_PathID,out var camera))File.WriteAllText(Path.Combine(output,entry.Name+"-camera-"+camera.m_PathID+".json"),JsonConvert.SerializeObject(camera.ToType(),Formatting.Indented));
                var sceneModel=new ModelConverter(go,new ModelConverter.Options { game=catalog.Game,exportMaterials=false,convertTextures=false,
                    materials=new(),uvs=Enumerable.Range(0,8).ToDictionary(i=>"UV"+i,i=>(true,0)) },Array.Empty<AnimationClip>());
                Console.WriteLine($"SCENE MODEL meshes={sceneModel.MeshList.Count} vertices={sceneModel.MeshList.Sum(m=>m.VertexList.Count)} scale={sceneModel.RootFrame.LocalScale}");
            }
            catalog.Filter("R3KalieninaMd010031",ClassIDType.Animator,CancellationToken.None);
            var animator=(Animator)session.Load(catalog.Read(0));
            var model=new ModelConverter(animator,new ModelConverter.Options { game=catalog.Game,exportMaterials=false,convertTextures=false,
                materials=new(),uvs=Enumerable.Range(0,8).ToDictionary(i=>"UV"+i,i=>(true,0)) },Array.Empty<AnimationClip>());
            Console.WriteLine($"EXPORT ROOT {model.RootFrame.Name} scale={model.RootFrame.LocalScale.X},{model.RootFrame.LocalScale.Y},{model.RootFrame.LocalScale.Z}");
            var suffix=queries.Length>1?queries[1]:"baseline";
            if(suffix=="fixed")
            {
                catalog.Filter("BoardAct1004",ClassIDType.AnimationClip,CancellationToken.None);
                var clipEntry=Enumerable.Range(0,catalog.Count).Select(i=>catalog.Read(i)).First(e=>e.Container.Contains("r3kalieninamdcommon"));
                var clip=(AnimationClip)session.Load(clipEntry);model.AnimationList.Add(model.ConvertPreviewAnimation(clip));
            }
            var export=Path.Combine(output,"export-unit-"+suffix+".fbx");
            Fbx.Exporter.Export(export,model,new Fbx.ExportOptions { exportAllNodes=true,exportSkins=true,exportBlendShape=true,exportAnimations=true,scaleFactor=1,fbxVersion=3,fbxFormat=1,boneSize=1 });
            Fbx.Exporter.Export(Path.Combine(output,"export-unit-"+suffix+"-binary.fbx"),model,new Fbx.ExportOptions { exportAllNodes=true,exportSkins=true,exportBlendShape=true,exportAnimations=true,scaleFactor=1,fbxVersion=3,fbxFormat=0,boneSize=1 });
            Console.WriteLine("EXPORTED "+export);return;
        }
        if(queries[0]=="scene")
        {
            var entries=catalog.FindAssets(e=>e.Type is ClassIDType.Camera or ClassIDType.Cubemap
                || e.Container.Contains("uiscenemain02",StringComparison.OrdinalIgnoreCase)
                || e.Container.Contains("uimain3dkalie",StringComparison.OrdinalIgnoreCase),50000);
            File.WriteAllLines(Path.Combine(output,"scene-inventory.tsv"),new[]{"Index\tType\tName\tContainer\tCAB\tPathID\tBytes"}.Concat(entries.Select(e=>$"{e.Index}\t{e.Type}\t{e.Name}\t{e.Container}\t{e.SerializedFileName}\t{e.PathID}\t{e.SerializedSize}")));
            Console.WriteLine($"SCENE INVENTORY count={entries.Count} cameras={entries.Count(e=>e.Type==ClassIDType.Camera)} cubes={entries.Count(e=>e.Type==ClassIDType.Cubemap)}");
            foreach(var e in entries.Where(e=>e.Type==ClassIDType.Cubemap).Take(2))
            {
                var obj=session.Load(e);
                File.WriteAllLines(Path.Combine(output,e.Index+"-cube.tree.txt"),obj.serializedType.m_Type.m_Nodes.Select(n=>new string(' ',n.m_Level)+n.m_Type+" "+n.m_Name));
                if(e.SerializedSize<16*1024*1024)File.WriteAllText(Path.Combine(output,e.Index+"-cube.json"),JsonConvert.SerializeObject(obj.ToType(),Formatting.Indented));
                Console.WriteLine($"CUBE {e.Index} {e.SerializedSize} {e.Name} {e.Container}");
            }
            foreach(var e in entries.Where(e=>e.Type==ClassIDType.Camera && e.Container.Contains("ui",StringComparison.OrdinalIgnoreCase)).Take(12))
            {
                var obj=session.Load(e);File.WriteAllText(Path.Combine(output,e.Index+"-camera.json"),JsonConvert.SerializeObject(obj.ToType(),Formatting.Indented));
                Console.WriteLine($"CAMERA {e.Index} {e.Container}");
            }
            return;
        }
        if(queries[0]=="bindings")
        {
            catalog.Filter("",ClassIDType.AnimationClip,CancellationToken.None);
            var open=typeof(CatalogAssetSession).GetMethod("OpenReader",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
            var fast=typeof(AnimationClipBindings).Assembly.GetType("AnimeStudio.AnimationBindingReader").GetMethod("TryRead");
            int fastCount=0;
            var clock=System.Diagnostics.Stopwatch.StartNew();
            for(int i=0;i<catalog.Count;i++)
            {
                var asset=catalog.Read(i);
                var reader=open.Invoke(session,new object[]{asset,CancellationToken.None});
                object[] parameters={reader,null};
                if((bool)fast.Invoke(null,parameters))
                {
                    fastCount++;
                    var signature=(AnimationClipBindings)parameters[1];
                    var complete=AnimationClipBindings.Read((AnimationClip)session.Load(asset));
                    if(!signature.Hashes.SequenceEqual(complete.Hashes) || !signature.Paths.SequenceEqual(complete.Paths)
                        || !(signature.Morphs??Array.Empty<MorphClipBinding>()).SequenceEqual(complete.Morphs??Array.Empty<MorphClipBinding>()))
                        throw new InvalidOperationException("Fast/full binding mismatch: "+asset.Index+" "+asset.Container);
                }
                session.ReleaseParsedObjects();
                if(i%5000==0)Console.WriteLine($"PARITY {i}/{catalog.Count} fast={fastCount} seconds={clock.Elapsed.TotalSeconds:F1}");
            }
            if(fastCount<catalog.Count*.9)throw new InvalidOperationException("Fast reader unexpectedly fell back for most PGR clips: "+fastCount);
            Console.WriteLine($"PASS BINDING PARITY clips={catalog.Count} fast={fastCount} seconds={clock.Elapsed.TotalSeconds:F2}");return;
        }
        if(queries[0]=="preview")
        {
            var environment=PgrPreviewEnvironment.Load(catalog);
            Console.WriteLine($"LOBBY SCENE error={environment.Scene?.Error} meshes={environment.Scene?.Model?.MeshList.Count} cameras={environment.Scene?.Cameras.Count} maps={environment.Scene?.Lightmaps.Count} cube={environment.Lighting.FirstOrDefault()?.Cubemap?.Name}");
            foreach(var camera in environment.Scene?.Cameras??new())Console.WriteLine($"LOBBY CAMERA {camera.Name} pos={camera.Position.X},{camera.Position.Y},{camera.Position.Z} fov={camera.FieldOfView}");
            if(environment.Scene?.Model is {} sceneModel)
            {
                var lines=new List<string>();
                void Frames(ImportedFrame f){lines.Add($"{f.Path}\t{f.LocalPosition.X},{f.LocalPosition.Y},{f.LocalPosition.Z}");for(int i=0;i<f.Count;i++)Frames(f[i]);}
                Frames(sceneModel.RootFrame);File.WriteAllLines(Path.Combine(output,"lobby-frames.tsv"),lines);
                foreach(var group in sceneModel.MaterialList.GroupBy(m=>m.Preview?.ShaderName))Console.WriteLine($"SCENE SHADER {group.Key} count={group.Count()} error={group.First().Preview?.OriginalShaderError}");
            }
            if(environment.Error!=null || environment.Uber==null || environment.Lut==null || environment.BloomPasses.Length<3 || environment.Lighting.Count==0)
                throw new InvalidOperationException("Lobby profile incomplete: "+environment.Error);
            File.WriteAllText(Path.Combine(output,"preview-environment.json"),JsonConvert.SerializeObject(environment,Formatting.Indented));
            Console.WriteLine($"LOBBY PROFILE lights={environment.Lighting.Count} bloomPasses={environment.BloomPasses.Length} lut={environment.Lut.Name}:{environment.Lut.Width}x{environment.Lut.Height} exposure={environment.Exposure} contrast={environment.Contrast} keywords={string.Join(',',environment.Uber.Keywords)}");
            var containers=environment.Lighting.Select(l=>l.Source).Append(environment.ProfilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fixture=Path.GetFullPath("artifacts/animation-material-fixture/PGR_Data/StreamingAssets");
            var sources=catalog.FindAssets(e=>containers.Contains(e.Container) || e.Type==ClassIDType.Texture2D && e.Name==environment.Lut.Name
                || e.Type==ClassIDType.Shader && (e.Container=="assets/product/shader/xbloom.shader" || e.Container=="assets/product/shader/xpostuber.shader"),256)
                .Select(e=>e.Source).Concat(environment.SourceBundles).Distinct().ToArray();
            foreach(var source in sources)File.Copy(source,Path.Combine(fixture,Path.GetFileName(source)),true);
            Console.WriteLine($"LOBBY FIXTURE bundles={sources.Length} addedBytes={sources.Sum(s=>new FileInfo(s).Length)}");
            return;
        }
        if(queries[0]=="lighting")
        {
            foreach(var query in queries.Skip(1))
            {
                catalog.FilterTypes(query,new[]{ClassIDType.MonoBehaviour,ClassIDType.Light,ClassIDType.RenderSettings},CancellationToken.None);
                Console.WriteLine($"LIGHTING QUERY {query} count={catalog.Count}");
                for(int i=0;i<catalog.Count;i++)
                {
                    var entry=catalog.Read(i);var obj=session.Load(entry);var nodes=obj.serializedType?.m_Type?.m_Nodes;
                    if(nodes?.Any(n=>Regex.IsMatch(n.m_Name,@"CharacterLight|NoShadowColor|GlobalLight|SkinRamp|CharacterColorGrading|AmbientColor",RegexOptions.IgnoreCase))==true || entry.Type==ClassIDType.RenderSettings)
                    {
                        Console.WriteLine($"LIGHTING {entry.Index} {entry.Container} {obj.Name}");
                        File.WriteAllText(Path.Combine(output,entry.Index+"-lighting.json"),JsonConvert.SerializeObject(obj.ToType(),Formatting.Indented));
                    }
                    session.ReleaseParsedObjects();
                }
            }
            return;
        }
        foreach(var query in queries)
        {
            catalog.Filter(query,null,CancellationToken.None);
            Console.WriteLine($"ENV QUERY {query} matches={catalog.Count}");
            for(int i=0;i<Math.Min(catalog.Count,100);i++)
            {
                var entry=catalog.Read(i);if(entry.Type is not(ClassIDType.MonoBehaviour or ClassIDType.TextAsset or ClassIDType.Light or ClassIDType.Camera or ClassIDType.AnimationClip))continue;
                try
                {
                    var obj=session.Load(entry);var label=entry.Index+"-"+entry.Type;
                    var name=obj.Name;
                    if(obj is MonoBehaviour mono && mono.m_Script.TryGet(out var script))name+=" / "+script.m_Namespace+"."+script.m_ClassName;
                    var nodes=obj.serializedType?.m_Type?.m_Nodes;
                    Console.WriteLine($"ENV {label} {name} bytes={entry.SerializedSize} tree={nodes?.Count??0} {entry.Container}");
                    if(nodes!=null)File.WriteAllLines(Path.Combine(output,label+".tree.txt"),nodes.Select(n=>new string(' ',n.m_Level)+n.m_Type+" "+n.m_Name+" size="+n.m_ByteSize+" flags="+n.m_MetaFlag));
                    if(entry.SerializedSize<2*1024*1024 && obj is not AnimationClip)
                        File.WriteAllText(Path.Combine(output,label+".json"),JsonConvert.SerializeObject(obj.ToType(),Formatting.Indented));
                }
                catch(Exception e){Console.WriteLine($"ENV ERROR {entry.Index}: {e.Message}");}
            }
        }
    }
}
