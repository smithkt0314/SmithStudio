using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using CUE4Parse.UE4.Versions;
using FModel.Settings;
using FModel.ViewModels.ApiEndpoints.Models;
using Newtonsoft.Json;

namespace FModel;

// Compiled into the staged FModel source. The original checkout is never modified.
internal static class StudioBootstrap
{
    internal static string SettingsPath(string original)
    {
        var root = Environment.GetEnvironmentVariable("ANIMESTUDIO_FMODEL_DATA");
        if (string.IsNullOrWhiteSpace(root)) return original;
        Directory.CreateDirectory(root);
        return Path.Combine(root, "AppSettings.json");
    }

    internal static bool IsHubSession => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANIMESTUDIO_GAME_DIRECTORY"));

    internal static void Apply()
    {
        if (!IsHubSession) return;
        var folder = Path.GetFullPath(Environment.GetEnvironmentVariable("ANIMESTUDIO_GAME_DIRECTORY")!);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        if (!Enum.TryParse<EGame>(Environment.GetEnvironmentVariable("ANIMESTUDIO_GAME_PROFILE"), out var game) || !Enum.IsDefined(game))
            throw new InvalidOperationException("Unknown Unreal game profile.");
        var settings = UserSettings.Default;
        ImportMatchingProfile(settings, folder);
        var profile = DirectorySettings.Default(game == EGame.GAME_WutheringWaves ? "Wuthering Waves" : "Unreal Engine", folder, true, game);
        profile.UeVersion = game;
        var key = Environment.GetEnvironmentVariable("ANIMESTUDIO_AES");
        if (!string.IsNullOrWhiteSpace(key)) profile.AesKeys.MainKey = key;
        Environment.SetEnvironmentVariable("ANIMESTUDIO_AES", null);
        var mapping = Environment.GetEnvironmentVariable("ANIMESTUDIO_MAPPING");
        if (!string.IsNullOrWhiteSpace(mapping))
        {
            if (!File.Exists(mapping)) throw new FileNotFoundException("Mapping file not found.", mapping);
            profile.Endpoints[(int)EEndpointType.Mapping].FilePath = mapping;
            profile.Endpoints[(int)EEndpointType.Mapping].Overwrite = true;
        }
        settings.PerDirectory[folder] = profile;
        settings.GameDirectory = folder;
        settings.CurrentDir = profile;
        var root = Environment.GetEnvironmentVariable("ANIMESTUDIO_FMODEL_DATA");
        if (!string.IsNullOrWhiteSpace(root)) settings.OutputDirectory = Directory.CreateDirectory(Path.Combine(root, "Output")).FullName;
        settings.ShowChangelog = false;
        settings.AesReload = EAesReload.Never;
        settings.DiscordRpc = EDiscordRpc.Never;
        settings.LoadingMode = ELoadingMode.All;
    }

    private static void ImportMatchingProfile(UserSettings settings, string folder)
    {
        settings.PerDirectory.TryGetValue(folder, out var target);
        // Debug and Release have separate settings. Prefer the latest profile, then
        // merge missing keys even when the Hub already saved an older profile.
        var legacyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FModel");
        var paths = new[] { "AppSettings.json", "AppSettings_Debug.json" }
            .Select(name => Path.Combine(legacyRoot, name)).Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc);
        foreach (var path in paths)
        {
            try
            {
                var previous = JsonConvert.DeserializeObject<UserSettings>(File.ReadAllText(path));
                var matches = previous?.PerDirectory.Values.Where(candidate =>
                {
                    if (string.IsNullOrWhiteSpace(candidate.GameDirectory)) return false;
                    var prior = Path.GetFullPath(candidate.GameDirectory).TrimEnd(Path.DirectorySeparatorChar);
                    return folder.Equals(prior, StringComparison.OrdinalIgnoreCase)
                        || folder.StartsWith(prior + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                }).OrderByDescending(candidate => candidate.GameDirectory.Length);
                if (matches == null) continue;
                foreach (var match in matches)
                {
                    if (target == null) settings.PerDirectory[folder] = target = match;
                    else MergeMissingKeys(target, match);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }
    }

    internal static void MergeMissingKeys(DirectorySettings target, DirectorySettings source)
    {
        if (source.AesKeys == null) return;
        target.AesKeys ??= new AesResponse();
        if (string.IsNullOrWhiteSpace(target.AesKeys.MainKey)) target.AesKeys.MainKey = source.AesKeys.MainKey;
        target.AesKeys.DynamicKeys ??= new List<DynamicKey>();
        var known = target.AesKeys.DynamicKeys.Select(key => key.Guid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in source.AesKeys.DynamicKeys ?? new List<DynamicKey>())
        {
            if (!key.IsValid || !known.Add(key.Guid)) continue;
            target.AesKeys.DynamicKeys.Add(new DynamicKey { Guid = key.Guid, Key = key.Key, Name = key.Name });
        }
    }

    internal static void ShowPackages()
    {
        if (!IsHubSession) return;
        // Mounting indexes and showing package paths does not deserialize every asset.
        Application.Current.Dispatcher.Invoke(() =>
        {
            var view = Services.ApplicationService.ApplicationView;
            view.LoadingModes.LoadCommand.Execute(null);
        });
    }
}
