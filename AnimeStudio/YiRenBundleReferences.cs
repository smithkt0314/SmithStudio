using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace AnimeStudio;

internal static class YiRenBundleReferences
{
    internal static string[] Expand(string[] sources, CancellationToken token)
    {
        var files = new List<string>(sources);
        var seen = new HashSet<string>(sources, StringComparer.OrdinalIgnoreCase);
        var manifests = new Dictionary<string, Dictionary<uint, uint[]>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            string path = files[i];
            string bundleDirectory = Path.GetDirectoryName(path);
            if (!uint.TryParse(Path.GetFileName(path), NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ||
                !string.Equals(Path.GetFileName(bundleDirectory), "bundle", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!manifests.TryGetValue(bundleDirectory, out var references))
            {
                string manifest = Path.Combine(Path.GetDirectoryName(bundleDirectory), "Config", "BundleInfo.bytes");
                references = null;
                if (File.Exists(manifest))
                {
                    try { references = Read(manifest, token); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
                    {
                        Logger.Warning($"YiRenZhiXia · {manifest}: {ex.Message}");
                    }
                }
                manifests.Add(bundleDirectory, references);
            }

            if (references == null || !references.TryGetValue(id, out var dependencies))
                continue;

            foreach (uint dependency in dependencies)
            {
                token.ThrowIfCancellationRequested();
                string dependencyPath = Path.Combine(bundleDirectory, dependency.ToString(CultureInfo.InvariantCulture));
                if (seen.Add(dependencyPath) && File.Exists(dependencyPath))
                    files.Add(dependencyPath);
            }
        }
        return files.ToArray();
    }

    private static Dictionary<uint, uint[]> Read(string path, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < 24 or > 32 * 1024 * 1024)
            throw new InvalidDataException("BundleInfo size is out of range.");
        using var reader = new BinaryReader(file, Encoding.UTF8);
        Expect(reader, 5);
        file.Position = 12;
        Expect(reader, 19);
        if (!reader.ReadBytes(19).AsSpan().SequenceEqual("BundleConfigRuntime"u8))
            throw new InvalidDataException("Unknown BundleInfo format.");
        Expect(reader, 0, 13, 0, 31, 7);
        int versionLength = ReadCount(reader, 128);
        file.Seek(versionLength, SeekOrigin.Current);

        Expect(reader, 26);
        int rootCount = ReadCount(reader, 500000);
        Expect(reader, 9);
        for (int i = 0; i < rootCount; i++)
        {
            token.ThrowIfCancellationRequested();
            reader.Read7BitEncodedInt();
        }

        Expect(reader, 44, 31, 26);
        int count = ReadCount(reader, 500000);
        Expect(reader, 9);
        var ids = new uint[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            ids[i] = unchecked((uint)reader.Read7BitEncodedInt());
        }

        Expect(reader, 42);
        if (ReadCount(reader, count) != count)
            throw new InvalidDataException("BundleInfo ID and reference counts differ.");
        Expect(reader, 12);
        var references = new Dictionary<uint, uint[]>(count);
        foreach (uint id in ids)
        {
            token.ThrowIfCancellationRequested();
            Expect(reader, 31);
            Expect(reader, 10);
            int length = ReadCount(reader, count);
            Expect(reader, 9);
            var dependencies = length == 0 ? Array.Empty<uint>() : new uint[length];
            for (int i = 0; i < dependencies.Length; i++)
                dependencies[i] = unchecked((uint)reader.Read7BitEncodedInt());
            Expect(reader, 15);
            if (!references.TryAdd(id, dependencies))
                throw new InvalidDataException("Duplicate BundleInfo ID.");
        }
        Expect(reader, 15);
        return references;
    }

    private static int ReadCount(BinaryReader reader, int maximum)
    {
        int value = reader.Read7BitEncodedInt();
        if (value < 0 || value > maximum || value > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("BundleInfo count is out of range.");
        return value;
    }

    private static void Expect(BinaryReader reader, params byte[] markers)
    {
        foreach (byte marker in markers)
            Expect(reader, marker);
    }

    private static void Expect(BinaryReader reader, byte marker)
    {
        if (reader.ReadByte() != marker)
            throw new InvalidDataException("Unexpected BundleInfo section.");
    }
}
