using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace AnimeStudio;

// The debug manifest stores parallel arrays of unsigned bundle IDs and UTF-8 names.
public sealed class YiRenCatalog
{
    internal static bool HasSignature(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 8 && BinaryPrimitives.ReadUInt64BigEndian(bytes) == 0x0C7B171300000000UL;

    // A direct Unity payload at +32 is optional. Accept it only when the complete
    // serialized file header fits and describes the entire remaining stream.
    internal readonly record struct Container(bool Valid, bool DirectAsset, string Message);
    internal static Container Parse(Stream input)
    {
        long previous = input.Position;
        try
        {
            input.Position = 0;
            Span<byte> prefix = stackalloc byte[80];
            int read = input.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
            if (!HasSignature(prefix[..read])) return new(false, false, "YiRenZhiXia 서명 불일치");
            if (read < 32) return new(false, false, "YiRenZhiXia 헤더가 잘렸습니다.");
            long size = BinaryPrimitives.ReadInt64BigEndian(prefix[16..]);
            if (size != input.Length)
                return new(false, false, $"YiRenZhiXia 크기 불일치 · 기록 {size:N0} / 실제 {input.Length:N0} bytes");
            bool direct = false;
            if (read == 80)
            {
                var data = prefix[32..];
                long offset = BinaryPrimitives.ReadInt64BigEndian(data[32..]);
                long metadata = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
                direct = BinaryPrimitives.ReadUInt32BigEndian(data[8..]) is 22 or 23
                    && data[16] <= 1 && metadata > 0 && metadata + 48 <= offset && offset < size - 32
                    && BinaryPrimitives.ReadInt64BigEndian(data[24..]) == size - 32;
            }
            return new(true, direct, $"YiRenZhiXia 전용 번들 · 서명 확인 · 기록 크기 {size:N0} bytes 일치");
        }
        finally { input.Position = previous; }
    }

    public static string Inspect(Stream input) => Parse(input).Message;

    private readonly Dictionary<string, Dictionary<uint, string>> roots = new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<uint, string> ReadNames(string path, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 32 * 1024 * 1024) throw new InvalidDataException("Manifest too large");
        using var reader = new BinaryReader(file, new UTF8Encoding(false, true));
        if (reader.ReadByte() != 5) throw new InvalidDataException("Unknown manifest version");
        file.Position = 12;
        if (reader.ReadString() != "BundleConfigDebugInfo" ||
            !reader.ReadBytes(7).AsSpan().SequenceEqual(new byte[] { 0, 13, 0, 31, 12, 31, 26 }))
            throw new InvalidDataException("Unexpected bundle manifest");
        int count = reader.Read7BitEncodedInt();
        if (count is < 1 or > 500000 || reader.ReadByte() != 9) throw new InvalidDataException("Invalid bundle count");
        var ids = new uint[count];
        for (int i = 0; i < count; i++) ids[i] = unchecked((uint)reader.Read7BitEncodedInt());
        if (reader.ReadByte() != 42 || reader.Read7BitEncodedInt() != count || reader.ReadByte() != 7)
            throw new InvalidDataException("Missing bundle names");
        var names = new Dictionary<uint, string>(count);
        foreach (uint id in ids)
        {
            token.ThrowIfCancellationRequested();
            int length = reader.Read7BitEncodedInt();
            if (length is < 1 or > 8192 || length > file.Length - file.Position) throw new InvalidDataException("Invalid bundle name");
            names[id] = Encoding.UTF8.GetString(reader.ReadBytes(length));
        }
        return names;
    }

    public AssetEntry Read(string source, CancellationToken token)
    {
        string name = Path.GetFileName(source);
        string directory = Path.GetDirectoryName(source);
        if (Path.HasExtension(source) && !Path.GetExtension(source).Equals(".bundle", StringComparison.OrdinalIgnoreCase)) return null;
        var info = new FileInfo(source);
        AssetEntry Entry(ClassIDType type, string label) => new()
        {
            Name = name, Container = label, Source = source, SerializedFileName = "@external",
            Type = type, SerializedSize = info.Length
        };
        if (Path.GetFileName(directory).Equals("bundle", StringComparison.OrdinalIgnoreCase)
            && (name == "bundle" || uint.TryParse(name, out _)))
        {
            var root = Directory.GetParent(directory);
            if (root == null) return null;
            if (root.Parent?.Name.Equals("ExtraRes", StringComparison.OrdinalIgnoreCase) == true)
                root = root.Parent.Parent;
            if (root == null) return null;
            if (!roots.TryGetValue(root.FullName, out var names))
            {
                string manifest = Path.Combine(root.FullName, "Config", "BundleConfigDebugInfo.bytes");
                try { names = ReadNames(manifest, token); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or DecoderFallbackException)
                {
                    Logger.Warning($"YiRenZhiXia · {manifest}: {ex.Message}");
                    names = new();
                }
                roots.Add(root.FullName, names);
            }
            if (uint.TryParse(name, out uint id) && names.TryGetValue(id, out string label))
                return Entry(ClassIDType.AssetBundle, label);
        }
        if (source.Contains($"{Path.DirectorySeparatorChar}Video{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
        {
            byte[] header = Header(source);
            if (VideoFileFormats.DetectExtension(header) == ".usm")
            {
                name += ".usm";
                return Entry(ClassIDType.VideoClip, directory);
            }
            if (header.AsSpan().StartsWith("uc\x01\0"u8)) return Entry(ClassIDType.DefaultAsset, "UC video · " + directory);
        }
        if (info.Length >= 8 && HasSignature(Header(source)))
            return Entry(ClassIDType.AssetBundle, directory);
        return null;
    }

    private static byte[] Header(string path)
    {
        using var file = File.OpenRead(path);
        return new BinaryReader(file).ReadBytes(32);
    }

    public static string Describe(string path, string label)
    {
        var info = new FileInfo(path);
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file);
        var header = reader.ReadBytes(32);
        if (header.AsSpan().StartsWith("uc\x01\0"u8)) return $"UC video · {label}\r\n{info.FullName}\r\n{info.Length:N0} bytes";
        var container = Parse(file);
        string detail = !container.Valid ? "헤더 검사 실패" : container.DirectAsset ? "Unity 직렬화 데이터 감지"
            : YiRenContainer.IsCompressedContainer(path) ? "압축 컨테이너 · Unity 직렬화 데이터"
            : info.Length > 16 * 1024 * 1024 ? "내부 검사 결과는 에셋 목록에서 확인하세요."
            : $"내부 표준 UnityFS 번들 {AFKJourneyUtils.ScanUnityFsChunks(path).Count}개";
        return $"{container.Message}\r\n{label}\r\n\r\n{info.FullName}\r\n{info.Length:N0} bytes\r\n{Convert.ToHexString(header)}\r\n\r\n{detail}\r\n읽힌 객체는 목록에 별도로 표시됩니다. Raw로 원본을 저장할 수 있습니다.";
    }
}
