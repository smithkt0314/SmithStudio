using System.IO;
using System.Text.Json;

namespace AnimeStudio.Hub;

public sealed record UnityProfileVariant(string Type, string DisplayName)
{
    public override string ToString() => DisplayName;
}
public sealed record UnityProfileOption(string Name, string Category, UnityProfileVariant[] Variants)
{
    public override string ToString() => Name;
}

public static class UnityProfileCatalog
{
    private sealed record Manifest(int Version, UnityProfileOption[] Profiles);

    public static UnityProfileOption[] Read(string executable)
    {
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "game-profiles.json");
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path));
        if (manifest?.Version != 1 || manifest.Profiles == null || manifest.Profiles.Any(p =>
            string.IsNullOrWhiteSpace(p.Name) || p.Variants == null || p.Variants.Length == 0 ||
            p.Variants.Any(v => string.IsNullOrWhiteSpace(v.Type) || string.IsNullOrWhiteSpace(v.DisplayName))))
            throw new InvalidDataException("Unity 프로필 목록이 올바르지 않습니다. SmithStudio 통합판을 다시 빌드하세요.");
        return manifest.Profiles;
    }
}
