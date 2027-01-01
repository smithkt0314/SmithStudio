using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AnimeStudio
{
    public static class UsmKnownKeys
    {
        private sealed record Entry(ulong Key, string Aes);
        private sealed record Table(Dictionary<string, Entry> Names, Dictionary<string, Entry> Paths);
        private static readonly Lazy<Table> starRail = new(() => Load("hkrpg"));
        private static readonly Lazy<Table> zenless = new(() => Load("nap"));
        private static Table Load(string game)
        {
            var names = Read(game + "_keys.json", false);
            var paths = Read(game + "_keys_by_path.json", true);
            return new(names, paths);
        }
        private static Dictionary<string, Entry> Read(string filename, bool byPath)
        {
            var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            string path = Path.Combine(AppContext.BaseDirectory, "media", "keys", filename);
            if (!File.Exists(path)) return result;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var entries = document.RootElement;
            if (byPath && !entries.TryGetProperty("keys", out entries)) return result;
            foreach (var entry in entries.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.String && ulong.TryParse(entry.Value.GetString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var mask))
                    result[entry.Name] = new(mask, null);
                else if (entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("aes", out var aes))
                {
                    string hex = aes.GetString()?.PadLeft(32, '0');
                    if (hex?.Length != 32) continue;
                    ulong audio = 0;
                    if (entry.Value.TryGetProperty("audio", out var audioValue)) ulong.TryParse(audioValue.GetString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out audio);
                    result[entry.Name] = new(audio, hex);
                }
            }
            return result;
        }
        private static Entry Get(string source, string gameType)
        {
            if (string.IsNullOrWhiteSpace(source)) return null;
            var normalized = source.Replace('\\', '/');
            bool sr = gameType is "SR" or "SR_CB2" || normalized.Contains("/StarRail_Data/", StringComparison.OrdinalIgnoreCase);
            bool zzz = gameType is "ZZZ" or "ZZZ_CB1" or "ZZZ_CB2" || normalized.Contains("/ZenlessZoneZero_Data/", StringComparison.OrdinalIgnoreCase);
            if ((!sr && !zzz) || !Path.GetExtension(source).Equals(".usm", StringComparison.OrdinalIgnoreCase)) return null;
            var table = zzz ? zenless.Value : starRail.Value;
            // Several ZZZ videos share a basename but use different keys. Prefer
            // the path relative to Video/HD over the general filename table.
            const string videoRoot = "/Video/HD/";
            int root = normalized.IndexOf(videoRoot, StringComparison.OrdinalIgnoreCase);
            string relative = root >= 0 ? normalized[(root + videoRoot.Length)..] : !Path.IsPathRooted(source) ? normalized.TrimStart('/') : null;
            if (relative != null && table.Paths.TryGetValue(relative[..^4], out var specific)) return specific;
            return table.Names.GetValueOrDefault(Path.GetFileNameWithoutExtension(source));
        }
        public static bool TryGet(string source, string gameType, out ulong key)
        { var entry = Get(source, gameType); key = entry?.Key ?? 0; return entry != null && entry.Aes == null; }
        public static bool TryGetAes(string source, string gameType, out string aes, out ulong audio)
        { var entry = Get(source, gameType); aes = entry?.Aes; audio = entry?.Key ?? 0; return aes != null; }
    }
}
