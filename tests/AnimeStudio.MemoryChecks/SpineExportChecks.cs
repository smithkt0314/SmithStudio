using AnimeStudio;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using System.Text;

internal static class SpineExportChecks
{
    internal static void Run()
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        using var catalog = new FolderAssetCatalog(game);
        catalog.Build(Path.GetFullPath("artifacts/spine-fixture/PGR_Data/StreamingAssets"), false, CancellationToken.None);
        using var session = new CatalogAssetSession(catalog);
        var root = Path.GetFullPath("artifacts/spine-export-check/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        foreach (var part in new[] { "Role", "BG", "Fn", "effect" })
        {
            var name = "V48UiMovieCG_Woyuwo_" + part;
            CatalogAsset Find(string n, ClassIDType t) => catalog.FindAssets(e => e.Name == n && e.Type == t, 1).First();
            var mono = (MonoBehaviour)session.Load(Find(name + "_SkeletonData", ClassIDType.MonoBehaviour));
            var skeleton = (TextAsset)session.Load(Find(name, ClassIDType.TextAsset));
            var atlas = (TextAsset)session.Load(Find(name + ".atlas", ClassIDType.TextAsset));
            var texture = (Texture2D)session.Load(Find(name, ClassIDType.Texture2D));
            var destination = Path.Combine(root, part);
            SpineSkeletonExporter.Export(mono, destination);
            if (!File.ReadAllBytes(Path.Combine(destination, name + ".json")).SequenceEqual(skeleton.m_Script)
                || !File.ReadAllBytes(Path.Combine(destination, name + ".atlas")).SequenceEqual(atlas.m_Script))
                throw new Exception("Spine source bytes changed");
            var manifest = JObject.Parse(File.ReadAllText(Path.Combine(destination, "spine-export.json")));
            if ((string)manifest["SpineVersion"] != "4.3.23" || (bool)manifest["OriginalSkeletonBytes"] != true)
                throw new Exception("Spine export manifest incorrect");
            foreach (var page in manifest["Pages"]!)
            {
                var imagePath = Path.Combine(destination, (string)page["File"]!);
                using var codec = SKCodec.Create(imagePath);
                using var bitmap = new SKBitmap(codec.Info.WithColorType(SKColorType.Bgra8888).WithAlphaType(SKAlphaType.Unpremul));
                if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success
                    || bitmap.Width != texture.m_Width || bitmap.Height != texture.m_Height)
                    throw new Exception("Exported Spine PNG size/decode incorrect");
                var pixels = new byte[texture.m_Width * texture.m_Height * 4];
                if (!new Texture2DConverter(texture).DecodeTexture2D(pixels)) throw new Exception("Original texture decode failed");
                var pngPixels = bitmap.ConvertToBytes(); var stride = texture.m_Width * 4;
                for (int y = 0; y < texture.m_Height; y++)
                    if (!pngPixels.AsSpan(y * stride, stride).SequenceEqual(pixels.AsSpan((texture.m_Height - y - 1) * stride, stride)))
                        throw new Exception("Spine PNG pixels/orientation/transparent RGB changed");
            }
            var reimportAtlas = new Spine.Atlas(new StringReader(File.ReadAllText(Path.Combine(destination, name + ".atlas"))), destination, new ExportedPages());
            var data = new Spine.SkeletonJson(new Spine.AtlasAttachmentLoader(reimportAtlas))
                .ReadSkeletonData(new StringReader(File.ReadAllText(Path.Combine(destination, name + ".json"))));
            if (data.Bones.Count == 0 || data.Animations.Count == 0) throw new Exception("Exported Spine data cannot be reimported");
            reimportAtlas.Dispose();
            try { SpineSkeletonExporter.Export(mono, destination); throw new Exception("Existing Spine output overwritten"); }
            catch (IOException) { }
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            try { SpineSkeletonExporter.Export(mono, Path.Combine(root, part + "-canceled"), canceled.Token); throw new Exception("Canceled Spine export published"); }
            catch (OperationCanceledException) { }
            var originalWidth = texture.m_Width;
            try
            {
                texture.m_Width = 0;
                try { SpineSkeletonExporter.Export(mono, Path.Combine(root, part + "-failed")); throw new Exception("Invalid PNG published"); }
                catch (InvalidDataException) { }
            }
            finally { texture.m_Width = originalWidth; }
            if (Directory.Exists(Path.Combine(root, part + "-failed")) || Directory.EnumerateDirectories(root, ".spine-export-*").Any())
                throw new Exception("Spine partial export leaked");
            var originalAtlas = atlas.m_Script;
            try
            {
                var page = (string)manifest["Pages"]![0]!["File"]!;
                atlas.m_Script = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(originalAtlas).Replace(page, "nested/" + Path.ChangeExtension(page, ".jpg")));
                var renamed = Path.Combine(root, part + "-renamed");
                SpineSkeletonExporter.Export(mono, renamed);
                if (!File.Exists(Path.Combine(renamed, "nested", page)) || !File.ReadAllText(Path.Combine(renamed, name + ".atlas")).Contains("nested/" + page))
                    throw new Exception("Spine atlas page rewrite mismatch");
                atlas.m_Script = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(originalAtlas).Replace(page, "../escaped.png"));
                try { SpineSkeletonExporter.Export(mono, Path.Combine(root, part + "-unsafe")); throw new Exception("Unsafe Spine path accepted"); }
                catch (InvalidDataException) { }
            }
            finally { atlas.m_Script = originalAtlas; }
            Console.WriteLine($"PASS SPINE EXPORT {part}: original skeleton/atlas bytes, full-resolution PNG pixels/alpha/orientation, runtime reimport, existing-output preservation, cancellation, failed-output cleanup, nested page rewrite and unsafe-path rejection");
        }
        Console.WriteLine("OUTPUT " + root);
    }
    private sealed class ExportedPages : Spine.TextureLoader
    {
        public void Load(Spine.AtlasPage page, string path)
        {
            using var codec = SKCodec.Create(path) ?? throw new Exception("Missing exported atlas page: " + path);
            if (page.width != codec.Info.Width || page.height != codec.Info.Height) throw new Exception("Exported atlas dimensions disagree");
        }
        public void Unload(object texture) { }
    }
}
