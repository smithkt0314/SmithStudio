using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AnimeStudio;

internal static class UnityCNKeyRecoveryChecks
{
    private const string Signature = "#$unity3dchina!@";

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "SmithStudio-UnityCNRecoveryChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string bundlePath = Path.Combine(root, "unitycn.bundlefile");
            string metadataPath = Path.Combine(root, "global-metadata.dat");
            byte[] key = Encoding.ASCII.GetBytes("Nightingale@2019");
            Check(key.Length == 16, "test key length");

            // New Unity revision: UnityCN flags are 0x400 / 0x1000.
            WriteBundle(bundlePath, "2021.3.18f1", 0x400, key);
            WriteMetadata(metadataPath, key, rawOnly: false);
            var result = UnityCNKeyRecovery.Recover(bundlePath, metadataPath);
            Check(result.Found && result.Key!.AsSpan().SequenceEqual(key), "ASCII mode finds the embedded key");
            Check(result.HexKey == "4E69676874696E67616C654032303139" && result.AsciiKey == "Nightingale@2019", "hex and ASCII key text");
            Check(!result.RawKeys && result.KeysChecked > 0 && result.KeysPerSecond >= 0, "ASCII statistics");
            Console.WriteLine($"PASS UnityCN recovery: ASCII key found after {result.KeysChecked:N0} candidates in {result.Elapsed.TotalSeconds:0.000}s ({result.KeysPerSecond:N0}/s)");

            // ASCII mode must not test arbitrary binary windows; raw mode must.
            byte[] rawKey = { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF };
            WriteBundle(bundlePath, "2022.3.2f1", 0x1000, rawKey);
            WriteMetadata(metadataPath, rawKey, rawOnly: true);
            var asciiMiss = UnityCNKeyRecovery.Recover(bundlePath, metadataPath);
            Check(!asciiMiss.Found && asciiMiss.KeysChecked > 0, "ASCII mode skips binary candidates");
            var rawResult = UnityCNKeyRecovery.Recover(bundlePath, metadataPath, rawKeys: true);
            Check(rawResult.Found && rawResult.Key!.AsSpan().SequenceEqual(rawKey) && rawResult.RawKeys, "raw mode finds a non-printable key");
            Check(rawResult.AsciiKey == null && rawResult.HexKey == Convert.ToHexString(rawKey), "raw key display values");
            Console.WriteLine($"PASS UnityCN recovery: raw mode found binary key after {rawResult.KeysChecked:N0} candidates in {rawResult.Elapsed.TotalSeconds:0.000}s ({rawResult.KeysPerSecond:N0}/s)");

            // Not-found must report statistics instead of a key.
            WriteBundle(bundlePath, "2021.3.18f1", 0x400, key);
            WriteMetadata(metadataPath, Encoding.ASCII.GetBytes("NoMatchingKey!!!"), rawOnly: false);
            var miss = UnityCNKeyRecovery.Recover(bundlePath, metadataPath);
            Check(!miss.Found && miss.Key == null && miss.HexKey == "" && miss.KeysChecked > 0, "missing key returns an empty result");

            // Unity changed the UnityCN flag value across these revision boundaries.
            (string Revision, uint Flags, bool Detected)[] boundaries =
            {
                ("2019.4.0f1", 0x200, true),
                ("2020.3.34f1", 0x200, true),
                ("2020.3.35f1", 0x200, false),
                ("2021.3.2f1", 0x200, true),
                ("2021.3.3f1", 0x200, false),
                ("2022.3.1f1", 0x200, true),
                ("2022.3.2f1", 0x200, false),
                ("2022.3.2f1", 0x400, true),
                ("2022.3.2f1", 0x1000, true),
            };
            WriteMetadata(metadataPath, key, rawOnly: false);
            foreach (var boundary in boundaries)
            {
                WriteBundle(bundlePath, boundary.Revision, boundary.Flags, key);
                bool detected;
                try { detected = UnityCNKeyRecovery.Recover(bundlePath, metadataPath).Found; }
                catch (UnityCNKeyRecoveryException error) when (error.Failure == UnityCNKeyRecoveryFailure.NotUnityCNEncrypted) { detected = false; }
                Check(detected == boundary.Detected, $"UnityCN flag detection for {boundary.Revision} flags=0x{boundary.Flags:X}");
            }

            // Input validation must be explicit.
            File.WriteAllText(bundlePath, "this is not a UnityFS bundle");
            ExpectFailure(() => UnityCNKeyRecovery.Recover(bundlePath, metadataPath), UnityCNKeyRecoveryFailure.InvalidBundleFile);
            WriteBundle(bundlePath, "2021.3.18f1", 0x400, key);
            File.WriteAllBytes(metadataPath, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            ExpectFailure(() => UnityCNKeyRecovery.Recover(bundlePath, metadataPath), UnityCNKeyRecoveryFailure.InvalidMetadataFile);
            WriteBundle(bundlePath, "2021.3.18f1", 0, key);
            WriteMetadata(metadataPath, key, rawOnly: false);
            ExpectFailure(() => UnityCNKeyRecovery.Recover(bundlePath, metadataPath), UnityCNKeyRecoveryFailure.NotUnityCNEncrypted);
            WriteBundle(bundlePath, "2021.3.18f1", 0x400, key);
            File.WriteAllBytes(bundlePath, File.ReadAllBytes(bundlePath)[..20]);
            ExpectFailure(() => UnityCNKeyRecovery.Recover(bundlePath, metadataPath), UnityCNKeyRecoveryFailure.InvalidBundleFile);

            // Pre-cancelled work must not produce a key.
            WriteBundle(bundlePath, "2021.3.18f1", 0x400, key);
            try
            {
                UnityCNKeyRecovery.Recover(bundlePath, metadataPath, cancellationToken: new CancellationToken(true));
                throw new Exception("cancellation was ignored");
            }
            catch (OperationCanceledException) { }

            // Large raw scan exercises the parallel path.
            byte[] large = new byte[2_000_000];
            Array.Fill(large, (byte)0x5A);
            new byte[] { 0xAF, 0x1B, 0xB1, 0xFA }.CopyTo(large, 0);
            rawKey.CopyTo(large, 1_700_000);
            File.WriteAllBytes(metadataPath, large);
            WriteBundle(bundlePath, "2021.3.18f1", 0x400, rawKey);
            var parallel = UnityCNKeyRecovery.Recover(bundlePath, metadataPath, rawKeys: true);
            Check(parallel.Found && parallel.Key!.AsSpan().SequenceEqual(rawKey), "parallel raw scan finds a key near the end");
            Check(parallel.KeysChecked > 0, "parallel raw scan reports checked candidates");
            Console.WriteLine($"PASS UnityCN recovery: parallel raw scan of {large.Length:N0} bytes in {parallel.Elapsed.TotalSeconds:0.000}s ({parallel.KeysPerSecond:N0}/s)");

            Console.WriteLine("PASS UnityCN recovery: ASCII/raw candidates, version flag boundaries, validation, cancellation, parallel scan");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static void WriteBundle(string path, string revision, uint flags, byte[] key)
    {
        byte[] signatureKey = Encoding.ASCII.GetBytes("SignatureKey1234");
        using var aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.Key = key;
        byte[] encrypted = aes.EncryptEcb(signatureKey, PaddingMode.None);
        byte[] signatureBytes = new byte[16];
        byte[] signature = Encoding.ASCII.GetBytes(Signature);
        for (int i = 0; i < 16; i++) signatureBytes[i] = (byte)(encrypted[i] ^ signature[i]);

        using var stream = new MemoryStream();
        void Text(string value) { stream.Write(Encoding.ASCII.GetBytes(value)); stream.WriteByte(0); }
        void U32(uint value) { Span<byte> buffer = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(buffer, value); stream.Write(buffer); }
        void U64(ulong value) { Span<byte> buffer = stackalloc byte[8]; BinaryPrimitives.WriteUInt64BigEndian(buffer, value); stream.Write(buffer); }
        Text("UnityFS");
        U32(6);
        Text("5.x.x");
        Text(revision);
        U64(0x200);
        U32(0);
        U32(0);
        U32(flags);
        U32(0);
        stream.Write(new byte[16]);
        stream.Write(new byte[16]);
        stream.WriteByte(0);
        stream.Write(signatureBytes);
        stream.Write(signatureKey);
        stream.WriteByte(0);
        while (stream.Length < 220) stream.WriteByte(0);
        File.WriteAllBytes(path, stream.ToArray());
    }

    private static void WriteMetadata(string path, byte[] key, bool rawOnly)
    {
        using var stream = new MemoryStream();
        stream.Write(new byte[] { 0xAF, 0x1B, 0xB1, 0xFA });
        stream.Write(new byte[] { 0x00, 0x01, 0x02, 0x03, 0xFE, 0xFF });
        stream.Write(Encoding.ASCII.GetBytes("decoy__candidate__value__not__used"));
        if (rawOnly)
        {
            stream.Write(new byte[] { 0x00, 0x7F, 0xFF, 0x00 });
            stream.Write(key);
            stream.Write(new byte[] { 0x00, 0x7F, 0xFF, 0x00 });
        }
        else
        {
            stream.Write(Encoding.ASCII.GetBytes("Prefix" + Encoding.ASCII.GetString(key) + "Suffix"));
        }
        stream.Write(new byte[] { 0x00, 0x7F, 0xFF, 0x00 });
        stream.Write(Encoding.ASCII.GetBytes("more___printable___noise___data"));
        File.WriteAllBytes(path, stream.ToArray());
    }

    private static void ExpectFailure(Action action, UnityCNKeyRecoveryFailure failure)
    {
        try { action(); }
        catch (UnityCNKeyRecoveryException error) when (error.Failure == failure) { return; }
        throw new Exception("Expected UnityCN recovery failure: " + failure);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("UnityCN recovery check failed: " + message);
    }
}
