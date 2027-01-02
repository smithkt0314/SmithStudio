using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnimeStudio.Hub;

internal static class UnrealAesChecks
{
    internal static void Run(string root)
    {
        ParseKeysJson();
        StoredKeys(root);
        LocalScanAndPakValidation(root);
        Console.WriteLine("PASS Unreal AES finder: JSON shapes, FModel stored keys, PE/string scan, encrypted pak validation");
    }

    internal static void RunLive(string folder, string profile, bool scan)
    {
        var outcome = UnrealAesFinder.FindAsync(folder, profile, null, true, true, scan,
            null, default).GetAwaiter().GetResult();
        foreach (var candidate in outcome.Candidates)
        {
            Console.WriteLine($"CANDIDATE quality={candidate.Quality} main={(candidate.MainKey.Length > 0 ? "yes" : "no")} " +
                $"dynamic={candidate.DynamicKeys.Count} source={candidate.Source}");
            Console.WriteLine("  " + candidate.Detail.Replace(Environment.NewLine, " | "));
        }
        foreach (var note in outcome.Notes) Console.WriteLine("NOTE " + note);
        Console.WriteLine($"RESULT candidates={outcome.Candidates.Count} notes={outcome.Notes.Count}");
    }

    internal static void RunLocalScan(string folder)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = UnrealAesFinder.ScanFiles(folder, null, default);
        watch.Stop();
        Console.WriteLine($"SCAN candidates={result.Candidates.Count} seconds={watch.Elapsed.TotalSeconds:F1}");
        foreach (var candidate in result.Candidates.Take(12))
            Console.WriteLine($"{candidate.Quality} {candidate.MainKey} entropy={candidate.Entropy:F2} source={candidate.Source}");
        foreach (var note in result.Notes) Console.WriteLine("NOTE " + note);
    }

    internal static void RenderDialog(string output)
    {
        var window = new UnrealAesRecoveryWindow(Path.Combine(Path.GetTempPath(), "no-game"),
            "GAME_SilverPalace");
        var list = (ListBox)window.FindName("CandidatesBox");
        list.ItemsSource = new[]
        {
            new UnrealAesCandidate
            {
                MainKey = "0x" + new string('A', 64),
                DynamicKeys = Enumerable.Range(0, 837)
                    .Select(index => new UnrealDynamicKey(index.ToString("X32"), "0x" + new string('B', 64), "")).ToArray(),
                Source = "공개 키 목록 · formagginoo.github.io",
                Quality = "공개 목록",
                Detail = "URL: https://formagGinoo.github.io/silverpalace-keys/global/keys.json" + Environment.NewLine +
                    "메인 키: 있음" + Environment.NewLine + "동적 키: 837개" + Environment.NewLine +
                    "로컬 암호화 아카이브 1769개 · 메인 키 컨테이너 415개 · 동적 GUID 798개 · 동적 키 확보 798/798 · 메인 키 있음",
            },
        };
        list.SelectedIndex = 0;
        ((TextBlock)window.FindName("StatusText")).Text = "후보 1개를 찾았습니다. 사용할 키를 선택하세요.";
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(780, 640));
        root.Arrange(new Rect(0, 0, 780, 640));
        root.UpdateLayout();
        var bitmap = new RenderTargetBitmap(780, 640, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using var stream = File.Create(output);
        encoder.Save(stream);
        Console.WriteLine("WROTE " + Path.GetFullPath(output));
    }

    private static void ParseKeysJson()
    {
        var main = new string('A', 64);
        var guid = new string('1', 32);
        var key = new string('B', 64);
        var objectJson = $"{{\"mainKey\":\"0x{main}\",\"dynamicKeys\":[{{\"guid\":\"{guid}\",\"key\":\"0x{key}\",\"name\":\"dyn\"}}]}}";
        var parsed = UnrealAesFinder.ParseKeysJson(objectJson);
        Require(parsed.MainKey == "0x" + main && parsed.DynamicKeys.Count == 1 &&
            parsed.DynamicKeys[0].Guid == guid && parsed.DynamicKeys[0].Key == "0x" + key &&
            parsed.DynamicKeys[0].Name == "dyn", "object AES key JSON");

        var arrayJson = $"[\"0x{main}\",[{{\"guid\":\"{guid}\",\"key\":\"{key}\"}}]]";
        parsed = UnrealAesFinder.ParseKeysJson(arrayJson);
        Require(parsed.MainKey == "0x" + main && parsed.DynamicKeys.Count == 1 &&
            parsed.DynamicKeys[0].Key == "0x" + key, "FModel endpoint array AES key JSON");

        var dynamicOnlyJson = $"[{{\"guid\":\"{guid}\",\"key\":\"0x{key}\"}}]";
        parsed = UnrealAesFinder.ParseKeysJson(dynamicOnlyJson);
        Require(parsed.MainKey.Length == 0 && parsed.DynamicKeys.Count == 1, "dynamic-only AES key JSON");
    }

    private static void StoredKeys(string root)
    {
        var directory = Path.Combine(root, "aes-stored");
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
        var game = Path.Combine(directory, "Game Folder 한글");
        Directory.CreateDirectory(game);
        var main = new string('C', 64);
        var guid = new string('2', 32);
        var key = new string('D', 64);
        var settings = Path.Combine(directory, "AppSettings.json");
        var gameJson = JsonSerializer.Serialize(game);
        File.WriteAllText(settings,
            "{ \"PerDirectory\": { " + gameJson + ": { \"GameDirectory\": " + gameJson +
            ", \"AesKeys\": { \"mainKey\": \"0x" + main + "\", \"dynamicKeys\": [ { \"guid\": \"" + guid +
            "\", \"key\": \"0x" + key + "\", \"name\": \"dyn\" } ] }, \"Endpoints\": [ { \"Url\": \"https://example.invalid/aes.json\" } ] } } }");
        var candidates = UnrealAesFinder.FindStored(Path.Combine(game, "Content", "Paks"), [settings], out var endpoint);
        Require(candidates.Count == 1 && candidates[0].MainKey == "0x" + main &&
            candidates[0].DynamicKeys.Count == 1 && candidates[0].Quality == "저장됨", "FModel stored AES keys");
        Require(endpoint == "https://example.invalid/aes.json", "FModel AES endpoint");
    }

    private static void LocalScanAndPakValidation(string root)
    {
        var directory = Path.Combine(root, "aes-local");
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
        var game = Path.Combine(directory, "Game");
        Directory.CreateDirectory(game);
        const string textKey = "0123456789ABCDEFFEDCBA98765432100123456789ABCDEFFEDCBA9876543210";
        const string patternKey = "3A7F9C1D5B2E8046F1A9C3D7E5B2048C6D1F3A5C7E9B0D2F4A6C8E0B1D3F5A7C";
        File.WriteAllText(Path.Combine(game, "config.ini"), "-AES=0x" + textKey + Environment.NewLine);

        var pattern = "C7 ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ?";
        var exe = new byte[256];
        Array.Fill(exe, (byte)0x90);
        var tokens = pattern.Split(' ');
        for (var index = 0; index < tokens.Length; index++)
            if (tokens[index] != "?") exe[index] = Convert.ToByte(tokens[index], 16);
        var patternBytes = Convert.FromHexString(patternKey);
        var dwordOffsets = new[] { 2, 9, 16, 23, 30, 37, 44, 51 };
        for (var index = 0; index < 8; index++) Buffer.BlockCopy(patternBytes, index * 4, exe, dwordOffsets[index], 4);
        File.WriteAllBytes(Path.Combine(game, "Game-Win64-Shipping.exe"), exe);

        var plain = new byte[272];
        BinaryPrimitives.WriteInt32LittleEndian(plain, 4);
        plain[4] = (byte)'a'; plain[5] = (byte)'b'; plain[6] = (byte)'c'; plain[7] = 0;
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString(textKey);
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var encryptor = aes.CreateEncryptor();
        var encrypted = new byte[272];
        encryptor.TransformBlock(plain, 0, plain.Length, encrypted, 0);
        var footer = new byte[221];
        for (var index = 0; index < 16; index++) footer[index] = 0x11;
        footer[16] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(17, 4), 0x5A6F12E1);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(21, 4), 8);
        BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(25, 8), 0);
        BinaryPrimitives.WriteInt64LittleEndian(footer.AsSpan(33, 8), 272);
        var pak = new byte[encrypted.Length + footer.Length];
        Buffer.BlockCopy(encrypted, 0, pak, 0, encrypted.Length);
        Buffer.BlockCopy(footer, 0, pak, encrypted.Length, footer.Length);
        File.WriteAllBytes(Path.Combine(game, "pakchunk0-Test-WindowsClient.pak"), pak);

        var scan = UnrealAesFinder.ScanFiles(game, null, default);
        Require(scan.Candidates.Any(candidate => candidate.MainKey == "0x" + textKey && candidate.Quality == "검증됨"),
            "text key validated against an encrypted pak index");
        Require(scan.Candidates.Any(candidate => candidate.MainKey == "0x" + patternKey && candidate.Quality == "후보"),
            "AESDumpster pattern key extracted from an executable");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Unreal AES check failed: " + message);
    }
}
