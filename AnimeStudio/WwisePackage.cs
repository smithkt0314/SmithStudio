using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    // AKPK index and BNK DIDX/DATA ranges only. Compressed media never enters
    // this index; the decoder opens one bounded range of the original file.
    public sealed class WwisePackage
    {
        public sealed record Track(ulong Id, uint Language, string Bank, long Offset, long Length)
        { public string Name => (Bank.Length == 0 ? "" : Bank + "/") + Id + (Language == 0 ? "" : $" [language {Language}]"); }
        public Track[] Tracks { get; }
        private WwisePackage(Track[] tracks) => Tracks = tracks;
        public static bool HasHeader(string path)
        {
            if (!File.Exists(path)) return false;
            using var input = File.OpenRead(path); Span<byte> signature = stackalloc byte[4];
            return input.Read(signature) == 4 && signature.SequenceEqual("AKPK"u8);
        }
        public static WwisePackage Read(string path, CancellationToken token = default)
        {
            using var file = File.OpenRead(path); using var reader = new BinaryReader(file, Encoding.UTF8, true);
            if (reader.ReadUInt32() != 0x4B504B41) throw new InvalidDataException("Wwise AKPK 패키지가 아닙니다.");
            uint headerSize = reader.ReadUInt32();
            if (reader.ReadUInt32() != 1) throw new NotSupportedException("이 Wwise PCK 바이트 순서/버전은 지원하지 않습니다.");
            uint languages = reader.ReadUInt32(), banks = reader.ReadUInt32(), streamed = reader.ReadUInt32(), external = reader.ReadUInt32();
            long tableEnd = 28L + languages + banks + streamed + external;
            if (tableEnd > file.Length || tableEnd > (long)headerSize + 8) throw new InvalidDataException("잘린 PCK 색인입니다.");
            var tracks = new List<Track>();
            void Range(long offset, long length, long minimum, long maximum)
            { if (offset < minimum || length < 0 || offset > maximum || length > maximum - offset) throw new InvalidDataException("PCK 트랙 범위가 파일/뱅크를 벗어났습니다."); }
            void Bank(ulong bankId, uint language, long start, long length)
            {
                long end = start + length, didx = -1, data = -1; uint didxSize = 0, dataSize = 0;
                for (long position = start; position + 8 <= end;)
                {
                    token.ThrowIfCancellationRequested(); file.Position = position;
                    uint tag = reader.ReadUInt32(), size = reader.ReadUInt32(); Range(position + 8, size, start, end);
                    if (tag == 0x58444944) { didx = position + 8; didxSize = size; }
                    if (tag == 0x41544144) { data = position + 8; dataSize = size; }
                    position += 8L + size;
                }
                if (didx < 0 || data < 0) return; // Metadata-only soundbank.
                if (didxSize % 12 != 0) throw new InvalidDataException("잘못된 BNK DIDX 색인입니다.");
                for (long position = didx; position < didx + didxSize; position += 12)
                {
                    token.ThrowIfCancellationRequested(); file.Position = position;
                    uint id = reader.ReadUInt32(), offset = reader.ReadUInt32(), size = reader.ReadUInt32();
                    Range(data + offset, size, data, data + dataSize);
                    if (size >= 12) tracks.Add(new(id, language, bankId.ToString(), data + offset, size));
                }
            }
            void Table(long start, uint bytes, bool wide)
            {
                Range(start, bytes, 28, tableEnd); if (bytes < 4) throw new InvalidDataException("잘못된 PCK 테이블입니다.");
                file.Position = start; uint count = reader.ReadUInt32(); int entrySize = wide ? 24 : 20;
                if (count > 1_000_000 || 4L + (long)count * entrySize > bytes) throw new InvalidDataException("잘못된 PCK 트랙 수입니다.");
                for (uint i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested(); file.Position = start + 4 + (long)i * entrySize;
                    ulong id = wide ? reader.ReadUInt64() : reader.ReadUInt32();
                    uint block = reader.ReadUInt32(), size = reader.ReadUInt32(), address = reader.ReadUInt32(), language = reader.ReadUInt32();
                    long offset = checked((long)block * address); Range(offset, size, tableEnd, file.Length);
                    if (size < 12) continue;
                    file.Position = offset; uint signature = reader.ReadUInt32();
                    if (signature is 0x46464952 or 0x58464952) tracks.Add(new(id, language, "", offset, size));
                    else if (signature == 0x44484B42) Bank(id, language, offset, size);
                }
            }
            long position = 28L + languages;
            Table(position, banks, false); position += banks;
            Table(position, streamed, false); position += streamed;
            Table(position, external, true);
            return new(tracks.ToArray());
        }
    }
}
