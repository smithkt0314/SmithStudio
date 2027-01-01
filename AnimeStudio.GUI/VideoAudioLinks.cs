using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace AnimeStudio.GUI
{
    // Explicitly chosen pairings are metadata only. Never reopen assets at startup.
    internal sealed class VideoAudioLinks
    {
        internal sealed record Link(string AudioPath, int Track, long VideoLength, long VideoModified, long AudioLength, long AudioModified);
        private readonly string path;
        private readonly object gate = new();
        internal VideoAudioLinks(string storagePath = null) => path = storagePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio", "VideoAudioLinks.json");
        private Dictionary<string, Link> Read()
        {
            if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new InvalidDataException("Video audio link file exceeds 2 MiB.");
                return new(JsonSerializer.Deserialize<Dictionary<string, Link>>(File.ReadAllText(path)) ?? new(), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            { Logger.Warning("Video audio links: " + error.Message); return new(StringComparer.OrdinalIgnoreCase); }
        }
        internal Link Find(string video)
        {
            lock (gate)
            {
                try
                {
                    if (!Read().TryGetValue(Path.GetFullPath(video), out var link) || link == null || string.IsNullOrWhiteSpace(link.AudioPath) || link.Track < 1) return null;
                    var source = new FileInfo(video); var audio = new FileInfo(link.AudioPath);
                    return source.Exists && audio.Exists && source.Length == link.VideoLength && source.LastWriteTimeUtc.Ticks == link.VideoModified &&
                        audio.Length == link.AudioLength && audio.LastWriteTimeUtc.Ticks == link.AudioModified ? link : null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                { Logger.Warning("Video audio link ignored: " + error.Message); return null; }
            }
        }
        internal void Remember(string video, string audio, int track)
        {
            // Staged Unity resources have a new temporary identity on every open.
            if (video.Contains("AnimeStudio-Audio-", StringComparison.OrdinalIgnoreCase)) return;
            var source = new FileInfo(video); var sound = new FileInfo(audio);
            if (!source.Exists || !sound.Exists) return;
            lock (gate)
            {
                var links = Read();
                if (links.Count >= 2048 && !links.ContainsKey(source.FullName)) return;
                links[source.FullName] = new(sound.FullName, Math.Max(1, track), source.Length, source.LastWriteTimeUtc.Ticks, sound.Length, sound.LastWriteTimeUtc.Ticks);
                Save(links);
            }
        }
        internal void Forget(string video)
        { lock (gate) { var links = Read(); if (links.Remove(Path.GetFullPath(video))) Save(links); } }
        private void Save(Dictionary<string, Link> links)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temporary, JsonSerializer.Serialize(links)); File.Move(temporary, path, overwrite: true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
