using AnimeStudio;
using SmithStudio;
using System.Text;
using System.Buffers.Binary;
using System.Security.Cryptography;
using SkiaSharp;

internal static class SpineInputChecks
{
    public static void Run()
    {
        string root = Path.GetFullPath("artifacts/spine-input-checks"); Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("SMITHSTUDIO_SPINE_SETTINGS", Path.Combine(root, "settings"));
        var unity = new SpineInputSettings("Unity"); unity.Select("3.8");
        var unreal = new SpineInputSettings("Unreal"); unreal.Select("4.3");
        Require(new SpineInputSettings("Unity").Version == "3.8" && new SpineInputSettings("Unreal").Version == "4.3", "workspace reader choices persist independently");
        SpinePreviewLoader.Input.Select("Auto");
        string source = Path.Combine(root, "quad.json");
        const string json = """
        {"skeleton":{"spine":"3.8.79","hash":"fixture"},"bones":[{"name":"root"},{"name":"moving","parent":"root"}],"slots":[{"name":"quad","bone":"moving","attachment":"quad"}],"skins":[{"name":"default","attachments":{"quad":{"quad":{"width":8,"height":8}}}}],"animations":{"move":{"bones":{"moving":{"translate":[{"time":0,"x":0,"y":0},{"time":1,"x":12,"y":0}]}}}}}
        """;
        File.WriteAllText(source, json);
        File.WriteAllText(Path.Combine(root, "quad.atlas"), "quad.png\nsize: 8,8\nformat: RGBA8888\nfilter: Linear,Linear\nrepeat: none\nquad\n  rotate: false\n  xy: 0, 0\n  size: 8, 8\n  orig: 8, 8\n  offset: 0, 0\n  index: -1\n");
        using (var bitmap = new SKBitmap(8, 8)) { bitmap.Erase(SKColors.Red); using var canvas = new SKCanvas(bitmap); using var paint = new SKPaint { Color = SKColors.Blue }; canvas.DrawRect(0, 4, 8, 4, paint); using var image = SKImage.FromBitmap(bitmap); using var bytes = image.Encode(SKEncodedImageFormat.Png, 100); using var file = File.Create(Path.Combine(root, "quad.png")); bytes.SaveTo(file); }
        byte[] original = SHA256.HashData(File.ReadAllBytes(source));
        using (var asset = SpinePreviewLoader.LoadFile(source))
        {
            var player = new SpinePreviewPlayer(asset); Require(player.VertexCount == 6 && player.BoneCount == 2 && player.Animations.SequenceEqual(new[] { "move" }), "Auto selects real 3.8 reader and builds GPU geometry");
            float first = player.Vertices[0]; player.Seek(.5f); Require(Math.Abs(player.Vertices[0] - first - 6) < .01f, "3.8 animation seek changes posed vertices");
            Require(ReferenceEquals(player.Vertices, player.Vertices), "3.8 preview retains reusable vertex buffers");
        }
        File.WriteAllText(source, json.Replace("3.8.79", "3.7.99"));
        byte[] manualSourceHash = SHA256.HashData(File.ReadAllBytes(source));
        bool unsupported = false; try { using var _ = SpinePreviewLoader.LoadFile(source); } catch (NotSupportedException) { unsupported = true; }
        Require(unsupported, "Auto refuses unsupported header versions");
        SpinePreviewLoader.Input.Select("3.8");
        using (var asset = SpinePreviewLoader.LoadFile(source)) Require(new SpinePreviewPlayer(asset).VertexCount == 6 && asset.Version == "3.7.99", "manual selection routes to chosen reader while preserving original metadata");
        Require(SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(manualSourceHash), "manual reader does not rewrite the original version in the source file");
        File.WriteAllText(source, json.Replace("\"spine\":\"3.8.79\",", ""));
        using (var asset = SpinePreviewLoader.LoadFile(source)) Require(new SpinePreviewPlayer(asset).VertexCount == 6 && asset.ReaderVersion == "3.8", "manual reader can open structurally valid JSON with a missing version field");
        File.WriteAllText(source, json); Require(SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(original), "reader selection leaves source bytes unchanged");
        string binary = Path.Combine(root, "empty.skel");
        using (var stream = File.Create(binary))
        {
            void String(string value) { byte[] bytes = Encoding.UTF8.GetBytes(value); stream.WriteByte((byte)(bytes.Length + 1)); stream.Write(bytes); }
            void Float(float value) { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteSingleBigEndian(bytes, value); stream.Write(bytes); }
            String(""); String("3.8.79"); for (int i = 0; i < 4; i++) Float(0); stream.WriteByte(0); stream.WriteByte(0); stream.WriteByte(1); String("root");
            foreach (float value in new[] { 0f, 0, 0, 1, 1, 0, 0, 0 }) Float(value);
            stream.WriteByte(0); stream.WriteByte(0); for (int i = 0; i < 8; i++) stream.WriteByte(0);
        }
        File.Copy(Path.Combine(root, "quad.atlas"), Path.Combine(root, "empty.atlas"), true);
        SpinePreviewLoader.Input.Select("Auto");
        using (var asset = SpinePreviewLoader.LoadFile(binary)) Require(new SpinePreviewPlayer(asset).BoneCount == 1 && asset.Version == "3.8.79", "binary 3.8 version detection and versioned reader");
        string modern = Path.Combine(root, "quad43.json"); File.WriteAllText(modern, json.Replace("3.8.79", "4.3.23"));
        File.Copy(Path.Combine(root, "quad.atlas"), Path.Combine(root, "quad43.atlas"), true);
        using (var asset = SpinePreviewLoader.LoadFile(modern))
        {
            var player = new SpinePreviewPlayer(asset); Require(asset.ReaderVersion == "4.3" && player.VertexCount == 6, "Auto dispatches 4.3 to the original modern runtime");
            float first = player.Vertices[0]; player.Seek(.5f); Require(Math.Abs(player.Vertices[0] - first - 6) < .01f, "4.3 input still samples animation correctly");
        }
        string modernJson = File.ReadAllText(modern); File.WriteAllText(modern, modernJson.Replace("\"spine\":\"4.3.23\",", ""));
        byte[] modernHash = SHA256.HashData(File.ReadAllBytes(modern)); SpinePreviewLoader.Input.Select("4.3");
        using (var asset = SpinePreviewLoader.LoadFile(modern)) Require(new SpinePreviewPlayer(asset).VertexCount == 6 && asset.Version == "감지 실패", "manual 4.3 reads an unversioned JSON without misreporting the detected version");
        Require(SHA256.HashData(File.ReadAllBytes(modern)).SequenceEqual(modernHash), "manual 4.3 leaves source metadata untouched");
        File.WriteAllText(modern, modernJson); SpinePreviewLoader.Input.Select("Auto");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        bool stopped = false; try { using var _ = SpinePreviewLoader.LoadFile(source, canceled.Token); } catch (OperationCanceledException) { stopped = true; }
        Require(stopped, "Spine file reads observe cancellation");
        Console.WriteLine("PASS Spine input: Auto/manual readers, JSON/SKEL, pose, independent persisted workspace choices, unchanged source, cancellation");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS " + message); }
}
