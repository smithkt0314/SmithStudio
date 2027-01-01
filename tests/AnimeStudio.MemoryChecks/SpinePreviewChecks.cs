using AnimeStudio;
using System.Text;

internal static class SpinePreviewChecks
{
    internal static void Run()
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        using var catalog = new FolderAssetCatalog(game);
        catalog.Build(Path.GetFullPath("artifacts/spine-fixture/PGR_Data/StreamingAssets"), false, CancellationToken.None);
        using var session = new CatalogAssetSession(catalog);
        int checkedAssets = 0;
        foreach (var part in new[] { "Role", "BG", "Fn", "effect" })
        {
            var name = "V48UiMovieCG_Woyuwo_" + part;
            foreach (var assetName in new[] { name, name + ".atlas", name + "_Atlas", name + "_SkeletonData" })
            {
                var entry = catalog.FindAssets(e => e.Name == assetName && e.Type is ClassIDType.TextAsset or ClassIDType.MonoBehaviour, 1).First();
                using var asset = SpinePreviewLoader.TryLoad(session.Load(entry), entry, catalog, session)
                    ?? throw new Exception("Spine selection not detected: " + assetName);
                if (asset.Name != name) throw new Exception("Wrong atlas/skeleton owner: " + assetName);
                var player = new SpinePreviewPlayer(asset);
                if (player.VertexCount == 0 || asset.Pages.Count == 0) throw new Exception("Empty Spine geometry");
                player.Loop = false; player.Advance(player.Duration + 1);
                if (!player.Finished || player.Seconds != player.Duration) throw new Exception("Non-loop timeline did not finish");
                player.Seek(0); player.SetAnimation(null);
                if (player.Duration != 0) throw new Exception("Setup pose timeline unavailable: " + assetName);
                _ = player.Bounds(); // Effect attachments may intentionally be hidden in the setup pose.
                player.SetAnimation(player.Animations[0]);
                foreach (var skin in player.Skins) player.SetSkin(skin);
                for (int i = 0; i < 30; i++) { player.Advance(1f / 60); _ = player.Bounds(); }
                if (asset.Pages.Sum(p => (long)p.Texture.Pixels.Length) > 96L * 1024 * 1024) throw new Exception("Texture budget exceeded");
                checkedAssets++;
            }
        }
        var role = catalog.FindAssets(e => e.Type == ClassIDType.TextAsset && e.Name == "V48UiMovieCG_Woyuwo_Role", 1).First();
        var text = (TextAsset)session.Load(role);
        var original = text.m_Script;
        try
        {
            text.m_Script = Encoding.UTF8.GetBytes("{\"skeleton\":{\"spine\":\"3.7.99\"},\"bones\":[]}");
            try { using var invalid = SpinePreviewLoader.TryLoad(text, role, catalog, session); throw new Exception("Unsupported version accepted"); }
            catch (NotSupportedException) { }
            text.m_Script = Encoding.UTF8.GetBytes("{\"message\":\"ordinary JSON, not skeleton data\"}");
            if (SpinePreviewLoader.TryLoad(text, role, catalog, session) != null) throw new Exception("Ordinary JSON detected as Spine");
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            try { using var invalid = SpinePreviewLoader.TryLoad(text, role, catalog, session, canceled.Token); throw new Exception("Canceled load accepted"); }
            catch (OperationCanceledException) { }
        }
        finally { text.m_Script = original; }
        using var detached = SpinePreviewLoader.TryLoad(text, role, catalog, session);
        session.Dispose();
        // A clipped quad plus a fully excluded quad catches accidental unclipped fallback.
        var clippingJson = """
            {"skeleton":{"hash":"synthetic-test","spine":"4.3.23"},"bones":[{"name":"root"}],
             "slots":[{"name":"mask","bone":"root","attachment":"mask"},{"name":"inside","bone":"root","attachment":"quad"},{"name":"outside","bone":"root","attachment":"quad"}],
             "skins":[{"name":"default","attachments":{
               "mask":{"mask":{"type":"clipping","end":"outside","vertexCount":4,"vertices":[-0.5,-0.5,-0.5,0.5,0.5,0.5,0.5,-0.5]}},
               "inside":{"quad":{"type":"mesh","path":$REGION$,"uvs":[0,0,0,1,1,1,1,0],"triangles":[0,1,2,2,3,0],"vertices":[-1,-1,-1,1,1,1,1,-1]}},
               "outside":{"quad":{"type":"mesh","path":$REGION$,"uvs":[0,0,0,1,1,1,1,0],"triangles":[0,1,2,2,3,0],"vertices":[2,2,2,3,3,3,3,2]}}
             }}]}
            """;
        clippingJson = clippingJson.Replace("$REGION$", Newtonsoft.Json.JsonConvert.SerializeObject(detached.Atlases[0].Regions[0].name));
        var clippingData = new Spine.SkeletonJson(new Spine.AtlasAttachmentLoader(detached.Atlases)).ReadSkeletonData(new StringReader(clippingJson));
        var clipped = new SpinePreviewPlayer(new SpinePreviewAsset { Data = clippingData });
        var clippedBounds = clipped.Bounds();
        if (clipped.VertexCount == 0 || Math.Abs(clippedBounds.Width - 1) > .0001 || Math.Abs(clippedBounds.Height - 1) > .0001)
            throw new Exception("Spine clipping bounds or fully excluded geometry incorrect");
        var independent = new SpinePreviewPlayer(detached);
        for (int i = 0; i < 240; i++) independent.Advance(1f / 60);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++) independent.Advance(1f / 60);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (allocated != 0) throw new Exception("Steady Spine pose sampling allocated: " + allocated);
        Console.WriteLine($"PASS SPINE {checkedAssets} real PGR selections (JSON/atlas/AtlasAsset/SkeletonData), exact ownership, four skeletons, skins, setup pose, non-loop completion, version guard, ordinary JSON, cancellation, clipping/exclusion, detached lifetime and 120-frame zero allocations");
    }
}
