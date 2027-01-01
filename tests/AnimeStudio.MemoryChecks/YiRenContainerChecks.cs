using System.Buffers.Binary;
using AnimeStudio;

internal static class YiRenContainerChecks
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "SmithStudio-YiRenContainerChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            byte[] first = Enumerable.Range(0, 4096).Select(i => (byte)(i * 31 + 7)).ToArray();
            byte[] second = Enumerable.Range(0, 1234).Select(i => (byte)(i * 17 + 3)).ToArray();
            byte[] expected = first.Concat(second).ToArray();
            var cabHeader = new byte[48];
            new byte[] { 0x0C, 0x7B, 0x17, 0x13, 0, 0, 0, 0 }.CopyTo(cabHeader, 0);
            Convert.FromHexString("E71E8F4239FB517813753CAD57D3BC4A").CopyTo(cabHeader, 32);
            Check(YiRenContainer.GetCabName(cabHeader) == "CAB-7ee1f82493bf15873157c3da753dcba4", "CAB GUID to name");

            var cases = new[]
            {
                (Version: 1, TableCompression: (byte)3, BlockCompressions: new byte[] { 3, 3 }, SerializedSize: expected.Length, ResourceSize: 0),
                (Version: 1, TableCompression: (byte)3, BlockCompressions: new byte[] { 3, 3 }, SerializedSize: first.Length, ResourceSize: second.Length),
                (Version: 2, TableCompression: (byte)3, BlockCompressions: new byte[] { 3, 3 }, SerializedSize: first.Length, ResourceSize: second.Length),
                (Version: 2, TableCompression: (byte)0, BlockCompressions: new byte[] { 0, 3 }, SerializedSize: first.Length, ResourceSize: second.Length),
            };
            int index = 0;
            foreach (var item in cases)
            {
                string path = Path.Combine(root, $"container-{index++}.bin");
                WriteContainer(path, item.Version, new[] { first, second }, item.SerializedSize, item.ResourceSize,
                    0x1122334455667788UL, item.TableCompression, item.BlockCompressions);
                Check(YiRenContainer.IsCompressedContainer(path), "header recognition");
                Check(YiRenContainer.TryDecode(path, out var decoded), "container decode");
                Check(decoded.CabName == "CAB-7ee1f82493bf15873157c3da753dcba4", "CAB name");
                Check(decoded.Data.AsSpan().SequenceEqual(expected), "decoded payload matches the original blocks");
                Check(decoded.SerializedSize == item.SerializedSize, "serialized file size");
                Check(decoded.ResourceOffset == item.SerializedSize, "resource offset");
                Check(decoded.ResourceSize == item.ResourceSize, "resource size");
                Console.WriteLine($"PASS YiRen container v{item.Version}: table={(item.TableCompression == 0 ? "stored" : "lz4")}, "
                    + $"blocks={string.Join('/', item.BlockCompressions)}, serialized={decoded.SerializedSize:N0}, resource={decoded.ResourceSize:N0}");
            }

            string invalid = Path.Combine(root, "not-a-container.bin");
            File.WriteAllBytes(invalid, new byte[128]);
            Check(!YiRenContainer.IsCompressedContainer(invalid) && !YiRenContainer.TryDecode(invalid, out _), "non-container is rejected");
            Console.WriteLine("PASS YiRen container: versioned tables, Split payload/resource, stored blocks and non-container rejection");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void WriteContainer(string path, int version, byte[][] blocks, int serializedSize, int resourceSize,
        ulong key, byte tableCompression, byte[] blockCompressions)
    {
        var table = new MemoryStream();
        var buffer = new byte[8];
        void U32(uint value) { BinaryPrimitives.WriteUInt32BigEndian(buffer, value); table.Write(buffer[..4]); }
        void U64(ulong value) { BinaryPrimitives.WriteUInt64BigEndian(buffer, value); table.Write(buffer); }

        if (version == 1)
        {
            U32(1);
            U64((ulong)serializedSize);
            U32(4);
            U32((uint)blocks.Length);
        }
        else
        {
            U32(2);
            U64((ulong)serializedSize);
            U32(4);
            U64((ulong)serializedSize);
            U64((ulong)resourceSize);
            U32(0);
            U32((uint)blocks.Length);
        }

        var compressedBlocks = new List<byte[]>();
        for (int i = 0; i < blocks.Length; i++)
        {
            byte compression = blockCompressions[i];
            byte[] block = blocks[i];
            byte[] compressed = compression == 0 ? (byte[])block.Clone() : Lz4LiteralBlock(block);
            compressedBlocks.Add(compressed);
            U64(Pack(compression, compressed.Length, block.Length));
        }

        byte[] tableBytes = table.ToArray();
        byte[] compressedTable = tableCompression == 0 ? tableBytes : Lz4LiteralBlock(tableBytes);
        long dataStart = 48 + ((compressedTable.Length + 15) / 16 * 16);
        long fileLength = dataStart + compressedBlocks.Sum(b => b.Length);
        byte[] encryptedTable = EncryptTable(compressedTable, key, (ulong)fileLength);

        using var file = new MemoryStream();
        Span<byte> header = stackalloc byte[48];
        header.Clear();
        new byte[] { 0x0C, 0x7B, 0x17, 0x13, 0, 0, 0, 0 }.CopyTo(header);
        Convert.FromHexString("E71E8F4239FB517813753CAD57D3BC4A").CopyTo(header[32..]);
        BinaryPrimitives.WriteUInt64BigEndian(header[8..], key);
        BinaryPrimitives.WriteUInt64BigEndian(header[16..], (ulong)fileLength);
        ulong descriptor = Pack(tableCompression, encryptedTable.Length, tableBytes.Length);
        BinaryPrimitives.WriteUInt64BigEndian(header[24..], descriptor);
        file.Write(header);
        file.Write(encryptedTable);
        while (file.Position < dataStart) file.WriteByte(0);
        foreach (byte[] compressed in compressedBlocks) file.Write(compressed);
        File.WriteAllBytes(path, file.ToArray());
    }

    private static byte[] EncryptTable(byte[] plain, ulong key, ulong fileSize)
    {
        byte[] current = plain;
        for (int i = 0; i < 3; i++) current = TransformTable(current, key, fileSize);
        return current;
    }

    private static byte[] TransformTable(byte[] input, ulong key, ulong fileSize)
    {
        var buffer = (byte[])input.Clone();
        int size = buffer.Length;
        int half = size / 2;
        for (int i = 0; i < half; i++)
        {
            int shift = (i * 8) & 63;
            buffer[i] ^= (byte)(key >> shift);
            int mirrorShift = ((size - 1 - i) * 7) & 63;
            buffer[size - 1 - i] ^= (byte)(((fileSize ^ key) >> mirrorShift) ^ (key >> shift));
            (buffer[i], buffer[size - 1 - i]) = (buffer[size - 1 - i], buffer[i]);
        }
        if ((size & 1) != 0)
        {
            buffer[half] ^= (byte)(((fileSize ^ key) >> ((half * 9) & 63)) ^ (key + fileSize));
        }
        return buffer;
    }

    private static byte[] Lz4LiteralBlock(byte[] data)
    {
        using var output = new MemoryStream();
        if (data.Length < 15)
        {
            output.WriteByte((byte)(data.Length << 4));
        }
        else
        {
            output.WriteByte(0xF0);
            int remaining = data.Length - 15;
            while (remaining >= 255)
            {
                output.WriteByte(255);
                remaining -= 255;
            }
            output.WriteByte((byte)remaining);
        }
        output.Write(data);
        return output.ToArray();
    }

    private static ulong Pack(uint compression, int compressedSize, int uncompressedSize) =>
        ((ulong)compression << 56) | ((ulong)(uint)compressedSize << 28) | (uint)uncompressedSize;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("YiRen container check failed: " + message);
    }
}
