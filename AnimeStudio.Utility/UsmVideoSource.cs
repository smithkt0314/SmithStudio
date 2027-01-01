using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    // Chunk layout and masking follow CriCodecs/src/usm/usm_container.hpp,
    // usm_reader.cpp and usm_crypto.cpp in the user's CriCodecs checkout.
    // Unlike a whole-container demux, only the selected compressed streams are
    // staged on disk; at most one bounded chunk is allocated.
    public sealed class UsmVideoSource : IDisposable
    {
        public string VideoPath { get; private set; }
        public string AudioPath { get; private set; }
        public bool IsAes { get; private set; }
        private readonly string directory;
        private UsmVideoSource(string directory) => this.directory = directory;
        public static UsmVideoSource Prepare(string path, ulong? key = null, CancellationToken token = default, string aesKey = null)
        {
            using var input = File.OpenRead(path);
            Span<byte> header = stackalloc byte[32]; input.ReadExactly(header[..4]); input.Position = 0;
            if (!header[..4].SequenceEqual("CRID"u8))
            {
                if (header[..4].SequenceEqual("SFSH"u8)) throw new NotSupportedException("SFSH 변형 USM은 아직 지원하지 않습니다.");
                return new(null) { VideoPath = path, AudioPath = path };
            }
            var result = new UsmVideoSource(Path.Combine(Path.GetTempPath(), "AnimeStudio-Video-" + Guid.NewGuid().ToString("N")));
            try
            {
                if (aesKey == null && !key.HasValue)
                {
                    if (UsmKnownKeys.TryGetAes(path, null, out var foundAes, out var audioKey)) { aesKey = foundAes; key = audioKey; }
                    else if (UsmKnownKeys.TryGet(path, null, out var knownKey)) key = knownKey;
                }
                ulong streamKey = key ?? 0;
                using var aes = aesKey == null ? null : new UsmAesCipher(input, aesKey);
                result.IsAes = aes != null;
                Directory.CreateDirectory(result.directory);
                result.VideoPath = Path.Combine(result.directory, "video.bin");
                var audioPath = Path.Combine(result.directory, "audio.bin");
                using (var video = File.Create(result.VideoPath))
                using (var audio = File.Create(audioPath))
                {
                    int videoChannel = -1, audioChannel = -1;
                    bool audioIsHca = false;
                    var crypto = new Mask(streamKey);
                    while (input.Position < input.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        input.ReadExactly(header);
                        long chunkStart = input.Position - 32;
                        long chunkSize = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
                        int offset = BinaryPrimitives.ReadUInt16BigEndian(header[8..]);
                        int padding = BinaryPrimitives.ReadUInt16BigEndian(header[10..]);
                        long end = checked(chunkStart + 8 + chunkSize);
                        long start = checked(chunkStart + 8 + offset);
                        long payloadLength = end - start - padding;
                        if (chunkSize < 24 || offset < 24 || end > input.Length || payloadLength < 0)
                            throw new InvalidDataException("잘못되거나 잘린 USM 청크입니다.");
                        bool isVideo = header[..4].SequenceEqual("@SFV"u8);
                        bool isAudio = header[..4].SequenceEqual("@SFA"u8);
                        bool stream = (BinaryPrimitives.ReadUInt16BigEndian(header[14..]) & 3) == 0;
                        int channel = header[12];
                        if (stream && isVideo && videoChannel < 0) videoChannel = channel;
                        if (stream && isAudio && audioChannel < 0) audioChannel = channel;
                        if (stream && (isVideo && channel == videoChannel || isAudio && channel == audioChannel) && payloadLength > 0)
                        {
                            input.Position = start;
                            var output = isVideo ? video : audio;
                            if (streamKey != 0 || aes != null)
                            {
                                long paddedLength = payloadLength + padding;
                                if (paddedLength > 32 * 1024 * 1024) throw new InvalidDataException("USM 청크가 32 MiB 제한을 초과했습니다.");
                                byte[] buffer = ArrayPool<byte>.Shared.Rent((int)paddedLength);
                                try
                                {
                                    input.ReadExactly(buffer.AsSpan(0, (int)paddedLength));
                                    var data = buffer.AsSpan(0, (int)paddedLength);
                                    if (isVideo && aes != null) aes.Video(data[..(int)payloadLength], BinaryPrimitives.ReadUInt32BigEndian(header[16..]), token);
                                    else if (isVideo) crypto.Video(data);
                                    else
                                    {
                                        if (audio.Length == 0) audioIsHca = IsHca(data);
                                        if (!audioIsHca) crypto.Audio(data);
                                    }
                                    output.Write(data[..(int)payloadLength]);
                                }
                                finally { ArrayPool<byte>.Shared.Return(buffer); }
                            }
                            else
                            {
                                byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
                                try
                                {
                                    while (payloadLength > 0)
                                    {
                                        token.ThrowIfCancellationRequested();
                                        int count = (int)Math.Min(payloadLength, 64 * 1024);
                                        input.ReadExactly(buffer.AsSpan(0, count)); output.Write(buffer, 0, count); payloadLength -= count;
                                    }
                                }
                                finally { ArrayPool<byte>.Shared.Return(buffer); }
                            }
                        }
                        input.Position = end;
                    }
                    if (video.Length == 0) throw new InvalidDataException("USM에 재생 가능한 @SFV 영상 트랙이 없습니다.");
                    if (audio.Length > 0) result.AudioPath = audioPath;
                }
                result.VideoPath = Rename(result.VideoPath, true);
                if (Path.GetExtension(result.VideoPath) is ".h264" or ".m2v")
                    result.VideoPath = Remux(result.VideoPath, token);
                if (result.AudioPath != null)
                {
                    result.AudioPath = Rename(result.AudioPath, false);
                    if (streamKey != 0)
                    { Span<byte> keyBytes = stackalloc byte[8]; BinaryPrimitives.WriteUInt64BigEndian(keyBytes, streamKey); File.WriteAllBytes(result.AudioPath + "key", keyBytes.ToArray()); }
                }
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        private static bool IsHca(ReadOnlySpan<byte> bytes) => bytes.Length >= 4 && (bytes[0] & 127) == 'H' && (bytes[1] & 127) == 'C' && (bytes[2] & 127) == 'A' && bytes[3] == 0;
        private static string Remux(string raw, CancellationToken token)
        {
            // CriStudio also timestamps raw elementary streams before playback.
            // Stream copy preserves compressed frames; no video transcode or PCM cache.
            string tool = Path.Combine(Path.GetDirectoryName(typeof(UsmVideoSource).Assembly.Location), "media", "ffmpeg.exe");
            string extension = Path.GetExtension(raw) == ".h264" ? ".mp4" : ".ts";
            string output = Path.ChangeExtension(raw, extension);
            using var process = new Process { StartInfo = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true } };
            foreach (string arg in new[] { "-hide_banner", "-v", "error", "-nostdin", "-y", "-i", raw, "-map", "0:v:0", "-c:v", "copy", "-an", output }) process.StartInfo.ArgumentList.Add(arg);
            process.Start();
            var error = new StringBuilder();
            process.ErrorDataReceived += (_, e) => { if (e.Data != null && error.Length < 4096) error.AppendLine(e.Data[..Math.Min(e.Data.Length, 4096 - error.Length)]); };
            process.BeginErrorReadLine();
            using var cancel = token.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } });
            process.WaitForExit(); token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidDataException("USM 영상 타임스탬프 생성 실패. 암호화 키를 확인해 주세요. " + error);
            File.Delete(raw);
            return output;
        }
        private static string Rename(string path, bool video)
        {
            Span<byte> prefix = stackalloc byte[32];
            using (var file = File.OpenRead(path)) { int count = file.Read(prefix); prefix = prefix[..count]; }
            bool h264 = prefix.Length >= 5 && prefix[..4].SequenceEqual(new byte[] { 0, 0, 0, 1 }) && (prefix[4] & 31) is 7 or 9
                || prefix.Length >= 4 && prefix[..3].SequenceEqual(new byte[] { 0, 0, 1 }) && (prefix[3] & 31) is 7 or 9;
            string extension = video ? VideoFileFormats.DetectExtension(prefix) ?? (h264 ? ".h264" : ".m2v")
                : AudioFileFormats.DetectExtension(prefix) ?? ".bin";
            string renamed = Path.ChangeExtension(path, extension); if (path != renamed) File.Move(path, renamed);
            return renamed;
        }
        public void Dispose()
        {
            if (directory == null || !Directory.Exists(directory)) return;
            foreach (var file in Directory.GetFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
        private sealed class Mask
        {
            private readonly byte[] first = new byte[32], second = new byte[32], audio = new byte[32];
            public Mask(ulong key)
            {
                unchecked
                {
                    var m = first;
                    m[0] = (byte)key; m[1] = (byte)(key >> 8); m[2] = (byte)(key >> 16); m[3] = (byte)((key >> 24) - 0x34);
                    m[4] = (byte)((key >> 32) + 0xF9); m[5] = (byte)((key >> 40) ^ 0x13); m[6] = (byte)((key >> 48) + 0x61);
                    m[7] = (byte)~m[0]; m[8] = (byte)(m[2] + m[1]); m[9] = (byte)(m[1] - m[7]); m[10] = (byte)~m[2]; m[11] = (byte)~m[1];
                    m[12] = (byte)(m[11] + m[9]); m[13] = (byte)(m[8] - m[3]); m[14] = (byte)~m[13]; m[15] = (byte)(m[10] - m[11]);
                    m[16] = (byte)(m[8] - m[15]); m[17] = (byte)(m[16] ^ m[7]); m[18] = (byte)~m[15]; m[19] = (byte)(m[3] ^ 0x10);
                    m[20] = (byte)(m[4] - 0x32); m[21] = (byte)(m[5] + 0xED); m[22] = (byte)(m[6] ^ 0xF3); m[23] = (byte)(m[19] - m[15]);
                    m[24] = (byte)(m[21] + m[7]); m[25] = (byte)(0x21 - m[19]); m[26] = (byte)(m[20] ^ m[23]); m[27] = (byte)(m[22] + m[22]);
                    m[28] = (byte)(m[23] + 0x44); m[29] = (byte)(m[3] + m[4]); m[30] = (byte)(m[5] - m[22]); m[31] = (byte)(m[29] ^ m[19]);
                    for (int i = 0; i < 32; i++) { second[i] = (byte)~first[i]; audio[i] = i % 2 == 0 ? second[i] : (byte)"URUC"[(i >> 1) & 3]; }
                }
            }
            public void Video(Span<byte> data)
            {
                if (data.Length <= 0x240) return;
                var payload = data[0x40..]; int length = payload.Length / 8 * 8;
                Span<byte> mask = stackalloc byte[32]; second.CopyTo(mask);
                for (int i = 256; i < length; i++) { int n = i & 31; payload[i] ^= mask[n]; mask[n] = (byte)(payload[i] ^ second[n]); }
                first.CopyTo(mask);
                for (int i = 0; i < 256; i++) { int n = i & 31; mask[n] ^= payload[i + 256]; payload[i] ^= mask[n]; }
            }
            public void Audio(Span<byte> data)
            {
                if (data.Length <= 0x140) return;
                var payload = data[0x140..]; int length = payload.Length / 8 * 8;
                for (int i = 0; i < length; i++) payload[i] ^= audio[i & 31];
            }
        }
    }
}
