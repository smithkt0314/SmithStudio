using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    // Reads only PCK tables and the selected event's HIRC. Audio stays on disk.
    // Wwise bank v135 layout checked against the installed ZZZ banks and wwiser's
    // annotated dumps (https://github.com/bnnm/wwiser); no Wwise runtime is required.
    public static class ZzzVideoAudio
    {
        public sealed record Media(string Path, long Offset, long Length, uint Id, bool Localized, double Delay, double VolumeDb, double ClipIn = 0, double Duration = 3600);
        public sealed record Plan(string Event, string Language, Media[] Media, bool HasEffects = false, string Warning = null);
        private sealed record Range(string Path, ulong Id, long Offset, long Length);
        private sealed record Node(byte Type, byte[] Data);
        private sealed class Parameters
        {
            internal uint Parent;
            internal double Volume, Delay;
            internal bool Effects;
        }
        private static readonly object gate = new();
        private static string indexedRoot, fingerprint;
        private static Range[] banks = Array.Empty<Range>();
        private static readonly Dictionary<uint, Range> eventBanks = new();

        public static string FindRoot(string video)
        {
            if (string.IsNullOrEmpty(video)) return null;
            for (var directory = new FileInfo(video).Directory; directory != null; directory = directory.Parent)
                if ((directory.Name.Equals("StreamingAssets", StringComparison.OrdinalIgnoreCase) || directory.Name.Equals("Persistent", StringComparison.OrdinalIgnoreCase)) &&
                    directory.Parent?.Name.Equals("ZenlessZoneZero_Data", StringComparison.OrdinalIgnoreCase) == true)
                    return Path.Combine(directory.Parent.FullName, "StreamingAssets");
            return null;
        }

        private static string[] AudioDirectories(string root, string language = null)
        {
            string suffix = Path.Combine("Audio", "Windows", "Full", language ?? "");
            return new[] { Path.Combine(Path.GetDirectoryName(root), "Persistent", suffix), Path.Combine(root, suffix) }
                .Where(Directory.Exists).ToArray();
        }

        public static uint EventId(string name)
        {
            uint hash = 2166136261;
            foreach (byte value in Encoding.UTF8.GetBytes(name.ToLowerInvariant())) hash = unchecked(hash * 16777619) ^ value;
            return hash;
        }
        private static string LanguageDirectory(string audio)
        {
            var folders = Directory.GetDirectories(audio).Where(d => Directory.EnumerateFiles(d, "*.pck").Any())
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray();
            return folders.FirstOrDefault(d => Path.GetFileName(d).Equals("Kr", StringComparison.OrdinalIgnoreCase)) ?? folders.FirstOrDefault();
        }
        public static string Language(string video)
        {
            string root = FindRoot(video); if (root == null) return null;
            string audio = Path.Combine(root, "Audio", "Windows", "Full");
            if (!Directory.Exists(audio)) return null;
            string language = Path.GetFileName(LanguageDirectory(audio));
            return language?.ToUpperInvariant() switch { "CN" => "CH", var code => code };
        }

        public static Plan Find(string video, CancellationToken token = default, ZzzTimelineAudio.Cue[] cues = null)
        {
            string root = FindRoot(video);
            if (root == null) return null;
            string audio = Path.Combine(root, "Audio", "Windows", "Full");
            if (!Directory.Exists(audio)) return null;
            string eventName = "Play_" + Path.GetFileNameWithoutExtension(video);
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                var language = LanguageDirectory(audio);
                var commonDirectories = AudioDirectories(root);
                var voiceDirectories = language == null ? Array.Empty<string>() : AudioDirectories(root, Path.GetFileName(language));
                // Hotfix event definitions and media override the released bank.
                var packages = commonDirectories.SelectMany(d => Directory.GetFiles(d, "*.pck").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    .Concat(voiceDirectories.SelectMany(d => Directory.GetFiles(d, "*.pck")
                        .Where(p => Path.GetFileName(p).StartsWith("SoundBank", StringComparison.OrdinalIgnoreCase) ||
                            Path.GetFileName(p) is "Hotfix.pck" or "Patch.pck").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))).ToArray();
                string stamp = string.Join("|", packages.Select(p => { var f = new FileInfo(p); return p + ":" + f.Length + ":" + f.LastWriteTimeUtc.Ticks; }));
                if (root != indexedRoot || fingerprint != stamp)
                {
                    var ranges = new List<Range>();
                    foreach (var package in packages) ranges.AddRange(ReadTable(package, 0, token));
                    banks = ranges.ToArray(); eventBanks.Clear(); indexedRoot = root; fingerprint = stamp;
                }
                var schedule = cues?.Length > 0 ? cues : new[] { new ZzzTimelineAudio.Cue(eventName, 0, 0, 3600) };
                if (eventBanks.Count > 512) eventBanks.Clear();
                var wanted = schedule.Select(c => EventId(c.Event)).Where(id => !eventBanks.ContainsKey(id)).ToHashSet();
                if (wanted.Count > 0)
                {
                    foreach (var group in banks.GroupBy(b => b.Path))
                    {
                        using var file = File.OpenRead(group.Key);
                        foreach (var candidate in group)
                        {
                            token.ThrowIfCancellationRequested();
                            IndexEvents(file, candidate, wanted);
                            if (wanted.Count == 0) break;
                        }
                        if (wanted.Count == 0) break;
                    }
                }
                if (wanted.Count > 0)
                {
                    if (cues == null) return null;
                    if (schedule.All(c => wanted.Contains(EventId(c.Event))))
                        throw new FileNotFoundException("Missing Wwise timeline events: " + string.Join(", ", schedule.Select(c => c.Event).Take(5)));
                }
                string warning = wanted.Count == 0 ? null : "일부 이벤트를 찾지 못함: " +
                    string.Join(", ", schedule.Where(c => wanted.Contains(EventId(c.Event))).Select(c => c.Event).Distinct().Take(5));
                Dictionary<uint, Node> nodes = null;
                var sounds = new List<(uint Id, bool Localized, double Delay, double Volume, double ClipIn, double Duration)>();
                var visiting = new HashSet<uint>();
                ZzzTimelineAudio.Cue currentCue = null;
                bool hasEffects = false;
                void Walk(uint id, double delay = 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (!visiting.Add(id) || visiting.Count > 64) throw new InvalidDataException("Wwise event graph contains a cycle or is too deep.");
                    try
                    {
                        if (!nodes.TryGetValue(id, out var node)) throw new NotSupportedException($"Wwise object {id} is in an unresolved dependency bank.");
                        using var r = new BinaryReader(new MemoryStream(node.Data, false));
                        r.ReadUInt32();
                        if (node.Type == 4)
                        {
                            int count = Variable(r); if (count > 256) throw new InvalidDataException("Too many Wwise actions.");
                            for (int i = 0; i < count; i++) Walk(r.ReadUInt32(), delay);
                            return;
                        }
                        if (node.Type == 3)
                        {
                            ushort action = r.ReadUInt16(); uint target = r.ReadUInt32(); r.ReadByte();
                            var properties = Properties(r);
                            if ((action >> 8) is 4 or 0x21) Walk(target, delay + properties.Delay);
                            return; // Stop/seek actions are not additional simultaneous sounds.
                        }
                        uint mediaId = 0; bool localized = false;
                        if (node.Type == 2)
                        {
                            uint codec = r.ReadUInt32(); r.ReadByte(); mediaId = r.ReadUInt32(); r.ReadUInt32(); localized = (r.ReadByte() & 1) != 0;
                            if (codec != 0x40001 && codec != 0x10001 && codec != 0x20001)
                                throw new NotSupportedException($"Wwise codec/source {codec:X8} needs a game-provided source.");
                        }
                        else if (node.Type is not (6 or 7 or 9)) throw new NotSupportedException($"Wwise container type {node.Type} is not supported for video audio.");
                        var parameters = BaseParameters(r);
                        hasEffects |= parameters.Effects;
                        if (node.Type == 2)
                        {
                            double volume = parameters.Volume;
                            uint parent = parameters.Parent; var parents = new HashSet<uint>();
                            while (parent != 0 && nodes.TryGetValue(parent, out var ancestor) && ancestor.Type is 6 or 7 or 9)
                            {
                                if (!parents.Add(parent)) throw new InvalidDataException("Wwise parent cycle.");
                                using var ar = new BinaryReader(new MemoryStream(ancestor.Data, false)); ar.ReadUInt32();
                                var inherited = BaseParameters(ar); volume += inherited.Volume; parent = inherited.Parent;
                                hasEffects |= inherited.Effects;
                            }
                            sounds.Add((mediaId, localized, delay + parameters.Delay, volume, currentCue.ClipIn, currentCue.Duration));
                            if (sounds.Count > 256) throw new NotSupportedException("Video event exceeds 256 sounds.");
                            return;
                        }
                        delay += parameters.Delay;
                        if (node.Type == 6)
                        {
                            r.ReadByte(); r.ReadUInt32(); uint selected = r.ReadUInt32(); r.ReadByte();
                            Children(r); int count = Count(r); uint[] chosen = null;
                            for (int i = 0; i < count; i++) { uint state = r.ReadUInt32(); var children = Children(r); if (state == selected) chosen = children; }
                            if (chosen == null) throw new NotSupportedException("Wwise switch has no default branch.");
                            foreach (uint child in chosen) Walk(child, delay);
                        }
                        else
                        {
                            var children = Children(r);
                            if (node.Type == 9 && r.ReadUInt32() != 0) throw new NotSupportedException("Wwise RTPC blend layers need game parameters.");
                            foreach (uint child in children) Walk(child, delay);
                        }
                    }
                    finally { visiting.Remove(id); }
                }
                var loaded = new Dictionary<Range, Dictionary<uint, Node>>();
                foreach (var cue in schedule)
                {
                    if (wanted.Contains(EventId(cue.Event))) continue;
                    currentCue = cue; var bank = eventBanks[EventId(cue.Event)];
                    if (!loaded.TryGetValue(bank, out nodes)) { nodes = ReadNodes(bank, token); loaded.Add(bank, nodes); }
                    Walk(EventId(cue.Event), cue.Start);
                }
                if (sounds.Count == 0) return null;
                var commonMedia = FindMedia(commonDirectories, sounds.Where(s => !s.Localized).Select(s => s.Id).ToHashSet(), token);
                var voiceMedia = FindMedia(voiceDirectories, sounds.Where(s => s.Localized).Select(s => s.Id).ToHashSet(), token);
                var media = new List<Media>();
                foreach (var sound in sounds)
                {
                    string directory = sound.Localized ? language : audio;
                    if (directory == null) throw new FileNotFoundException("The installed voice-language package is missing.");
                    if (!(sound.Localized ? voiceMedia : commonMedia).TryGetValue(sound.Id, out var found))
                        throw new FileNotFoundException($"Wwise media {sound.Id} ({Path.GetFileName(directory)}) is missing from the installed PCK files.");
                    // Timeline Wwise clips post events; a one-second trigger clip does
                    // not truncate the sound posted by that event.
                    media.Add(new(found.Path, found.Offset, found.Length, sound.Id, sound.Localized, sound.Delay, sound.Volume, sound.ClipIn));
                }
                return new(eventName, language == null ? "SFX" : Path.GetFileName(language), media.ToArray(), hasEffects, warning);
            }
        }

        private static Dictionary<uint, Range> FindMedia(string[] directories, HashSet<uint> wanted, CancellationToken token)
        {
            var result = new Dictionary<uint, Range>();
            if (wanted.Count == 0) return result;
            var packages = directories.SelectMany(d => Directory.GetFiles(d, "*.pck")
                .OrderBy(p => Path.GetFileName(p) is "Hotfix.pck" or "Patch.pck" ? 0 : 1)
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)).ToArray();
            foreach (var package in packages)
            foreach (var media in ReadTable(package, 1, token))
                if (media.Id <= uint.MaxValue && wanted.Remove((uint)media.Id)) result.Add((uint)media.Id, media);
            // Only use memory media if no complete streamed version exists. DIDX
            // prefetch fragments otherwise produce silent/truncated movie audio.
            foreach (var package in packages)
            {
                if (wanted.Count == 0) break;
                using var file = File.OpenRead(package); using var r = new BinaryReader(file);
                foreach (var bank in ReadTable(package, 0, token))
                {
                    if (wanted.Count == 0) break;
                    var chunks = Chunks(file, bank).ToArray();
                    var index = chunks.FirstOrDefault(c => c.Tag == 0x58444944); var data = chunks.FirstOrDefault(c => c.Tag == 0x41544144);
                    if (index.Size == 0 || data.Size == 0) continue;
                    if (index.Size % 12 != 0) throw new InvalidDataException("Invalid DIDX table.");
                    file.Position = index.Start;
                    for (int i = 0; i < index.Size / 12; i++)
                    {
                        token.ThrowIfCancellationRequested(); uint id = r.ReadUInt32(), offset = r.ReadUInt32(), size = r.ReadUInt32();
                        if (wanted.Remove(id))
                        {
                            if (offset > data.Size || size > data.Size - offset) throw new InvalidDataException("DIDX media exceeds DATA bounds.");
                            result.Add(id, new(package, id, data.Start + offset, size));
                        }
                    }
                }
            }
            return result;
        }

        private static IEnumerable<Range> ReadTable(string path, int table, CancellationToken token)
        {
            using var file = File.OpenRead(path); using var r = new BinaryReader(file);
            if (r.ReadUInt32() != 0x4B504B41) yield break;
            uint size = r.ReadUInt32(); if (r.ReadUInt32() != 1) throw new NotSupportedException("Unsupported PCK byte order.");
            uint languages = r.ReadUInt32(), bankBytes = r.ReadUInt32(), mediaBytes = r.ReadUInt32(), externalBytes = r.ReadUInt32();
            long end = 28L + languages + bankBytes + mediaBytes + externalBytes;
            if (end > file.Length || end > size + 8L) throw new InvalidDataException("Truncated PCK table.");
            long start = 28L + languages + (table == 0 ? 0 : bankBytes);
            uint bytes = table == 0 ? bankBytes : mediaBytes;
            file.Position = start; uint count = r.ReadUInt32();
            if (bytes < 4 || count > 1_000_000 || 4L + count * 20L > bytes) throw new InvalidDataException("Invalid PCK entry count.");
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested(); uint id = r.ReadUInt32(), block = r.ReadUInt32(), length = r.ReadUInt32(), address = r.ReadUInt32(); r.ReadUInt32();
                long offset = (long)block * address;
                if (offset < end || length > file.Length - offset) throw new InvalidDataException("PCK entry exceeds package bounds.");
                yield return new(path, id, offset, length);
            }
        }

        private static IEnumerable<(uint Tag, long Start, uint Size)> Chunks(Stream file, Range bank)
        {
            using var r = new BinaryReader(file, Encoding.UTF8, true);
            long end = bank.Offset + bank.Length;
            for (long p = bank.Offset; p + 8 <= end;)
            {
                file.Position = p; uint tag = r.ReadUInt32(), size = r.ReadUInt32();
                if (size > end - p - 8) throw new InvalidDataException("Truncated BNK chunk.");
                yield return (tag, p + 8, size); p += 8L + size;
            }
        }
        private static void IndexEvents(Stream file, Range bank, HashSet<uint> wanted)
        {
            using var r = new BinaryReader(file, Encoding.UTF8, true);
            bool version = false;
            foreach (var chunk in Chunks(file, bank))
            {
                if (chunk.Tag == 0x44484B42) { file.Position = chunk.Start; version = r.ReadUInt32() == 135; }
                if (!version || chunk.Tag != 0x43524948) continue;
                file.Position = chunk.Start; int count = Count(r); long end = chunk.Start + chunk.Size;
                for (int i = 0; i < count; i++)
                {
                    if (file.Position + 9 > end) throw new InvalidDataException("Truncated HIRC object.");
                    byte type = r.ReadByte(); uint size = r.ReadUInt32(); long next = file.Position + size;
                    if (size < 4 || next > end) throw new InvalidDataException("Invalid HIRC object size.");
                    uint id = r.ReadUInt32();
                    if (type == 4 && wanted.Remove(id)) eventBanks[id] = bank;
                    file.Position = next;
                }
            }
        }
        private static Dictionary<uint, Node> ReadNodes(Range bank, CancellationToken token)
        {
            using var file = File.OpenRead(bank.Path); using var r = new BinaryReader(file);
            var nodes = new Dictionary<uint, Node>();
            foreach (var chunk in Chunks(file, bank))
            {
                if (chunk.Tag != 0x43524948) continue;
                if (chunk.Size > 8 * 1024 * 1024) throw new NotSupportedException("HIRC metadata exceeds 8 MiB.");
                file.Position = chunk.Start; int count = Count(r); long end = chunk.Start + chunk.Size;
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested(); byte type = r.ReadByte(); uint size = r.ReadUInt32();
                    if (size < 4 || size > end - file.Position) throw new InvalidDataException("Invalid HIRC object.");
                    byte[] data = r.ReadBytes(checked((int)size));
                    nodes.Add(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data), new(type, data));
                }
            }
            return nodes;
        }
        private static int Count(BinaryReader r) { uint n = r.ReadUInt32(); if (n > 100_000) throw new InvalidDataException("Invalid Wwise count."); return (int)n; }
        private static uint[] Children(BinaryReader r) { int n = Count(r); var children = new uint[n]; for (int i = 0; i < n; i++) children[i] = r.ReadUInt32(); return children; }
        private static int Variable(BinaryReader r)
        {
            int value = 0;
            for (int i = 0; i < 5; i++) { byte b = r.ReadByte(); value = checked((value << 7) | (b & 127)); if ((b & 128) == 0) return value; }
            throw new InvalidDataException("Invalid Wwise variable integer.");
        }
        private static Parameters Properties(BinaryReader r)
        {
            var result = new Parameters(); int count = r.ReadByte(); var ids = r.ReadBytes(count);
            foreach (byte id in ids)
            {
                int bits = r.ReadInt32(); float value = BitConverter.Int32BitsToSingle(bits);
                if (id is 0 or 6) result.Volume += value;
                if (id == 0x0F) result.Delay += bits / 1000.0;
                if (id == 0x3B) result.Delay += value;
                if (id == 0x3A && bits != 1) throw new NotSupportedException("Looping Wwise sound needs a playback schedule.");
                if (id == 2 && value != 0 || id == 0x36 && value != 1) throw new NotSupportedException("Pitch/time-shifted Wwise audio is unsupported.");
            }
            int ranges = r.ReadByte(); if (ranges != 0) throw new NotSupportedException("Random Wwise property ranges need game state.");
            if (!double.IsFinite(result.Volume) || !double.IsFinite(result.Delay) || result.Delay < 0 || result.Delay > 3600) throw new InvalidDataException("Invalid Wwise playback properties.");
            return result;
        }
        private static Parameters BaseParameters(BinaryReader r)
        {
            r.ReadByte(); int effects = r.ReadByte();
            if (effects != 0) { r.ReadByte(); for (int i = 0; i < effects; i++) { r.ReadByte(); r.ReadUInt32(); r.ReadByte(); r.ReadByte(); } }
            r.ReadByte(); r.ReadUInt32(); uint parent = r.ReadUInt32(); r.ReadByte();
            var result = Properties(r); result.Parent = parent; result.Effects = effects != 0;
            byte positioning = r.ReadByte();
            if ((positioning & 3) == 3)
            {
                r.ReadByte(); // Spatialization flags; preview uses a centered listener.
                if (((positioning >> 5) & 3) != 0) throw new NotSupportedException("Wwise automated emitter paths require scene state.");
            }
            byte aux = r.ReadByte(); if ((aux & 8) != 0) for (int i = 0; i < 4; i++) r.ReadUInt32(); r.ReadUInt32();
            r.ReadByte(); r.ReadByte(); r.ReadUInt16(); r.ReadByte(); r.ReadByte();
            int stateProps = Variable(r); for (int i = 0; i < stateProps; i++) { Variable(r); r.ReadByte(); r.ReadByte(); }
            int groups = Variable(r);
            for (int i = 0; i < groups; i++) { r.ReadUInt32(); r.ReadByte(); int states = Variable(r); for (int j = 0; j < states; j++) { r.ReadUInt32(); r.ReadUInt32(); } }
            int curves = r.ReadUInt16();
            for (int i = 0; i < curves; i++) { r.ReadUInt32(); r.ReadByte(); r.ReadByte(); Variable(r); r.ReadUInt32(); r.ReadByte(); int points = r.ReadUInt16(); for (int j = 0; j < points; j++) { r.ReadSingle(); r.ReadSingle(); r.ReadUInt32(); } }
            return result;
        }
    }
}
