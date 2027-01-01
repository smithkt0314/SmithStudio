using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    using Color = System.Drawing.Color;
    internal sealed class VideoPreviewControl : UserControl
    {
        private readonly PictureBox picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black, AccessibleName = "Video frame" };
        private readonly Button play = new() { Text = "Play", AutoSize = true, Enabled = false };
        private readonly Button pause = new() { Text = "Pause", AutoSize = true, Enabled = false };
        private readonly Button stop = new() { Text = "Stop", AutoSize = true, Enabled = false };
        private readonly CheckBox loop = new() { Text = "Loop", AutoSize = true };
        private readonly VideoSeekBar seek = new() { Dock = DockStyle.Top };
        private readonly TrackBar volume = new() { Minimum = 0, Maximum = 100, Value = 70, Width = 110, TickStyle = TickStyle.None, AutoSize = false, Height = 28, AccessibleName = "Video volume" };
        private readonly Label status = StudioUi.Label("Ready");
        private readonly Label time = StudioUi.Label("0:00 / 0:00");
        private readonly Button attachAudio = new() { Text = "Connect audio…", AutoSize = true, Enabled = false };
        private readonly NumericUpDown audioTrack = new() { Minimum = 1, Maximum = 1, Value = 1, Width = 80, Enabled = false, AccessibleName = "Video audio track" };
        private readonly Label audioStatus = StudioUi.Label("No audio track");
        private readonly CheckBox autoAudio = new() { Text = "Auto-connect", Checked = true, AutoSize = true };
        private readonly Button forgetAudio = new() { Text = "Forget link", AutoSize = true, Enabled = false };
        private VideoAudioLinks audioLinks = new();
        private readonly TextBox key = new() { Width = 145, AccessibleName = "USM decryption key" };
        private readonly Button recover = new() { Text = "Recover key…", AutoSize = true, Enabled = false };
        private readonly Button apply = new() { Text = "Apply key", AutoSize = true };
        private AudioInput recoveryInput;
        private CancellationTokenSource keyRecoveryCancellation;
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 15 };
        private readonly Stopwatch clock = new();
        private Session session;
        private CancellationTokenSource loading;
        private CancellationTokenSource audioLoading;
        private Bitmap bitmap;
        private bool playing, decoding, pendingFrame, dragging, seeking, resumeAfterSeek, updatingAudioTrack;
        private readonly SemaphoreSlim decoderOperation = new(1, 1);
        private string connectedAudioPath;
        private double offset;
        private int revision;
        private FMOD.System system;
        public event Action<string> PreviewError;
        public event Action<ulong> KeyChanged;
        public bool HasVideo => session != null;

        private sealed class Session : IDisposable
        {
            public AudioInput Input;
            public UsmVideoSource Source;
            public VideoDecoder Video;
            public VgmAudioDecoder Audio;
            public VideoAudioSource AudioSource;
            public string AudioPath;
            public VgmAudioPlayback Playback;
            public FMOD.Channel Channel;
            public string AudioNote = "No audio track";
            public void Dispose()
            {
                Channel?.stop(); Channel = null;
                Playback?.Dispose(); Playback = null;
                AudioSource?.Dispose(); AudioSource = null; Audio = null;
                Video?.Dispose(); Video = null;
                Source?.Dispose(); Source = null;
                Input?.Dispose(); Input = null;
            }
        }
        public VideoPreviewControl()
        {
            Dock = DockStyle.Fill; Visible = false; Padding = new Padding(12); AccessibleName = "Video preview";
            var row = StudioUi.Row(StudioUi.Label("VIDEO PREVIEW", true), play, pause, stop, loop);
            var details = StudioUi.Row(time, StudioUi.Label("Volume"), volume);
            var keys = StudioUi.Row(StudioUi.Label("USM key (hex)"), key, apply, recover);
            var audioRow = StudioUi.Row(attachAudio, StudioUi.Label("Audio track"), audioTrack, autoAudio, forgetAudio);
            var top = StudioUi.Stack(DockStyle.Top, row, details, keys, audioRow, audioStatus, status);
            var toolbar = new Panel { Dock = DockStyle.Top, AutoScroll = true, BackColor = StudioUi.Surface, AccessibleName = "Video controls" };
            toolbar.Controls.Add(top);
            bool arrangingToolbar = false;
            void FitToolbar()
            {
                if (arrangingToolbar) return;
                arrangingToolbar = true;
                try
                {
                    int available = Math.Max(60, ClientSize.Height - Padding.Vertical - 100);
                    toolbar.Height = Math.Min(top.Height, available);
                    toolbar.AutoScrollMinSize = new Size(0, top.Height);
                }
                finally { arrangingToolbar = false; }
            }
            top.SizeChanged += (_, _) => FitToolbar(); SizeChanged += (_, _) => FitToolbar();
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 32 }; bottom.Controls.Add(seek);
            Controls.Add(picture); Controls.Add(bottom); Controls.Add(toolbar); StudioUi.Apply(this); picture.BackColor = Color.Black; FitToolbar();
            play.Click += async (_, _) =>
            {
                if (session == null) return;
                if (session.Video.Info.Duration > 0 && Position >= session.Video.Info.Duration - 0.05) await SeekAsync(0);
                Start();
            };
            pause.Click += (_, _) => Pause(); stop.Click += async (_, _) => { Pause(); await SeekAsync(0); };
            volume.ValueChanged += (_, _) => session?.Channel?.setVolume(volume.Value / 100f);
            seek.SeekStarted += () => { dragging = true; resumeAfterSeek |= playing; Pause(); };
            seek.PositionChanging += () => SetTime((session?.Video.Info.Duration ?? 0) * seek.Value / seek.Maximum);
            seek.SeekRequested += async () => { dragging = false; await SeekAsync((session?.Video.Info.Duration ?? 0) * seek.Value / seek.Maximum); };
            attachAudio.Click += async (_, _) =>
            {
                using var dialog = new OpenFileDialog { Title = "Connect video audio", Filter = "Audio / game audio|*.wav;*.wem;*.ogg;*.mp3;*.m4a;*.flac;*.hca;*.adx;*.acb;*.awb;*.pck;*.bnk|All files|*.*" };
                if (dialog.ShowDialog(this) == DialogResult.OK) await ConnectAudioAsync(dialog.FileName);
            };
            audioTrack.ValueChanged += async (_, _) => { if (!updatingAudioTrack && connectedAudioPath != null) await ConnectAudioAsync(connectedAudioPath, (int)audioTrack.Value); };
            forgetAudio.Click += (_, _) =>
            {
                if (session == null) return;
                try { audioLinks.Forget(session.Input.Path); forgetAudio.Enabled = false; audioStatus.Text = "Saved audio link removed. Current playback is unchanged."; }
                catch (Exception error) { audioStatus.Text = error.Message; }
            };
            timer.Tick += async (_, _) => await TickAsync();
            apply.Click += (_, _) =>
            {
                var text = key.Text.Trim(); if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
                if (text.Length == 0) { KeyChanged?.Invoke(0); return; }
                if (ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) KeyChanged?.Invoke(value);
                else status.Text = "USM 키는 64비트 16진수로 입력하세요.";
            };
            recover.Click += async (_, _) =>
            {
                if (recoveryInput == null || keyRecoveryCancellation != null) return;
                using var input = recoveryInput.Retain();
                var cancellation = keyRecoveryCancellation = new CancellationTokenSource();
                int request = revision; recover.Enabled = false; Pause();
                var updates = new Progress<string>(text => { if (!IsDisposed && request == revision && !cancellation.IsCancellationRequested) status.Text = text; });
                try
                {
                    var result = await Task.Run(() => UsmKeyFinder.Find(input.Path, cancellation.Token, updates), cancellation.Token);
                    if (IsDisposed || request != revision || cancellation.IsCancellationRequested) return;
                    key.Text = result.Key.ToString("X16");
                    status.Text = $"복구 후보 {result.Key:X16} · {result.FramesChecked} 프레임 검증 통과. Apply key를 누르세요.";
                    Logger.Info($"USM recover-key [{System.IO.Path.GetFileName(input.Path)}]: {result.Key:X16}, {result.FramesChecked} frames checked");
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error)
                { if (!IsDisposed && request == revision && !cancellation.IsCancellationRequested) { status.Text = error.Message; PreviewError?.Invoke(error.Message); } }
                finally
                {
                    if (ReferenceEquals(keyRecoveryCancellation, cancellation)) keyRecoveryCancellation = null;
                    cancellation.Dispose(); if (!IsDisposed) recover.Enabled = recoveryInput != null && !key.ReadOnly;
                }
            };
        }
        private double Position => offset + clock.Elapsed.TotalSeconds;
        public async Task OpenAsync(AudioInput input, FMOD.System audioSystem, ulong usmKey, CancellationToken token, string aesKey = null, FolderAssetCatalog catalog = null)
        {
            Clear(); system = audioSystem; Visible = true;
            recoveryInput = input.Retain(); recover.Enabled = keyRecoveryCancellation == null;
            key.ReadOnly = aesKey != null; apply.Enabled = aesKey == null; recover.Enabled &= aesKey == null;
            key.Text = aesKey == null ? usmKey == 0 ? "" : usmKey.ToString("X16") : "AES-128 (automatic)";
            status.Text = "Opening video…";
            var cancellation = loading = CancellationTokenSource.CreateLinkedTokenSource(token);
            var currentToken = cancellation.Token;
            bool automaticAudio = autoAudio.Checked;
            Session pending = new() { Input = input };
            try
            {
                await Task.Run(() =>
                {
                    pending.Source = UsmVideoSource.Prepare(input.Path, usmKey, currentToken, aesKey);
                    currentToken.ThrowIfCancellationRequested();
                    pending.Video = new VideoDecoder(pending.Source.VideoPath);
                    currentToken.ThrowIfCancellationRequested();
                    if (!pending.Video.Read()) throw new InvalidOperationException("영상에 표시할 프레임이 없습니다.");
                    var savedAudio = automaticAudio ? audioLinks.Find(input.Path) : null;
                    string audioPath = savedAudio?.AudioPath ?? pending.Source.AudioPath;
                    audioPath ??= automaticAudio ? VideoAudioSource.FindCompanion(input.Path) : null;
                    if (audioPath != null)
                    {
                        try
                        {
                            pending.AudioSource = VideoAudioSource.Open(audioPath, currentToken, savedAudio?.Track ?? 0);
                            pending.Audio = pending.AudioSource.Decoder;
                            pending.AudioPath = audioPath;
                            pending.AudioNote = pending.Audio != null ? savedAudio != null ? "Auto-connected saved audio: " + Path.GetFileName(audioPath)
                                : audioPath != pending.Source.AudioPath ? "Auto-connected: " + Path.GetFileName(audioPath) : $"{pending.Audio.Info.Channels} ch audio" : pending.AudioSource.Note;
                        }
                        catch (NotSupportedException error) { pending.AudioNote = error.Message; Logger.Warning(error.Message); }
                    }
                    else pending.AudioNote = "영상 내부에 오디오 트랙이 없습니다. 게임의 별도 음원이 필요합니다.";
                    if (automaticAudio && pending.Audio == null && VideoAudioSource.FindCompanion(input.Path) is { } companion && companion != audioPath)
                    {
                        pending.AudioSource?.Dispose();
                        try
                        {
                            pending.AudioSource = VideoAudioSource.Open(companion, currentToken); pending.Audio = pending.AudioSource.Decoder;
                            if (pending.Audio != null) { pending.AudioPath = companion; pending.AudioNote = "Auto-connected: " + Path.GetFileName(companion); }
                        }
                        catch (NotSupportedException error) { pending.AudioNote = error.Message; Logger.Warning(error.Message); }
                    }
                    if (automaticAudio && pending.Audio == null && ZzzVideoAudio.FindRoot(input.Path) != null)
                    {
                        pending.AudioSource?.Dispose(); pending.AudioSource = null;
                        try
                        {
                            pending.AudioSource = VideoAudioSource.OpenZzzCompanion(input.Path, pending.Video.Info.Duration, currentToken, catalog);
                            pending.Audio = pending.AudioSource?.Decoder;
                            pending.AudioNote = pending.AudioSource?.Note ?? "ZZZ: 영상에 오디오가 없고 대응 이벤트를 찾지 못했습니다. 만화·튜토리얼 영상은 별도 재생 지시가 필요합니다.";
                        }
                        catch (Exception error) when (error is NotSupportedException or IOException)
                        { pending.AudioNote = "ZZZ audio: " + error.Message; Logger.Warning(pending.AudioNote); }
                    }
                    currentToken.ThrowIfCancellationRequested();
                }, currentToken);
                currentToken.ThrowIfCancellationRequested();
                if (pending.Audio != null)
                {
                    pending.Playback = new VgmAudioPlayback(system, pending.Audio, FMOD.MODE.LOOP_OFF);
                    PositionAudio(pending, 0);
                }
                session = pending; pending = null;
                if (session.Source.IsAes) { key.Text = "AES-128 (automatic)"; key.ReadOnly = true; apply.Enabled = recover.Enabled = false; }
                var info = session.Video.Info;
                bitmap = new Bitmap(info.Width, info.Height, PixelFormat.Format32bppArgb); picture.Image = bitmap;
                PaintFrame(); offset = session.Video.Position;
                status.Text = $"{info.Width} × {info.Height} · {info.FrameRate:0.###} fps" + (session.Source.IsAes ? " · AES-128" : "");
                audioStatus.Text = session.AudioNote;
                connectedAudioPath = session.AudioPath;
                ConfigureAudioTrack();
                forgetAudio.Enabled = audioLinks.Find(session.Input.Path) != null;
                attachAudio.Enabled = true;
                seek.SmallChange = Math.Max(1, (int)(5 / Math.Max(1, info.Duration) * seek.Maximum));
                play.Enabled = pause.Enabled = stop.Enabled = true; seek.Enabled = info.Duration > 0;
                UpdateTime(); Start();
            }
            catch (OperationCanceledException) when (currentToken.IsCancellationRequested) { if (token.IsCancellationRequested) throw; }
            catch (Exception error)
            {
                if (!currentToken.IsCancellationRequested) { status.Text = error.Message; PreviewError?.Invoke(error.Message); }
            }
            finally
            {
                pending?.Dispose();
                if (ReferenceEquals(loading, cancellation)) loading = null;
                cancellation.Dispose();
            }
        }
        private void Start()
        {
            if (session == null || playing || seeking || dragging) return;
            if (session.Playback != null && (session.Channel == null || session.Channel.isPlaying(out var active) != FMOD.RESULT.OK || !active)) PositionAudio(session, offset);
            playing = true; clock.Restart(); session.Channel?.setPaused(false); timer.Start();
        }
        private void Pause()
        {
            if (playing) offset = Position;
            playing = false; clock.Reset(); timer.Stop(); session?.Channel?.setPaused(true);
        }
        private async Task TickAsync()
        {
            if (session == null || !playing || decoding || seeking || dragging) return;
            var current = session; int request = revision;
            bool locked = false;
            try
            {
                system?.update();
                if (current.Playback?.DecodeError is { } audioError) throw audioError;
                // Use the audio clock while it is alive; the stopwatch covers silent tails.
                if (current.Channel != null && current.Channel.isPlaying(out var active) == FMOD.RESULT.OK && active
                    && current.Channel.getPosition(out var ms, FMOD.TIMEUNIT.MS) == FMOD.RESULT.OK)
                { offset = ms / 1000.0; clock.Restart(); }
                if (pendingFrame)
                {
                    if (current.Video.Position > Position + 0.008) return;
                    PaintFrame(); pendingFrame = false; UpdateTime();
                }
                decoding = true;
                await decoderOperation.WaitAsync(); locked = true;
                if (!ReferenceEquals(current, session) || request != revision) return;
                bool frame = await Task.Run(current.Video.Read);
                if (!ReferenceEquals(current, session) || request != revision) return;
                if (!frame)
                {
                    Pause(); offset = Math.Max(current.Video.Info.Duration, current.Video.Position);
                    decoderOperation.Release(); locked = false;
                    if (loop.Checked) { await SeekAsync(0); Start(); } else UpdateTime();
                    return;
                }
                pendingFrame = true;
            }
            catch (Exception error)
            { if (ReferenceEquals(current, session) && request == revision) FailPlayback(error.Message); }
            finally { if (locked) decoderOperation.Release(); decoding = false; }
        }
        private async Task SeekAsync(double seconds)
        {
            if (session == null) return;
            var current = session; resumeAfterSeek |= playing; Pause(); int request = ++revision;
            seeking = true; bool locked = false;
            try
            {
                await decoderOperation.WaitAsync(); locked = true;
                if (!ReferenceEquals(current, session) || request != revision) return;
                double duration = current.Video.Info.Duration;
                seconds = Math.Clamp(seconds, 0, Math.Max(0, duration - 1 / current.Video.Info.FrameRate));
                bool frame = await Task.Run(() => { current.Video.Seek(seconds); return current.Video.Read(); });
                if (!ReferenceEquals(current, session) || request != revision) return;
                pendingFrame = false;
                if (frame) { offset = current.Video.Position; PaintFrame(); }
                PositionAudio(current, offset);
                UpdateTime();
            }
            catch (Exception error) { if (ReferenceEquals(current, session) && request == revision) { resumeAfterSeek = false; FailPlayback(error.Message); } }
            finally
            {
                if (locked) decoderOperation.Release();
                if (ReferenceEquals(current, session) && request == revision)
                { seeking = false; bool resume = resumeAfterSeek; resumeAfterSeek = false; if (resume) Start(); }
            }
        }
        private void PositionAudio(Session current, double seconds)
        {
            if (current.Playback == null) return;
            current.Channel?.stop(); current.Channel = null;
            if (seconds >= current.Audio.Info.Duration) return;
            var result = system.playSound(current.Playback.Sound, null, true, out current.Channel);
            if (result != FMOD.RESULT.OK) throw new InvalidOperationException("Video audio playback: " + result);
            result = current.Channel.setPosition((uint)Math.Clamp(seconds * 1000, 0, uint.MaxValue), FMOD.TIMEUNIT.MS);
            if (result != FMOD.RESULT.OK) throw new InvalidOperationException("Video audio seek: " + result);
            current.Channel.setVolume(volume.Value / 100f);
        }
        private async Task ConnectAudioAsync(string path, int track = 0)
        {
            if (session == null) return;
            var current = session; bool resume = playing; Pause(); int request = ++revision;
            audioLoading?.Cancel();
            var cancellation = audioLoading = new CancellationTokenSource();
            VideoAudioSource source = null; attachAudio.Enabled = audioTrack.Enabled = false;
            try
            {
                source = await Task.Run(() => VideoAudioSource.Open(path, cancellation.Token, track), cancellation.Token);
                if (!ReferenceEquals(current, session) || !ReferenceEquals(audioLoading, cancellation) || cancellation.IsCancellationRequested) return;
                if (source.Decoder == null) throw new NotSupportedException(source.Note);
                var playback = new VgmAudioPlayback(system, source.Decoder, FMOD.MODE.LOOP_OFF);
                current.Channel?.stop(); current.Channel = null; current.Playback?.Dispose(); current.AudioSource?.Dispose();
                current.AudioSource = source; source = null; current.Audio = current.AudioSource.Decoder; current.Playback = playback;
                connectedAudioPath = path;
                current.AudioPath = path;
                ConfigureAudioTrack();
                bool remembered = false;
                if (autoAudio.Checked)
                {
                    try { audioLinks.Remember(current.Input.Path, path, (int)audioTrack.Value); remembered = audioLinks.Find(current.Input.Path) != null; }
                    catch (Exception error) { Logger.Warning("Could not save video audio link: " + error.Message); }
                }
                forgetAudio.Enabled = remembered;
                audioStatus.Text = "Connected: " + Path.GetFileName(path) + $" · {audioTrack.Value}/{audioTrack.Maximum}" + (remembered ? " · 다음에 이 영상을 열면 자동 연결됩니다." : "");
                PositionAudio(current, offset); if (resume && request == revision) Start();
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) { if (ReferenceEquals(current, session) && request == revision) { audioStatus.Text = error.Message; Logger.Warning(error.Message); if (resume) Start(); } }
            finally
            {
                source?.Dispose();
                if (ReferenceEquals(audioLoading, cancellation))
                {
                    audioLoading = null;
                    if (ReferenceEquals(current, session)) { attachAudio.Enabled = true; audioTrack.Enabled = audioTrack.Maximum > 1; }
                }
                cancellation.Dispose();
            }
        }
        private void ConfigureAudioTrack()
        {
            updatingAudioTrack = true;
            try
            {
                audioTrack.Maximum = Math.Max(1, session?.Audio?.Info.SubsongCount ?? 1);
                audioTrack.Value = Math.Clamp(session?.Audio?.Info.SubsongIndex ?? 1, 1, audioTrack.Maximum);
                audioTrack.Enabled = audioTrack.Maximum > 1;
            }
            finally { updatingAudioTrack = false; }
        }
        private void FailPlayback(string message)
        {
            Pause(); pendingFrame = false;
            // A decoder can conceal errors before eventually rejecting a stream.
            // Do not leave that damaged frame visible after reporting the failure.
            picture.Image = null;
            status.Text = message; PreviewError?.Invoke(message);
        }
        private void PaintFrame()
        {
            var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(session.Video.Pixels, 0, data.Scan0, session.Video.Pixels.Length); }
            finally { bitmap.UnlockBits(data); }
            picture.Image = bitmap;
            picture.Invalidate();
        }
        private void UpdateTime()
        {
            double duration = session?.Video.Info.Duration ?? 0;
            if (!dragging) SetTime(offset);
            if (!dragging) seek.Value = duration > 0 ? (int)Math.Clamp(offset / duration * seek.Maximum, 0, seek.Maximum) : 0;
        }
        private void SetTime(double seconds)
        { time.Text = TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"hh\:mm\:ss\.ff") + " / " + TimeSpan.FromSeconds(Math.Max(0, session?.Video.Info.Duration ?? 0)).ToString(@"hh\:mm\:ss\.ff"); }
        public void Clear()
        {
            keyRecoveryCancellation?.Cancel();
            audioLoading?.Cancel(); audioLoading = null;
            recoveryInput?.Dispose(); recoveryInput = null; recover.Enabled = false;
            ++revision; loading?.Cancel(); loading = null; Pause();
            dragging = seeking = resumeAfterSeek = false; connectedAudioPath = null;
            var old = session; session = null; old?.Dispose();
            picture.Image = null; bitmap?.Dispose(); bitmap = null;
            pendingFrame = false; offset = 0; Visible = false;
            play.Enabled = pause.Enabled = stop.Enabled = seek.Enabled = false;
            attachAudio.Enabled = audioTrack.Enabled = false;
            forgetAudio.Enabled = false;
        }
        protected override void Dispose(bool disposing)
        { if (disposing) { Clear(); timer.Dispose(); } base.Dispose(disposing); }
    }
}
