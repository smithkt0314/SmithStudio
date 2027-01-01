using AnimeStudio;
using System.Text.Json;

internal static class ZzzAnimationChecks
{
    internal static void Run(string entriesPath)
    {
        var saved = JsonSerializer.Deserialize<CatalogAsset[]>(File.ReadAllText(entriesPath))!;
        var sources = saved.Select(a => a.Source).Concat(new[] { "1761604491.blk", "351942014.blk", "1147652298.blk" }
            .Select(p => Path.Combine(Path.GetDirectoryName(saved[0].Source)!, p))).Distinct().Where(File.Exists).ToArray();
        using var catalog = new FolderAssetCatalog(GameManager.GetGameByType(GameType.ZZZ));
        catalog.BuildSources(sources, false, CancellationToken.None);
        Check(catalog.FailedFiles == 0, "Source scan failed");
        Console.WriteLine($"PASS catalog: {catalog.LoadedFiles} files, {catalog.Count} assets");
        foreach (var source in new[] { "1265126620.blk", "1557759114.blk" })
        {
            var entry = catalog.FindAssets(a => a.Type == ClassIDType.Animator && a.Name == "Avatar_Female_Size02_Ellen" && a.Source.EndsWith(source), 1).Single();
            using var session = new CatalogAssetSession(catalog);
            var animator = (Animator)session.Load(entry);
            var references = AnimatorClipReferences.Read(animator);
            var model = new ModelConverter(animator, new ModelConverter.Options { game = catalog.Game,
                collectAnimations = false, exportMaterials = false, convertTextures = false, materials = new HashSet<Material>(),
                uvs = Enumerable.Range(0,8).ToDictionary(i => "UV"+i, _ => (true,0)), texs = new Dictionary<string,int>() }, Array.Empty<AnimationClip>());
            Check(model.MeshList.Count > 1 && model.MeshList.Sum(m => m.VertexList.Count) > 20000, "Separate render meshes missing");
            Check(model.MorphList.Count > 0, "Face morph mesh missing");
            var attached = model.CreatePreviewSkeleton(entry.Name);
            Check(catalog.FindCompatibleAnimations(attached, references, CancellationToken.None, updateView:false).Matches > 20, "Export skeleton lost Avatar hash aliases");
            model.DetachPreviewSources();
            var skeleton = model.CreatePreviewSkeleton(entry.Name);
            var result = catalog.FindCompatibleAnimations(skeleton, references, CancellationToken.None, updateView:false);
            var withoutController = catalog.FindCompatibleAnimations(skeleton, Array.Empty<CatalogAssetReference>(), CancellationToken.None, updateView:false);
            Check(result.Matches > 20 && withoutController.Matches > 20, "Compatible body clips missing");
            Check(withoutController.Assets.All(a => !a.Name.Contains("EllenOnCampus") && !a.Name.Contains("_Cam_")), "Different outfit/camera clip accepted");
            Check(!skeleton.MayOwnClip("Avatar_Female_Size02_EllenOnCampus_Ani_Idle"), "Outfit prefix collision");
            Check(!skeleton.MayOwnClip("Avatar_Male_Size03_Lycaon_Ani_Idle"), "Different character accepted");
            Check(result.Assets.Any(a=>!references.Any(r=>r.PathID==a.PathID && r.SerializedFileName==a.SerializedFileName)), "Controller-only restriction remains");
            Console.WriteLine($"PASS {source}: meshes={model.MeshList.Count}, vertices={model.MeshList.Sum(m=>m.VertexList.Count)}, morphs={model.MorphList.Count}, clips={result.Matches}, controllerless={withoutController.Matches}, inspected={result.Inspected}");
            using var clips = new CatalogAssetSession(catalog);
            foreach (var suffix in new[] { "Ani_Attack_Normal_02_04", "Ani_Idle", "Ani_UI_Detail" })
            {
                var clip = result.Assets.First(a=>a.Name.EndsWith(suffix));
                var animation = model.ConvertPreviewAnimation((AnimationClip)clips.Load(clip));
                var player = new ModelAnimationPlayer(model);
                Check(player.TrySetAnimation(animation, out var why), "Clip binding failed: " + why);
                Check(player.Duration > 0 && player.MatchedTracks > 100 && player.UnmatchedTracks == 0, "Incomplete body binding");
                Check(player.MatchedMorphTracks > 0, "Morph curves not bound");
                player.Sample(0); var start = player.Positions.ToArray();
                player.Sample(player.Duration * 0.5f);
                Check(player.Positions.All(p=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z)), "Invalid skinning output");
                Check(player.Positions.Where((p,i)=>System.Numerics.Vector3.DistanceSquared(p,start[i])>1e-8f).Any(), "Pose is static");
                Console.WriteLine($"PASS playback: {clip.Name}, {player.MatchedTracks} bones, {player.MatchedMorphTracks} morphs, {player.Duration:F3}s; vertices move");
            }
        }
        // A failed source must not stay at the front of the reusable import queue.
        var manager = new AssetsManager { Game = catalog.Game, SkipProcess=true };
        try
        {
            try { manager.LoadFiles(new[] { Path.Combine(Path.GetDirectoryName(sources[0])!, "missing-fixture.blk") }, mergeSplitAssets:false); }
            catch(FileNotFoundException) { }
            manager.LoadFiles(new[] { sources.First(p=>p.EndsWith("351942014.blk")) }, mergeSplitAssets:false);
            Check(manager.assetsFileList.Count>0, "A missing source poisoned subsequent loads");
            Console.WriteLine("PASS recovery: a missing source does not poison the next load");
        }
        finally { manager.Clear(); }
    }
    private static void Check(bool condition, string message) { if(!condition) throw new Exception(message); }
}
