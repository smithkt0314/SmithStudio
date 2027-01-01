using Newtonsoft.Json;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    /// <summary>Forward-only map import. Compressed maps expand to a temporary file, never a whole-map byte array.</summary>
    public sealed class AssetMapStream : IDisposable
    {
        public static bool IsAssetMapPath(string path)
        {
            if (!File.Exists(path)) return false;
            var extension = Path.GetExtension(path);
            if (extension.Equals(".map", StringComparison.OrdinalIgnoreCase)) return true;
            if (!extension.Equals(".json", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                using var text = File.OpenText(path);
                using var json = new JsonTextReader(text) { MaxDepth = 32 };
                return json.Read() && json.TokenType == JsonToken.StartObject && json.Read()
                    && json.TokenType == JsonToken.PropertyName && (string)json.Value is "GameType" or "AssetEntries";
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return false; }
        }
        private readonly string path;
        private readonly CancellationToken token;
        private Stream stream;
        private Wire input;
        private int count;
        public GameType GameType { get; private set; }
        public string PathName => path;

        public AssetMapStream(string path, CancellationToken token = default)
        {
            this.path = Path.GetFullPath(path); this.token = token;
            token.ThrowIfCancellationRequested();
            try
            {
                if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
                {
                    using var text = File.OpenText(path);
                    using var json = new JsonTextReader(text) { MaxDepth = 32 };
                    var found = false;
                    while (json.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if (json.TokenType != JsonToken.PropertyName || json.Depth != 1) continue;
                        var name = (string)json.Value;
                        if (!json.Read()) throw new EndOfStreamException();
                        if (name == "GameType") { GameType = JsonSerializer.CreateDefault().Deserialize<GameType>(json); found = true; break; }
                        json.Skip();
                    }
                    if (!found) throw new InvalidDataException("Asset Map has no GameType.");
                }
                else
                {
                    stream = File.OpenRead(path);
                    var wire = new Wire(stream, token);
                    var start = stream.Position;
                    var code = wire.Peek();
                    bool compressed = false;
                    if (Wire.IsExtension(code))
                    {
                        var (length, type) = wire.Extension();
                        if (type != 99) throw new InvalidDataException("Unsupported Asset Map extension.");
                        var end = checked(stream.Position + length);
                        var expanded = checked((int)wire.Number());
                        var temp = Temp();
                        try { Decode(stream, end - stream.Position, temp, expanded, token); stream.Dispose(); stream = temp; compressed = true; }
                        catch { temp.Dispose(); throw; }
                    }
                    else
                    {
                        var outer = wire.Array();
                        if (outer > 0 && Wire.IsExtension(wire.Peek()))
                        {
                            var (length, type) = wire.Extension();
                            if (type != 98 || outer > 1_000_001) throw new InvalidDataException("Invalid LZ4 Asset Map header.");
                            var end = checked(stream.Position + length);
                            var lengths = new int[outer - 1];
                            for (int i = 0; i < lengths.Length; i++) lengths[i] = checked((int)wire.Number());
                            if (stream.Position != end) throw new InvalidDataException("Invalid LZ4 length table.");
                            var temp = Temp();
                            try
                            {
                                foreach (var size in lengths) Decode(stream, wire.BinaryLength(), temp, size, token);
                                stream.Dispose(); stream = temp; compressed = true;
                            }
                            catch { temp.Dispose(); throw; }
                        }
                    }
                    stream.Position = compressed ? 0 : start;
                    input = new Wire(stream, token);
                    if (input.Array() != 2) throw new InvalidDataException("Expected [GameType, AssetEntries] Asset Map.");
                    GameType = (GameType)checked((int)input.Number());
                    count = input.Array();
                }
            }
            catch { Dispose(); throw; }
        }

        private static FileStream Temp() => new(Path.Combine(Path.GetTempPath(), "AnimeStudio-map-" + Guid.NewGuid().ToString("N")),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose);

        public IEnumerable<AssetEntry> ReadEntries()
        {
            int read = 0;
            try
            {
                if (input == null)
                {
                    using var text = File.OpenText(path);
                    using var json = new JsonTextReader(text) { MaxDepth = 32 };
                    var serializer = JsonSerializer.CreateDefault();
                    var found = false;
                    while (json.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if (json.TokenType != JsonToken.PropertyName || json.Depth != 1 || (string)json.Value != "AssetEntries") continue;
                        if (!json.Read() || json.TokenType != JsonToken.StartArray) throw new InvalidDataException("Invalid AssetEntries array.");
                        found = true;
                        while (json.Read() && json.TokenType != JsonToken.EndArray)
                        {
                            token.ThrowIfCancellationRequested();
                            if (json.TokenType != JsonToken.StartObject) throw new InvalidDataException("Invalid Asset Map entry.");
                            yield return serializer.Deserialize<AssetEntry>(json) ?? throw new InvalidDataException("Null Asset Map entry.");
                            if (++read % 256 == 0) StringCache.Clear();
                        }
                        if (json.TokenType != JsonToken.EndArray) throw new EndOfStreamException();
                        break;
                    }
                    if (!found) throw new InvalidDataException("Asset Map has no AssetEntries.");
                }
                else
                {
                    for (; read < count; read++)
                    {
                        token.ThrowIfCancellationRequested();
                        var fields = input.Array();
                        if (fields < 6 || fields > 64) throw new InvalidDataException("Invalid Asset Map entry field count.");
                        var entry = new AssetEntry { Name = input.String(), Container = input.String(), Source = input.String(),
                            PathID = input.Number(), Type = (ClassIDType)checked((int)input.Number()), Hash = input.String(),
                            Offset = fields > 6 ? input.Number() : -1 };
                        for (int i = 7; i < fields; i++) input.Skip();
                        yield return entry;
                        if (read % 256 == 0) StringCache.Clear();
                    }
                    if (stream.Position != stream.Length) throw new InvalidDataException("Trailing data in Asset Map.");
                }
            }
            finally { StringCache.Clear(); }
        }

        // Compression framing: MessagePack-CSharp v3.1.4 MessagePackSerializer.TryDecompress.
        // https://github.com/MessagePack-CSharp/MessagePack-CSharp/blob/v3.1.4/src/MessagePack/MessagePackSerializer.cs
        // LZ4 raw blocks use a 64 KiB back-reference window. Flush that ring directly to
        // disk, including for the older single-block format whose expanded size can be GB.
        private static void Decode(Stream source, long compressedSize, Stream output, int expected, CancellationToken token)
        {
            if (compressedSize < 0 || expected < 0 || compressedSize > source.Length - source.Position) throw new InvalidDataException("Invalid LZ4 block size.");
            var end = source.Position + compressedSize;
            var ring = new byte[65536];
            int produced = 0;
            int Byte() { if (source.Position >= end) throw new EndOfStreamException(); return source.ReadByte() is var b && b >= 0 ? b : throw new EndOfStreamException(); }
            int Length(int value) { if (value == 15) { int b; do { b = Byte(); value = checked(value + b); } while (b == 255); } return value; }
            void Emit(byte value)
            {
                if (produced >= expected) throw new InvalidDataException("LZ4 output exceeds declared size.");
                ring[produced++ & 65535] = value;
                if ((produced & 65535) == 0) { token.ThrowIfCancellationRequested(); output.Write(ring); }
            }
            while (source.Position < end)
            {
                token.ThrowIfCancellationRequested();
                var code = Byte();
                var literals = Length(code >> 4);
                for (int i = 0; i < literals; i++) Emit((byte)Byte());
                if (source.Position == end) break;
                var back = Byte() | Byte() << 8;
                if (back == 0 || back > produced) throw new InvalidDataException("Invalid LZ4 back-reference.");
                var copies = checked(Length(code & 15) + 4);
                for (int i = 0; i < copies; i++) Emit(ring[(produced - back) & 65535]);
            }
            if (produced != expected) throw new InvalidDataException("Truncated LZ4 Asset Map.");
            output.Write(ring.AsSpan(0, produced & 65535));
        }

        public void Dispose() { stream?.Dispose(); stream = null; }

        private sealed class Wire
        {
            private readonly Stream stream;
            private readonly CancellationToken token;
            internal Wire(Stream stream, CancellationToken token) { this.stream = stream; this.token = token; }
            private byte Byte() { var b = stream.ReadByte(); return b < 0 ? throw new EndOfStreamException() : (byte)b; }
            internal byte Peek() { var code = Byte(); stream.Position--; return code; }
            private ulong Unsigned(int bytes) { ulong value = 0; for (int i = 0; i < bytes; i++) value = value << 8 | Byte(); return value; }
            internal long Number()
            {
                var code = Byte();
                if (code <= 0x7f) return code;
                if (code >= 0xe0) return unchecked((sbyte)code);
                return code switch { 0xcc => (long)Unsigned(1), 0xcd => (long)Unsigned(2), 0xce => (long)Unsigned(4), 0xcf => checked((long)Unsigned(8)),
                    0xd0 => unchecked((sbyte)Unsigned(1)), 0xd1 => unchecked((short)Unsigned(2)), 0xd2 => unchecked((int)Unsigned(4)), 0xd3 => unchecked((long)Unsigned(8)),
                    _ => throw new InvalidDataException("Expected MessagePack integer.") };
            }
            internal int Array()
            {
                var code = Byte();
                return code is >= 0x90 and <= 0x9f ? code & 15 : code switch { 0xdc => (int)Unsigned(2), 0xdd => checked((int)Unsigned(4)),
                    _ => throw new InvalidDataException("Expected MessagePack array.") };
            }
            internal string String()
            {
                var code = Byte(); if (code == 0xc0) return null;
                var size = code is >= 0xa0 and <= 0xbf ? code & 31 : code switch { 0xd9 => (int)Unsigned(1), 0xda => (int)Unsigned(2), 0xdb => checked((int)Unsigned(4)),
                    _ => throw new InvalidDataException("Expected MessagePack string.") };
                if (size > 4 * 1024 * 1024) throw new InvalidDataException("Asset Map string is too large.");
                var bytes = new byte[size]; stream.ReadExactly(bytes); return Encoding.UTF8.GetString(bytes);
            }
            internal int BinaryLength() => Byte() switch { 0xc4 => (int)Unsigned(1), 0xc5 => (int)Unsigned(2), 0xc6 => checked((int)Unsigned(4)),
                _ => throw new InvalidDataException("Expected MessagePack binary block.") };
            internal static bool IsExtension(byte code) => code is 0xc7 or 0xc8 or 0xc9 or >= 0xd4 and <= 0xd8;
            internal (long Length, byte Type) Extension()
            {
                var code = Byte();
                long length = code switch { 0xc7 => (long)Unsigned(1), 0xc8 => (long)Unsigned(2), 0xc9 => (long)Unsigned(4),
                    0xd4 => 1, 0xd5 => 2, 0xd6 => 4, 0xd7 => 8, 0xd8 => 16, _ => throw new InvalidDataException("Expected MessagePack extension.") };
                return (length, Byte());
            }
            internal void Skip(int depth = 0)
            {
                token.ThrowIfCancellationRequested();
                if (depth > 32) throw new InvalidDataException("Asset Map nesting is too deep.");
                var code = Peek();
                if (code is >= 0x90 and <= 0x9f or 0xdc or 0xdd) { var n = Array(); for (int i = 0; i < n; i++) Skip(depth + 1); }
                else if (code is >= 0xa0 and <= 0xbf or 0xd9 or 0xda or 0xdb) _ = String();
                else if (code is 0xc0 or 0xc2 or 0xc3) Byte();
                else _ = Number();
            }
        }
    }
}
