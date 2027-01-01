using AnimeStudio.Yuna;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class PreviewRegressionChecks
{
    public static void CheckAtlasReferences(string root)
    {
        string path = Path.Combine(root, "atlas-reference.pack");
        using (var output = File.Create(path))
        using (var writer = new BinaryWriter(output, Encoding.UTF8))
        {
            writer.Write("PLPcK"u8); writer.Write(new byte[33]);
            foreach (var (name, text) in new[]
            {
                ("effect/test.atlas", "shared/first.atlas\r\n"), ("effect/shared/first.atlas", "final.atlas\n"),
                ("effect/shared/final.atlas", "texture.sct\nsize: 8,8\nformat: RGBA8888\nfilter: Linear,Linear\nrepeat: none\n"),
                ("effect/cycle-a.atlas", "cycle-b.atlas\n"), ("effect/cycle-b.atlas", "cycle-a.atlas\n"),
                ("effect/invalid.atlas", "../outside.atlas\n"), ("effect/missing.atlas", "not-found.atlas\n")
            })
            {
                byte[] nameBytes = Encoding.UTF8.GetBytes(name), bytes = Encoding.UTF8.GetBytes(text);
                writer.Write(19 + nameBytes.Length + bytes.Length); writer.Write((byte)2); writer.Write((byte)nameBytes.Length);
                writer.Write(bytes.Length); writer.Write(new byte[5]); writer.Write(nameBytes); writer.Write(bytes); writer.Write(new byte[8]);
            }
        }
        using var archive = YunaPackage.Open(path, cacheDirectory: Path.Combine(root, "atlas-reference-cache"));
        var resolved = YunaSpineAtlas.Resolve(archive, new YunaEntry("effect/test.scsp", 0, 0));
        if (resolved.Entry.Path != "effect/shared/final.atlas" || !resolved.Text.StartsWith("texture.sct")) throw new Exception("Nested atlas reference did not resolve relative to its owner");
        foreach (string invalid in new[] { "effect/cycle-a.atlas", "effect/invalid.atlas", "effect/missing.atlas" })
        {
            bool rejected = false;
            try { YunaSpineAtlas.Resolve(archive, archive.FindEntry(invalid)!); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { rejected = true; }
            if (!rejected) throw new Exception("Invalid atlas reference was accepted: " + invalid);
        }
        Console.WriteLine("PASS nested relative atlas references; cycles, unsafe paths and missing targets fail explicitly");
    }
    public static int Run(string source)
    {
        string root = Path.GetFullPath("artifacts/YunaChecks");
        CheckAtlasReferences(root);
        using var archive = YunaPackage.Open(source, cacheDirectory: Path.Combine(root, "real-cache"));
        CheckInputOverride(archive, root);
        int failed = 0;
        foreach (string path in new[] { "camera/1006008_cha_node.scsp", "camera/1005006_fatal_cm_shake.scsp", "node/1006008_cha_node.scsp",
            "fields/b_earth_outdoor0_3/sky.scsp", "effect/common_buff_front.scsp", "effect/common_buff_back.scsp",
            "effect/hit_pierce_poison_s2.scsp", "face/portrait/1049.scsp", "card/unique_1021_02.scsp",
            "effect/tenebria_1069_u3_attack_target_b2.scsp", "effect/nihilum_void_search_3000255_eff.scsp", "model/1008001.scsp" })
        {
            try
            {
                var player = YunaSpinePlayer.LoadAsync(archive, archive.FindEntry(path)!).GetAwaiter().GetResult();
                player.Loop = false; player.Seek(player.Duration * .5f); var pixels = player.Render(800, 400);
                if (path.StartsWith("camera/") || path.StartsWith("node/"))
                {
                    if (!player.IsNodeAnimation || player.PageCount != 0 || !player.NodePose.Contains("회전")) throw new Exception("Texture-free data was not classified and visualized");
                    string pose = player.NodePose; player.Seek(player.Duration * .9f);
                    if (pose == player.NodePose) throw new Exception("Node animation did not move across the timeline");
                }
                else if (player.TriangleCount == 0) throw new Exception("Visual skeleton produced no triangles");
                if (path == "fields/b_earth_outdoor0_3/sky.scsp" && (player.Data.Events.Count != 1
                    || !player.Data.Animations.Items[0].Timelines.Any(t => t is Spine.EventTimeline))) throw new Exception("Event timeline was lost");
                if (path == "fields/b_earth_outdoor0_3/sky.scsp")
                {
                    var json = System.Text.Json.Nodes.JsonNode.Parse(YunaSpine.ConvertToJsonAsync(archive.Read(archive.FindEntry(path)!)).GetAwaiter().GetResult())!;
                    int checkedRegions = 0;
                    foreach (var skinNode in json["skins"]!.AsArray())
                        foreach (var (slot, attachments) in skinNode!["attachments"]!.AsObject())
                            foreach (var (name, value) in attachments!.AsObject())
                                if (value?["_yunaVertices"] is System.Text.Json.Nodes.JsonArray vertices && vertices.Count == 8
                                    && player.Data.FindSkin(skinNode["name"]!.GetValue<string>()).GetAttachment(player.Data.FindSlotIndex(slot), name) is Spine.RegionAttachment region)
                                {
                                    float difference = region.Offset.Zip(vertices, (a, b) => Math.Abs(a - b!.GetValue<float>())).Max();
                                    if (difference > .05f) throw new Exception($"Compiled region coordinates differ from runtime: {name}, {difference}");
                                    checkedRegions++;
                                }
                    if (checkedRegions == 0) throw new Exception("Compiled region coordinates were not checked");
                    Console.WriteLine($"PASS {checkedRegions} compiled region quads match runtime bone-local geometry");
                }
                var bitmap = BitmapSource.Create(800, 400, 96, 96, PixelFormats.Bgra32, null, pixels, 800 * 4);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(root, "bulk-" + path.Replace('/', '_') + ".png")); png.Save(file);
                Console.WriteLine($"PASS bulk regression {path} ({player.TriangleCount} triangles; {player.TextureNotes.Length} notes)");
            }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + path + "\n" + ex); }
        }
        foreach (string path in new[] { "effect/adelheid_unique_technical_attack_target_firework8.scsp", "background/story/hyperion_corridor.scsp", "story_loading/model/hyperion_corridor.scsp" })
        {
            var entry = archive.FindEntry(path)!;
            try
            {
                File.WriteAllText(Path.Combine(root, "regression-" + path.Replace('/', '_') + ".json"), YunaSpine.ConvertToJsonAsync(archive.Read(entry)).GetAwaiter().GetResult());
                var player = YunaSpinePlayer.LoadAsync(archive, entry).GetAwaiter().GetResult();
                if (path.StartsWith("effect/", StringComparison.Ordinal) && YunaSpineAtlas.Resolve(archive, entry).Entry.Path != "effect/adel_firework.atlas") throw new Exception("Shared effect atlas was not resolved");
                if (path == "background/story/hyperion_corridor.scsp" && player.TextureNotes.Length != 1) throw new Exception("Texture resolution difference was not recorded");
                int best = 0; byte[] pixels = [];
                foreach (string animation in player.Animations)
                {
                    player.SetAnimation(animation);
                    for (int probe = 0; probe < 8; probe++)
                    {
                        player.Seek(player.Duration * probe / 8); var frame = player.Render(800, 400);
                        if (player.TriangleCount > best) { best = player.TriangleCount; pixels = frame.ToArray(); }
                    }
                    Console.WriteLine($"ANIMATION {animation} duration={player.Duration} peakTriangles={best}");
                }
                if (best == 0) throw new Exception("No visible triangles across the animation timeline");
                var bitmap = BitmapSource.Create(800, 400, 96, 96, PixelFormats.Bgra32, null, pixels, 800 * 4);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(root, "regression-" + path.Replace('/', '_') + ".png")); png.Save(file);
                Console.WriteLine("PASS preview " + path + $" ({best} triangles)");
            }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + path + "\n" + ex); }
        }
        foreach (string path in new[] { "background/story/hyperion_corridor.sct", "story_loading/model/hyperion_corridor.sct" })
        {
            var image = YunaTexture.Decode(archive.Read(archive.FindEntry(path)!));
            var bitmap = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Bgra, image.Width * 4);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(root, "regression-" + path.Replace('/', '_') + ".png")); png.Save(file);
            Console.WriteLine($"TEXTURE {path} {image.Width} x {image.Height}");
        }
        return failed == 0 ? 0 : 1;
    }
    private static void CheckInputOverride(YunaPackage real, string root)
    {
        byte[] raw = YunaTexture.Decompress(real.Read(real.FindEntry("camera/1006008_cha_node.scsp")!));
        int at = raw.AsSpan().IndexOf("3.8.79.scsp"u8);
        if (at < 0) throw new Exception("Missing version fixture");
        "3.7.99.scsp"u8.CopyTo(raw.AsSpan(at));
        using var compressed = new MemoryStream(); compressed.WriteByte(0xF0);
        int remaining = raw.Length - 15; while (remaining >= 255) { compressed.WriteByte(255); remaining -= 255; } compressed.WriteByte((byte)remaining); compressed.Write(raw);
        using var block = new MemoryStream(); using (var writer = new BinaryWriter(block, Encoding.UTF8, true)) { writer.Write(raw.Length); writer.Write((int)compressed.Length); writer.Write(compressed.ToArray()); }
        string path = Path.Combine(root, "input-override.pack");
        using (var stream = File.Create(path))
        using (var writer = new BinaryWriter(stream))
        {
            byte[] name = "node/wrong.scsp"u8.ToArray(), bytes = block.ToArray();
            writer.Write("PLPcK"u8); writer.Write(new byte[33]); writer.Write(19 + name.Length + bytes.Length); writer.Write((byte)2); writer.Write((byte)name.Length);
            writer.Write(bytes.Length); writer.Write(new byte[5]); writer.Write(name); writer.Write(bytes); writer.Write(new byte[8]);
        }
        using var archive = YunaPackage.Open(path, cacheDirectory: Path.Combine(root, "input-override-cache")); var entry = archive.FindEntry("node/wrong.scsp")!;
        bool autoRejected = false; try { YunaSpinePlayer.LoadAsync(archive, entry).GetAwaiter().GetResult(); } catch (NotSupportedException) { autoRejected = true; }
        var player = YunaSpinePlayer.LoadAsync(archive, entry, inputVersion: "3.8").GetAwaiter().GetResult();
        if (!autoRejected || !player.IsNodeAnimation || player.Data.Version != "3.7.99") throw new Exception("Yuna manual input reader did not override Auto without rewriting the detected version");
        Console.WriteLine("PASS Yuna Auto rejects mismatched header; manual 3.8 reads compatible layout and preserves original metadata");
    }
}
