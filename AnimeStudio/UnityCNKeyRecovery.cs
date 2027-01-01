#nullable enable
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AnimeStudio
{
    public enum UnityCNKeyRecoveryFailure
    {
        InvalidBundleFile,
        NotUnityCNEncrypted,
        InvalidMetadataFile
    }

    public sealed class UnityCNKeyRecoveryException : Exception
    {
        public UnityCNKeyRecoveryFailure Failure { get; }

        public UnityCNKeyRecoveryException(UnityCNKeyRecoveryFailure failure, string message) : base(message)
        {
            Failure = failure;
        }
    }

    public sealed record UnityCNKeyRecoveryProgress(long KeysChecked, TimeSpan Elapsed);

    public sealed record UnityCNKeyRecoveryResult(byte[]? Key, long KeysChecked, TimeSpan Elapsed, double KeysPerSecond, bool RawKeys)
    {
        public bool Found => Key is { Length: UnityCNKeyRecovery.KeySize };
        public string HexKey => Key == null ? string.Empty : Convert.ToHexString(Key);

        public string? AsciiKey
        {
            get
            {
                if (Key == null) return null;
                foreach (byte value in Key)
                {
                    if (value < 0x20 || value > 0x7E) return null;
                }
                return Encoding.ASCII.GetString(Key);
            }
        }
    }

    /// <summary>
    /// Recovers a UnityCN bundle key by checking candidate 16-byte keys from an IL2CPP
    /// global-metadata.dat against the encrypted header signature. This mirrors the
    /// behaviour of AXiX-official/UnityCNBurst: printable ASCII runs (overlapping 16-byte
    /// windows) by default, or every 16-byte window of the metadata file in raw mode.
    /// </summary>
    public static class UnityCNKeyRecovery
    {
        public const int KeySize = 16;
        private const int BundleProbeSize = 200;
        private const int RawChunkSize = 262144;
        private const int ProgressIntervalMilliseconds = 150;
        private const string BundleMagic = "UnityFS";
        private static readonly byte[] UnityCNSignature = Encoding.ASCII.GetBytes("#$unity3dchina!@");
        private static readonly byte[] MetadataMagic = { 0xAF, 0x1B, 0xB1, 0xFA };

        private readonly record struct BundleKeyMaterial(byte[] SignatureBytes, byte[] SignatureKey);

        public static UnityCNKeyRecoveryResult Recover(
            string bundlePath,
            string metadataPath,
            bool rawKeys = false,
            IProgress<UnityCNKeyRecoveryProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(bundlePath)) throw new ArgumentException("번들 파일 경로가 비어 있습니다.", nameof(bundlePath));
            if (string.IsNullOrWhiteSpace(metadataPath)) throw new ArgumentException("global-metadata.dat 경로가 비어 있습니다.", nameof(metadataPath));

            var bundle = ReadBundleSignature(bundlePath);
            cancellationToken.ThrowIfCancellationRequested();

            var metadata = File.ReadAllBytes(metadataPath);
            if (metadata.Length < MetadataMagic.Length || !metadata.AsSpan(0, MetadataMagic.Length).SequenceEqual(MetadataMagic))
                throw new UnityCNKeyRecoveryException(UnityCNKeyRecoveryFailure.InvalidMetadataFile,
                    "global-metadata.dat 헤더가 올바르지 않거나 암호화되어 있습니다. 게임에서 추출한 원본 파일을 선택하세요.");
            cancellationToken.ThrowIfCancellationRequested();

            // UnityCN decrypts the signature with AES-128-ECB using the bundle key and then
            // XORs the result with the stored signature bytes; the plaintext signature is fixed.
            var expected = new byte[KeySize];
            for (int i = 0; i < KeySize; i++) expected[i] = (byte)(UnityCNSignature[i] ^ bundle.SignatureBytes[i]);

            var watch = Stopwatch.StartNew();
            long checkedKeys;
            byte[]? key = rawKeys
                ? FindRawKey(metadata, bundle.SignatureKey, expected, progress, cancellationToken, out checkedKeys)
                : FindAsciiKey(metadata, bundle.SignatureKey, expected, progress, cancellationToken, out checkedKeys);
            watch.Stop();
            double keysPerSecond = watch.Elapsed.TotalSeconds > 0 ? checkedKeys / watch.Elapsed.TotalSeconds : 0;
            return new UnityCNKeyRecoveryResult(key, checkedKeys, watch.Elapsed, keysPerSecond, rawKeys);
        }

        private static BundleKeyMaterial ReadBundleSignature(string path)
        {
            var data = new byte[BundleProbeSize];
            int length = 0;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                while (length < data.Length)
                {
                    int read = stream.Read(data, length, data.Length - length);
                    if (read <= 0) break;
                    length += read;
                }
            }

            if (length < BundleMagic.Length || !data.AsSpan(0, BundleMagic.Length).SequenceEqual(Encoding.ASCII.GetBytes(BundleMagic)))
                throw InvalidBundle("번들 파일 헤더가 올바르지 않습니다. UnityFS 번들 파일인지 확인하세요.");

            // UnityFS header: signature, format version (u32 BE), minimum Unity version,
            // Unity revision, bundle size (u64 BE), compressed/uncompressed blocks-info sizes,
            // then flags. The UnityCN metadata block follows the flags.
            int offset = SkipNullTerminatedString(data, 0, length);
            offset += 4;
            offset += SkipNullTerminatedString(data, offset, length);
            int revisionLength = SkipNullTerminatedString(data, offset, length);
            var revision = ParseUnityRevision(data.AsSpan(offset, revisionLength));
            offset += revisionLength;
            offset += 8;
            offset += 4;
            offset += 4;
            if (offset + 4 > length) throw InvalidBundle("번들 파일 헤더가 너무 짧습니다.");
            uint flags = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
            offset += 4;

            // Unity changed the UnityCN flag value in 2020.3.35 / 2021.3.3 / 2022.3.2.
            uint unityCnMask = IsLegacyRevision(revision) ? 0x200u : 0x1400u;
            if ((flags & unityCnMask) == 0)
                throw new UnityCNKeyRecoveryException(UnityCNKeyRecoveryFailure.NotUnityCNEncrypted,
                    "이 번들 파일은 UnityCN으로 암호화되어 있지 않습니다.");

            if (offset + 69 > length) throw InvalidBundle("번들 파일의 UnityCN 헤더가 잘려 있습니다.");
            return new BundleKeyMaterial(
                data.AsSpan(offset + 37, KeySize).ToArray(),
                data.AsSpan(offset + 53, KeySize).ToArray());
        }

        private static int SkipNullTerminatedString(byte[] data, int start, int length)
        {
            if (start < 0 || start >= length) throw InvalidBundle("번들 파일 헤더가 잘려 있습니다.");
            int end = start;
            while (end < length && data[end] != 0) end++;
            if (end >= length) throw InvalidBundle("번들 파일 헤더 문자열이 끝나지 않았습니다.");
            return end - start + 1;
        }

        private static (int Major, int Minor, int Patch) ParseUnityRevision(ReadOnlySpan<byte> data)
        {
            int major = 0, minor = 0, patch = 0, dots = 0, number = 0;
            foreach (byte value in data)
            {
                if (value >= (byte)'0' && value <= (byte)'9')
                {
                    number = number * 10 + (value - '0');
                }
                else
                {
                    switch (dots)
                    {
                        case 0: major = number; break;
                        case 1: minor = number; break;
                        case 2: patch = number; return (major, minor, patch);
                        default: return (major, minor, patch);
                    }
                    dots++;
                    number = 0;
                }
            }
            return (major, minor, patch);
        }

        private static bool IsLegacyRevision((int Major, int Minor, int Patch) version) =>
            version.Major < 2020 ||
            (version.Major == 2020 && version.Minor == 3 && version.Patch <= 34) ||
            (version.Major == 2021 && version.Minor == 3 && version.Patch <= 2) ||
            (version.Major == 2022 && version.Minor == 3 && version.Patch <= 1);

        private static byte[]? FindAsciiKey(byte[] metadata, byte[] signatureKey, byte[] expected,
            IProgress<UnityCNKeyRecoveryProgress>? progress, CancellationToken cancellationToken, out long checkedKeys)
        {
            var watch = Stopwatch.StartNew();
            using var aes = CreateAes();
            var candidate = new byte[KeySize];
            var output = new byte[KeySize];
            int consecutive = 0;
            long count = 0;
            double lastReport = 0;
            for (int i = 0; i < metadata.Length; i++)
            {
                int offset = i;
                if ((offset & 0xFFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                byte value = metadata[offset];
                if (value >= 0x20 && value <= 0x7E)
                {
                    consecutive++;
                    if (consecutive >= KeySize)
                    {
                        Buffer.BlockCopy(metadata, offset - KeySize + 1, candidate, 0, KeySize);
                        count++;
                        if (Matches(aes, candidate, signatureKey, expected, output))
                        {
                            checkedKeys = count;
                            progress?.Report(new UnityCNKeyRecoveryProgress(count, watch.Elapsed));
                            return (byte[])candidate.Clone();
                        }
                        if ((count & 0xFF) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var elapsed = watch.Elapsed;
                            if (progress != null && elapsed.TotalMilliseconds - lastReport >= ProgressIntervalMilliseconds)
                            {
                                lastReport = elapsed.TotalMilliseconds;
                                progress.Report(new UnityCNKeyRecoveryProgress(count, elapsed));
                            }
                        }
                    }
                }
                else
                {
                    consecutive = 0;
                }
            }
            checkedKeys = count;
            progress?.Report(new UnityCNKeyRecoveryProgress(count, watch.Elapsed));
            return null;
        }

        private static byte[]? FindRawKey(byte[] metadata, byte[] signatureKey, byte[] expected,
            IProgress<UnityCNKeyRecoveryProgress>? progress, CancellationToken cancellationToken, out long checkedKeys)
        {
            long total = metadata.Length - KeySize + 1;
            if (total <= 0)
            {
                checkedKeys = 0;
                return null;
            }

            var watch = Stopwatch.StartNew();
            int workerCount = Math.Min(Environment.ProcessorCount, 16);
            if (workerCount <= 1 || total < 500_000)
            {
                using var aes = CreateAes();
                var candidate = new byte[KeySize];
                var output = new byte[KeySize];
                long count = 0;
                double lastReport = 0;
                for (long offset = 0; offset < total; offset++)
                {
                    Buffer.BlockCopy(metadata, (int)offset, candidate, 0, KeySize);
                    count++;
                    if (Matches(aes, candidate, signatureKey, expected, output))
                    {
                        checkedKeys = count;
                        progress?.Report(new UnityCNKeyRecoveryProgress(count, watch.Elapsed));
                        return (byte[])candidate.Clone();
                    }
                    if ((offset & 0xFFF) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var elapsed = watch.Elapsed;
                        if (progress != null && elapsed.TotalMilliseconds - lastReport >= ProgressIntervalMilliseconds)
                        {
                            lastReport = elapsed.TotalMilliseconds;
                            progress.Report(new UnityCNKeyRecoveryProgress(count, elapsed));
                        }
                    }
                }
                checkedKeys = count;
                progress?.Report(new UnityCNKeyRecoveryProgress(count, watch.Elapsed));
                return null;
            }

            byte[]? found = null;
            long completed = 0;
            long lastProgressTicks = 0;
            int chunkCount = (int)((total + RawChunkSize - 1) / RawChunkSize);
            var options = new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = workerCount };
            Parallel.For(0, chunkCount, options,
                () => (Aes: CreateAes(), Candidate: new byte[KeySize], Output: new byte[KeySize]),
                (chunk, state, local) =>
                {
                    long start = (long)chunk * RawChunkSize;
                    long end = Math.Min(total, start + RawChunkSize);
                    long processed = 0;
                    for (long offset = start; offset < end; offset++)
                    {
                        Buffer.BlockCopy(metadata, (int)offset, local.Candidate, 0, KeySize);
                        processed++;
                        if (Matches(local.Aes, local.Candidate, signatureKey, expected, local.Output))
                        {
                            Volatile.Write(ref found, (byte[])local.Candidate.Clone());
                            state.Stop();
                            break;
                        }
                        if ((offset & 0x3FF) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (state.ShouldExitCurrentIteration) { state.Stop(); break; }
                        }
                    }
                    Interlocked.Add(ref completed, processed);
                    if (progress != null)
                    {
                        long now = Stopwatch.GetTimestamp();
                        long last = Interlocked.Read(ref lastProgressTicks);
                        if (now - last > Stopwatch.Frequency / 8 && Interlocked.CompareExchange(ref lastProgressTicks, now, last) == last)
                            progress.Report(new UnityCNKeyRecoveryProgress(Interlocked.Read(ref completed), watch.Elapsed));
                    }
                    return local;
                },
                local => local.Aes.Dispose());
            checkedKeys = Interlocked.Read(ref completed);
            progress?.Report(new UnityCNKeyRecoveryProgress(checkedKeys, watch.Elapsed));
            return Volatile.Read(ref found);
        }

        private static Aes CreateAes()
        {
            var aes = Aes.Create();
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            return aes;
        }

        private static bool Matches(Aes aes, byte[] candidate, byte[] signatureKey, byte[] expected, byte[] output)
        {
            aes.Key = candidate;
            aes.EncryptEcb(signatureKey, output, PaddingMode.None);
            return output.AsSpan().SequenceEqual(expected);
        }

        private static UnityCNKeyRecoveryException InvalidBundle(string message) =>
            new(UnityCNKeyRecoveryFailure.InvalidBundleFile, message);
    }
}
