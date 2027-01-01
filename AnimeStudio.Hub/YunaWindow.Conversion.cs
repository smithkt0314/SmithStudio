using AnimeStudio.Yuna;
using Microsoft.Win32;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AnimeStudio.Hub;

public partial class YunaWindow
{
    private async void ConvertSelected(object sender, RoutedEventArgs e)
    {
        if (package == null) return;
        var files = selected.ToArray();
        if (files.Length == 0) return;
        var dialog = new OpenFolderDialog { Title = "Spine JSON·atlas·PNG / DB JSON 저장 위치" };
        if (dialog.ShowDialog(this) != true) return;
        var archive = package;
        await Run(async token =>
        {
            int done = 0, written = 0, skipped = 0; var failures = new List<string>();
            foreach (var entry in files)
            {
                token.ThrowIfCancellationRequested(); StatusText.Text = $"변환 중 {++done:N0}/{files.Length:N0} · {entry.Path}";
                try
                {
                    var result = await ExportConvertedAsync(archive, entry, dialog.FolderName, token);
                    written += result.Written; skipped += result.Skipped;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(entry.Path + ": " + ex.Message);
                }
                ProgressBar.Value = (double)done / files.Length;
            }
            if (failures.Count > 0)
            {
                SpinePreview.Clear(); SpinePreview.Visibility = Visibility.Collapsed;
                YunaPackage.WriteExport(dialog.FolderName, "conversion-errors-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".txt",
                    output => output.Write(Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, failures))), token);
                PreviewText.Text = string.Join(Environment.NewLine, failures); PreviewText.Visibility = Visibility.Visible; ImageBackground.Visibility = Visibility.Collapsed;
            }
            StatusText.Text = $"변환 완료 · 저장 {written:N0}개 · 기존 파일 {skipped:N0}개 · 실패 {failures.Count:N0}개 · {dialog.FolderName}";
        });
    }

    public static async Task<(int Written, int Skipped)> ExportConvertedAsync(YunaPackage archive, YunaEntry entry, string directory, CancellationToken token = default)
    {
        return await Task.Run(async () =>
        {
            int written = 0, skipped = 0;
            void Write(string path, Action<Stream> action) { if (YunaPackage.WriteExport(directory, path, action, token)) written++; else skipped++; }
            void Text(string path, string text) => Write(path, stream => stream.Write(Encoding.UTF8.GetBytes(text)));
            void Png(YunaEntry source, string path)
            {
                Write(path, stream =>
                {
                    var decoded = YunaTexture.Decode(archive.Read(source, token: token));
                    var bitmap = BitmapSource.Create(decoded.Width, decoded.Height, 96, 96, PixelFormats.Bgra32, null, decoded.Bgra, decoded.Width * 4); bitmap.Freeze();
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(stream);
                });
            }
            if (entry.Type is "SCT" or "SCT2") Png(entry, Path.ChangeExtension(entry.Path, ".png"));
            else if (entry.Type == "DB") Text(Path.ChangeExtension(entry.Path, ".json"), YunaDatabase.ConvertToJson(archive, entry, token));
            else if (entry.Type == "SCSP")
            {
                string json = await YunaSpine.ConvertToJsonAsync(archive.Read(entry, token: token), token);
                var skeleton = JsonNode.Parse(json)!;
                if (!YunaSpine.RequiresAtlas(skeleton))
                {
                    Text(Path.ChangeExtension(entry.Path, ".json"), json);
                    return (written, skipped);
                }
                string atlasPath = Path.ChangeExtension(entry.Path, ".atlas");
                var atlas = YunaSpineAtlas.Prepare(archive, entry, skeleton, token);
                json = skeleton.ToJsonString();
                string text = atlas.Text.Replace("\r\n", "\n");
                string[] lines = text.Split('\n'); var pages = new List<(YunaEntry Source, string Path)>();
                bool page = true;
                for (int i = 0; i < lines.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(lines[i])) { page = true; continue; }
                    if (!page) continue;
                    page = false; string name = YunaPackage.NormalizePath(lines[i].Trim());
                    string relative = YunaPackage.NormalizePath((Path.GetDirectoryName(atlas.Entry.Path)?.Replace('\\', '/') + "/" + name).TrimStart('/'));
                    var texture = archive.FindEntry(relative)
                        ?? throw new FileNotFoundException("atlas 텍스처를 찾지 못했습니다: " + relative);
                    if (texture.Type is not ("SCT" or "SCT2")) throw new NotSupportedException("atlas 텍스처 형식: " + texture.Type);
                    string pngPath = Path.ChangeExtension(relative, ".png");
                    pages.Add((texture, pngPath));
                    lines[i] = Path.GetRelativePath(Path.GetDirectoryName(atlasPath) is { Length: > 0 } folder ? folder : ".", pngPath).Replace('\\', '/');
                }
                if (pages.Count == 0) throw new InvalidDataException("atlas 페이지가 없습니다.");
                // JSON/atlas are published after the referenced images decode successfully.
                foreach (var texture in pages) Png(texture.Source, texture.Path);
                Text(atlasPath, string.Join('\n', lines)); Text(Path.ChangeExtension(entry.Path, ".json"), json);
            }
            else throw new NotSupportedException("변환 대상이 아닙니다: " + entry.Type);
            return (written, skipped);
        }, token);
    }
}
