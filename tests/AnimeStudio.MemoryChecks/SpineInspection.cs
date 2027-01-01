using AnimeStudio;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

internal static class SpineInspection
{
    internal static void Run(FolderAssetCatalog catalog)
    {
        var output = Path.GetFullPath("artifacts/spine-inspection"); Directory.CreateDirectory(output);
        var entries = catalog.FindAssets(e => e.Type is ClassIDType.TextAsset or ClassIDType.MonoBehaviour or ClassIDType.MonoScript or ClassIDType.Material or ClassIDType.Texture2D
            && (e.Container.Contains("spine", StringComparison.OrdinalIgnoreCase) || e.Name.Contains("skeleton", StringComparison.OrdinalIgnoreCase)
                || e.Name.EndsWith(".atlas", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".skel", StringComparison.OrdinalIgnoreCase)), 10000);
        File.WriteAllText(Path.Combine(output, "inventory.json"), JsonConvert.SerializeObject(entries, Formatting.Indented));
        Console.WriteLine($"SPINE candidates={entries.Count} types={string.Join(';', entries.GroupBy(e => e.Type).Select(g => g.Key + "=" + g.Count()))}");
        using var session = new CatalogAssetSession(catalog);
        int textCount = 0, monoCount = 0;
        foreach (var entry in entries)
        {
            if (entry.Type == ClassIDType.TextAsset && textCount < 12)
            {
                var text = (TextAsset)session.Load(entry); var head = text.m_Script.AsSpan(0, Math.Min(120, text.m_Script.Length));
                Console.WriteLine($"TEXT {entry.Name} bytes={text.m_Script.Length} container={entry.Container} head={Regex.Replace(Encoding.UTF8.GetString(head), @"[^\x20-\x7e]", ".")}");
                File.WriteAllBytes(Path.Combine(output, $"sample-{textCount++}-{Regex.Replace(entry.Name, @"[^\w.\-]", "_")}.bytes"), text.m_Script);
            }
            if (entry.Type == ClassIDType.MonoBehaviour && entry.Container.Contains("/ui/spine/") && monoCount < 8)
            {
                var mono = (MonoBehaviour)session.Load(entry);
                var json = JsonConvert.SerializeObject(mono.ToType(), Formatting.Indented);
                Console.WriteLine($"MONO {entry.Name} container={entry.Container} head={json[..Math.Min(500, json.Length)]}");
                File.WriteAllText(Path.Combine(output, $"mono-{monoCount++}.json"), json);
            }
        }
        var target = entries.First(e => e.Type == ClassIDType.MonoBehaviour && e.Name == "V48UiMovieCG_Woyuwo_Role_SkeletonData");
        using var preview = SpinePreviewLoader.TryLoad(session.Load(target), target, catalog, session)
            ?? throw new Exception("Actual Spine SkeletonDataAsset was not detected");
        var sources = session.LoadedSources.ToArray();
        var fixture = Path.GetFullPath("artifacts/spine-fixture/PGR_Data/StreamingAssets"); Directory.CreateDirectory(fixture);
        foreach (var source in sources) File.Copy(source, Path.Combine(fixture, Path.GetFileName(source)), overwrite: true);
        session.Dispose(); // The player must not need an open Unity bundle.
        var player = new SpinePreviewPlayer(preview);
        if (preview.Version != "4.3.23" || player.VertexCount == 0 || preview.Pages.Count == 0) throw new Exception("Actual Spine geometry/atlas unavailable");
        var initial = player.Vertices.AsSpan(0, player.VertexCount * SpinePreviewPlayer.Stride).ToArray();
        var startBounds = player.Bounds();
        player.Advance(.75f);
        var different = player.VertexCount * SpinePreviewPlayer.Stride != initial.Length
            || !player.Vertices.AsSpan(0, initial.Length).SequenceEqual(initial);
        if (!different) throw new Exception("Real Spine animation did not change its pose");
        player.Seek(0);
        if (!player.Vertices.AsSpan(0, initial.Length).SequenceEqual(initial)) throw new Exception("Spine seek did not restore the initial pose");
        foreach (var skin in player.Skins) { player.SetSkin(skin); player.Advance(.016f); _ = player.Bounds(); }
        for (int i = 0; i < 240; i++) { player.Advance(1f / 60); _ = player.Bounds(); }
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++) player.Advance(1f / 60);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var textureBytes = preview.Pages.Sum(p => (long)p.Texture.Pixels.Length);
        if (textureBytes > 96L * 1024 * 1024) throw new Exception("Spine atlas decode budget exceeded");
        Console.WriteLine($"PASS REAL SPINE version={preview.Version} bones={player.BoneCount} vertices={player.VertexCount} batches={player.Batches.Count} pages={preview.Pages.Count} texturesMiB={textureBytes / 1048576.0:F1} animations={string.Join(',',player.Animations)} skins={string.Join(',',player.Skins)} duration={player.Duration} motion={different} sample120Allocated={allocated} fixtureFiles={sources.Length} bounds={startBounds}");
    }
}
