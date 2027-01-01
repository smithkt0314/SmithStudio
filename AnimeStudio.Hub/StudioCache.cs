using System.IO;

namespace AnimeStudio.Hub;

internal static class StudioCache
{
    internal enum Kind { Unity, Animation, Yuna }
    internal readonly record struct Usage(long Bytes, int Files, int Errors);

    internal static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio");

    // Each catalog uses SHA-256 names. Keep the allowed locations and file types
    // identical for measuring and deleting, even when other files share a directory.
    internal static Usage Inspect(string root, Kind kind, CancellationToken token, bool clear = false)
    {
        long bytes = 0;
        int files = 0, errors = 0;
        try
        {
            var directory = new DirectoryInfo(root);
            if (!SafeDirectory(directory)) return default;
            directory = new DirectoryInfo(Path.Combine(root, kind == Kind.Yuna ? "YunaCatalog-v1" : "FolderCatalog-v1"));
            if (!SafeDirectory(directory)) return default;
            switch (kind)
            {
                case Kind.Unity:
                    Visit(directory, ".cache");
                    break;
                case Kind.Animation:
                    var bindings = new DirectoryInfo(Path.Combine(directory.FullName, "AnimationBindings-v1"));
                    if (!SafeDirectory(bindings)) break;
                    foreach (var partition in bindings.EnumerateDirectories())
                    {
                        token.ThrowIfCancellationRequested();
                        if (IsHash(partition.Name) && SafeDirectory(partition))
                            Visit(partition, ".binding");
                    }
                    break;
                case Kind.Yuna:
                    Visit(directory, ".index");
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors++; }
        return new Usage(bytes, files, errors);

        static bool SafeDirectory(DirectoryInfo folder) =>
            folder.Exists && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint);

        static bool IsHash(string name) => name.Length == 64 && name.All(char.IsAsciiHexDigit);

        void Visit(DirectoryInfo folder, string extension)
        {
            foreach (var file in folder.EnumerateFiles("*" + extension))
            {
                token.ThrowIfCancellationRequested();
                if (!file.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase)
                    || !IsHash(Path.GetFileNameWithoutExtension(file.Name))) continue;
                try
                {
                    if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    long length = file.Length;
                    if (clear) file.Delete();
                    bytes += length;
                    files++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors++; }
            }
        }
    }

    internal static string Size(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        int i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return i == 0 ? $"{bytes:N0} B" : $"{value:N2} {units[i]}";
    }
}
