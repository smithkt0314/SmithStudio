using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    public sealed partial class FolderAssetCatalog
    {
        private sealed record SourceHint(string Path, long Length, long Modified);
        private static readonly object hintGate = new();
        private static string hintRoot, hintStamp;
        private static Dictionary<string, List<SourceHint>> timelineHints;

        // Checkpoints are optional location hints only. The caller reopens the
        // original bundle with its selected game reader and verifies the asset.
        // Never restore objects or trust cached PPtrs from another workspace.
        public static string[] FindCachedTimelineSources(string root, string name, CancellationToken token = default,
            string cacheDirectory = null)
        {
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            cacheDirectory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio", "FolderCatalog-v1");
            if (!Directory.Exists(cacheDirectory)) return Array.Empty<string>();
            lock (hintGate)
            {
                token.ThrowIfCancellationRequested();
                var files = Directory.GetFiles(cacheDirectory, "*.cache").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
                string stamp = string.Join("|", files.Select(p => { var f = new FileInfo(p); return p + ":" + f.Length + ":" + f.LastWriteTimeUtc.Ticks; }));
                if (timelineHints == null || !root.Equals(hintRoot, StringComparison.OrdinalIgnoreCase) || stamp != hintStamp)
                {
                    var hints = new Dictionary<string, List<SourceHint>>(StringComparer.OrdinalIgnoreCase);
                    foreach (string file in files)
                    {
                        token.ThrowIfCancellationRequested();
                        try { ReadHints(file, root, hints, token); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
                        { Logger.Warning("Optional audio timeline cache skipped: " + e.Message); }
                    }
                    timelineHints = hints; hintRoot = root; hintStamp = stamp;
                }
                if (!timelineHints.TryGetValue(name, out var candidates)) return Array.Empty<string>();
                return candidates.Where(h =>
                {
                    var info = new FileInfo(h.Path);
                    return info.Exists && info.Length == h.Length && info.LastWriteTimeUtc.Ticks == h.Modified;
                }).Select(h => h.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        private static void ReadHints(string path, string root, Dictionary<string, List<SourceHint>> hints, CancellationToken token)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            if (stream.Length < 4 || r.ReadInt32() != 0x31435341) return;
            while (stream.Position + 8 <= stream.Length)
            {
                token.ThrowIfCancellationRequested();
                long length = r.ReadInt64();
                if (length < 54 || length > stream.Length - stream.Position) return; // Incomplete writer tail.
                long end = stream.Position + length;
                stream.Position += 32;
                string Text()
                {
                    int bytes = r.Read7BitEncodedInt();
                    if (bytes < 0 || bytes > 65536 || bytes > end - stream.Position) throw new InvalidDataException("Invalid cached asset string.");
                    return Encoding.UTF8.GetString(r.ReadBytes(bytes));
                }
                void SkipText()
                {
                    int bytes = r.Read7BitEncodedInt();
                    if (bytes < 0 || bytes > 65536 || bytes > end - stream.Position) throw new InvalidDataException("Invalid cached asset string.");
                    stream.Position += bytes;
                }
                int Count()
                {
                    if (end - stream.Position < 4) throw new EndOfStreamException();
                    int count = r.ReadInt32();
                    if (count < 0 || count > (end - stream.Position) / 9) throw new InvalidDataException("Invalid cached asset count.");
                    return count;
                }
                string source = Text();
                if (end - stream.Position < 17) throw new EndOfStreamException();
                long sourceLength = r.ReadInt64(), modified = r.ReadInt64();
                bool loaded = r.ReadBoolean();
                if (!loaded || !source.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { stream.Position = end; continue; }
                int cabs = Count();
                for (int i = 0; i < cabs; i++) { SkipText(); stream.Position += 8; }
                int count = Count();
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string asset = Text(); SkipText(); SkipText(); SkipText();
                    if (end - stream.Position < 32) throw new EndOfStreamException();
                    r.ReadInt64(); var type = (ClassIDType)r.ReadInt32(); stream.Position += 20;
                    if (type != ClassIDType.MonoBehaviour || !asset.EndsWith("_Timeline", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!hints.TryGetValue(asset, out var values))
                    {
                        if (hints.Count >= 25000) throw new InvalidDataException("Too many cached audio timeline names.");
                        hints.Add(asset, values = new());
                    }
                    var hint = new SourceHint(source, sourceLength, modified);
                    if (values.Count < 64 && !values.Contains(hint)) values.Add(hint);
                }
                if (stream.Position != end) throw new InvalidDataException("Invalid cached asset frame.");
            }
        }
    }
}
