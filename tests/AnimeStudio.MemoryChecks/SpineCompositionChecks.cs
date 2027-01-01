using AnimeStudio;
using Newtonsoft.Json;
using System.Numerics;

internal static class SpineCompositionChecks
{
    internal static void Run()
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        foreach (var fixture in new[] { "spine-fixture", "spine-luxiya-fixture" })
        {
            using var catalog = new FolderAssetCatalog(game);
            catalog.Build(Path.GetFullPath("artifacts/" + fixture + "/PGR_Data/StreamingAssets"), false, CancellationToken.None);
            catalog.FilterTypes("", null, CancellationToken.None, includeSpineSkeletons: true);
            var count = catalog.Count;
            if (count != (fixture == "spine-fixture" ? 4 : 3)) throw new Exception("Spine filter did not isolate SkeletonData");
            var ids = Enumerable.Range(0, count).Select(i => catalog.Read(i).Index).ToHashSet();
            catalog.Sort(CatalogSortColumn.Name, true, CancellationToken.None);
            if (!Enumerable.Range(0, count).Select(i => catalog.Read(i).Index).ToHashSet().SetEquals(ids)) throw new Exception("Sorted Spine selection identities changed");
            catalog.FilterTypes("Role", new[] { ClassIDType.Texture2D }, CancellationToken.None, includeSpineSkeletons: true);
            if (catalog.Count != 2) throw new Exception("Spine/type union or text search incorrect");
            catalog.FilterTypes("", new[] { ClassIDType.MonoBehaviour }, CancellationToken.None, includeSpineSkeletons: true);
            if (catalog.Count <= count) throw new Exception("Spine/Mono union unexpectedly restricted normal MonoBehaviour");
            using var session = new CatalogAssetSession(catalog);
            var entry = catalog.FindAssets(e => FolderAssetCatalog.IsSpineSkeletonData(e) && e.Name.Contains("Role"), 1).First();
            var selected = session.Load(entry);
            var single = SpinePreviewLoader.TryLoad(selected, entry, catalog, session) ?? throw new Exception("Missing Spine single preview");
            using var combined = SpinePreviewSceneLoader.Compose(selected, single);
            if (combined.Scenes?.Length != (fixture == "spine-fixture" ? 2 : 5)) throw new Exception("Prefab instances were merged or lost");
            var player = new SpinePreviewPlayer(combined);
            if (player.LayerCount != count || player.VertexCount == 0) throw new Exception("Missing Spine composition layers");
            foreach (var scene in combined.Scenes.Select((s, i) => (s, i)))
            {
                player.SetScene(scene.i); player.Advance(.75f); _ = player.Bounds();
                if (player.LayerCount != scene.s.Layers.Length) throw new Exception("Scene selection layer mismatch");
            }
            player.SetScene(0);
            for (int i = 0; i < 240; i++) player.Advance(1f / 60);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 120; i++) player.Advance(1f / 60);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (allocated != 0) throw new Exception("Steady composition sampling allocated: " + allocated);
            var output = Path.GetFullPath("artifacts/spine-corrected-export/" + Guid.NewGuid().ToString("N"));
            foreach (var candidate in catalog.FindAssets(e => e.Type == ClassIDType.MonoBehaviour && (e.Name.EndsWith("_SkeletonData") || e.Name.EndsWith("_Atlas")), 100))
            {
                var source = session.Load(candidate);
                var owner = SpineSkeletonExporter.ResolveSkeletonData(source) ?? throw new Exception("No export owner: " + candidate.Name);
                if (candidate.Name.EndsWith("_SkeletonData") && owner.m_PathID != candidate.PathID) throw new Exception("SkeletonData export target changed");
                SpineSkeletonExporter.Export(owner, Path.Combine(output, candidate.Name));
                var manifest = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(output, candidate.Name, "spine-export.json")));
                var payload = File.ReadAllText(Path.Combine(output, candidate.Name, (string)manifest["Skeleton"]!));
                if (!payload.Contains("\"bones\"") || !payload.Contains("\"animations\"")) throw new Exception("Export was a Unity reference dump");
            }
            Console.WriteLine($"PASS {fixture}: Spine filter/union/search/sort IDs; {combined.Scenes.Length - 1} distinct prefabs; {count} composed layers; 120-frame allocation={allocated}; direct SkeletonData and Atlas exports contain bones/animations. OUTPUT {output}");
        }
    }
    internal static void Inspect()
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        foreach (var fixture in new[] { "spine-fixture", "spine-luxiya-fixture" })
        {
            using var catalog = new FolderAssetCatalog(game);
            catalog.Build(Path.GetFullPath("artifacts/" + fixture + "/PGR_Data/StreamingAssets"), false, CancellationToken.None);
            using var session = new CatalogAssetSession(catalog);
            var entries = catalog.FindAssets(e => e.Type == ClassIDType.MonoBehaviour, 200);
            var output = Path.GetFullPath("artifacts/spine-composition/" + fixture); Directory.CreateDirectory(output);
            foreach (var entry in entries)
            {
                var mono = (MonoBehaviour)session.Load(entry);
                var json = JsonConvert.SerializeObject(mono.ToType(), Formatting.Indented);
                File.WriteAllText(Path.Combine(output, entry.PathID + ".json"), json);
                Console.WriteLine($"MONO {entry.Name} {entry.PathID} skeleton={SpineSkeletonExporter.IsSkeletonData(mono)} fields={string.Join(',', mono.ToType().Keys.Cast<object>())}");
                if (mono.serializedType?.m_Type?.m_Nodes?.Any(n => n.m_Name == "skeletonDataAsset") == true && mono.m_GameObject.TryGet(out var go))
                {
                    foreach (var component in go.m_Components)
                        if (component.TryGet(out var obj) && obj is Transform transform)
                        {
                            Console.WriteLine($"GRAPHIC {go.Name} {transform.m_PathID} pos={transform.m_LocalPosition} scale={transform.m_LocalScale} parent={transform.m_Father.m_PathID}");
                            Dump(transform, output, new HashSet<long>());
                        }
                }
                if (entry.Name.EndsWith("_SkeletonData") || entry.Name.EndsWith("_Atlas"))
                {
                    var resolved = SpineSkeletonExporter.ResolveSkeletonData(mono);
                    Console.WriteLine($"EXPORT RESOLVE {entry.Name} -> {resolved?.Name} path={resolved?.m_PathID}");
                }
            }
        }
    }
    private static void Dump(Transform node, string output, HashSet<long> seen)
    {
        if (!seen.Add(node.m_PathID)) return;
        File.WriteAllText(Path.Combine(output, "transform-" + node.m_PathID + ".json"), JsonConvert.SerializeObject(node.ToType(), Formatting.Indented));
        if (node.m_GameObject.TryGet(out var go)) File.WriteAllText(Path.Combine(output, "gameobject-" + go.m_PathID + ".json"), JsonConvert.SerializeObject(go.ToType(), Formatting.Indented));
        if (node.m_Father.TryGet(out var parent)) Dump(parent, output, seen);
    }
}
