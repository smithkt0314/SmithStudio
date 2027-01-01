using System.IO;
using System.Text.Json;

namespace AnimeStudio.Hub;

public sealed class HubSettings
{
    public string Engine { get; set; } = "Unity";
    public string UnityExecutable { get; set; } = "";
    public string UnityProfileType { get; set; } = "";
    public string UnityProfileName { get; set; } = "";
    public string UnrealExecutable { get; set; } = "";
    public string YunaFolder { get; set; } = @"E:\Game\Games\ChaosZeroNightmare";
    public string UnrealFolder { get; set; } = @"E:\Game\Kuro\Wuthering Waves\Wuthering Waves Game\Client";
    public string UnrealProfile { get; set; } = "GAME_WutheringWaves";
    public string MappingPath { get; set; } = "";

    // Retain the existing data path when rebranding, including profiles, keys and export history.
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio", "Hub");

    public static HubSettings Load(string path)
    {
        try { return JsonSerializer.Deserialize<HubSettings>(File.ReadAllText(path)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var pending = path + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(pending, path, overwrite: true);
    }
}
