using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class MainForm
    {
        private AudioInput audioInput;
        private VgmAudioDecoder audioDecoder;
        private VgmAudioPlayback audioPlayback;
        private FMOD.Sound audioBankSound;
        private CancellationTokenSource audioPreviewCancellation;
        private NumericUpDown audioTrack;
        private Label audioTrackCount;
        private TextBox audioDescription;
        private Button exportAudioTrack;
        private bool updatingAudioTrack;
        private ListView audioTracks;
        private Label audioTracksStatus;
        private VgmAudioDecoder.Track[] audioTrackEntries = Array.Empty<VgmAudioDecoder.Track>();
        private CancellationTokenSource audioTracksCancellation;
        private AssetItem audioSourceItem;
        private ulong? audioHcaKey;
        private int audioHcaKeyTrack;

        private void InitializeAudioPreview()
        {
            try { AudioFileFormats.AddExtensions(VgmAudioDecoder.GetExtensions()); }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            { Logger.Warning("vgmstream unavailable; using FMOD audio support: " + error.Message); }
            audioTrack = new NumericUpDown { Minimum = 1, Maximum = 1, Value = 1, Width = 86, AccessibleName = "Audio track" };
            audioTrackCount = StudioUi.Label("/ 1");
            var export = exportAudioTrack = new Button { Text = "Export this track…", AutoSize = true, Enabled = false };
            var findKey = new Button { Text = "Find HCA key…", AutoSize = true };
            audioDescription = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Bottom, Height = 116, Font = StudioUi.Monospace, AccessibleName = "Audio format information" };
            audioTracks = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
                HideSelection = false, MultiSelect = false, VirtualMode = true, AccessibleName = "Audio tracks" };
            audioTracks.Columns.Add("#", 52); audioTracks.Columns.Add("Title / track name", 430);
            audioTracks.Columns.Add("Duration", 88); audioTracks.Columns.Add("Format", 150);
            audioTracks.RetrieveVirtualItem += (_, e) =>
            {
                var track = audioTrackEntries[e.ItemIndex];
                e.Item = new ListViewItem(new[] { (e.ItemIndex + 1).ToString(),
                    string.IsNullOrWhiteSpace(track?.Name) ? $"Track {e.ItemIndex + 1}" : track.Name,
                    track == null ? "…" : track.Duration <= 0 ? "—" : TimeSpan.FromSeconds(track.Duration).ToString(@"hh\:mm\:ss\.fff"),
                    track == null ? "" : track.SampleRate <= 0 ? "Select to inspect" : $"{track.SampleRate:N0} Hz / {track.Channels} ch" });
            };
            audioTracks.ItemSelectionChanged += async (_, e) =>
            {
                if (e.IsSelected && !updatingAudioTrack && audioSourceItem != null)
                    await OpenAudioPreviewAsync(audioSourceItem, e.ItemIndex + 1, autoPlay: true);
            };
            audioTracks.MouseClick += (_, e) =>
            {
                // Clicking the already-selected row does not raise a selection event.
                if (e.Button == MouseButtons.Left && audioPreviewCancellation == null && channel != null &&
                    audioTracks.HitTest(e.Location).Item?.Index == (int)audioTrack.Value - 1)
                    FMODplayButton_Click(audioTracks, EventArgs.Empty);
            };
            audioTracksStatus = StudioUi.Label("Tracks"); audioTracksStatus.Dock = DockStyle.Top;
            FMODpanel.Controls.Clear();
            FMODpanel.Padding = new Padding(16);
            var heading = StudioUi.Label("AUDIO PREVIEW", true);
            var tracks = StudioUi.Row(heading, StudioUi.Label("Track"), audioTrack, audioTrackCount, export);
            var controls = StudioUi.Row(FMODplayButton, FMODpauseButton, FMODstopButton, FMODloopButton, findKey);
            findKey.Click += async (_, _) =>
            {
                if (audioInput == null || audioSourceItem == null) return;
                var sourceItem = audioSourceItem;
                int track = (int)audioTrack.Value;
                using var lease = audioInput.Retain();
                channel?.setPaused(true); timer.Stop(); FMODstatusLabel.Text = "Paused";
                using var dialog = new HcaKeyFinderDialog(lease, track, sourceItem.Text);
                if (dialog.ShowDialog(this) == DialogResult.OK && dialog.SelectedKey is { } key && ReferenceEquals(sourceItem, audioSourceItem))
                    await OpenAudioPreviewAsync(sourceItem, track, hcaKey: key);
            };
            foreach (var button in new[] { FMODplayButton, FMODpauseButton, FMODstopButton }) { button.AutoSize = true; button.Size = new System.Drawing.Size(85, 34); }
            FMODloopButton.AutoSize = true;
            FMODvolumeBar.AutoSize = false; FMODvolumeBar.Size = new System.Drawing.Size(130, 28);
            FMODvolumeBar.TickStyle = TickStyle.None;
            var details = StudioUi.Row(FMODstatusLabel, FMODtimerLabel, StudioUi.Label("Volume"), FMODvolumeBar);
            FMODstatusLabel.AutoSize = FMODtimerLabel.AutoSize = true;
            FMODprogressBar.Dock = DockStyle.Top; FMODprogressBar.AutoSize = false; FMODprogressBar.Height = 32;
            FMODinfoLabel.Dock = DockStyle.Top; FMODinfoLabel.AutoSize = true; FMODinfoLabel.Padding = new Padding(0, 8, 0, 8);
            FMODcopyright.Dock = DockStyle.Bottom; FMODcopyright.AutoSize = true;
            FMODcopyright.Text = "Decoded by vgmstream / FMOD · Playback by FMOD";
            var top = StudioUi.Stack(DockStyle.Top, tracks, controls, details);
            FMODpanel.Controls.Add(audioTracks); FMODpanel.Controls.Add(audioDescription); FMODpanel.Controls.Add(FMODcopyright);
            FMODpanel.Controls.Add(audioTracksStatus);
            FMODpanel.Controls.Add(FMODinfoLabel); FMODpanel.Controls.Add(FMODprogressBar); FMODpanel.Controls.Add(top);
            StudioUi.Apply(FMODpanel); audioDescription.Font = StudioUi.Monospace;
            audioTrack.ValueChanged += async (_, _) =>
            {
                if (!updatingAudioTrack && audioSourceItem != null)
                    await OpenAudioPreviewAsync(audioSourceItem, (int)audioTrack.Value, autoPlay: true);
            };
            export.Click += async (_, _) =>
            {
                if (audioInput == null || audioDecoder == null) return;
                using var dialog = new SaveFileDialog { Title = "Export audio track", Filter = "Wave audio (*.wav)|*.wav",
                    FileName = Exporter.FixFileName(lastSelectedItem?.Text ?? "audio") + $"_{audioTrack.Value:0000}.wav" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                using var input = audioInput.Retain();
                var index = (int)audioTrack.Value;
                var key = index == audioHcaKeyTrack ? audioHcaKey : null;
                export.Enabled = false;
                try
                {
                    await Task.Run(() => { using var decoder = new VgmAudioDecoder(input.Path, index, key); decoder.ExportWave(dialog.FileName, overwrite: true); });
                    StatusStripUpdate("Exported audio track: " + dialog.FileName);
                }
                catch (Exception error) { Logger.Error(error.ToString()); StatusStripUpdate(error.Message); }
                finally { export.Enabled = audioDecoder != null; }
            };
        }

        private static AudioInput CreateAudioInput(AssetItem item, CancellationToken token) => item.IsVirtual
            ? AudioInput.FromFile(item.ExternalPath) : item.Asset is AudioClip clip ? AudioInput.FromClip(clip, token)
            : item.Asset is TextAsset text ? AudioInput.FromTextAsset(text, token)
            : throw new NotSupportedException("This asset is not an audio source.");

        private async Task OpenAudioPreviewAsync(AssetItem item, int subsong = 0, CancellationToken token = default, ulong? hcaKey = null, bool autoPlay = false)
        {
            ClearWorkspaceIssue();
            var changingTrack = ReferenceEquals(audioSourceItem, item) && audioInput != null;
            FMODreset(changingTrack);
            if (hcaKey.HasValue) { audioHcaKey = hcaKey; audioHcaKeyTrack = Math.Max(1, subsong); }
            var selectedKey = Math.Max(1, subsong) == audioHcaKeyTrack ? audioHcaKey : null;
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            audioPreviewCancellation = cancellation;
            var currentToken = cancellation.Token;
            AudioInput pendingInput = changingTrack ? audioInput.Retain() : null;
            VgmAudioDecoder pendingDecoder = null;
            Exception nativeError = null;
            FMODpanel.Visible = true;
            audioTrack.Enabled = false;
            FMODstatusLabel.Text = "Opening audio…";
            try
            {
                await Task.Run(() =>
                {
                    pendingInput ??= CreateAudioInput(item, currentToken);
                    currentToken.ThrowIfCancellationRequested();
                    try { pendingDecoder = new VgmAudioDecoder(pendingInput.Path, subsong, selectedKey); }
                    catch (Exception error) when (error is NotSupportedException or DllNotFoundException) { nativeError = error; }
                    currentToken.ThrowIfCancellationRequested();
                }, currentToken);
                currentToken.ThrowIfCancellationRequested();
                audioInput?.Dispose(); audioInput = pendingInput; pendingInput = null;
                audioDecoder = pendingDecoder; pendingDecoder = null;
                lastSelectedItem = item;
                audioSourceItem = item;
                int count, index;
                if (audioDecoder != null)
                {
                    audioPlayback = new VgmAudioPlayback(system, audioDecoder, loopMode);
                    sound = audioPlayback.Sound;
                    var info = audioDecoder.Info;
                    count = Math.Max(1, info.SubsongCount); index = Math.Max(1, info.SubsongIndex);
                    FMODinfoLabel.Text = $"vgmstream · {info.SampleRate:N0} Hz · {info.Channels} channels · PCM 16-bit";
                    audioDescription.Text = audioDecoder.Description.Replace("\n", Environment.NewLine);
                    if (selectedKey.HasValue) audioDescription.AppendText($"\r\nApplied HCA key: {selectedKey:X16} (this track)");
                    exportAudioTrack.Enabled = true;
                }
                else
                {
                    var result = system.createStream(audioInput.Path, loopMode, out audioBankSound);
                    if (result != FMOD.RESULT.OK) throw new NotSupportedException(nativeError?.Message ?? ("vgmstream / FMOD가 이 오디오를 읽지 못했습니다: " + result));
                    audioBankSound.getNumSubSounds(out var children);
                    count = Math.Max(1, children); index = Math.Clamp(subsong == 0 ? 1 : subsong, 1, count);
                    sound = audioBankSound;
                    if (children > 0 && audioBankSound.getSubSound(index - 1, out sound) != FMOD.RESULT.OK)
                        throw new InvalidDataException("Failed to open the selected audio track.");
                    sound.getDefaults(out var hz, out _); sound.getFormat(out _, out var format, out var channels, out _);
                    FMODinfoLabel.Text = $"FMOD · {hz:N0} Hz · {channels} channels · {format}";
                    audioDescription.Text = "Decoded by FMOD. Original data is streamed from disk.";
                }
                if (sound.getLength(out FMODlenms, FMOD.TIMEUNIT.MS) != FMOD.RESULT.OK || FMODlenms == 0)
                    throw new InvalidDataException("The audio stream has no playable duration.");
                var play = system.playSound(sound, null, true, out channel);
                if (play != FMOD.RESULT.OK) throw new InvalidOperationException("Audio playback: " + play);
                updatingAudioTrack = true;
                try
                {
                    audioTrack.Maximum = count; audioTrack.Value = index; audioTrack.Enabled = count > 1; audioTrackCount.Text = "/ " + count;
                    if (!changingTrack)
                    {
                        audioTrackEntries = new VgmAudioDecoder.Track[count];
                        audioTracks.VirtualListSize = count;
                    }
                    if (audioDecoder != null) audioTrackEntries[index - 1] = audioDecoder.GetTrack();
                    audioTracks.SelectedIndices.Clear(); audioTracks.SelectedIndices.Add(index - 1);
                    audioTracks.EnsureVisible(index - 1); audioTracks.Invalidate();
                }
                finally { updatingAudioTrack = false; }
                if (!changingTrack) LoadAudioTrackNames();
                FMODpauseButton.Text = "Pause";
                if (autoPlay)
                {
                    var resume = channel.setPaused(false);
                    if (resume != FMOD.RESULT.OK) throw new InvalidOperationException("Audio playback: " + resume);
                    timer.Start();
                }
                FMODstatusLabel.Text = autoPlay ? "Playing" : "Ready";
                FMODtimerLabel.Text = "0:00 / " + TimeSpan.FromMilliseconds(FMODlenms).ToString(@"m\:ss");
                item.InfoText = FMODinfoLabel.Text;
                StatusStripUpdate(autoPlay ? "Playing selected audio track." : "Audio ready. Select a track or press Play to listen.");
            }
            catch (OperationCanceledException) when (currentToken.IsCancellationRequested)
            { if (token.IsCancellationRequested) throw; }
            catch (Exception error)
            {
                if (!currentToken.IsCancellationRequested)
                { FMODreset(); FMODpanel.Visible = true; FMODstatusLabel.Text = "Unable to open"; audioDescription.Text = error.Message; StatusStripUpdate(error.Message); ShowWorkspaceError(error, "오디오 프리뷰"); }
            }
            finally
            {
                pendingDecoder?.Dispose(); pendingInput?.Dispose();
                if (ReferenceEquals(audioPreviewCancellation, cancellation)) audioPreviewCancellation = null;
                cancellation.Dispose();
            }
        }

        private async void LoadAudioTrackNames()
        {
            var cancellation = audioTracksCancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            var entries = audioTrackEntries;
            using var input = audioInput.Retain();
            audioTracksStatus.Text = $"{entries.Length:N0} tracks · Reading track names…";
            try
            {
                if (audioDecoder?.IsPackage == true)
                {
                    // Package headers provide all IDs at once. Publish one UI
                    // batch rather than queueing a callback per WEM.
                    var names = await Task.Run(() =>
                    {
                        var result = new VgmAudioDecoder.Track[entries.Length];
                        VgmAudioDecoder.ReadTracks(input.Path, entries.Length, track => result[track.Index - 1] = track, token);
                        return result;
                    }, token);
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(entries, audioTrackEntries) || IsDisposed) return;
                    for (int i = 0; i < entries.Length; i++) if (entries[i]?.SampleRate is not > 0) entries[i] = names[i];
                    audioTracks.Invalidate();
                }
                else if (audioDecoder != null)
                {
                    var progress = new Progress<VgmAudioDecoder.Track>(track =>
                    {
                        if (token.IsCancellationRequested || !ReferenceEquals(entries, audioTrackEntries) || IsDisposed) return;
                        if (track.Index >= 1 && track.Index <= entries.Length)
                        { if (track.SampleRate > 0 || entries[track.Index - 1]?.SampleRate is not > 0) entries[track.Index - 1] = track; audioTracks.RedrawItems(track.Index - 1, track.Index - 1, false); }
                    });
                    await Task.Run(() => VgmAudioDecoder.ReadTracks(input.Path, entries.Length,
                        track => ((IProgress<VgmAudioDecoder.Track>)progress).Report(track), token), token);
                }
                else
                {
                    for (int i = 0; i < entries.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var child = audioBankSound;
                        audioBankSound.getNumSubSounds(out var children);
                        if (children > 0) audioBankSound.getSubSound(i, out child);
                        var name = new System.Text.StringBuilder(1024); child.getName(name, name.Capacity); child.getLength(out var length, FMOD.TIMEUNIT.MS);
                        child.getDefaults(out var hz, out _); child.getFormat(out _, out _, out var channels, out _);
                        entries[i] = new(i + 1, name.ToString(), length / 1000.0, channels, (int)hz);
                    }
                    audioTracks.Invalidate();
                }
                if (!token.IsCancellationRequested) audioTracksStatus.Text = $"{entries.Length:N0} tracks · Click a track to preview";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            { if (!token.IsCancellationRequested) audioTracksStatus.Text = "Some track names could not be read: " + error.Message; }
            finally
            {
                if (ReferenceEquals(audioTracksCancellation, cancellation)) audioTracksCancellation = null;
                cancellation.Dispose();
            }
        }

        private void ReleaseAudioPreview(bool keepSource = false)
        {
            if (exportAudioTrack != null) exportAudioTrack.Enabled = false;
            audioPreviewCancellation?.Cancel(); audioPreviewCancellation = null;
            if (channel != null) channel.stop();
            channel = null;
            if (audioPlayback != null) { sound = null; audioPlayback.Dispose(); audioPlayback = null; }
            if (audioBankSound != null) { sound = null; audioBankSound.release(); audioBankSound = null; }
            audioDecoder?.Dispose(); audioDecoder = null;
            if (!keepSource)
            {
                audioTracksCancellation?.Cancel(); audioTracksCancellation = null;
                audioSourceItem = null;
                audioHcaKey = null; audioHcaKeyTrack = 0;
                if (audioTracks != null) { audioTracks.VirtualListSize = 0; audioTracksStatus.Text = "Tracks"; }
                audioTrackEntries = Array.Empty<VgmAudioDecoder.Track>();
                audioInput?.Dispose(); audioInput = null;
            }
        }
    }
}
