using System;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    // vgmstream handles game codecs; FFmpeg supplies ordinary MP4/AAC audio.
    // PCM fallback is streamed to an owned disk file, never a whole-file array.
    public sealed class VideoAudioSource : IDisposable
    {
        public VgmAudioDecoder Decoder { get; private set; }
        public string Note { get; private set; }
        private string directory;
        private VideoAudioSource() { }
        public static VideoAudioSource Open(string path, CancellationToken token = default, int track = 0)
        {
            token.ThrowIfCancellationRequested();
            var result = new VideoAudioSource();
            try
            {
                try { result.Decoder = new VgmAudioDecoder(path, track); return result; }
                catch (NotSupportedException) when (track == 0) { }
                result.directory = Path.Combine(Path.GetTempPath(), "AnimeStudio-VideoAudio-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(result.directory);
                string wave = Path.Combine(result.directory, "audio.wav");
                string tool = Path.Combine(Path.GetDirectoryName(typeof(VideoAudioSource).Assembly.Location), "media", "ffmpeg.exe");
                using var process = new Process { StartInfo = new(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true } };
                foreach (string arg in new[] { "-hide_banner", "-v", "error", "-nostdin", "-y", "-i", path, "-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2", "-rf64", "auto", wave }) process.StartInfo.ArgumentList.Add(arg);
                var error = new StringBuilder();
                process.ErrorDataReceived += (_, e) => { if (e.Data != null && error.Length < 4096) error.AppendLine(e.Data[..Math.Min(e.Data.Length, 4096 - error.Length)]); };
                process.Start(); process.BeginErrorReadLine();
                using var cancellation = token.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
                process.WaitForExit(); token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                {
                    string message = error.ToString();
                    if (!message.Contains("matches no streams", StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("오디오 디코딩 실패: " + message);
                    result.Note = "영상에 오디오 트랙이 없습니다. 별도 음원을 연결할 수 있습니다.";
                    result.DeleteTemporary(); return result;
                }
                result.Decoder = new VgmAudioDecoder(wave); return result;
            }
            catch { result.Dispose(); throw; }
        }
        public static string FindCompanion(string video)
        {
            if (string.IsNullOrEmpty(video)) return null;
            foreach (string extension in new[] { ".wav", ".wem", ".ogg", ".mp3", ".m4a", ".flac", ".hca", ".adx" })
            { string candidate = Path.ChangeExtension(video, extension); if (File.Exists(candidate)) return candidate; }
            return null;
        }
        public static VideoAudioSource OpenZzzCompanion(string video, double duration, CancellationToken token = default, FolderAssetCatalog catalog = null)
        {
            token.ThrowIfCancellationRequested();
            var cues = ZzzTimelineAudio.Read(video, catalog, ZzzVideoAudio.Language(video), token);
            if (cues?.Length == 0) cues = null;
            var plan = ZzzVideoAudio.Find(video, token, cues);
            if (plan == null) return null;
            if (!double.IsFinite(duration) || duration <= 0 || duration > 3600) throw new NotSupportedException("ZZZ video duration is invalid or exceeds one hour.");
            var result = new VideoAudioSource { directory = Path.Combine(Path.GetTempPath(), "AnimeStudio-VideoAudio-" + Guid.NewGuid().ToString("N")) };
            Directory.CreateDirectory(result.directory);
            try
            {
                string Number(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);
                var inputs = new System.Collections.Generic.Dictionary<(string Path, long Offset, long Length), string>();
                foreach (var media in plan.Media)
                {
                    token.ThrowIfCancellationRequested();
                    var identity = (media.Path, media.Offset, media.Length);
                    if (inputs.ContainsKey(identity)) continue;
                    string wem = Path.Combine(result.directory, "source-" + inputs.Count + ".wem");
                    string wave = Path.ChangeExtension(wem, ".wav");
                    using (var source = File.OpenRead(media.Path))
                    using (var output = File.Create(wem))
                    {
                        if (media.Offset < 0 || media.Length > source.Length - media.Offset) throw new InvalidDataException("ZZZ audio range exceeds package bounds.");
                        source.Position = media.Offset;
                        var buffer = new byte[65536]; long remaining = media.Length;
                        while (remaining > 0)
                        {
                            token.ThrowIfCancellationRequested(); int size = (int)Math.Min(buffer.Length, remaining);
                            source.ReadExactly(buffer.AsSpan(0, size)); output.Write(buffer, 0, size); remaining -= size;
                        }
                    }
                    using (var decoder = new VgmAudioDecoder(wem)) decoder.ExportWave(wave, token);
                    File.Delete(wem); inputs.Add(identity, wave);
                }
                string tool = Path.Combine(Path.GetDirectoryName(typeof(VideoAudioSource).Assembly.Location), "media", "ffmpeg.exe");
                using var process = new Process { StartInfo = new(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true } };
                foreach (string arg in new[] { "-hide_banner", "-v", "error", "-nostdin", "-y" }) process.StartInfo.ArgumentList.Add(arg);
                var waves = inputs.Values.ToArray();
                foreach (string wave in waves) { process.StartInfo.ArgumentList.Add("-i"); process.StartInfo.ArgumentList.Add(wave); }
                var filter = new StringBuilder();
                for (int i = 0; i < plan.Media.Length; i++)
                {
                    var media = plan.Media[i]; string wave = inputs[(media.Path, media.Offset, media.Length)];
                    filter.Append('[').Append(Array.IndexOf(waves, wave)).Append(":a]atrim=start=").Append(Number(media.ClipIn)).Append(":duration=").Append(Number(media.Duration))
                        .Append(",asetpts=PTS-STARTPTS,aformat=sample_rates=48000:channel_layouts=stereo,volume=")
                        .Append(Number(media.VolumeDb)).Append("dB,adelay=").Append(Number(media.Delay * 1000)).Append(":all=1[a").Append(i).Append("];");
                }
                for (int i = 0; i < plan.Media.Length; i++) filter.Append("[a").Append(i).Append(']');
                filter.Append("amix=inputs=").Append(plan.Media.Length).Append(":normalize=0:duration=longest,apad=whole_dur=").Append(Number(duration)).Append("[out]");
                string mixed = Path.Combine(result.directory, "audio.wav");
                foreach (string arg in new[] { "-filter_complex", filter.ToString(), "-map", "[out]", "-t", Number(duration), "-c:a", "pcm_s16le", "-rf64", "auto", mixed }) process.StartInfo.ArgumentList.Add(arg);
                var error = new StringBuilder();
                process.ErrorDataReceived += (_, e) => { if (e.Data != null && error.Length < 4096) error.AppendLine(e.Data[..Math.Min(e.Data.Length, 4096 - error.Length)]); };
                process.Start(); process.BeginErrorReadLine();
                using var cancel = token.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
                process.WaitForExit(); token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0) throw new NotSupportedException("ZZZ audio mix: " + error);
                foreach (string wave in waves) File.Delete(wave);
                result.Decoder = new VgmAudioDecoder(mixed);
                result.Note = $"ZZZ · {plan.Event} · {plan.Language} · {plan.Media.Length} layers" + (cues == null ? " · 음성 타임라인은 전체 StreamingAssets 폴더를 열어 연결하세요." : " · original timeline");
                if (plan.HasEffects) result.Note += " · 게임 DSP 효과 제외";
                if (plan.Warning != null) { result.Note += " · 부분 연결: " + plan.Warning; Logger.Warning("ZZZ video audio: " + plan.Warning); }
                Logger.Info("Video audio auto-connected: " + result.Note);
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        private void DeleteTemporary()
        {
            if (directory == null) return;
            foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
            Directory.Delete(directory); directory = null;
        }
        public void Dispose() { Decoder?.Dispose(); Decoder = null; DeleteTemporary(); }
    }
}
