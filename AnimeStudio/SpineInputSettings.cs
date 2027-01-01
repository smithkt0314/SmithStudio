#nullable enable
using System;
using System.IO;
using System.Linq;

namespace SmithStudio;

/// <summary>Input reader preference, isolated per workspace. Never changes exported asset versions.</summary>
public sealed class SpineInputSettings
{
    public static readonly string[] Versions = { "Auto", "3.8", "4.3" };
    private readonly string path;
    public string Version { get; private set; } = "Auto";
    public SpineInputSettings(string engine, string? directory = null)
    {
        if (engine is not ("Unity" or "Unreal" or "Yuna")) throw new ArgumentException("Unknown workspace", nameof(engine));
        path = Path.Combine(directory ?? Environment.GetEnvironmentVariable("SMITHSTUDIO_SPINE_SETTINGS") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio", "Hub", "Spine"), engine + ".txt");
        try { string value = File.ReadAllText(path).Trim(); if (Versions.Contains(value)) Version = value; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    public void Select(string version)
    {
        if (!Versions.Contains(version)) throw new ArgumentException("지원하지 않는 Spine 입력 버전입니다: " + version);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try { File.WriteAllText(temporary, version); File.Move(temporary, path, true); Version = version; }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public string Resolve(string? detected, params string[] supported)
    {
        string? selected = Version == "Auto" ? Versions.Skip(1).FirstOrDefault(v => detected?.StartsWith(v + ".", StringComparison.Ordinal) == true) : Version;
        if (selected == null || !supported.Contains(selected))
            throw new NotSupportedException($"Spine 입력 {detected ?? "버전 감지 실패"} · 선택 {Version}: 이 로더는 {string.Join(", ", supported)}을 지원합니다.");
        return selected;
    }
    public static string Display(string version) => version == "Auto" ? "자동 감지" : "Spine " + version;
}
