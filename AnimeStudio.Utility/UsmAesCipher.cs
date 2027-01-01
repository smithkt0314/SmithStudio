using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace AnimeStudio
{
    // Method-2 USM: per-chunk AES-CTR, nonce || big-endian frameTime || counter.
    // The nonce belongs to this file's VIDEO_HDRINFO; never borrow another copy's.
    internal sealed class UsmAesCipher : IDisposable
    {
        private readonly Aes aes = Aes.Create();
        private readonly byte[] nonce;
        private readonly byte[] counters = new byte[4096], stream = new byte[4096];
        internal UsmAesCipher(FileStream input, string key)
        {
            byte[] head = new byte[(int)Math.Min(input.Length, 65536)];
            input.Position = 0; input.ReadExactly(head); input.Position = 0;
            int marker = head.AsSpan().IndexOf("<NULL>\0VIDEO_HDRINFO"u8);
            if (marker < 8) { aes.Dispose(); throw new InvalidDataException("AES USM의 VIDEO_HDRINFO nonce를 찾지 못했습니다."); }
            nonce = head.AsSpan(marker - 8, 8).ToArray(); aes.Key = Convert.FromHexString(key);
        }
        internal void Video(Span<byte> data, uint frameTime, CancellationToken token)
        {
            if (data.Length <= 64 || data.StartsWith("@UTF"u8)) return;
            var body = data[64..]; uint block = 0;
            for (int position = 0; position < body.Length; position += stream.Length)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(stream.Length, body.Length - position);
                int padded = (count + 15) / 16 * 16;
                for (int i = 0; i < padded; i += 16)
                {
                    nonce.CopyTo(counters, i); BinaryPrimitives.WriteUInt32BigEndian(counters.AsSpan(i + 8), frameTime);
                    BinaryPrimitives.WriteUInt32BigEndian(counters.AsSpan(i + 12), block++);
                }
                aes.EncryptEcb(counters.AsSpan(0, padded), stream.AsSpan(0, padded), PaddingMode.None);
                for (int i = 0; i < count; i++) body[position + i] ^= stream[i];
            }
        }
        public void Dispose() => aes.Dispose();
    }
}
