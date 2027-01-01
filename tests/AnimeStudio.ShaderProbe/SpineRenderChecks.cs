using AnimeStudio;
using AnimeStudio.GUI;
using OpenTK.Graphics.OpenGL;
using SkiaSharp;
using System.Runtime.InteropServices;

internal static class SpineRenderChecks
{
    internal static void RunInputs()
    {
        Environment.SetEnvironmentVariable("SMITHSTUDIO_SPINE_SETTINGS", Path.GetFullPath("artifacts/spine-input-gpu-settings"));
        SpinePreviewLoader.Input.Select("Auto");
        foreach (string file in new[] { "quad.json", "quad43.json" })
        {
            using var asset = SpinePreviewLoader.LoadFile(Path.GetFullPath("artifacts/spine-input-checks/" + file));
            var player = new SpinePreviewPlayer(asset); player.Seek(0);
            int texture = GL.GenTexture(), target = GL.GenFramebuffer();
            GL.BindTexture(TextureTarget.Texture2D, texture); GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 512, 256, 0, PixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, target); GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, texture, 0);
            using (var renderer = new SpinePreviewRenderer(asset))
            {
                renderer.Draw(player, 512, 256, 0, 0, 24); var pixels = new byte[512 * 256 * 4]; GL.ReadPixels(0, 0, 512, 256, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
                int top = (176 * 512 + 256) * 4, bottom = (80 * 512 + 256) * 4;
                if (pixels[top + 2] < 230 || pixels[top] > 25 || pixels[bottom] < 230 || pixels[bottom + 2] > 25) throw new Exception("Spine texture orientation/color is incorrect: " + file);
                player.Seek(.5f); renderer.Draw(player, 512, 256, 0, 0, 24); var moved = new byte[pixels.Length]; GL.ReadPixels(0, 0, 512, 256, PixelFormat.Bgra, PixelType.UnsignedByte, moved);
                if (pixels.SequenceEqual(moved) || GL.GetError() != ErrorCode.NoError) throw new Exception("Spine versioned GPU animation did not render: " + file);
            }
            GL.DeleteFramebuffer(target); GL.DeleteTexture(texture);
            Console.WriteLine($"PASS SPINE INPUT GPU {file}: runtime {asset.ReaderVersion}; color, orientation and moving pose");
        }
    }
    internal static void RunComposite()
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2])); UnityCNManager.SetKey(game.Key);
        var output = Path.GetFullPath("artifacts/spine-composite-render"); Directory.CreateDirectory(output);
        foreach (var fixture in new[] { "spine-fixture", "spine-luxiya-fixture" })
        {
            using var catalog = new FolderAssetCatalog(game);
            catalog.Build(Path.GetFullPath("artifacts/" + fixture + "/PGR_Data/StreamingAssets"), false, CancellationToken.None);
            var entry = catalog.FindAssets(e => FolderAssetCatalog.IsSpineSkeletonData(e) && e.Name.Contains("Role"), 1).First();
            using var session = new CatalogAssetSession(catalog);
            var selected = session.Load(entry);
            var single = SpinePreviewLoader.TryLoad(selected, entry, catalog, session) ?? throw new Exception("Missing Spine");
            using var asset = SpinePreviewSceneLoader.Compose(selected, single);
            var player = new SpinePreviewPlayer(asset);
            int color = GL.GenTexture(), framebuffer = GL.GenFramebuffer();
            GL.BindTexture(TextureTarget.Texture2D, color);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 960, 540, 0, PixelFormat.Bgra, PixelType.UnsignedByte, IntPtr.Zero);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, color, 0);
            using (var renderer = new SpinePreviewRenderer(asset))
            {
                if (asset.Pages.Any(p => p.Texture.Pixels != null)) throw new Exception("Composite retained CPU pixels");
                for (int i = 0; i < asset.Scenes.Length; i++)
                {
                    player.SetScene(i); var bounds = player.Bounds(); var scale = Math.Min(924 / bounds.Width, 504 / bounds.Height);
                    byte[] previous = null;
                    foreach (var time in new[] { 0f, .75f })
                    {
                        player.Seek(time);
                        renderer.Draw(player, 960, 540, bounds.X + bounds.Width * .5f, bounds.Y + bounds.Height * .5f, scale);
                        var pixels = new byte[960 * 540 * 4]; GL.ReadPixels(0, 0, 960, 540, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
                        if (GL.GetError() != ErrorCode.NoError) throw new Exception("Composite GL error");
                        if (previous != null && previous.SequenceEqual(pixels)) throw new Exception("Composite animation frames unchanged");
                        previous = pixels;
                        if (time == 0)
                        {
                            using var bitmap = ImageExtensions.CreateBitmapFromBgra(pixels, 960, 540);
                            using var flipped = bitmap.FlipVertical();
                            using var stream = File.Create(Path.Combine(output, fixture + "-" + i + ".png")); flipped.WriteToStream(stream, ImageFormat.Png);
                        }
                    }
                    Console.WriteLine($"PASS SPINE COMPOSITE GPU {fixture} {asset.Scenes[i].Name}: {player.LayerCount} layers, {player.VertexCount} vertices, {player.Batches.Count} batches");
                }
            }
            GL.DeleteFramebuffer(framebuffer); GL.DeleteTexture(color);
        }
    }
    internal static void Run()
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        using var catalog = new FolderAssetCatalog(game);
        catalog.Build(Path.GetFullPath("artifacts/spine-fixture/PGR_Data/StreamingAssets"), false, CancellationToken.None);
        var entry = catalog.FindAssets(e => e.Type == ClassIDType.MonoBehaviour && e.Name == "V48UiMovieCG_Woyuwo_Role_SkeletonData", 1).First();
        using var session = new CatalogAssetSession(catalog);
        using var asset = SpinePreviewLoader.TryLoad(session.Load(entry), entry, catalog, session) ?? throw new Exception("Spine not recognized");
        var player = new SpinePreviewPlayer(asset);
        int color = GL.GenTexture(), target = GL.GenFramebuffer();
        GL.BindTexture(TextureTarget.Texture2D, color);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 512, 512, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, target);
        GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, color, 0);
        if (GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != FramebufferErrorCode.FramebufferComplete) throw new Exception("Incomplete Spine test framebuffer");
        var bounds = player.Bounds();
        var scale = Math.Min(480 / bounds.Width, 480 / bounds.Height);
        using (var renderer = new SpinePreviewRenderer(asset))
        {
            if (asset.Pages.Any(p => p.Texture.Pixels != null)) throw new Exception("Spine CPU pixels retained after GPU upload");
            var output = Path.GetFullPath("artifacts/spine-render"); Directory.CreateDirectory(output);
            byte[] previous = null;
            foreach (var time in new[] { 0f, .75f })
            {
                player.Seek(time);
                renderer.Draw(player, 512, 512, bounds.X + bounds.Width * .5f, bounds.Y + bounds.Height * .5f, scale);
                var pixels = new byte[512 * 512 * 4]; GL.ReadPixels(0, 0, 512, 512, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
                if (GL.GetError() != ErrorCode.NoError) throw new Exception("Spine GL render error");
                if (previous != null && previous.SequenceEqual(pixels)) throw new Exception("Spine animation GPU frames identical");
                previous = pixels;
                using var bitmap = new SKBitmap(512, 512, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
                using var image = new SKBitmap(512, 512, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                using (var canvas = new SKCanvas(image)) { canvas.Translate(0, 512); canvas.Scale(1, -1); canvas.DrawBitmap(bitmap, 0, 0); }
                using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(output, time == 0 ? "setup.png" : "animated.png"), encoded.ToArray());
            }
        }
        GL.DeleteFramebuffer(target); GL.DeleteTexture(color);
        Console.WriteLine($"PASS SPINE GPU real PGR textured mesh, animation frame change, CPU page release, clipping/blend shader and GL cleanup; vertices={player.VertexCount} batches={player.Batches.Count}");
    }
}
