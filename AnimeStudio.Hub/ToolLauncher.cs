using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AnimeStudio.Hub;

public static class ToolLauncher
{
    public static string ResolveExecutable(string configured, string engine, string baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        return Path.Combine(baseDirectory, engine, engine == "Unity" ? "AnimeStudio.GUI.exe" : "FModel.exe");
    }

    public static ProcessStartInfo Prepare(HubSettings settings, string baseDirectory, string dataDirectory,
        string aesKey = "", string unityKey = "", IReadOnlyList<UnrealDynamicKey>? dynamicKeys = null)
    {
        var unity = settings.Engine == "Unity";
        if (!unity && settings.Engine != "Unreal") throw new InvalidOperationException("엔진을 선택하세요.");
        var executable = ResolveExecutable(unity ? settings.UnityExecutable : settings.UnrealExecutable,
            settings.Engine, baseDirectory);
        if (!File.Exists(executable)) throw new FileNotFoundException("작업 프로그램이 없습니다. 실행 파일 경로를 확인하거나 build-hub.ps1로 빌드하세요.", executable);
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        // A Unity session starts empty and restores only its own window layout.
        if (unity)
        {
            start.Environment["ANIMESTUDIO_HUB_THEME"] = "FModel";
            foreach (var name in new[] { "ANIMESTUDIO_GAME_DIRECTORY", "ANIMESTUDIO_GAME_PROFILE", "ANIMESTUDIO_MAPPING", "ANIMESTUDIO_AES",
                "SMITHSTUDIO_UNITY_PROFILE_TYPE", "SMITHSTUDIO_UNITY_PROFILE_NAME", "SMITHSTUDIO_UNITY_PROFILE_KEY" }) start.Environment.Remove(name);
            if (!string.IsNullOrEmpty(settings.UnityProfileType))
            {
                var variant = UnityProfileCatalog.Read(executable).SelectMany(p => p.Variants).FirstOrDefault(v =>
                    v.Type == settings.UnityProfileType && v.DisplayName == settings.UnityProfileName);
                if (variant == null) throw new InvalidOperationException("선택한 Unity 게임 프로필이 없습니다. 프로필을 다시 선택하세요.");
                start.Environment["SMITHSTUDIO_UNITY_PROFILE_TYPE"] = variant.Type;
                start.Environment["SMITHSTUDIO_UNITY_PROFILE_NAME"] = variant.DisplayName;
                if (variant.Type == "UnityCNCustomKey")
                {
                    var customKey = unityKey.Trim();
                    if (customKey.Length is not (32 or 48 or 64) || !customKey.All(Uri.IsHexDigit))
                        throw new InvalidOperationException("UnityCN 사용자 키는 32, 48 또는 64자리 16진수여야 합니다.");
                    start.Environment["SMITHSTUDIO_UNITY_PROFILE_KEY"] = customKey;
                }
            }
            return start;
        }

        var markerPath = Path.Combine(start.WorkingDirectory, "studio-bridge.json");
        if (!File.Exists(markerPath)) throw new InvalidOperationException("통합 실행을 지원하는 FModel 빌드가 필요합니다. build-hub.ps1로 생성한 Unreal/FModel.exe를 선택하세요.");
        using var marker = JsonDocument.Parse(File.ReadAllText(markerPath));
        if (!marker.RootElement.TryGetProperty("Protocol", out var protocol) || protocol.GetInt32() != 1)
            throw new InvalidOperationException("지원하지 않는 FModel 연결 버전입니다. 통합판을 다시 빌드하세요.");
        if (!UnrealProfileCatalog.Read(executable).Any(profile => profile.Id == settings.UnrealProfile))
            throw new InvalidOperationException("지원하는 게임 프로필을 선택하세요.");
        var folder = Path.GetFullPath(settings.UnrealFolder.Trim());
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("에셋 폴더를 찾을 수 없습니다: " + folder);
        if (!string.IsNullOrWhiteSpace(settings.MappingPath) && !File.Exists(settings.MappingPath))
            throw new FileNotFoundException("매핑 파일을 찾을 수 없습니다.", settings.MappingPath);
        var key = aesKey.Trim();
        if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) key = key[2..];
        if (key.Length != 0 && (key.Length != 64 || key.Any(c => !Uri.IsHexDigit(c))))
            throw new InvalidOperationException("AES 키는 64자리 16진수여야 합니다. 0x 접두사는 생략해도 됩니다.");
        var dynamicSupported = marker.RootElement.TryGetProperty("DynamicKeys", out var dynamicFlag) &&
            dynamicFlag.ValueKind == JsonValueKind.True;
        var keys = new List<UnrealDynamicKey>();
        foreach (var entry in dynamicKeys ?? Array.Empty<UnrealDynamicKey>())
        {
            var guid = entry.Guid?.Trim() ?? "";
            var dynamicKey = entry.Key?.Trim() ?? "";
            if (dynamicKey.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) dynamicKey = dynamicKey[2..];
            if (guid.Length != 32 || !guid.All(Uri.IsHexDigit) ||
                dynamicKey.Length != 64 || !dynamicKey.All(Uri.IsHexDigit))
                throw new InvalidOperationException("동적 AES 키 형식이 올바르지 않습니다.");
            keys.Add(new UnrealDynamicKey(guid.ToUpperInvariant(), "0x" + dynamicKey.ToUpperInvariant(), entry.Name ?? ""));
        }
        if (keys.Count > 0 && !dynamicSupported)
            throw new InvalidOperationException("동적 키 전달을 지원하지 않는 FModel 연결 빌드입니다. build-hub.ps1로 다시 빌드하세요.");
        start.Environment["ANIMESTUDIO_FMODEL_DATA"] = Path.Combine(Path.GetFullPath(dataDirectory), "Unreal");
        start.Environment["ANIMESTUDIO_GAME_DIRECTORY"] = folder;
        start.Environment["ANIMESTUDIO_GAME_PROFILE"] = settings.UnrealProfile;
        start.Environment["ANIMESTUDIO_MAPPING"] = string.IsNullOrWhiteSpace(settings.MappingPath) ? "" : Path.GetFullPath(settings.MappingPath);
        start.Environment["ANIMESTUDIO_AES"] = key.Length == 0 ? "" : "0x" + key;
        if (keys.Count == 0)
        {
            start.Environment["ANIMESTUDIO_DYNAMIC_AES_FILE"] = "";
            return start;
        }
        var directory = Path.Combine(Path.GetTempPath(), "SmithStudio");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"aes-{Guid.NewGuid():N}.json");
        var payload = new
        {
            mainKey = key.Length == 0 ? "" : "0x" + key,
            dynamicKeys = keys.Select(entry => new { guid = entry.Guid, key = entry.Key, name = entry.Name }).ToArray(),
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload), new UTF8Encoding(false));
        start.Environment["ANIMESTUDIO_DYNAMIC_AES_FILE"] = path;
        return start;
    }
}
