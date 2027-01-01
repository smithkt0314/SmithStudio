using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace AnimeStudio
{
    /// <summary>
    /// Decoder for the compressed YiRenZhiXia (UC/LevelInfinite) bundle container.
    /// The 48-byte header is followed by an encrypted LZ4/Oodle table describing
    /// independently compressed data blocks. The decoded blocks form a standard
    /// Unity SerializedFile that the regular asset loader can read.
    /// </summary>
    public static class YiRenContainer
    {
        private const int HeaderSize = 48;
        private const int Alignment = 16;
        private const int CompressionStored = 0;
        private const int CompressionLz4 = 3;
        private const int CompressionOodle = 5;

        private readonly record struct Block(byte Compression, int CompressedSize, int UncompressedSize);
        private readonly record struct Table(int Version, int SerializedSize, int ResourceOffset, int ResourceSize, List<Block> Blocks);

        /// <summary>The decoded blocks form a SerializedFile followed by an optional resource stream.</summary>
        public sealed record Decoded(byte[] Data, string CabName, int SerializedSize, int ResourceOffset, int ResourceSize);

        /// <summary>Checks only the 48-byte container header; no data is decompressed.</summary>
        public static bool IsCompressedContainer(ReadOnlySpan<byte> header)
        {
            if (header.Length < HeaderSize || !YiRenCatalog.HasSignature(header)) return false;
            ulong descriptor = BinaryPrimitives.ReadUInt64BigEndian(header.Slice(24, 8));
            byte compression = (byte)(descriptor >> 56);
            int compressed = (int)((descriptor >> 28) & 0x0FFFFFFF);
            int uncompressed = (int)(descriptor & 0x0FFFFFFF);
            return (compression is CompressionStored or 2 or CompressionLz4 or CompressionOodle) &&
                   compressed > 0 && uncompressed > 0;
        }

        public static bool IsCompressedContainer(string path)
        {
            try
            {
                using var file = File.OpenRead(path);
                Span<byte> header = stackalloc byte[HeaderSize];
                return file.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) == HeaderSize &&
                       IsCompressedContainer(header);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Attempts to decode a compressed container. Returns false when the file is not a
        /// compressed container (or is damaged) so callers can keep the older container paths.
        /// </summary>
        public static bool TryDecode(string path, out Decoded decoded)
        {
            decoded = null;
            try
            {
                using var file = File.OpenRead(path);
                if (file.Length < HeaderSize)
                {
                    return false;
                }
                Span<byte> header = stackalloc byte[HeaderSize];
                file.ReadExactly(header);
                if (!IsCompressedContainer(header))
                {
                    return false;
                }
                file.Position = 0;
                decoded = Decode(file, file.Length, GetCabName(header));
                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException)
            {
                Logger.Warning($"YiRenZhiXia 압축 번들 해제 실패 · {path} · {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// The 16 bytes at header offset 32 identify the embedded CAB. The engine uses the
        /// nibble-swapped hexadecimal form ("CAB-…") as the SerializedFile name, which is also
        /// what external dependency references inside the decoded assets use.
        /// </summary>
        public static string GetCabName(ReadOnlySpan<byte> header)
        {
            if (header.Length < HeaderSize || !YiRenCatalog.HasSignature(header))
            {
                throw new InvalidDataException("YiRenZhiXia 컨테이너 헤더가 너무 짧습니다.");
            }
            const string hex = "0123456789abcdef";
            var name = new char[36];
            name[0] = 'C';
            name[1] = 'A';
            name[2] = 'B';
            name[3] = '-';
            for (int i = 0; i < 16; i++)
            {
                byte value = header[32 + i];
                name[4 + i * 2] = hex[value & 0x0F];
                name[5 + i * 2] = hex[value >> 4];
            }
            return new string(name);
        }

        private static Decoded Decode(Stream input, long fileLength, string cabName)
        {
            Span<byte> header = stackalloc byte[HeaderSize];
            input.ReadExactly(header);
            if (!IsCompressedContainer(header))
            {
                throw new InvalidDataException("지원하지 않는 YiRenZhiXia 컨테이너 헤더입니다.");
            }

            ulong key = BinaryPrimitives.ReadUInt64BigEndian(header.Slice(8, 8));
            ulong declaredSize = BinaryPrimitives.ReadUInt64BigEndian(header.Slice(16, 8));
            if (declaredSize != (ulong)fileLength)
            {
                throw new InvalidDataException("YiRenZhiXia 컨테이너 크기와 헤더가 일치하지 않습니다.");
            }

            ulong descriptor = BinaryPrimitives.ReadUInt64BigEndian(header.Slice(24, 8));
            byte tableCompression = (byte)(descriptor >> 56);
            int tableCompressed = (int)((descriptor >> 28) & 0x0FFFFFFF);
            int tableUncompressed = (int)(descriptor & 0x0FFFFFFF);
            long dataStart = HeaderSize + ((long)tableCompressed + Alignment - 1) / Alignment * Alignment;
            if (dataStart > fileLength)
            {
                throw new InvalidDataException("YiRenZhiXia 테이블 크기가 파일 범위를 벗어났습니다.");
            }

            var encryptedTable = new byte[tableCompressed];
            input.ReadExactly(encryptedTable);
            var tablePlain = DecryptTable(encryptedTable, key, declaredSize);
            var table = Decompress(tableCompression, tablePlain, tableUncompressed);
            var tableInfo = ReadTable(table);
            var blocks = tableInfo.Blocks;

            long required = dataStart;
            long total = 0;
            foreach (var block in blocks)
            {
                required += block.CompressedSize;
                total += block.UncompressedSize;
                if (required > fileLength || total > int.MaxValue - 64)
                {
                    throw new InvalidDataException("YiRenZhiXia 블록 테이블이 파일 범위를 벗어났습니다.");
                }
            }

            input.Position = dataStart;
            using var output = new MemoryStream((int)total);
            var compressed = new byte[blocks.Count == 0 ? 0 : Max(blocks, b => b.CompressedSize)];
            foreach (var block in blocks)
            {
                input.ReadExactly(compressed.AsSpan(0, block.CompressedSize));
                var plain = Decompress(block.Compression, compressed.AsSpan(0, block.CompressedSize), block.UncompressedSize);
                output.Write(plain, 0, plain.Length);
            }
            if (output.Length != total)
            {
                throw new InvalidDataException("YiRenZhiXia 블록 해제 크기가 테이블과 일치하지 않습니다.");
            }
            byte[] decoded = output.ToArray();
            if (tableInfo.SerializedSize <= 0 || tableInfo.SerializedSize > decoded.Length)
            {
                throw new InvalidDataException("YiRenZhiXia 직렬화 데이터 크기가 테이블과 일치하지 않습니다.");
            }
            int resourceOffset = tableInfo.ResourceOffset;
            int resourceSize = tableInfo.ResourceSize;
            if (tableInfo.Version == 1)
            {
                // Version 1 only records the SerializedFile size. Any remaining
                // decoded bytes are the resource stream.
                resourceOffset = tableInfo.SerializedSize;
                resourceSize = decoded.Length - tableInfo.SerializedSize;
            }
            else if (resourceSize > 0)
            {
                if ((long)resourceOffset < tableInfo.SerializedSize ||
                    (long)resourceOffset + resourceSize > decoded.Length)
                {
                    throw new InvalidDataException("YiRenZhiXia 리소스 범위가 테이블과 일치하지 않습니다.");
                }
            }
            return new Decoded(decoded, cabName, tableInfo.SerializedSize,
                resourceSize > 0 ? resourceOffset : tableInfo.SerializedSize, resourceSize);
        }

        private static Table ReadTable(byte[] table)
        {
            if (table.Length < 20)
            {
                throw new InvalidDataException("YiRenZhiXia 블록 테이블이 너무 짧습니다.");
            }
            uint version = BinaryPrimitives.ReadUInt32BigEndian(table);
            int countOffset, entriesOffset;
            ulong serializedSize, resourceOffset = 0, resourceSize = 0;
            switch (version)
            {
                case 1:
                    serializedSize = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(4, 8));
                    countOffset = 16;
                    entriesOffset = 20;
                    break;
                case 2:
                    if (table.Length < 40)
                    {
                        throw new InvalidDataException("YiRenZhiXia 블록 테이블이 너무 짧습니다.");
                    }
                    serializedSize = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(4, 8));
                    resourceOffset = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(16, 8));
                    resourceSize = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(24, 8));
                    countOffset = 36;
                    entriesOffset = 40;
                    break;
                default:
                    throw new InvalidDataException($"지원하지 않는 YiRenZhiXia 블록 테이블 버전 {version}입니다.");
            }
            if (serializedSize == 0 || serializedSize > int.MaxValue ||
                resourceOffset > int.MaxValue || resourceSize > int.MaxValue)
            {
                throw new InvalidDataException("YiRenZhiXia 테이블 크기가 지원 범위를 벗어났습니다.");
            }

            uint count = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(countOffset, 4));
            if (count > 1_000_000 || (long)entriesOffset + (long)count * 8 > table.Length)
            {
                throw new InvalidDataException("YiRenZhiXia 블록 테이블 항목 수가 올바르지 않습니다.");
            }

            var blocks = new List<Block>((int)count);
            for (int i = 0; i < count; i++)
            {
                ulong value = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(entriesOffset + i * 8, 8));
                byte compression = (byte)(value >> 56);
                int compressedSize = (int)((value >> 28) & 0x0FFFFFFF);
                int uncompressedSize = (int)(value & 0x0FFFFFFF);
                if (compressedSize <= 0 || uncompressedSize <= 0)
                {
                    throw new InvalidDataException("YiRenZhiXia 블록 크기가 0입니다.");
                }
                blocks.Add(new Block(compression, compressedSize, uncompressedSize));
            }
            return new Table((int)version, (int)serializedSize, (int)resourceOffset, (int)resourceSize, blocks);
        }

        private static byte[] DecryptTable(ReadOnlySpan<byte> encrypted, ulong key, ulong fileSize)
        {
            var buffer = encrypted.ToArray();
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
                int middle = half;
                byte xor = (byte)(((fileSize ^ key) >> ((half * 9) & 63)) ^ (key + fileSize));
                buffer[middle] ^= xor;
            }
            return buffer;
        }

        private static byte[] Decompress(byte compression, ReadOnlySpan<byte> compressed, int uncompressedSize)
        {
            var output = new byte[uncompressedSize];
            switch (compression)
            {
                case CompressionStored:
                {
                    if (compressed.Length != uncompressedSize)
                    {
                        throw new InvalidDataException("YiRenZhiXia 저장 블록 크기가 테이블과 일치하지 않습니다.");
                    }
                    return compressed.ToArray();
                }
                case 2:
                case CompressionLz4:
                {
                    int written = LZ4.Instance.Decompress(compressed, output);
                    if (written != uncompressedSize)
                    {
                        throw new InvalidDataException($"YiRenZhiXia LZ4 블록 크기 불일치 · {written:N0} / {uncompressedSize:N0}");
                    }
                    return output;
                }
                case CompressionOodle:
                {
                    int written = OodleHelper.Decompress(compressed.ToArray(), output);
                    if (written != uncompressedSize)
                    {
                        throw new InvalidDataException($"YiRenZhiXia Oodle 블록 크기 불일치 · {written:N0} / {uncompressedSize:N0}");
                    }
                    return output;
                }
                default:
                    throw new NotSupportedException($"지원하지 않는 YiRenZhiXia 압축 방식 {compression}입니다.");
            }
        }

        private static int Max(List<Block> blocks, Func<Block, int> selector)
        {
            int max = 0;
            foreach (var block in blocks)
            {
                int value = selector(block);
                if (value > max) max = value;
            }
            return max;
        }
    }
}
