using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.CompilerServices;

namespace AnimeStudio
{
    // Unity Timeline serialized fields, checked against the shipped ZZZ audio
    // timelines and Unity's com.unity.timeline TrackAsset/TimelineClip sources.
    public static class ZzzTimelineAudio
    {
        public sealed record Cue(string Event, double Start, double ClipIn, double Duration);
        private sealed class Index
        {
            internal int Count = -1;
            internal ILookup<string, CatalogAsset> Assets;
        }
        private static readonly ConditionalWeakTable<FolderAssetCatalog, Index> indexes = new();
        public static Cue[] Read(string video, FolderAssetCatalog catalog, string language, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var cues = ReadCatalog(video, catalog, language, token);
            if (cues != null) return cues;
            string root = ZzzVideoAudio.FindRoot(video);
            if (root == null) return null;
            string name = Path.GetFileNameWithoutExtension(video) + "_Timeline";
            var sources = FolderAssetCatalog.FindCachedTimelineSources(root, name, token);
            if (sources.Length == 0) return null;
            Logger.Info("Reading original ZZZ audio timeline from " + sources.Length + " indexed source bundle(s).");
            // Only the named timeline's bundles are opened, even when the user
            // opened just Video or a single USM. No workspace assets are restored.
            using var audioCatalog = new FolderAssetCatalog(catalog?.Game.Type.IsZZZGroup() == true
                ? catalog.Game : GameManager.GetGameByType(GameType.ZZZ)) { UnityVersion = catalog?.UnityVersion ?? string.Empty };
            audioCatalog.BuildSources(sources, false, token);
            return ReadCatalog(video, audioCatalog, language, token);
        }
        private static Cue[] ReadCatalog(string video, FolderAssetCatalog catalog, string language, CancellationToken token)
        {
            if (catalog == null || !catalog.Game.Type.IsZZZGroup()) return null;
            string name = Path.GetFileNameWithoutExtension(video) + "_Timeline";
            var index = indexes.GetValue(catalog, _ => new Index());
            CatalogAsset[] matches;
            lock (index)
            {
                if (index.Count != catalog.TotalCount)
                {
                    var assets = catalog.FindAssets(a => a.Type == ClassIDType.MonoBehaviour && a.Name.EndsWith("_Timeline", StringComparison.OrdinalIgnoreCase), 25000, token);
                    if (assets.Count == 25000) throw new NotSupportedException("Too many audio timeline candidates in this workspace.");
                    index.Assets = assets.ToLookup(a => a.Name, StringComparer.OrdinalIgnoreCase); index.Count = catalog.TotalCount;
                }
                matches = index.Assets[name].Where(a => File.Exists(a.Source)).DistinctBy(a => (a.SerializedFileName, a.PathID)).ToArray();
            }
            if (matches.Length == 0) return null;
            if (matches.Length > 1) throw new NotSupportedException("Multiple original audio timelines match this video.");
            using var session = new CatalogAssetSession(catalog);
            if (session.Load(matches[0], token) is not MonoBehaviour timeline) return null;
            return Read(timeline, language, token);
        }
        public static Cue[] Read(MonoBehaviour timeline, string language, CancellationToken token = default)
        {
            var cues = new List<Cue>(); var visited = new HashSet<(SerializedFile, long)>();
            MonoBehaviour Resolve(BinaryReader r, MonoBehaviour owner)
            {
                var pointer = new PPtr<MonoBehaviour>(r.ReadInt32(), r.ReadInt64(), owner.assetsFile);
                if (pointer.IsNull) return null;
                if (!pointer.TryGet(out var value)) throw new FileNotFoundException("Missing audio timeline dependency: " + pointer.m_PathID);
                return value;
            }
            void Curve(BinaryReader r)
            {
                int count = Count(r); Skip(r, checked(count * 28L + 12));
            }
            void Track(MonoBehaviour track)
            {
                if (track == null || !visited.Add((track.assetsFile, track.m_PathID))) return;
                token.ThrowIfCancellationRequested();
                if (visited.Count > 512) throw new InvalidDataException("Audio timeline graph exceeds 512 tracks.");
                if (track.Name is "CH" or "CN" or "EN" or "JP" or "KR")
                    if (!track.Name.Equals(language, StringComparison.OrdinalIgnoreCase)) return;
                using var r = Payload(track);
                if (r.ReadInt32() != 3) throw new NotSupportedException("Unsupported Unity audio track serialization version.");
                Skip(r, 12); // Legacy animation clip.
                r.ReadBoolean(); Align(r); bool muted = r.ReadBoolean(); Align(r);
                Text(r); Skip(r, 24); // Custom type, curves, parent.
                int children = Count(r); var subtracks = new List<MonoBehaviour>();
                for (int i = 0; i < children; i++) subtracks.Add(Resolve(r, track));
                Text(r); // Persistent track GUID.
                int clips = Count(r);
                for (int i = 0; i < clips; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (r.ReadInt32() != 1) throw new NotSupportedException("Unsupported Unity timeline clip version.");
                    double start = r.ReadDouble(), clipIn = r.ReadDouble(); var asset = Resolve(r, track);
                    double duration = r.ReadDouble(), speed = r.ReadDouble(); Skip(r, 12 + 32);
                    Curve(r); Curve(r); Skip(r, 8);
                    int names = Count(r); for (int j = 0; j < names; j++) Text(r);
                    Skip(r, 12); r.ReadBoolean(); Align(r); Skip(r, 8 + 16); Text(r);
                    if (muted || asset == null) continue;
                    if (!asset.m_Script.TryGet(out var script)) throw new FileNotFoundException("Missing original timeline clip script.");
                    // Mixed cinematic timelines also contain animation, subtitle
                    // and camera clips. Their payload is not a Wwise event string.
                    if (script.m_ClassName != "WwiseAudioClip") continue;
                    if (!double.IsFinite(start) || !double.IsFinite(clipIn) || !double.IsFinite(duration) || start < 0 || clipIn < 0 || duration <= 0 || Math.Abs(speed - 1) > 1e-8)
                        throw new NotSupportedException("Invalid or time-scaled audio timeline clip.");
                    using var ar = Payload(asset); string eventName = Text(ar);
                    if (!eventName.StartsWith("Play_", StringComparison.Ordinal)) continue;
                    cues.Add(new(eventName, start, clipIn, duration));
                    if (cues.Count > 256) throw new NotSupportedException("Video audio timeline exceeds 256 cues.");
                }
                if (!muted) foreach (var child in subtracks) Track(child);
            }
            using (var r = Payload(timeline))
            {
                if (r.ReadInt32() != 0) throw new NotSupportedException("Unsupported Unity audio timeline version.");
                int tracks = Count(r); var roots = new List<MonoBehaviour>();
                for (int i = 0; i < tracks; i++) roots.Add(Resolve(r, timeline));
                foreach (var root in roots) Track(root);
            }
            return cues.OrderBy(c => c.Start).ToArray();
        }
        private static BinaryReader Payload(MonoBehaviour mono)
        {
            if (mono.byteSize > 4 * 1024 * 1024) throw new NotSupportedException("Audio timeline metadata exceeds 4 MiB.");
            var r = new BinaryReader(new MemoryStream(mono.GetRawData(), false));
            // Modern Windows Unity MonoBehaviour: GameObject, enabled, script, name.
            Skip(r, mono.platform == BuildTarget.NoTarget ? 32 : 28); Text(r);
            return r;
        }
        private static void Align(BinaryReader r) => Skip(r, (4 - r.BaseStream.Position % 4) % 4);
        private static void Skip(BinaryReader r, long count)
        { if (count < 0 || count > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException("Truncated audio timeline."); r.BaseStream.Position += count; }
        private static int Count(BinaryReader r)
        { int count = r.ReadInt32(); if (count < 0 || count > 10000) throw new InvalidDataException("Invalid audio timeline array count."); return count; }
        private static string Text(BinaryReader r)
        { int count = Count(r); if (count > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException(); var text = System.Text.Encoding.UTF8.GetString(r.ReadBytes(count)); Align(r); return text; }
    }
}
