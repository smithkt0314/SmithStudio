using System;
using System.Collections.Generic;
using System.IO;

namespace AnimeStudio
{
    public static class ExportFile
    {
        private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

        public static string SafeName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "_";
            if (name.Length >= 260)
                return Path.GetRandomFileName();

            var safe = string.Create(name.Length, name, static (buffer, source) =>
            {
                var last = source.AsSpan().TrimEnd(". ").Length;
                for (int i = 0; i < buffer.Length; i++)
                    buffer[i] = i >= last || Array.IndexOf(InvalidNameChars, source[i]) >= 0 ? '_' : source[i];
            });
            var dot = safe.IndexOf('.');
            var stem = (dot < 0 ? safe.AsSpan() : safe.AsSpan(0, dot)).TrimEnd(' ');
            return IsDeviceName(stem) ? "_" + safe : safe;
        }

        private static bool IsDeviceName(ReadOnlySpan<char> stem) =>
            stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            stem.Length == 4 && (stem[3] is >= '0' and <= '9' or '¹' or '²' or '³') &&
                (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase));

        public static string CombineSafe(string folder, string path)
        {
            foreach (var part in path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part != ".")
                    folder = Path.Combine(folder, SafeName(part));
            }
            return folder;
        }

        public static bool TryWrite(string path, Action<Stream> write)
        {
            path = Path.GetFullPath(path);
            if (File.Exists(path))
                return false;
            var temporary = Path.Combine(Path.GetDirectoryName(path), Path.GetRandomFileName() + ".tmp");
            var created = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    write(stream);
                }
                try
                {
                    File.Move(temporary, path);
                    return true;
                }
                catch (IOException) when (File.Exists(path)) { return false; }
            }
            finally
            {
                if (created)
                    File.Delete(temporary);
            }
        }

        public static int ExtractStreams(string folder, List<StreamFile> files)
        {
            if (files == null)
                return 0;
            var count = 0;
            try
            {
                foreach (var file in files)
                {
                    if (file.stream == null || string.IsNullOrEmpty(file.path))
                        continue;
                    var path = CombineSafe(folder, file.path);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    if (TryWrite(path, destination => file.stream.CopyTo(destination)))
                        count++;
                }
                return count;
            }
            finally
            {
                foreach (var file in files)
                    file.stream?.Dispose();
            }
        }
    }
}
