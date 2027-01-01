using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.UE4.Assets.Exports.Wwise;
using CUE4Parse.UE4.Wwise;
using CUE4Parse.UE4.Wwise.Objects.HIRC.Containers;
using Serilog;

namespace FModel;

internal sealed class StudioVideoAudio : IDisposable
{
    internal sealed class Track
    {
        public uint Id;
        public string Name, Language, Events;
        public GameFile Entry;
        public bool DefaultEnabled;
        public bool Dialogue;
        public double Offset, SourceStart;
        public override string ToString() => Name;
    }

    // Match a complete WuWa movie ID, never just a character name or arbitrary substring.
    internal static Track[] Discover(AbstractVfsFileProvider provider, GameFile movie, CancellationToken token)
    {
        var match = Regex.Match(movie.NameWithoutExtension, @"^(M\d+(?:_\d+_\d+)?)(?:_\d+)?(?:_(?:Nanzhu|Nvzhu))?$", RegexOptions.IgnoreCase);
        if (!match.Success || !movie.Path.Contains("/Aki/Movies/", StringComparison.OrdinalIgnoreCase)) return [];
        var id = match.Groups[1].Value;
        var pattern = new Regex(@"(?:^|_)" + Regex.Escape(id) + @"(?:_|$)", RegexOptions.IgnoreCase);
        var candidates = provider.Files.Values.Where(f => f.Path.Contains("/WwiseAudio/Events/", StringComparison.OrdinalIgnoreCase) &&
            f.Path.Contains(id, StringComparison.OrdinalIgnoreCase) && f.Path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
            pattern.IsMatch(f.NameWithoutExtension))
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderBy(f => f.Path).Take(32).ToArray();
        var tracks = new Dictionary<(uint, string), Track>();
        var female = movie.NameWithoutExtension.EndsWith("_Nvzhu", StringComparison.OrdinalIgnoreCase);
        var male = movie.NameWithoutExtension.EndsWith("_Nanzhu", StringComparison.OrdinalIgnoreCase);
        foreach (var entry in candidates)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                provider.Files.TryGetValue(entry.Path, out var current);
                foreach (var ev in provider.LoadPackage(current ?? entry).GetExports().OfType<UAkAudioEvent>())
                {
                    if (ev.EventCookedData is not { } cooked) continue;
                    foreach (var (language, localized) in cooked.EventLanguageMap)
                    {
                        if (localized is not { } data) continue;
                        var lang = language.LanguageName.Text ?? "Unknown";
                        var generated = entry.Path[..entry.Path.IndexOf("/WwiseAudio/", StringComparison.OrdinalIgnoreCase)] + "/WwiseAudio_Generated/";
                        var timing = new Dictionary<uint, (double Start, double Trim)>();
                        foreach (var bank in data.SoundBanks)
                        {
                            if (!provider.Files.TryGetValue(generated + bank.SoundBankPathName.Text, out var bankFile)) continue;
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                using var ar = new FWwiseArchive(bankFile.CreateReader());
                                var reader = new WwiseReader(ar, new WwiseGameFileSource(bankFile));
                                foreach (var track in (reader.Hierarchies ?? []).Select(h => h.Data).OfType<HierarchyMusicTrack>())
                                    foreach (var group in track.Playlist.GroupBy(p => p.SourceId).Where(g => g.Count() == 1))
                                    {
                                        var clip = group.First();
                                        if (double.IsFinite(clip.PlayAt) && double.IsFinite(clip.BeginTrimOffset))
                                            timing.TryAdd(group.Key, (clip.PlayAt / 1000, clip.BeginTrimOffset / 1000));
                                    }
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) { Log.Warning(ex, "Could not read movie audio placement: {Bank}", bankFile.Path); }
                        }
                        foreach (var media in data.Media)
                        {
                            token.ThrowIfCancellationRequested();
                            var debug = media.DebugName.Text ?? "";
                            if (Path.GetFileNameWithoutExtension(debug.Replace('\\', '/')).StartsWith("silence", StringComparison.OrdinalIgnoreCase)) continue;
                            if ((female && debug.EndsWith("_mixed_m.wav", StringComparison.OrdinalIgnoreCase)) ||
                                (male && debug.EndsWith("_mixed_f.wav", StringComparison.OrdinalIgnoreCase))) continue;
                            if (!provider.Files.TryGetValue(generated + media.MediaPathName.Text, out var audio)) continue;
                            // Shared SFX/music are repeated in each language map but are one physical media.
                            var key = (media.MediaId, audio.Path);
                            if (tracks.TryGetValue(key, out var prior)) { prior.Events += ", " + entry.NameWithoutExtension; continue; }
                            var vocal = debug.Contains("lyric", StringComparison.OrdinalIgnoreCase);
                            var sfx = debug.Contains("sfx", StringComparison.OrdinalIgnoreCase);
                            var music = debug.Contains("music", StringComparison.OrdinalIgnoreCase);
                            var dialogue = debug.Contains("_vo_", StringComparison.OrdinalIgnoreCase);
                            var shared = Regex.IsMatch(media.MediaPathName.Text ?? "", @"^Media/\d+\.wem$", RegexOptions.IgnoreCase);
                            var trackLanguage = shared ? "SFX" : lang;
                            var name = Path.GetFileNameWithoutExtension(debug.Replace('\\', '/'));
                            var track = new Track { Id = media.MediaId, Entry = audio, Language = trackLanguage, Events = entry.NameWithoutExtension, Dialogue = dialogue,
                                Name = $"{(vocal ? "Vocal" : sfx ? "SFX" : music ? "Music" : dialogue ? "Dialogue" : "Audio")} · {name} · {trackLanguage}",
                                // Vocal/state/language variants are offered explicitly, not blindly mixed.
                                DefaultEnabled = shared && !vocal && (sfx || music) };
                            if (timing.TryGetValue(media.MediaId, out var placement))
                            { track.Offset = placement.Start; track.SourceStart = Math.Max(0, placement.Trim); }
                            tracks.Add(key, track);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Warning(ex, "Could not resolve movie audio event {Event}", entry.Path); }
        }
        var languages = tracks.Values.Where(t => t.Dialogue).Select(t => t.Language).Distinct().ToArray();
        var preferred = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (!languages.Contains(preferred, StringComparer.OrdinalIgnoreCase))
            preferred = languages.Contains("ko") ? "ko" : languages.OrderBy(l => l, StringComparer.Ordinal).FirstOrDefault();
        // One mixed dialogue for the selected protagonist and one language; never stack languages.
        foreach (var group in tracks.Values.Where(t => t.Dialogue).GroupBy(t => t.Language))
            if (group.Count() == 1 && group.Key.Equals(preferred, StringComparison.OrdinalIgnoreCase)) group.First().DefaultEnabled = true;
        return tracks.Values.OrderBy(t => t.Name).ToArray();
    }

    private sealed class Voice
    {
        public Track Track;
        public CheckBox Check;
        public TextBlock State;
        public MediaPlayer Player;
        public StudioVideoFile Wave;
        public bool Opened, Playing, Loading;
    }
    private readonly List<Voice> voices = new();
    private readonly Func<(TimeSpan Position, bool Playing, double Volume)> clock;
    private readonly CancellationTokenSource lifetime = new();
    private bool disposed, active;
    private long generation;
    public Border View { get; }

    internal StudioVideoAudio(Track[] tracks, Func<(TimeSpan, bool, double)> clock)
    {
        this.clock = clock;
        var rows = new StackPanel();
        rows.Children.Add(new TextBlock { Text = $"RELATED AUDIO ({tracks.Length})", FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 5) });
        rows.Children.Add(new TextBlock { Text = "Related Wwise audio · event time starts at video 0; adjust offset if needed. Vocal/language variants are optional.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) });
        foreach (var track in tracks)
        {
            var voice = new Voice { Track = track };
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var offset = new TextBox { Text = track.Offset.ToString("0.###", CultureInfo.InvariantCulture), Width = 65, Margin = new Thickness(6, 0, 4, 0),
                ToolTip = "Start offset in seconds. Positive = audio starts later; negative = earlier." };
            DockPanel.SetDock(offset, Dock.Right); row.Children.Add(offset);
            var seconds = new TextBlock { Text = "Offset (s)", VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(seconds, Dock.Right); row.Children.Add(seconds);
            voice.State = new TextBlock { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(voice.State, Dock.Right); row.Children.Add(voice.State);
            voice.Check = new CheckBox { Content = track.Name, IsChecked = track.DefaultEnabled, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Media {track.Id}\n{track.Entry.Path}\nEvents: {track.Events}" };
            row.Children.Add(voice.Check); rows.Children.Add(row); voices.Add(voice);
            voice.Check.Checked += (_, _) => { if (active) _ = Prepare(voice); };
            voice.Check.Unchecked += (_, _) => { voice.Player?.Pause(); voice.Playing = false; };
            void SetOffset()
            {
                if (double.TryParse(offset.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && Math.Abs(value) <= 86400)
                { track.Offset = value; Sync(true); }
                else offset.Text = track.Offset.ToString("0.###", CultureInfo.InvariantCulture);
            }
            offset.LostKeyboardFocus += (_, _) => SetOffset();
            offset.KeyDown += (_, args) => { if (args.Key == System.Windows.Input.Key.Enter) { SetOffset(); args.Handled = true; } };
        }
        var languages = tracks.Where(t => t.Dialogue).Select(t => t.Language).Distinct().OrderBy(l => l).ToArray();
        if (languages.Length > 0)
        {
            var languageRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 7) };
            languageRow.Children.Add(new TextBlock { Text = "Dialogue language", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            var language = new ComboBox { ItemsSource = languages, Width = 110, SelectedItem = tracks.FirstOrDefault(t => t.Dialogue && t.DefaultEnabled)?.Language,
                ToolTip = "Switch dialogue language. Shared effects and music remain selected." };
            languageRow.Children.Add(language); rows.Children.Insert(1, languageRow);
            language.SelectionChanged += (_, _) =>
            {
                var selected = language.SelectedItem as string;
                // Turn the old voice off first so no two languages can overlap while decoding.
                foreach (var voice in voices.Where(v => v.Track.Dialogue)) voice.Check.IsChecked = false;
                foreach (var voice in voices.Where(v => v.Track.Dialogue && v.Track.Language == selected)) voice.Check.IsChecked = true;
            };
        }
        View = new Border { Margin = new Thickness(12, 5, 12, 4),
            Child = new ScrollViewer { Content = rows, MaxHeight = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        View.Visibility = tracks.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void Activate(bool allowExternalAudio)
    {
        active = allowExternalAudio;
        View.IsEnabled = allowExternalAudio;
        View.ToolTip = allowExternalAudio ? null : "This MP4 has embedded audio; external tracks are disabled to avoid duplicate playback.";
        if (!active) return;
        foreach (var voice in voices.Where(v => v.Check.IsChecked == true)) _ = Prepare(voice);
    }

    internal StudioVideoExportTrack[] CaptureExportTracks() => voices.Where(v => v.Check.IsChecked == true)
        .Select(v => new StudioVideoExportTrack(v.Track.Entry, v.Track.Name, v.Track.Offset, v.Track.SourceStart)).ToArray();

    private async Task Prepare(Voice voice)
    {
        if (disposed || !active || voice.Loading) return;
        if (voice.Wave != null) { OpenPlayer(voice); Sync(true); return; }
        voice.Loading = true; voice.State.Text = "Decoding…";
        var request = generation;
        var token = lifetime.Token;
        StudioVideoFile wave = null;
        try
        {
            wave = await Task.Run(() =>
            {
                using var source = StudioVideoFile.Extract(voice.Track.Entry, token);
                return StudioWaveDecoder.Decode(source.FilePath, token);
            }, token);
            if (disposed) return;
            voice.Wave = wave; wave = null;
            voice.State.Text = "Ready";
            if (active && generation == request && voice.Check.IsChecked == true) OpenPlayer(voice);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!disposed) { voice.State.Text = "Failed (toggle to retry)"; voice.State.ToolTip = ex.Message; }
            Log.Warning(ex, "Movie audio failed: {MediaId}", voice.Track.Id);
        }
        finally
        {
            wave?.Dispose(); voice.Loading = false;
            // A decode can finish after a tab was unloaded and reloaded.
            if (!disposed && active && voice.Wave != null && voice.Player == null && voice.Check.IsChecked == true) OpenPlayer(voice);
        }
    }

    private void OpenPlayer(Voice voice)
    {
        if (voice.Player != null || voice.Wave == null || !active) return;
        var player = voice.Player = new MediaPlayer { Volume = 0 };
        player.MediaOpened += (_, _) =>
        {
            if (disposed || !ReferenceEquals(player, voice.Player)) return;
            voice.Opened = true; voice.State.Text = "Ready"; Sync(true);
        };
        player.MediaFailed += (_, args) =>
        {
            if (!ReferenceEquals(player, voice.Player)) return;
            voice.State.Text = "Playback failed"; voice.State.ToolTip = args.ErrorException.Message;
            voice.Opened = false; voice.Playing = false; player.Close(); voice.Player = null;
            Log.Warning(args.ErrorException, "Movie audio output failed: {MediaId}", voice.Track.Id);
        };
        player.Open(new Uri(voice.Wave.FilePath));
    }

    internal void Sync(bool force = false)
    {
        if (disposed || !active) return;
        var current = clock();
        foreach (var voice in voices)
        {
            if (!voice.Opened || voice.Player == null) continue;
            var position = current.Position.TotalSeconds - voice.Track.Offset + voice.Track.SourceStart;
            var duration = voice.Player.NaturalDuration.HasTimeSpan ? voice.Player.NaturalDuration.TimeSpan.TotalSeconds : double.MaxValue;
            var enabled = voice.Check.IsChecked == true;
            var inside = position >= voice.Track.SourceStart && position < duration;
            var shouldPlay = current.Playing && enabled && inside;
            voice.Player.Volume = Math.Clamp(current.Volume, 0, 1);
            if (force || shouldPlay != voice.Playing || (shouldPlay && Math.Abs(voice.Player.Position.TotalSeconds - position) > .15))
                voice.Player.Position = TimeSpan.FromSeconds(Math.Clamp(position, 0, duration));
            if (shouldPlay && !voice.Playing) voice.Player.Play();
            else if (!shouldPlay && voice.Playing) voice.Player.Pause();
            voice.Playing = shouldPlay;
        }
    }

    internal void Suspend()
    {
        active = false; generation++;
        foreach (var voice in voices)
        { voice.Player?.Close(); voice.Player = null; voice.Opened = voice.Playing = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; lifetime.Cancel(); Suspend();
        foreach (var voice in voices) { voice.Wave?.Dispose(); voice.Wave = null; }
        lifetime.Dispose();
    }
}
