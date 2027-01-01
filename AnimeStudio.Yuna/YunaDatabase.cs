using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace AnimeStudio.Yuna;

// PLPcK DB layout and rotating XOR key: MIT cznrip/ChaosZeroNightmare-AssetRipper.
public static class YunaDatabase
{
    private static readonly byte[] Key = Convert.FromHexString(
        "91AE4ED4644F585162EC1BD5EF24ADDBAF838242AEF51E97804B134FFD8CE5BB" +
        "4F6E3E6451147CDF56C318E5E964C999C0D95CC860822E6B418BE465D79A036D" +
        "BF67AB3DA72AB1023A4561F444E5CE858D23EA10FEB4899151AD7E43FF3E2419" +
        "A97B4DD3AF4EF5C829E5AF4ACE9436F6B6B6382E9DFD26642099011A4899089C" +
        "9D4B9F80BBB00A4CC73255CE1F78646E91C9C12313F5D840DC51457010D37D19" +
        "615BB69888B42B19E749F993C00337E9332F89B320C173A5653848788798A771" +
        "739E72DBC84C7946597149BDDAE4E3BD1A17856C85A555CFA24F6352D005933B" +
        "50042BE0BA4C708DE8EBB52059B2059C9BFE90D8923DF74B43911BBC00BB6BFA");
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static string ConvertToJson(YunaPackage archive, YunaEntry entry, CancellationToken token = default)
    {
        byte[] initial = archive.Read(entry, token: token);
        if (!initial.AsSpan().StartsWith("YUNADBSET\tFILTER"u8)) return ConvertToJson(initial, token);
        var chain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string ConvertEntry(YunaEntry source, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 16 || !chain.Add(source.Path)) throw new InvalidDataException("DB 묶음 참조에 순환 또는 과도한 깊이가 있습니다.");
            try
            {
                byte[] bytes = source == entry ? initial : archive.Read(source, token: token);
                if (!bytes.AsSpan().StartsWith("YUNADBSET\tFILTER"u8)) return ConvertToJson(bytes, token);
                using var output = new MemoryStream();
                using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartArray();
                    foreach (string line in Utf8.GetString(bytes).Split('\n').Skip(1))
                    {
                        string row = line.TrimEnd('\r'); if (string.IsNullOrWhiteSpace(row)) continue;
                        string[] fields = row.Split('\t');
                        if (fields.Length != 2 || fields[1] != "*") throw new NotSupportedException("아직 지원하지 않는 DB 묶음 필터입니다: " + row);
                        string name = YunaPackage.NormalizePath(fields[0]);
                        string path = YunaPackage.NormalizePath((Path.GetDirectoryName(source.Path)?.Replace('\\', '/') + "/" + name).TrimStart('/'));
                        var reference = archive.FindEntry(path) ?? throw new FileNotFoundException("DB 묶음의 원본이 없습니다: " + path);
                        using var document = JsonDocument.Parse(ConvertEntry(reference, depth + 1));
                        foreach (var value in document.RootElement.EnumerateArray()) { token.ThrowIfCancellationRequested(); value.WriteTo(writer); }
                        writer.Flush();
                        if (output.Length > 64 * 1024 * 1024) throw new InvalidDataException("DB 묶음 JSON이 64 MiB를 초과합니다.");
                    }
                    writer.WriteEndArray();
                }
                return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
            }
            finally { chain.Remove(source.Path); }
        }
        return ConvertEntry(entry, 0);
    }

    public static string ConvertToJson(byte[] input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (input.Length < 38 || input.Length > 64 * 1024 * 1024) throw new InvalidDataException("DB 크기가 올바르지 않습니다.");
        byte[] data = (byte[])input.Clone();
        if (!data.AsSpan(0, 5).SequenceEqual("PLPcK"u8))
        {
            int rotation = -1;
            for (int r = 0; r < 256; r++)
            {
                bool match = true;
                for (int j = 0; j < 5; j++) if ((data[j] ^ Key[(r + j) & 255]) != "PLPcK"u8[j]) { match = false; break; }
                if (match) { rotation = r; break; }
            }
            if (rotation < 0) throw new InvalidDataException("Yuna DB 헤더를 복호화하지 못했습니다.");
            for (int j = 0; j < data.Length; j++) data[j] ^= Key[(rotation + j) & 255];
        }
        ReadOnlySpan<byte> Slice(long position, long count)
        {
            if (position < 0 || count < 0 || position > data.Length - count) throw new InvalidDataException("DB 항목이 파일 범위를 벗어납니다.");
            return data.AsSpan((int)position, (int)count);
        }
        uint U32(long at) => BinaryPrimitives.ReadUInt32LittleEndian(Slice(at, 4));
        long U40(long at) => ((long)Slice(at, 1)[0] << 32) | U32(at + 1);
        if (BinaryPrimitives.ReadUInt16LittleEndian(Slice(6, 2)) != 38) throw new InvalidDataException("지원하지 않는 DB 헤더입니다.");
        uint buckets = U32(21); long table = U40(25);
        if (buckets > data.Length / 5 || U32(table) != 5L * (buckets + 1L) || Slice(table + 4, 1)[0] != 1)
            throw new InvalidDataException("DB 해시 테이블이 올바르지 않습니다.");
        Slice(table, 5L * (buckets + 1L));
        var entries = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var visited = new HashSet<long>();
        for (uint bucket = 0; bucket < buckets; bucket++)
        {
            token.ThrowIfCancellationRequested();
            long pos = U40(table + 5 + bucket * 5L);
            while (pos != 0)
            {
                if (!visited.Add(pos)) throw new InvalidDataException("DB 해시 연결에 순환 또는 중복이 있습니다.");
                Slice(pos, 15); int nameSize = data[pos + 5]; uint size = U32(pos + 6); long next = U40(pos + 10);
                string name = Utf8.GetString(Slice(pos + 15, nameSize));
                Slice(pos + 15 + nameSize, size);
                entries.TryAdd(name, data.AsMemory((int)(pos + 15 + nameSize), (int)size)); pos = next;
            }
        }
        uint Count(string name) => entries.TryGetValue(name, out var memory) && memory.Length == 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(memory.Span) : throw new InvalidDataException("DB 행·열 정보가 없습니다.");
        uint rows = Count("\trows"), cols = Count("\tcols");
        if (cols > entries.Count || rows > entries.Count || (long)rows * cols > 4_000_000) throw new InvalidDataException("DB 행·열 수가 올바르지 않습니다.");
        string[] names = new string[cols];
        for (int col = 0; col < cols; col++) names[col] = entries.TryGetValue("\t" + col, out var value) ? Utf8.GetString(value.Span) : throw new InvalidDataException("DB 열 이름이 없습니다.");
        using var output = new MemoryStream();
        using (var json = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartArray();
            for (int row = 0; row < rows; row++)
            {
                token.ThrowIfCancellationRequested();
                if (!entries.TryGetValue("\t\t" + row, out var pointer) || !entries.TryGetValue(Utf8.GetString(pointer.Span), out var values))
                    throw new InvalidDataException("DB 행 참조를 찾지 못했습니다.");
                var bytes = values.Span; int start = 0; json.WriteStartObject();
                foreach (string name in names)
                {
                    int end = bytes[start..].IndexOf((byte)0);
                    if (end < 0) throw new InvalidDataException("DB 행의 열 값이 잘렸습니다.");
                    json.WriteString(name, Utf8.GetString(bytes.Slice(start, end))); start += end + 1;
                }
                json.WriteEndObject(); json.Flush();
                if (output.Length > 64 * 1024 * 1024) throw new InvalidDataException("DB JSON 크기가 64 MiB를 초과합니다.");
            }
            json.WriteEndArray();
        }
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }
}
