using AnimeStudio.Yuna;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

try
{
    if (args.Contains("--full-preview-audit")) return await FullPreviewAudit.Run(args[0], args.Contains("--retry"));
    if (args.Contains("--inspect-scsp"))
    {
        using var archive = YunaPackage.Open(args[0], cacheDirectory: Path.GetFullPath("artifacts/YunaChecks/real-cache"));
        foreach (string path in args.Skip(2))
        {
            byte[] input = archive.Read(archive.FindEntry(path)!);
            string target = Path.GetFullPath("artifacts/YunaChecks/inspect-" + path.Replace('/', '_'));
            if (!path.EndsWith(".scsp", StringComparison.OrdinalIgnoreCase)) { File.WriteAllBytes(target, input); continue; }
            File.WriteAllBytes(target + ".raw", YunaTexture.Decompress(input));
            try { File.WriteAllText(target + ".json", await YunaSpine.ConvertToJsonAsync(input)); }
            catch (Exception ex) { Console.WriteLine(ex); }
            try { var player = await YunaSpinePlayer.LoadAsync(archive, archive.FindEntry(path)!); Console.WriteLine($"LOADED {path}: {player.PageCount} pages; {player.Animations.Length} animations; node={player.IsNodeAnimation}"); }
            catch (Exception ex) { Console.WriteLine(ex); }
            Console.WriteLine(target);
        }
        return 0;
    }
    if (args.Contains("--preview-regressions")) return PreviewRegressionChecks.Run(args[0]);
    string root = Path.GetFullPath("artifacts/YunaChecks"); Directory.CreateDirectory(root);
    void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS " + message); }
    void Fails(Action action, string message) { bool failed = false; try { action(); } catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or ArgumentException or OperationCanceledException) { failed = true; } Check(failed, message); }
    YunaSpinePlayer FixturePlayer(bool clipped, Spine.BlendMode blend, bool delayed = false)
    {
        var data = new Spine.SkeletonData(); var bone = new Spine.BoneData(0, "root", null); data.Bones.Add(bone);
        var clipSlot = new Spine.SlotData(0, "mask", bone) { AttachmentName = clipped ? "mask" : null };
        var quadSlot = new Spine.SlotData(1, "quad", bone) { AttachmentName = "quad", BlendMode = blend };
        data.Slots.Add(clipSlot); data.Slots.Add(quadSlot);
        var page = new Spine.AtlasPage { width = 1, height = 1, rendererObject = new YunaImage(1, 1, [0, 0, 255, 128]) };
        var region = new Spine.AtlasRegion { page = page, name = "quad", width = 1, height = 1, originalWidth = 1, originalHeight = 1, u2 = 1, v2 = 1 };
        var quad = new Spine.RegionAttachment("quad") { RendererObject = region, Width = 8, Height = 8 };
        quad.SetUVs(0, 0, 1, 1, false); quad.UpdateOffset();
        var mask = new Spine.ClippingAttachment("mask") { EndSlot = quadSlot, WorldVerticesLength = 8, Vertices = [-2, -2, -2, 2, 2, 2, 2, -2] };
        var skin = new Spine.Skin("default"); skin.SetAttachment(0, "mask", mask); skin.SetAttachment(1, "quad", quad);
        data.Skins.Add(skin); data.DefaultSkin = skin;
        if (delayed)
        {
            var color = new Spine.ColorTimeline(2) { SlotIndex = 1 };
            color.SetFrame(0, 0, 1, 1, 1, 0); color.SetFrame(1, 1, 1, 1, 1, 1);
            data.Animations.Add(new Spine.Animation("fade", new Spine.ExposedList<Spine.Timeline> { color }, 1));
        }
        var atlas = new Spine.Atlas([page], [region]);
        return (YunaSpinePlayer)typeof(YunaSpinePlayer).GetConstructor(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [typeof(Spine.Atlas), typeof(Spine.SkeletonData)], null)!.Invoke([atlas, data]);
    }
    var normal = FixturePlayer(false, Spine.BlendMode.Normal).Render(64, 64);
    var clipped = FixturePlayer(true, Spine.BlendMode.Normal).Render(64, 64);
    var red = Enumerable.Range(0, 4096).Where(i => normal[i * 4 + 2] != 25).ToArray();
    var masked = Enumerable.Range(0, 4096).Where(i => clipped[i * 4 + 2] != 25).ToArray();
    Check(red.Length > 3000 && red.Select(i => normal[i * 4 + 2]).Distinct().Single() == 140, "transparent triangles share edges without seams or double blending");
    Check(masked.Length > 700 && masked.Length < 900 && clipped[(4 * 64 + 4) * 4 + 2] == 25, "Spine clipping masks discard pixels outside their polygon");
    byte center = normal[(32 * 64 + 32) * 4 + 2];
    Check(FixturePlayer(false, Spine.BlendMode.Additive).Render(64, 64)[(32 * 64 + 32) * 4 + 2] > center
        && FixturePlayer(false, Spine.BlendMode.Multiply).Render(64, 64)[(32 * 64 + 32) * 4 + 2] < center, "additive and multiply slots use their own blend modes");
    var delayed = FixturePlayer(false, Spine.BlendMode.Normal, true); delayed.Render(64, 64); delayed.Loop = false; delayed.Seek(1);
    var delayedPixels = delayed.Render(64, 64);
    int delayedVisible = Enumerable.Range(0, 4096).Count(i => delayedPixels[i * 4 + 2] != 25);
    Check(delayedVisible > 3000 && delayedVisible < 3500, "effects with an invisible first frame fit automatically when content appears");
    byte[] payload = Enumerable.Range(0, 200_000).Select(i => (byte)(i * 17)).ToArray();
    using var pack = new MemoryStream(); using (var w = new BinaryWriter(pack, Encoding.UTF8, true))
    {
        w.Write("PLPcK"u8); w.Write(new byte[33]);
        foreach (var (name, bytes) in new[] { ("folder/한글.bin", payload), ("small.txt", "hello"u8.ToArray()), ("../escape.bin", new byte[] { 1 }) })
        {
            byte[] path = Encoding.UTF8.GetBytes(name); w.Write((uint)(19 + path.Length + bytes.Length)); w.Write((byte)2); w.Write((byte)path.Length);
            w.Write((uint)bytes.Length); w.Write(new byte[5]); w.Write(path); w.Write(bytes); w.Write(new byte[8]);
        }
    }
    var original = pack.ToArray(); var encrypted = original.ToArray(); uint state = 0x24D1C; byte[] key = new byte[129];
    for (int i = 0; i < key.Length; i++) { state = unchecked(state * 0x41C64E6D) & 0x7FFFFFFF; key[i] = (byte)(state >> 16); }
    for (int i = 0; i < encrypted.Length; i++) encrypted[i] ^= key[i % 129];
    string fixture = Path.Combine(root, "split/data.pack"); Directory.CreateDirectory(Path.GetDirectoryName(fixture)!);
    foreach (string old in Directory.GetFiles(Path.GetDirectoryName(fixture)!, "data.pack*")) File.Delete(old);
    int[] edges = [0, 41, 58, 300, 100_001, encrypted.Length];
    for (int i = 0; i < edges.Length - 1; i++) File.WriteAllBytes(fixture + (i == 0 ? "" : "~" + i), encrypted[edges[i]..edges[i + 1]]);
    string cache = Path.Combine(root, "cache"); if (Directory.Exists(cache)) foreach (string file in Directory.GetFiles(cache)) File.Delete(file);
    using (var archive = YunaPackage.Open(fixture, cacheDirectory: cache))
    {
        Check(archive.PartCount == 5 && archive.Encrypted && !archive.Cached && archive.Entries.Count == 2, "split encrypted archive scans across header/name/payload boundaries and rejects traversal");
        var entry = archive.Entries.Single(e => e.Type == "BIN");
        Check(archive.Read(entry).SequenceEqual(payload), "absolute XOR phase is correct across split files");
        string output = Path.Combine(root, "export-" + Guid.NewGuid().ToString("N"));
        Check(archive.Export(entry, output) && File.ReadAllBytes(Path.Combine(output, "folder/한글.bin")).SequenceEqual(payload), "selected file exports with original Unicode path and bytes");
        Check(!archive.Export(entry, output), "existing files are preserved");
        Fails(() => archive.Read(entry, 100), "preview has a bounded allocation limit");
        Fails(() => archive.Export(new("../outside.bin", 0, 1), output), "export cannot escape its destination");
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Fails(() => archive.CopyTo(entry, Stream.Null, cancel.Token), "selection/export cancellation is observed");
    }
    using (var archive = YunaPackage.Open(fixture, cacheDirectory: cache)) Check(archive.Cached && archive.Entries.Count == 2, "unchanged archive reopens through metadata cache");
    string index = Directory.GetFiles(cache, "*.index").Single(); var damaged = File.ReadAllBytes(index); damaged[damaged.Length / 2] ^= 0x80; File.WriteAllBytes(index, damaged);
    using (var archive = YunaPackage.Open(fixture, cacheDirectory: cache)) Check(!archive.Cached && archive.Read(archive.Entries.First()).SequenceEqual(payload), "corrupt checkpoint is rejected and rebuilt from source");
    File.SetLastWriteTimeUtc(fixture, File.GetLastWriteTimeUtc(fixture).AddSeconds(2));
    using (var archive = YunaPackage.Open(fixture, cacheDirectory: cache))
    {
        Check(!archive.Cached, "changed source stamp invalidates cached offsets");
        File.SetLastWriteTimeUtc(fixture, File.GetLastWriteTimeUtc(fixture).AddSeconds(2));
        Fails(() => archive.Read(archive.Entries.First()), "in-place game update prevents reading stale ranges");
    }
    string piece = fixture + "~2"; File.Move(piece, piece + ".backup");
    Fails(() => { using var _ = YunaPackage.Open(fixture, cacheDirectory: cache); }, "missing intermediate split part fails explicitly"); File.Move(piece + ".backup", piece);
    string plain = Path.Combine(root, "plain.pack"); File.WriteAllBytes(plain, original);
    using (var archive = YunaPackage.Open(plain, cacheDirectory: cache)) Check(!archive.Encrypted && archive.Entries.Count == 2, "plain PLPcK is supported");
    foreach (string unsafePath in new[] { "/root.bin", "C:/escape.bin", "a/../../b", "CON.txt", "a/stream:secret", "a./b" })
        Fails(() => YunaPackage.NormalizePath(unsafePath), "unsafe path rejected: " + unsafePath);
    Fails(() => YunaTexture.Decompress(new byte[8]), "malformed LZ4 is rejected");
    Fails(() => YunaDatabase.ConvertToJson(new byte[64]), "invalid DB is rejected rather than exported as empty JSON");
    Fails(() => YunaSpine.ConvertToJsonAsync(new byte[8]).GetAwaiter().GetResult(), "malformed SCSP fails without starting a decoder");
    var invalidScsp = new byte[110]; "scsp"u8.CopyTo(invalidScsp.AsSpan(8));
    using (var compressed = new MemoryStream())
    {
        using (var w = new BinaryWriter(compressed, Encoding.UTF8, true)) { w.Write(110); w.Write(112); w.Write((byte)0xF0); w.Write((byte)95); w.Write(invalidScsp); }
        var before = Directory.GetDirectories(Path.GetTempPath(), "SmithStudio-Yuna-*");
        Fails(() => YunaSpine.ConvertToJsonAsync(compressed.ToArray()).GetAwaiter().GetResult(), "native parser failure is isolated from the host");
        Check(!Directory.GetDirectories(Path.GetTempPath(), "SmithStudio-Yuna-*").Except(before).Any(), "failed native conversion removes temporary files");
    }
    string loosePath = Path.Combine(Path.GetDirectoryName(fixture)!, "data.unpacked/small.txt"); Directory.CreateDirectory(Path.GetDirectoryName(loosePath)!);
    File.WriteAllText(loosePath, "override", new UTF8Encoding(false));
    using (var archive = YunaPackage.Open(fixture, cacheDirectory: cache))
    {
        var entry = archive.Entries.Single(e => e.Path == "small.txt");
        Check(entry.LooseSource == Path.GetFullPath(loosePath) && Encoding.UTF8.GetString(archive.Read(entry)) == "override", "loose resources override packed revisions without applying archive XOR");
        Check(Encoding.UTF8.GetString(archive.ReadPrefix(entry, 4)) == "over", "non-image preview reads only its bounded prefix");
        File.WriteAllText(loosePath, "updated file"); Fails(() => archive.Read(entry), "changed loose resource invalidates the selection");
    }
    File.Delete(loosePath);
    if (args.Length > 0)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var archive = YunaPackage.Open(args[0], cacheDirectory: Path.Combine(root, "real-cache"));
        Check(archive.Entries.Count > 1000 && archive.PartCount == 6, "real Chaos Zero Nightmare six-part package loads");
        Console.WriteLine($"REAL {archive.Entries.Count:N0} files, {archive.Length:N0} bytes, {timer.Elapsed.TotalSeconds:F2}s, cached={archive.Cached}");
        File.WriteAllLines(Path.Combine(root, "types.txt"), archive.Entries.GroupBy(e => e.Type).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}: {g.Count()}"));
        File.WriteAllLines(Path.Combine(root, "entries.tsv"), archive.Entries.Select(e => $"{e.Path}\t{e.Offset}\t{e.Size}"));
        int images = 0;
        foreach (var entry in archive.Entries.Where(e => e.Type is "SCT" or "SCT2").Take(6))
        {
            var image = YunaTexture.Decode(archive.Read(entry));
            Check(image.Width > 0 && image.Bgra.Any(b => b != 0), "real SCT decoded: " + entry.Path);
            var bitmap = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Bgra, image.Width * 4);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(root, "sample-" + images++ + ".png")); png.Save(file);
        }
        Check(images > 0, "at least one real texture preview is available");
        var spine = archive.Entries.First(e => e.Type == "SCSP");
        Check(YunaTexture.Decompress(archive.Read(spine)).Length >= 106, "real SCSP compressed payload reads and decompresses");
        foreach (var entry in archive.Entries.Where(e => e.Type == "SCSP").Take(6))
        {
            string json = YunaSpine.ConvertToJsonAsync(archive.Read(entry)).GetAwaiter().GetResult();
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Check(doc.RootElement.GetProperty("bones").GetArrayLength() > 0, "SCSP becomes Spine JSON: " + entry.Path);
            Console.WriteLine("SPINE " + doc.RootElement.GetProperty("skeleton") + " animations=" + doc.RootElement.GetProperty("animations").EnumerateObject().Count());
            File.WriteAllText(Path.Combine(root, Path.GetFileName(entry.Path) + ".json"), json);
        }
        foreach (var entry in archive.Entries.Where(e => e.Type == "SCSP").Take(6))
        {
            var player = YunaSpinePlayer.LoadAsync(archive, entry).GetAwaiter().GetResult();
            var first = player.Render(640, 640).ToArray();
            if (entry == spine)
            {
                var firstBitmap = BitmapSource.Create(640, 640, 96, 96, PixelFormats.Bgra32, null, first, 640 * 4);
                var firstPng = new PngBitmapEncoder(); firstPng.Frames.Add(BitmapFrame.Create(firstBitmap));
                using var output = File.Create(Path.Combine(root, "spine-first.png")); firstPng.Save(output);
            }
            bool visible = false;
            for (int probe = 0; probe < 5; probe++)
            {
                player.Seek(player.Duration * probe / 5); var frame = player.Render(640, 640);
                visible |= player.TriangleCount > 0 && frame.Where((b, i) => i % 4 != 3).Distinct().Count() > 20;
            }
            Check(player.PageCount > 0 && visible, "real Spine renders textured triangles during its timeline: " + entry.Path);
            float duration = player.Duration; player.Loop = false; player.Seek(duration * .6f);
            var pixels = player.Render(640, 640); var drawTimer = System.Diagnostics.Stopwatch.StartNew();
            for (int frame = 0; frame < 10; frame++) { player.Advance(.016f); player.Render(640, 640); }
            Console.WriteLine($"RENDER {entry.Path}: {player.TriangleCount} triangles, {player.Animations.Length} animations, {drawTimer.Elapsed.TotalMilliseconds / 10:F1} ms/frame");
            Check(ReferenceEquals(pixels, player.Render(640, 640)), "Spine frame buffer is reused");
            string name = Path.GetFileNameWithoutExtension(entry.Path);
            var rendered = BitmapSource.Create(640, 640, 96, 96, PixelFormats.Bgra32, null, pixels, 640 * 4);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(rendered));
            using (var output = File.Create(Path.Combine(root, "spine-" + name + ".png"))) png.Save(output);
            if (entry == spine)
            {
                Check(!first.SequenceEqual(pixels), "Spine animation changes the rendered pose over time");
                player.Loop = true; player.Seek(player.Duration - .05f); player.Advance(.2f); float time = player.Seconds; player.SetSkin("angry");
                Check(Math.Abs(player.Seconds - time) < .001, "changing skin preserves playback time after an animation loop");
            }
        }
        foreach (var entry in archive.Entries.Where(e => e.Type == "DB").Take(6))
        {
            var bytes = archive.Read(entry); var copy = bytes.ToArray(); string json = YunaDatabase.ConvertToJson(bytes);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            Check(doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array && bytes.SequenceEqual(copy), "DB converts to JSON without changing input: " + entry.Path);
            Console.WriteLine("DB rows=" + doc.RootElement.GetArrayLength());
            File.WriteAllText(Path.Combine(root, Path.GetFileName(entry.Path) + ".json"), json);
        }
        var atlas = archive.Entries.First(e => e.Type == "ATLAS");
        var dbset = archive.Entries.Single(e => e.Path == "db/cond_timing.db");
        using (var combined = System.Text.Json.JsonDocument.Parse(YunaDatabase.ConvertToJson(archive, dbset)))
        {
            string[] references = Encoding.UTF8.GetString(archive.Read(dbset)).Split('\n').Skip(1).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => "db/" + l.Split('\t')[0]).ToArray();
            int expected = 0;
            foreach (string name in references)
            {
                using var table = System.Text.Json.JsonDocument.Parse(YunaDatabase.ConvertToJson(archive.Read(archive.Entries.Single(e => e.Path == name))));
                expected += table.RootElement.GetArrayLength();
            }
            Check(expected > 0 && combined.RootElement.GetArrayLength() == expected, "DBSET follows all referenced tables and combines their rows");
        }
        Console.WriteLine("ATLAS " + atlas.Path + "\n" + Encoding.UTF8.GetString(archive.ReadPrefix(atlas, 400)));
        if (args.Contains("--audit"))
        {
            int passed = 0; var failures = new List<string>();
            foreach (var entry in archive.Entries.Where(e => e.Type == "SCSP").Where((e, i) => i % 127 == 0).Take(100)
                .Concat(archive.Entries.Where(e => e.Type == "DB").Where((e, i) => i % 29 == 0).Take(30)))
            {
                try
                {
                    string json = entry.Type == "SCSP" ? YunaSpine.ConvertToJsonAsync(archive.Read(entry)).GetAwaiter().GetResult() : YunaDatabase.ConvertToJson(archive, entry);
                    using var doc = System.Text.Json.JsonDocument.Parse(json); passed++;
                }
                catch (Exception ex) { failures.Add(entry.Path + ": " + ex.Message); }
            }
            Console.WriteLine($"AUDIT passed={passed} failed={failures.Count}");
            File.WriteAllLines(Path.Combine(root, "conversion-audit.txt"), failures);
        }
        var bank = archive.Entries.First(e => e.Type == "BANK" && e.LooseSource != null);
        Check(archive.ReadPrefix(bank, 4).SequenceEqual("RIFF"u8.ToArray()), "external FMOD bank is included and remains byte-identical");
    }
    Console.WriteLine("All Yuna checks passed."); return 0;
}
catch (Exception e) { Console.Error.WriteLine(e); return 1; }
