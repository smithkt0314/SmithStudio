extern alias Spine38;
using S38 = Spine38::Spine;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SkiaSharp;

namespace AnimeStudio;

public static partial class SpinePreviewLoader
{
    public static SpinePreviewAsset LoadFile(string path, CancellationToken token = default)
    {
        path = Path.GetFullPath(path); string directory = Path.GetDirectoryName(path);
        byte[] input = Read(path, 64 * 1024 * 1024);
        TryGetVersion(input, Path.GetFileName(path), out string detected);
        string runtime = Input.Resolve(detected, "3.8", "4.3");
        string atlasPath = Path.ChangeExtension(path, ".atlas");
        if (!File.Exists(atlasPath) && path.EndsWith(".skel.bytes", StringComparison.OrdinalIgnoreCase)) atlasPath = path[..^11] + ".atlas";
        string atlasText = File.Exists(atlasPath) ? Encoding.UTF8.GetString(Read(atlasPath, 4 * 1024 * 1024)).TrimStart('\ufeff')
            : throw new FileNotFoundException("대응하는 Spine atlas가 없습니다.", atlasPath);
        var pages = new List<SpinePreviewPage>(); long total = 0;
        (SpinePreviewPage Page, int Width, int Height) Resolve(string relative)
        {
            token.ThrowIfCancellationRequested();
            string pagePath = Path.GetFullPath(Path.Combine(directory, relative));
            if (!pagePath.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Spine page path leaves its asset directory.");
            using var data = SKData.CreateCopy(Read(pagePath, 64 * 1024 * 1024)); using var codec = SKCodec.Create(data);
            if (codec == null) throw new InvalidDataException("Spine 이미지 디코딩 실패: " + relative);
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w <= 0 || h <= 0 || (long)w * h * 4 > 64 * 1024 * 1024 || total + (long)w * h * 4 > 128 * 1024 * 1024) throw new InvalidDataException("Spine texture budget exceeded.");
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            using var bitmap = new SKBitmap(info);
            if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success) throw new InvalidDataException("Spine 이미지가 잘렸습니다: " + relative);
            var pixels = new byte[checked(w * h * 4)];
            // Existing GL preview expects Unity's bottom-to-top texture row order.
            for (int y = 0; y < h; y++) Marshal.Copy(bitmap.GetPixels() + y * bitmap.RowBytes, pixels, (h - 1 - y) * w * 4, w * 4);
            total += pixels.Length;
            var page = new SpinePreviewPage { Texture = new PreviewTexture { Name = relative, Width = w, Height = h, Pixels = pixels } };
            pages.Add(page); return (page, w, h);
        }
        var asset = new SpinePreviewAsset { Name = Path.GetFileName(path), Version = detected ?? "감지 실패", ReaderVersion = runtime, Source = path, Pages = pages };
        try
        {
            if (runtime == "3.8")
            {
                asset.Atlases38 = new[] { new S38.Atlas(new StringReader(atlasText), "", new PageLoader38(Resolve)) };
                var loader = new S38.AtlasAttachmentLoader(asset.Atlases38);
                asset.Data38 = IsJson(input) ? new S38.SkeletonJson(loader).ReadSkeletonData(new StringReader(JsonInput(input, "3.8.0")))
                    : new S38.SkeletonBinary(loader).ReadSkeletonData(new MemoryStream(input, false));
            }
            else
            {
                asset.Atlases = new[] { new Spine.Atlas(new StringReader(atlasText), "", new PageLoader(Resolve)) };
                var loader = new Spine.AtlasAttachmentLoader(asset.Atlases);
                asset.Data = IsJson(input) ? new Spine.SkeletonJson(loader).ReadSkeletonData(new StringReader(JsonInput(input, "4.3.0")))
                    : new Spine.SkeletonBinary(loader).ReadSkeletonData(new MemoryStream(input, false));
            }
            token.ThrowIfCancellationRequested(); return asset;
        }
        catch { asset.Dispose(); throw; }
        byte[] Read(string file, int maximum)
        {
            token.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(file);
            if (stream.Length <= 0 || stream.Length > maximum) throw new InvalidDataException("Spine input size out of range: " + file);
            byte[] bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes); return bytes;
        }
    }
}
