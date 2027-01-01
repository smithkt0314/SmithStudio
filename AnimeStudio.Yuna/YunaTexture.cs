using System.Buffers.Binary;
using Texture2DDecoder;

namespace AnimeStudio.Yuna;

public sealed record YunaImage(int Width, int Height, byte[] Bgra);

public static class YunaTexture
{
    private const int Maximum = 64 * 1024 * 1024;
    public static YunaImage Decode(byte[] data)
    {
        var span = data.AsSpan(); int format, width, height, offset; byte flags = 0;
        if (span.Length >= 34 && span[..4].SequenceEqual("SCT2"u8))
        {
            offset = BinaryPrimitives.ReadInt32LittleEndian(span[12..]);
            format = BinaryPrimitives.ReadInt32LittleEndian(span[20..]);
            width = BinaryPrimitives.ReadUInt16LittleEndian(span[24..]); height = BinaryPrimitives.ReadUInt16LittleEndian(span[26..]); flags = span[32];
            if (offset < 34 || offset > data.Length) throw new InvalidDataException("Invalid SCT2 payload offset.");
        }
        else if (span.Length >= 9 && span[..3].SequenceEqual("SCT"u8))
        {
            format = span[4]; width = BinaryPrimitives.ReadUInt16LittleEndian(span[5..]); height = BinaryPrimitives.ReadUInt16LittleEndian(span[7..]); offset = 9; flags = 0x80;
        }
        else throw new InvalidDataException("SCT/SCT2 이미지가 아닙니다.");
        if (width < 1 || height < 1 || width > 16384 || height > 16384 || (long)width * height * 4 > Maximum)
            throw new NotSupportedException("SCT 프리뷰는 픽셀 버퍼 64 MiB까지 지원합니다.");
        var payload = span[offset..];
        int expected = format switch
        {
            4 or 16 => checked(width * height * 2), 102 => checked(width * height),
            19 or 40 => checked(((width + 3) / 4) * ((height + 3) / 4) * 16),
            44 => checked(((width + 5) / 6) * ((height + 5) / 6) * 16),
            47 => checked(((width + 7) / 8) * ((height + 7) / 8) * 16),
            _ => checked(width * height * 4)
        };
        byte[] raw;
        if ((flags & 0x11) != 0) // Raw/alpha containers may still hold an LZ4 block.
        {
            if (payload.Length < expected * .95 && payload.Length >= 8 && BinaryPrimitives.ReadInt32LittleEndian(payload) == expected) raw = Decompress(payload);
            else raw = payload.ToArray();
        }
        else raw = (flags & 0x80) != 0 || format == 40 ? Decompress(payload) : payload.ToArray();
        if (raw.Length < expected) throw new InvalidDataException("잘린 SCT 이미지 데이터입니다.");
        byte[] pixels = new byte[width * height * 4];
        bool decoded = true;
        switch (format)
        {
            case 40: decoded = TextureDecoder.DecodeASTC(raw, width, height, 4, 4, pixels); break;
            case 44: decoded = TextureDecoder.DecodeASTC(raw, width, height, 6, 6, pixels); break;
            case 47: decoded = TextureDecoder.DecodeASTC(raw, width, height, 8, 8, pixels); break;
            case 19: decoded = TextureDecoder.DecodeETC2A8(raw, width, height, pixels); break;
            case 4:
            case 16:
                for (int i = 0; i < width * height; i++)
                {
                    int v = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2));
                    pixels[i * 4] = (byte)((v & 31) * 255 / 31); pixels[i * 4 + 1] = (byte)(((v >> 5) & 63) * 255 / 63);
                    pixels[i * 4 + 2] = (byte)(((v >> 11) & 31) * 255 / 31); pixels[i * 4 + 3] = 255;
                }
                break;
            case 102:
                for (int i = 0; i < width * height; i++) { pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = raw[i]; pixels[i * 4 + 3] = 255; }
                break;
            case 0:
            case 6:
                if (raw.Length < pixels.Length) throw new NotSupportedException("지원하지 않는 SCT RGB 레이아웃입니다.");
                for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = raw[i + 2]; pixels[i + 1] = raw[i + 1]; pixels[i + 2] = raw[i]; pixels[i + 3] = raw[i + 3]; }
                break;
            default: throw new NotSupportedException($"아직 지원하지 않는 SCT 텍스처 형식: {format}");
        }
        if (!decoded) throw new InvalidDataException("SCT GPU 텍스처 디코딩에 실패했습니다.");
        return new(width, height, pixels);
    }

    public static byte[] Decompress(ReadOnlySpan<byte> source)
    {
        if (source.Length < 8) throw new InvalidDataException("잘린 Yuna LZ4 헤더입니다.");
        int size = BinaryPrimitives.ReadInt32LittleEndian(source), compressed = BinaryPrimitives.ReadInt32LittleEndian(source[4..]);
        if (size <= 0 || size > Maximum || compressed <= 0 || compressed > source.Length - 8) throw new InvalidDataException("잘못된 Yuna LZ4 크기입니다.");
        source = source.Slice(8, compressed); var output = new byte[size]; int read = 0, write = 0;
        while (read < source.Length)
        {
            int token = source[read++], literal = token >> 4;
            if (literal == 15) { byte b; do { if (read >= source.Length) throw new InvalidDataException("잘린 LZ4 리터럴입니다."); b = source[read++]; literal = checked(literal + b); } while (b == 255); }
            if (literal > source.Length - read || literal > size - write) throw new InvalidDataException("LZ4 리터럴 범위 오류입니다.");
            source.Slice(read, literal).CopyTo(output.AsSpan(write)); read += literal; write += literal;
            if (read == source.Length) break;
            if (source.Length - read < 2) throw new InvalidDataException("잘린 LZ4 매치입니다.");
            int distance = source[read] | source[read + 1] << 8; read += 2;
            if (distance == 0 || distance > write) throw new InvalidDataException("잘못된 LZ4 매치 거리입니다.");
            int match = token & 15;
            if (match == 15) { byte b; do { if (read >= source.Length) throw new InvalidDataException("잘린 LZ4 매치 길이입니다."); b = source[read++]; match = checked(match + b); } while (b == 255); }
            match += 4; if (match > size - write) throw new InvalidDataException("LZ4 출력 범위 오류입니다.");
            for (int i = 0; i < match; i++) { output[write] = output[write - distance]; write++; }
        }
        if (write != size) throw new InvalidDataException("Yuna LZ4 출력 길이가 맞지 않습니다.");
        return output;
    }
}
