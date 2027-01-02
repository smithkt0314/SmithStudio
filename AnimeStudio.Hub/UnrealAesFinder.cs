using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AnimeStudio.Hub;

public sealed record UnrealDynamicKey(string Guid, string Key, string Name);

internal sealed record UnrealAesProgress(string Stage, int FilesDone, int FilesTotal, long BytesDone, long BytesTotal);

internal sealed class UnrealAesCandidate
{
    public string MainKey { get; init; } = "";
    public IReadOnlyList<UnrealDynamicKey> DynamicKeys { get; init; } = Array.Empty<UnrealDynamicKey>();
    public string Source { get; init; } = "";
    public string Quality { get; init; } = "후보";
    public double Entropy { get; init; }
    public string Detail { get; set; } = "";
    public bool HasKey => MainKey.Length > 0 || DynamicKeys.Count > 0;

    public override string ToString()
    {
        if (MainKey.Length > 0)
            return $"[{Quality}] {MainKey} — {Source}" + (DynamicKeys.Count > 0 ? $" · 동적 키 {DynamicKeys.Count}개" : "");
        return $"[{Quality}] 동적 키 {DynamicKeys.Count}개 — {Source}";
    }
}

internal sealed class UnrealAesFindOutcome
{
    public List<UnrealAesCandidate> Candidates { get; } = [];
    public List<string> Notes { get; } = [];
}

internal sealed record UnrealAesScanResult(List<UnrealAesCandidate> Candidates, List<string> Notes);

internal static class UnrealAesFinder
{
    private const int MaxMountPointCheckLength = 128;
    private const int MountPointCheckSize = (4 + MaxMountPointCheckLength * 2 + 15) & ~15;
    private const int MaxDownloadBytes = 8 * 1024 * 1024;
    private const int MaxTextCandidates = 32;
    private const long MaxBinaryFileBytes = 512L * 1024 * 1024;
    private const long MaxTextFileBytes = 16L * 1024 * 1024;
    private const long MaxBinaryBytes = 1536L * 1024 * 1024;
    private const long MaxTextBytes = 128L * 1024 * 1024;
    private const int MaxBinaryFiles = 128;
    private const int MaxTextFiles = 4000;
    private const uint PakMagic = 0x5A6F12E1;
    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly string[] KeyPatterns =
    [
        "C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ?",
        "C7 ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ?",
        "C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? 48 ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ?",
        "C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? C3",
    ];

    private static readonly int[][] PatternDwordOffsets =
    [
        [3, 10, 17, 24, 35, 42, 49, 56],
        [2, 9, 16, 23, 30, 37, 44, 51],
        [3, 10, 21, 28, 35, 42, 49, 56],
        [51, 45, 38, 31, 24, 17, 10, 3],
    ];

    private static readonly HashSet<string> PatternFalsePositives = new(StringComparer.OrdinalIgnoreCase)
    {
        "FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9FFD9",
        "67E6096A85AE67BB72F36E3C3AF54FA57F520E518C68059BABD9831F19CDE05B",
        "D89E05C107D57C3617DD703039590EF7310BC0FF11155868A78FF964A44FFABE",
        "9A99593F9A99593F0AD7633F52B8BE3FE17A543FCDCC4C3D4260E53BAE47A13F",
        "6F168073B9B21449D742241700068ADABC306FA9AA3831164DEE8DE34E0EFBB0",
        "0AD7633FCDCC4C3DCDCCCC3D52B8BE3F9A99593F9A99593FC9767E3FE17A543F",
        "168073C7B21449C7430C00064310BC304314AA3843184DEE431C4E0E83C4205B",
        "E6096AC7AE67BBC7430C3AF543107F5243148C684318ABD9431C19CD436C2000",
        "9E05C1C7D57C36C7430C39594310310B431411154318A78F431CA44F436C1C00",
        "9E05C1C7D57C36C7DD7030C7590EF7C70BC0FFC7155868C78FF964C7A44FFABE",
        "168073C7B21449C7422417C7068ADAC7306FA9C7383116C7EE8DE3C74E0EFBB0",
        "0AD7633FCDCC4C3D00C742143DC742183FC7421C3FC742203FC742247E3FC742",
        "0000803F0AD7A33E0AD7633F52B8BE3FE17A543FCDCC4C3D4260E53B54AE47A1",
        "0AD7A33E0AD7633F52B8BE3FE17A543FCDCC4C3D4260E53BAE47A13F58583934",
        "0AD7A33E0AD7633F52B8BE3FE17A543FCDCC4C3D4260E53BAE47A13F38583934",
        "0000803F0AD7A33E0AD7633F52B8BE3FE17A543FCDCC4C3D4260E53B34AE47A1",
        "0000803F0000803F0AD7A33E0AD7633F52B8BE3FE17A543FCDCC4C3D4260E5",
        "0AD7633F52B8BE3FE17A543FCDCC4C3D4260E53BAE47A13F5839343C4CC9767E",
        "0AD7633F52B8BE3FE17A543FCDCC4C3D4260E53BAE47A13F5839343C4CC9767E",
        "07D57C3617DD703039590EF7310BC0FF11155868A78FF964A44FFABE6C1C0000",
        "85AE67BB72F36E3C3AF54FA57F520E518C68059BABD9831F19CDE05B6C200000",
        "E6096AC7AE67BBC7F36E3CC7F54FA5C7520E51C768059BC7D9831FC719CDE05B",
        "0AD7A33E0AD7633F52B8BE3FE17A543FCDCC4C3D4260E53BAE47A13F3C583934",
        "E4D6E74FE4D667500044AC47926595380080DC43000A9B46000080BF000080BF",
        "D04C8F7D71ECC047D8A60970FBA31C9E9EC1250BBBF6459AC480947212E1DB8C",
    };

    private static readonly byte?[][] ParsedPatterns = KeyPatterns.Select(ParsePattern).ToArray();

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ini", ".json", ".txt", ".cfg", ".log", ".xml", ".yaml", ".yml", ".conf", ".properties",
        ".manifest", ".dat", ".lua", ".js", ".toml", ".env", ".config",
    };

    private static readonly string[] ExcludedBinaryParts =
    [
        "\\installer\\", "\\redist\\", "\\anticheatexpert\\", "\\engine\\binaries\\thirdparty\\",
        "\\binaries\\thirdparty\\", "\\d3d12\\", "\\webcache", "\\crashreportclient\\",
    ];

    internal static async Task<UnrealAesFindOutcome> FindAsync(
        string folder, string? profile, string? publicKeyUrl,
        bool useStored, bool useOnline, bool scanFiles,
        IProgress<UnrealAesProgress>? progress, CancellationToken cancellationToken)
    {
        var outcome = new UnrealAesFindOutcome();
        var root = Path.GetFullPath(folder);
        if (!Directory.Exists(root))
        {
            outcome.Notes.Add("게임 폴더를 찾을 수 없습니다: " + root);
            return outcome;
        }

        string? storedEndpoint = null;
        if (useStored)
        {
            outcome.Candidates.AddRange(FindStored(root, out storedEndpoint));
            cancellationToken.ThrowIfCancellationRequested();
        }

        var url = publicKeyUrl?.Trim();
        if (string.IsNullOrWhiteSpace(url)) url = storedEndpoint ?? KnownPublicKeyUrl(profile, root);
        var complete = outcome.Candidates.Any(c => c.MainKey.Length > 0 && c.DynamicKeys.Count > 0);
        if (!complete && useOnline && !string.IsNullOrWhiteSpace(url))
        {
            var urls = new List<string> { url! };
            var fallback = PublicKeyFallbackUrl(profile, root, url!);
            if (!string.IsNullOrWhiteSpace(fallback) && !urls.Contains(fallback!, StringComparer.OrdinalIgnoreCase))
                urls.Add(fallback!);
            foreach (var candidateUrl in urls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    outcome.Candidates.Add(await FetchPublicKeysAsync(candidateUrl, cancellationToken));
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
                    or InvalidDataException or NotSupportedException or TaskCanceledException)
                {
                    if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested) throw;
                    outcome.Notes.Add($"공개 키 목록 실패 ({UrlLabel(candidateUrl)}): {ex.Message}");
                }
            }
        }

        complete = outcome.Candidates.Any(c => c.MainKey.Length > 0 && c.DynamicKeys.Count > 0);
        var haveMain = outcome.Candidates.Any(c => c.MainKey.Length > 0);
        if (!complete && scanFiles && !haveMain)
        {
            var scan = await Task.Run(() => ScanFiles(root, progress, cancellationToken), cancellationToken);
            outcome.Candidates.AddRange(scan.Candidates);
            outcome.Notes.AddRange(scan.Notes);
        }

        MergeMainAndDynamic(outcome);
        OrderCandidates(outcome);

        if (outcome.Candidates.Count > 0)
        {
            progress?.Report(new UnrealAesProgress("로컬 컨테이너 키 목록 확인", 0, 0, 0, 0));
            var containers = await Task.Run(() => AnalyzeContainers(root, cancellationToken), cancellationToken);
            foreach (var candidate in outcome.Candidates)
            {
                if (containers.EncryptedArchives == 0) continue;
                var text = containers.Describe(candidate);
                candidate.Detail = string.IsNullOrEmpty(candidate.Detail) ? text : candidate.Detail + Environment.NewLine + text;
            }
        }
        return outcome;
    }

    internal static string? KnownPublicKeyUrl(string? profile, string folder)
    {
        // Community-maintained list (formagGinoo/silverpalace-keys). The dialog
        // shows this URL and lets the user replace it with another key source.
        if (!string.Equals(profile, "GAME_SilverPalace", StringComparison.OrdinalIgnoreCase)) return null;
        return IsChinaRegion(folder)
            ? "https://formagGinoo.github.io/silverpalace-keys/cn/keys.json"
            : "https://formagGinoo.github.io/silverpalace-keys/global/keys.json";
    }

    private static string? PublicKeyFallbackUrl(string? profile, string folder, string url)
    {
        if (!string.Equals(profile, "GAME_SilverPalace", StringComparison.OrdinalIgnoreCase)) return null;
        var known = KnownPublicKeyUrl(profile, folder);
        if (known == null || !string.Equals(url, known, StringComparison.OrdinalIgnoreCase)) return null;
        return url.Contains("/cn/", StringComparison.OrdinalIgnoreCase)
            ? "https://raw.githubusercontent.com/formagGinoo/silverpalace-keys/main/cn/keys.json"
            : "https://raw.githubusercontent.com/formagGinoo/silverpalace-keys/main/global/keys.json";
    }

    private static bool IsChinaRegion(string folder)
    {
        var path = folder.Replace('/', '\\');
        foreach (var marker in new[] { "silverpalacelaunchercn", "silverpalacecn", "bilibili", "\\cn\\" })
        {
            if (path.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (path.Contains("google", StringComparison.OrdinalIgnoreCase)
            || path.Contains("global", StringComparison.OrdinalIgnoreCase)) return false;

        foreach (var relative in new[]
        {
            Path.Combine("SilverPalace", "Saved", "Env", "LaunchEnv.ini"),
            Path.Combine("Saved", "Env", "LaunchEnv.ini"),
        })
        {
            try
            {
                var file = Path.Combine(folder, relative);
                if (!File.Exists(file)) continue;
                var text = File.ReadAllText(file);
                var match = System.Text.RegularExpressions.Regex.Match(text, @"^\s*LaunchRegion\s*=\s*(.+?)\s*$",
                    System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!match.Success) continue;
                var region = match.Groups[1].Value;
                if (region.Contains("cn", StringComparison.OrdinalIgnoreCase)
                    || region.Contains("china", StringComparison.OrdinalIgnoreCase)
                    || region.Contains("bilibili", StringComparison.OrdinalIgnoreCase)) return true;
                if (region.Contains("glb", StringComparison.OrdinalIgnoreCase)
                    || region.Contains("global", StringComparison.OrdinalIgnoreCase)) return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    internal static List<UnrealAesCandidate> FindStored(string folder, out string? endpointUrl)
    {
        var paths = new List<string> { Path.Combine(HubSettings.DataDirectory, "Unreal", "AppSettings.json") };
        var legacyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FModel");
        var legacy = new[] { "AppSettings.json", "AppSettings_Debug.json" }
            .Select(name => Path.Combine(legacyRoot, name)).Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (legacy != null) paths.Add(legacy);
        return FindStored(folder, paths, out endpointUrl);
    }

    internal static List<UnrealAesCandidate> FindStored(string folder, IEnumerable<string> settingsPaths, out string? endpointUrl)
    {
        endpointUrl = null;
        var results = new List<UnrealAesCandidate>();
        var root = NormalizeFolder(folder);
        foreach (var path in settingsPaths)
        {
            if (!File.Exists(path)) continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { MaxDepth = 32 });
                if (!TryGetProperty(document.RootElement, "PerDirectory", out var perDirectory) ||
                    perDirectory.ValueKind != JsonValueKind.Object) continue;

                JsonElement best = default;
                var bestDirectory = "";
                foreach (var property in perDirectory.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.Object) continue;
                    var directory = GetString(property.Value, "GameDirectory");
                    if (string.IsNullOrWhiteSpace(directory)) directory = property.Name;
                    if (!MatchesFolder(root, directory)) continue;
                    if (bestDirectory.Length < directory.Length)
                    {
                        best = property.Value;
                        bestDirectory = directory;
                    }
                }
                if (bestDirectory.Length == 0) continue;

                if (endpointUrl == null &&
                    TryGetProperty(best, "Endpoints", out var endpoints) &&
                    endpoints.ValueKind == JsonValueKind.Array && endpoints.GetArrayLength() > 0 &&
                    endpoints[0].ValueKind == JsonValueKind.Object)
                {
                    var candidateUrl = GetString(endpoints[0], "Url");
                    if (!string.IsNullOrWhiteSpace(candidateUrl)) endpointUrl = candidateUrl.Trim();
                }

                var mainKey = "";
                var dynamicKeys = new List<UnrealDynamicKey>();
                if (TryGetProperty(best, "AesKeys", out var aes) && aes.ValueKind == JsonValueKind.Object)
                {
                    mainKey = NormalizeKey(GetString(aes, "mainKey")) ?? "";
                    if (TryGetProperty(aes, "dynamicKeys", out var dynamic) && dynamic.ValueKind == JsonValueKind.Array)
                        dynamicKeys = ParseDynamicKeys(dynamic);
                }
                if (mainKey.Length == 0 && dynamicKeys.Count == 0) continue;
                if (results.Any(existing => existing.MainKey == mainKey &&
                    existing.DynamicKeys.Count == dynamicKeys.Count &&
                    (dynamicKeys.Count == 0 || existing.DynamicKeys[0] == dynamicKeys[0]))) continue;
                results.Add(new UnrealAesCandidate
                {
                    MainKey = mainKey,
                    DynamicKeys = dynamicKeys,
                    Source = "FModel 저장 키 · " + Path.GetFileName(path),
                    Quality = "저장됨",
                    Detail = $"설정 파일: {path}{Environment.NewLine}프로필 폴더: {bestDirectory}{Environment.NewLine}"
                        + $"메인 키: {(mainKey.Length > 0 ? "있음" : "없음")}{Environment.NewLine}동적 키: {dynamicKeys.Count}개",
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
            }
        }
        return results;
    }

    internal static async Task<UnrealAesCandidate> FetchPublicKeysAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxDownloadBytes)
            throw new InvalidDataException("공개 키 목록이 너무 큽니다.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (memory.Length + read > MaxDownloadBytes) throw new InvalidDataException("공개 키 목록이 너무 큽니다.");
            memory.Write(buffer, 0, read);
        }
        var (mainKey, dynamicKeys) = ParseKeysJson(Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length));
        if (mainKey.Length == 0 && dynamicKeys.Count == 0)
            throw new InvalidDataException("응답에 mainKey/dynamicKeys가 없습니다.");
        return new UnrealAesCandidate
        {
            MainKey = mainKey,
            DynamicKeys = dynamicKeys,
            Source = "공개 키 목록 · " + UrlLabel(url),
            Quality = "공개 목록",
            Detail = $"URL: {url}{Environment.NewLine}메인 키: {(mainKey.Length > 0 ? "있음" : "없음")}{Environment.NewLine}동적 키: {dynamicKeys.Count}개",
        };
    }

    internal static (string MainKey, List<UnrealDynamicKey> DynamicKeys) ParseKeysJson(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;
        var mainKey = "";
        var dynamicKeys = new List<UnrealDynamicKey>();
        if (root.ValueKind == JsonValueKind.Object)
        {
            mainKey = NormalizeKey(GetString(root, "mainKey")) ?? "";
            if (TryGetProperty(root, "dynamicKeys", out var dynamic) && dynamic.ValueKind == JsonValueKind.Array)
                dynamicKeys = ParseDynamicKeys(dynamic);
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            if (root.GetArrayLength() >= 2 && root[0].ValueKind == JsonValueKind.String &&
                root[1].ValueKind == JsonValueKind.Array)
            {
                mainKey = NormalizeKey(root[0].GetString()) ?? "";
                dynamicKeys = ParseDynamicKeys(root[1]);
            }
            else if (root.GetArrayLength() == 1 && root[0].ValueKind == JsonValueKind.Array)
            {
                dynamicKeys = ParseDynamicKeys(root[0]);
            }
            else if (root.EnumerateArray().All(element => element.ValueKind == JsonValueKind.Object))
            {
                dynamicKeys = ParseDynamicKeys(root);
            }
        }
        return (mainKey, dynamicKeys);
    }

    private static List<UnrealDynamicKey> ParseDynamicKeys(JsonElement array)
    {
        var result = new List<UnrealDynamicKey>();
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object) continue;
            var guid = NormalizeGuid(GetString(element, "guid"));
            var key = NormalizeKey(GetString(element, "key"));
            if (guid == null || key == null) continue;
            result.Add(new UnrealDynamicKey(guid, key, GetString(element, "name") ?? ""));
        }
        return result;
    }

    internal static UnrealAesScanResult ScanFiles(string folder, IProgress<UnrealAesProgress>? progress, CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        var binaries = new List<(string Path, long Length)>();
        var texts = new List<(string Path, long Length)>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var path in Directory.EnumerateFiles(folder, "*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            long length;
            try { length = new FileInfo(path).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var extension = Path.GetExtension(path);
            if ((extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)) &&
                length <= MaxBinaryFileBytes && !IsExcludedBinary(path))
                binaries.Add((path, length));
            else if (TextExtensions.Contains(extension) && length <= MaxTextFileBytes)
                texts.Add((path, length));
        }

        binaries.Sort((left, right) =>
        {
            var score = BinaryScore(right.Path).CompareTo(BinaryScore(left.Path));
            return score != 0 ? score : right.Length.CompareTo(left.Length);
        });
        texts.Sort((left, right) =>
        {
            var score = TextScore(right.Path).CompareTo(TextScore(left.Path));
            return score != 0 ? score : left.Length.CompareTo(right.Length);
        });

        var selectedBinaries = new List<(string Path, long Length)>();
        long binaryBytes = 0;
        foreach (var file in binaries)
        {
            if (selectedBinaries.Count >= MaxBinaryFiles || binaryBytes + file.Length > MaxBinaryBytes)
            {
                notes.Add($"{selectedBinaries.Count}개 실행 파일/라이브러리만 검사했습니다. 나머지 {binaries.Count - selectedBinaries.Count}개는 크기 제한으로 생략했습니다.");
                break;
            }
            selectedBinaries.Add(file);
            binaryBytes += file.Length;
        }
        var selectedTexts = new List<(string Path, long Length)>();
        long textBytes = 0;
        foreach (var file in texts)
        {
            if (selectedTexts.Count >= MaxTextFiles || textBytes + file.Length > MaxTextBytes)
            {
                notes.Add($"{selectedTexts.Count}개 설정/문자열 파일만 검사했습니다. 나머지 {texts.Count - selectedTexts.Count}개는 크기 제한으로 생략했습니다.");
                break;
            }
            selectedTexts.Add(file);
            textBytes += file.Length;
        }

        var candidates = new Dictionary<string, RawCandidate>(StringComparer.OrdinalIgnoreCase);
        var filesTotal = selectedBinaries.Count + selectedTexts.Count;
        var bytesTotal = binaryBytes + textBytes;
        var filesDone = 0;
        long bytesDone = 0;
        foreach (var file in selectedBinaries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new UnrealAesProgress("실행 파일 AES 키 패턴 검색", filesDone, filesTotal, bytesDone, bytesTotal));
            try
            {
                var data = File.ReadAllBytes(file.Path);
                FindPatternKeys(data, file.Path, candidates);
                FindStringKeys(data, file.Path, candidates);
                bytesDone += file.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            filesDone++;
        }
        foreach (var file in selectedTexts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new UnrealAesProgress("설정/문자열 AES 키 검색", filesDone, filesTotal, bytesDone, bytesTotal));
            try
            {
                var data = File.ReadAllBytes(file.Path);
                FindStringKeys(data, file.Path, candidates);
                bytesDone += file.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            filesDone++;
        }
        progress?.Report(new UnrealAesProgress("AES 키 후보 검증", filesDone, filesTotal, bytesDone, bytesTotal));
        if (candidates.Count == 0) return new UnrealAesScanResult([], notes);

        var probes = FindEncryptedPakProbes(folder, 24, cancellationToken);
        var ordered = candidates.Values
            .OrderByDescending(candidate => candidate.Rank)
            .ThenByDescending(candidate => candidate.Entropy).ToList();
        var verified = new List<UnrealAesCandidate>();
        var unverified = new List<UnrealAesCandidate>();
        foreach (var candidate in ordered.Take(160))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var keyBytes = Convert.FromHexString(candidate.Hex);
            var matched = probes.Count == 0 ? 0 : CountMatchingPaks(probes, keyBytes, cancellationToken);
            var detail = $"파일: {candidate.Path}{Environment.NewLine}방식: {candidate.Method}{Environment.NewLine}엔트로피: {candidate.Entropy:F2}";
            detail += probes.Count == 0
                ? $"{Environment.NewLine}검증: 암호화 pak 없음 (후보)"
                : matched > 0
                    ? $"{Environment.NewLine}검증: AES-ECB 인덱스 검사 통과 (pak {matched}/{probes.Count})"
                    : $"{Environment.NewLine}검증: 일치하는 pak 없음 (후보)";
            var result = new UnrealAesCandidate
            {
                MainKey = "0x" + candidate.Hex,
                Source = candidate.Method,
                Quality = matched > 0 ? "검증됨" : "후보",
                Entropy = candidate.Entropy,
                Detail = detail,
            };
            (matched > 0 ? verified : unverified).Add(result);
        }
        if (verified.Count + unverified.Count > MaxTextCandidates)
            notes.Add($"키 후보가 많아 상위 {MaxTextCandidates}개만 표시합니다.");
        var results = new List<UnrealAesCandidate>();
        var verifiedTake = Math.Min(verified.Count, MaxTextCandidates);
        results.AddRange(verified.Take(verifiedTake));
        results.AddRange(unverified.Take(MaxTextCandidates - results.Count));
        return new UnrealAesScanResult(results, notes);
    }

    private static List<PakIndexInfo> FindEncryptedPakProbes(string folder, int maximum, CancellationToken cancellationToken)
    {
        var probes = new List<PakIndexInfo>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.pak", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryReadPakIndex(path, out var info) && info.Encrypted)
            {
                probes.Add(info);
                if (probes.Count >= maximum) break;
            }
        }
        return probes;
    }

    private static int CountMatchingPaks(List<PakIndexInfo> probes, byte[] key, CancellationToken cancellationToken)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        using var decryptor = aes.CreateDecryptor();
        var matched = 0;
        foreach (var probe in probes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(probe.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var size = (int)Math.Min(probe.IndexSize, MountPointCheckSize);
                var aligned = (size + 15) & ~15;
                if (aligned < 16) continue;
                var buffer = new byte[aligned];
                stream.Position = probe.IndexOffset;
                var read = 0;
                while (read < aligned)
                {
                    var count = stream.Read(buffer, read, aligned - read);
                    if (count <= 0) break;
                    read += count;
                }
                if (read < aligned) Array.Clear(buffer, read, aligned - read);
                decryptor.TransformBlock(buffer, 0, aligned, buffer, 0);
                if (IsValidIndex(buffer)) matched++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
            }
        }
        return matched;
    }

    private static void FindPatternKeys(byte[] data, string path, Dictionary<string, RawCandidate> candidates)
    {
        var ranges = GetPeRanges(data);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ranges.Count > 0) ScanPatternRanges(data, ranges, path, found, candidates);
        if (found.Count > 0) return;
        ScanPatternRanges(data, [new IntRange(0, data.Length)], path, found, candidates);
    }

    private static void ScanPatternRanges(byte[] data, List<IntRange> ranges, string path,
        HashSet<string> found, Dictionary<string, RawCandidate> candidates)
    {
        for (var patternIndex = 0; patternIndex < ParsedPatterns.Length; patternIndex++)
        {
            var pattern = ParsedPatterns[patternIndex];
            foreach (var range in ranges)
            {
                var limit = range.End - pattern.Length;
                for (var position = range.Start; position <= limit; position++)
                {
                    if (data[position] != 0xC7) continue;
                    var match = true;
                    for (var token = 0; token < pattern.Length; token++)
                    {
                        if (pattern[token] is { } value && data[position + token] != value)
                        {
                            match = false;
                            break;
                        }
                    }
                    if (!match || !IsPlausibleKeyPattern(data, position, patternIndex)) continue;
                    var key = new byte[32];
                    var offsets = PatternDwordOffsets[patternIndex];
                    for (var dword = 0; dword < 8; dword++)
                    {
                        var offset = position + offsets[dword];
                        if (offset < range.Start || offset + 4 > range.End) { match = false; break; }
                        Buffer.BlockCopy(data, offset, key, dword * 4, 4);
                    }
                    if (!match) continue;
                    var hex = Convert.ToHexString(key);
                    if (!found.Add(hex) || PatternFalsePositives.Contains(hex)) continue;
                    if (LooksLikeFloatConstantTable(key)) continue;
                    var entropy = Entropy(hex);
                    if (entropy < 3.3) continue;
                    AddCandidate(candidates, hex, "실행 파일 패턴", 3, entropy, path, "AESDumpster MOV 패턴");
                }
            }
        }
    }

    private static bool IsPlausibleKeyPattern(byte[] data, int position, int patternIndex)
    {
        foreach (var offset in PatternDwordOffsets[patternIndex])
        {
            if (position + offset + 4 > data.Length) return false;
        }
        return true;
    }

    private static bool LooksLikeFloatConstantTable(byte[] key)
    {
        var plausible = 0;
        for (var index = 0; index < 8; index++)
        {
            var value = BinaryPrimitives.ReadInt32LittleEndian(key.AsSpan(index * 4, 4));
            var single = BitConverter.Int32BitsToSingle(value);
            if (float.IsFinite(single) && Math.Abs(single) < 1000.0f) plausible++;
        }
        return plausible >= 7;
    }

    private static List<IntRange> GetPeRanges(byte[] data)
    {
        var ranges = new List<IntRange>();
        if (data.Length < 0x40 || data[0] != (byte)'M' || data[1] != (byte)'Z') return ranges;
        var nt = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0x3C, 4));
        if (nt < 0 || nt + 26 > data.Length ||
            data[nt] != (byte)'P' || data[nt + 1] != (byte)'E' || data[nt + 2] != 0 || data[nt + 3] != 0) return ranges;
        var optionalMagic = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(nt + 24, 2));
        if (optionalMagic != 0x020B) return ranges;
        var sections = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(nt + 6, 2));
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(nt + 20, 2));
        var table = nt + 24 + optionalSize;
        for (var index = 0; index < sections; index++)
        {
            var section = table + index * 40;
            if (section + 40 > data.Length) break;
            var name = Encoding.ASCII.GetString(data, section, 8).TrimEnd('\0');
            if (name is not (".text" or ".rdata")) continue;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(section + 16, 4));
            var pointer = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(section + 20, 4));
            if (pointer == 0 || size == 0 || (ulong)pointer + size > (ulong)data.Length) continue;
            ranges.Add(new IntRange((int)pointer, (int)(pointer + size)));
        }
        return ranges;
    }

    private readonly record struct IntRange(int Start, int End);

    private static void FindStringKeys(byte[] data, string path, Dictionary<string, RawCandidate> candidates)
    {
        for (var index = 0; index < data.Length; index++)
        {
            if (!IsHex(data[index])) continue;
            var start = index;
            while (index < data.Length && IsHex(data[index])) index++;
            if (index - start != 64) continue;
            var hex = Encoding.ASCII.GetString(data, start, 64).ToUpperInvariant();
            var entropy = Entropy(hex);
            if (entropy < 2.5) continue;
            AddCandidate(candidates, hex, "문자열(Hex)", 1, entropy, path, $"Hex 오프셋 0x{start:X}");
        }
        for (var index = 0; index < data.Length; index++)
        {
            if (!IsBase64(data[index])) continue;
            var start = index;
            while (index < data.Length && IsBase64(data[index])) index++;
            var length = index - start;
            if (length != 44 || data[start + 43] != (byte)'=') continue;
            var text = Encoding.ASCII.GetString(data, start, 44);
            try
            {
                var decoded = Convert.FromBase64String(text);
                if (decoded.Length != 32) continue;
                var hex = Convert.ToHexString(decoded);
                var entropy = Entropy(hex);
                if (entropy < 2.5) continue;
                AddCandidate(candidates, hex, "문자열(Base64)", 2, entropy, path, $"Base64 오프셋 0x{start:X}");
            }
            catch (FormatException) { }
        }
    }

    private static void AddCandidate(Dictionary<string, RawCandidate> candidates, string hex, string method,
        int rank, double entropy, string path, string methodDetail)
    {
        if (candidates.TryGetValue(hex, out var existing))
        {
            if (rank > existing.Rank)
            {
                existing.Rank = rank;
                existing.Method = method;
                existing.Entropy = Math.Max(existing.Entropy, entropy);
                existing.Path = path;
                existing.Detail = methodDetail;
            }
            return;
        }
        candidates[hex] = new RawCandidate(hex, method, rank, entropy, path, methodDetail);
    }

    private sealed class RawCandidate
    {
        public RawCandidate(string hex, string method, int rank, double entropy, string path, string detail)
        {
            Hex = hex; Method = method; Rank = rank; Entropy = entropy; Path = path; Detail = detail;
        }
        public string Hex { get; }
        public string Method { get; set; }
        public int Rank { get; set; }
        public double Entropy { get; set; }
        public string Path { get; set; }
        public string Detail { get; set; }
    }

    private static bool IsHex(byte value) =>
        value is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';

    private static bool IsBase64(byte value) =>
        value is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z'
            or >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'/' or (byte)'=';

    private static double Entropy(string hex)
    {
        if (hex.Length == 0) return 0;
        var counts = new int[16];
        foreach (var character in hex)
        {
            var value = character <= '9' ? character - '0' : (character & ~0x20) - 'A' + 10;
            if ((uint)value < 16) counts[value]++;
        }
        var entropy = 0.0;
        foreach (var count in counts)
        {
            if (count == 0) continue;
            var frequency = (double)count / hex.Length;
            entropy -= frequency * Math.Log2(frequency);
        }
        return entropy;
    }

    private static byte?[] ParsePattern(string pattern) =>
        pattern.Split(' ').Select(token => token is "?" or "??" ? (byte?)null : Convert.ToByte(token, 16)).ToArray();

    private static bool IsExcludedBinary(string path)
    {
        var normalized = path.Replace('/', '\\');
        return ExcludedBinaryParts.Any(part => normalized.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    private static int BinaryScore(string path)
    {
        var score = 0;
        if (Path.GetFileName(path).Contains("Shipping", StringComparison.OrdinalIgnoreCase)) score += 4;
        if (path.Contains("\\Binaries\\", StringComparison.OrdinalIgnoreCase)) score += 2;
        return score;
    }

    private static int TextScore(string path)
    {
        var name = Path.GetFileName(path);
        var score = 0;
        if (name.Contains("crypto", StringComparison.OrdinalIgnoreCase)) score += 6;
        if (name.Contains("key", StringComparison.OrdinalIgnoreCase)) score += 4;
        if (name.Contains("config", StringComparison.OrdinalIgnoreCase)) score += 3;
        if (name.Contains("engine", StringComparison.OrdinalIgnoreCase)) score += 2;
        if (name.Contains("game", StringComparison.OrdinalIgnoreCase)) score += 1;
        return score;
    }

    private static LocalContainerScan AnalyzeContainers(string folder, CancellationToken cancellationToken)
    {
        var scan = new LocalContainerScan();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var path in Directory.EnumerateFiles(folder, "*.utoc", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var header = new byte[144];
                var read = stream.Read(header, 0, header.Length);
                if (read < 144 || !header.AsSpan(0, 16).SequenceEqual(IoStoreTocMagic)) continue;
                if ((header[80] & 2) == 0) continue;
                scan.AddContainer(FormatGuid(header.AsSpan(64, 16)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        foreach (var path in Directory.EnumerateFiles(folder, "*.pak", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryReadPakIndex(path, out var info) && info.Encrypted) scan.AddContainer(info.KeyGuid);
        }
        return scan;
    }

    private static readonly byte[] IoStoreTocMagic =
        [0x2D, 0x3D, 0x3D, 0x2D, 0x2D, 0x3D, 0x3D, 0x2D, 0x2D, 0x3D, 0x3D, 0x2D, 0x2D, 0x3D, 0x3D, 0x2D];

    private sealed class LocalContainerScan
    {
        public int EncryptedArchives;
        public int MainKeyArchives;
        public HashSet<string> DynamicGuids { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void AddContainer(string guid)
        {
            EncryptedArchives++;
            if (string.IsNullOrEmpty(guid) || guid.All(character => character == '0')) MainKeyArchives++;
            else DynamicGuids.Add(guid);
        }

        public string Describe(UnrealAesCandidate candidate)
        {
            var text = $"로컬 암호화 아카이브 {EncryptedArchives}개 · 메인 키 컨테이너 {MainKeyArchives}개 · 동적 GUID {DynamicGuids.Count}개";
            if (DynamicGuids.Count > 0)
            {
                var available = candidate.DynamicKeys.Select(key => key.Guid).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var covered = DynamicGuids.Count(available.Contains);
                text += $" · 동적 키 확보 {covered}/{DynamicGuids.Count}";
                if (covered < DynamicGuids.Count) text += $" (누락 {DynamicGuids.Count - covered})";
            }
            if (MainKeyArchives > 0) text += candidate.MainKey.Length > 0 ? " · 메인 키 있음" : " · 메인 키 없음";
            return text;
        }
    }

    private sealed record PakIndexInfo(string Path, long IndexOffset, long IndexSize, bool Encrypted, string KeyGuid);

    private static bool TryReadPakIndex(string path, out PakIndexInfo info)
    {
        info = default!;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < 128) return false;
            var tailLength = (int)Math.Min(512, stream.Length);
            var tail = new byte[tailLength];
            stream.Position = stream.Length - tailLength;
            var read = 0;
            while (read < tailLength)
            {
                var count = stream.Read(tail, read, tailLength - read);
                if (count <= 0) break;
                read += count;
            }
            if (read < tailLength) return false;
            for (var magic = tailLength - 4; magic >= 17; magic--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(magic, 4)) != PakMagic) continue;
                var version = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(magic + 4, 4));
                if (version is < 4 or >= 15) continue;
                var indexOffset = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(magic + 8, 8));
                var indexSize = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(magic + 16, 8));
                if (indexOffset < 0 || indexSize <= 0 || indexOffset >= stream.Length ||
                    indexOffset + indexSize > stream.Length) continue;
                // Footer order is [EncryptionKeyGuid (version >= 7)][EncryptedIndex][Magic].
                var encrypted = tail[magic - 1] != 0;
                var guid = version >= 7 ? FormatGuid(tail.AsSpan(magic - 17, 16)) : new string('0', 32);
                info = new PakIndexInfo(path, indexOffset, indexSize, encrypted, guid);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static bool IsValidIndex(byte[] data)
    {
        if (data.Length < 5) return false;
        var length = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (length > MaxMountPointCheckLength || length < -MaxMountPointCheckLength) return false;
        if (length == 0) return data[4] == 0;
        if (length < 0)
        {
            var position = 4 - (length - 1) * 2;
            return position >= 0 && position + 2 <= data.Length &&
                BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(position)) == 0;
        }
        var end = 4 + length - 1;
        return end >= 0 && end < data.Length && data[end] == 0;
    }

    private static string FormatGuid(ReadOnlySpan<byte> raw)
    {
        var formatted = new byte[16];
        for (var group = 0; group < 4; group++)
            for (var index = 0; index < 4; index++)
                formatted[group * 4 + index] = raw[group * 4 + 3 - index];
        return Convert.ToHexString(formatted);
    }

    private static void MergeMainAndDynamic(UnrealAesFindOutcome outcome)
    {
        if (outcome.Candidates.Any(candidate => candidate.MainKey.Length > 0 && candidate.DynamicKeys.Count > 0)) return;
        var main = outcome.Candidates.LastOrDefault(candidate => candidate.MainKey.Length > 0);
        var dynamic = outcome.Candidates.LastOrDefault(candidate => candidate.DynamicKeys.Count > 0);
        if (main == null || dynamic == null || ReferenceEquals(main, dynamic)) return;
        outcome.Candidates.Insert(0, new UnrealAesCandidate
        {
            MainKey = main.MainKey,
            DynamicKeys = dynamic.DynamicKeys,
            Source = main.Source + " + " + dynamic.Source,
            Quality = "조합",
            Detail = $"메인 키 출처: {main.Source}{Environment.NewLine}동적 키 출처: {dynamic.Source}",
        });
    }

    private static void OrderCandidates(UnrealAesFindOutcome outcome)
    {
        var ordered = outcome.Candidates
            .OrderByDescending(CandidateScore)
            .ThenByDescending(candidate => candidate.Entropy).ToList();
        outcome.Candidates.Clear();
        outcome.Candidates.AddRange(ordered);
    }

    private static int CandidateScore(UnrealAesCandidate candidate)
    {
        if (candidate.MainKey.Length > 0 && candidate.DynamicKeys.Count > 0) return 100;
        if (candidate.Quality == "검증됨") return 80;
        if (candidate.MainKey.Length > 0) return 60;
        if (candidate.DynamicKeys.Count > 0) return 40;
        return 20;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, string name) =>
        TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? NormalizeKey(string? value)
    {
        if (value == null) return null;
        var text = value.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        return text.Length == 64 && text.All(Uri.IsHexDigit) ? "0x" + text.ToUpperInvariant() : null;
    }

    private static string? NormalizeGuid(string? value)
    {
        if (value == null) return null;
        var text = value.Trim();
        return text.Length == 32 && text.All(Uri.IsHexDigit) ? text.ToUpperInvariant() : null;
    }

    private static string NormalizeFolder(string folder)
    {
        try { return Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return folder; }
    }

    private static bool MatchesFolder(string normalizedFolder, string candidate)
    {
        try
        {
            var directory = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return normalizedFolder.Equals(directory, StringComparison.OrdinalIgnoreCase) ||
                normalizedFolder.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static string UrlLabel(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SmithStudio-Hub/1.0");
        return client;
    }
}
