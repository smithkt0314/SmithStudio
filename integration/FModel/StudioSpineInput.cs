using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Pak.Objects;
using Newtonsoft.Json.Linq;
using SmithStudio;

namespace FModel;

internal static class StudioSpineInput
{
    internal static void Attach(Window window)
    {
        var menu = Children<Menu>(window).FirstOrDefault();
        if (menu == null) return;
        // Adding children to the Settings command turns it into a submenu header in WPF.
        var views = menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header?.ToString() == "Views");
        const string inputHeader = "Spine input version";
        if (views == null || views.Items.OfType<MenuItem>().Any(i => i.Header?.ToString() == inputHeader)) return;
        var input = new MenuItem { Header = inputHeader };
        foreach (string version in SpineInputSettings.Versions)
        {
            var choice = new MenuItem { Header = SpineInputSettings.Display(version), IsCheckable = true, Tag = version };
            choice.Click += (_, _) =>
            {
                try { new SpineInputSettings("Unreal").Select(version); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(window, ex.Message, "Spine input"); }
            };
            input.Items.Add(choice);
        }
        input.SubmenuOpened += (_, _) => { string selected = new SpineInputSettings("Unreal").Version; foreach (MenuItem choice in input.Items) choice.IsChecked = (string)choice.Tag == selected; };
        views.Items.Add(new Separator());
        views.Items.Add(input);
    }

    // Raw Spine assets in an Unreal package use the same versioned reader as Unity.
    // UObject/USkeleton assets continue through CUE4Parse unchanged.
    internal static bool TryOpen(GameFile entry, AbstractVfsFileProvider provider, CancellationToken token)
    {
        string extension = entry.Extension.ToLowerInvariant();
        if (extension is not ("skel" or "json")) return false;
        if (extension == "json")
        {
            if (entry.Size <= 0 || entry.Size > 64 * 1024 * 1024) return false;
            token.ThrowIfCancellationRequested(); int length = (int)Math.Min(entry.Size, 4096); byte[] prefix;
            if (entry is FPakEntry) prefix = entry.Read(new FByteBulkDataHeader(default, length, (uint)length, 0, default));
            else { using var reader = entry.CreateReader(); prefix = new byte[length]; reader.ReadExactly(prefix); }
            string header = Encoding.UTF8.GetString(prefix);
            if (!header.Contains("\"skeleton\"", StringComparison.Ordinal) || !header.Contains("\"spine\"", StringComparison.Ordinal)) return false;
        }
        byte[] data = Read(entry, 64 * 1024 * 1024, token);
        if (extension == "json")
        {
            try { if (JObject.Parse(Encoding.UTF8.GetString(data))["skeleton"]?["spine"] == null) return false; }
            catch (Newtonsoft.Json.JsonException) { return false; }
        }
        string directory = entry.Path.Contains('/') ? entry.Path[..(entry.Path.LastIndexOf('/') + 1)] : "";
        string atlasPath = Path.ChangeExtension(entry.Path, ".atlas").Replace('\\', '/');
        if (!provider.TryGetGameFile(atlasPath, out var atlas)) throw new FileNotFoundException("Spine atlas가 없습니다: " + atlasPath);
        string viewer = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Unity", "AnimeStudio.GUI.exe"));
        if (!File.Exists(viewer)) throw new FileNotFoundException("SmithStudio의 Unity Spine 뷰어가 없습니다.", viewer);
        string root = Path.Combine(Path.GetTempPath(), "SmithStudio-FModel-Spine", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); bool started = false;
        try
        {
            string target = Path.Combine(root, Path.GetFileName(entry.Path)); File.WriteAllBytes(target, data);
            string text = Encoding.UTF8.GetString(Read(atlas, 4 * 1024 * 1024, token)).TrimStart('\ufeff');
            File.WriteAllText(Path.ChangeExtension(target, ".atlas"), text);
            long total = 0; bool page = true;
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line)) { page = true; continue; }
                if (!page) continue; page = false;
                string relative = line.Trim().Replace('\\', '/');
                if (Path.IsPathRooted(relative) || relative.Contains(':') || relative.Split('/').Any(p => p is "" or "." or "..")) throw new InvalidDataException("Spine atlas 페이지 경로가 올바르지 않습니다.");
                if (!provider.TryGetGameFile(directory + relative, out var texture)) throw new FileNotFoundException("Spine 이미지가 없습니다: " + directory + relative);
                total += texture.Size; if (total > 128 * 1024 * 1024) throw new InvalidDataException("Spine input texture budget exceeded.");
                string output = Path.GetFullPath(Path.Combine(root, relative));
                if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Spine path escapes its temporary directory.");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.WriteAllBytes(output, Read(texture, 64 * 1024 * 1024, token));
            }
            token.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(viewer) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(viewer)! };
            start.ArgumentList.Add("--spine-preview"); start.ArgumentList.Add(target); start.Environment["SMITHSTUDIO_SPINE_ENGINE"] = "Unreal";
            var process = Process.Start(start) ?? throw new IOException("Spine preview process failed to start."); started = true;
            _ = Task.Run(async () => { try { await process.WaitForExitAsync(); } finally { process.Dispose(); Cleanup(root); } });
            return true;
        }
        finally { if (!started) Cleanup(root); }
    }
    private static byte[] Read(GameFile entry, int maximum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); if (entry.Size <= 0 || entry.Size > maximum) throw new InvalidDataException("Spine input size out of range: " + entry.Path);
        using var stream = entry.CreateReader(); byte[] bytes = new byte[checked((int)entry.Size)]; stream.ReadExactly(bytes); return bytes;
    }
    private static void Cleanup(string directory)
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SmithStudio-FModel-Spine")) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(directory);
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(Path.GetFileName(target), "N", out _)) return;
        try { Directory.Delete(target, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    private static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); if (child is T item) yield return item;
            foreach (var nested in Children<T>(child)) yield return nested;
        }
    }
}
