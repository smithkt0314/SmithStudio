using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.FileProvider.Objects;

namespace FModel;

internal sealed record StudioVideoExportTrack(GameFile Entry, string Name, double Offset, double SourceStart);

internal static class StudioVideoExport
{
    internal static async Task SaveAsync(string video, string destination, StudioVideoExportTrack[] tracks,
        double duration, bool overwrite, CancellationToken token, IProgress<string> progress = null)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(destination);
        if (path.Equals(Path.GetFullPath(video), StringComparison.OrdinalIgnoreCase))
            throw new IOException("원본 프리뷰 파일과 다른 저장 위치를 선택하세요.");
        if (!double.IsFinite(duration) || duration <= 0 || tracks.Length > 64 ||
            tracks.Any(t => !double.IsFinite(t.Offset) || !double.IsFinite(t.SourceStart) || t.SourceStart < 0))
            throw new ArgumentException("영상 길이 또는 오디오 시간 설정이 올바르지 않습니다.");
        if (!overwrite && File.Exists(path)) throw new IOException("저장할 파일이 이미 있습니다.");
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var staging = Path.Combine(directory, "." + Path.GetFileNameWithoutExtension(path) + "." + Guid.NewGuid().ToString("N") + ".partial.mp4");
        var waves = new List<StudioVideoFile>();
        try
        {
            // Reserve an owned staging path. The destination changes only after full success.
            using (new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            if (tracks.Length == 0)
            {
                // Already has embedded audio: preserve the original file byte-for-byte.
                await using var source = new FileStream(video, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
                await using var target = new FileStream(staging, FileMode.Truncate, FileAccess.Write, FileShare.None, 65536, true);
                await source.CopyToAsync(target, StudioVideoFile.ChunkSize, token).ConfigureAwait(false);
            }
            else
            {
                var ffmpeg = Path.Combine(Path.GetDirectoryName(typeof(StudioVideoExport).Assembly.Location)!, "ffmpeg", "ffmpeg.exe");
                if (!File.Exists(ffmpeg)) throw new FileNotFoundException("동영상 내보내기에 필요한 FFmpeg가 없습니다.", ffmpeg);
                foreach (var track in tracks)
                {
                    token.ThrowIfCancellationRequested();
                    progress?.Report($"Decoding audio {waves.Count + 1}/{tracks.Length}: {track.Name}");
                    var wave = await Task.Run(() =>
                    {
                        using var source = StudioVideoFile.Extract(track.Entry, token);
                        return StudioWaveDecoder.Decode(source.FilePath, token);
                    }, token).ConfigureAwait(false);
                    waves.Add(wave);
                }
                var start = new ProcessStartInfo(ffmpeg)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                void Args(params string[] values) { foreach (var value in values) start.ArgumentList.Add(value); }
                Args("-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-progress", "pipe:1", "-nostats", "-filter_complex_threads", "2", "-i", video);
                foreach (var wave in waves) Args("-i", wave.FilePath);
                Args("-filter_complex", BuildFilter(tracks), "-map", "0:v:0", "-map", "[mixed]", "-map_metadata", "0",
                    "-c:v", "copy", "-c:a", "aac", "-b:a", "320k", "-ar", "48000", "-ac", "2", "-threads", "2",
                    "-t", Number(duration), "-movflags", "+faststart", "-f", "mp4", staging);
                using var process = new Process { StartInfo = start };
                if (!process.Start()) throw new IOException("FFmpeg를 시작하지 못했습니다.");
                void Kill()
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
                using var registration = token.Register(Kill);
                var errors = ReadErrors(process.StandardError);
                var output = ReadProgress(process.StandardOutput, duration, progress);
                try { await process.WaitForExitAsync(token).ConfigureAwait(false); }
                catch
                {
                    Kill();
                    await process.WaitForExitAsync().ConfigureAwait(false);
                    await Task.WhenAll(errors, output).ConfigureAwait(false);
                    throw;
                }
                var error = await errors.ConfigureAwait(false);
                await output.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0) throw new IOException("동영상 내보내기에 실패했습니다: " + error);
                if (new FileInfo(staging).Length == 0) throw new IOException("내보낸 동영상이 비어 있습니다.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(staging, path, overwrite);
            progress?.Report("Exported: " + path);
        }
        finally
        {
            foreach (var wave in waves) wave.Dispose();
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    private static string BuildFilter(StudioVideoExportTrack[] tracks)
    {
        var graph = new StringBuilder();
        for (var i = 0; i < tracks.Length; i++)
        {
            var track = tracks[i];
            var trim = track.SourceStart + Math.Max(0, -track.Offset);
            var delay = Math.Round(Math.Max(0, track.Offset) * 48000).ToString("0", CultureInfo.InvariantCulture);
            graph.Append($"[{i + 1}:a:0]atrim=start={Number(trim)},asetpts=PTS-STARTPTS,aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,adelay={delay}S:all=1,apad[a{i}];");
        }
        for (var i = 0; i < tracks.Length; i++) graph.Append($"[a{i}]");
        graph.Append($"amix=inputs={tracks.Length}:duration=longest:dropout_transition=0:normalize=0,alimiter=limit=0.98:level=0:latency=1[mixed]");
        return graph.ToString();
    }

    private static string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);

    private static async Task<string> ReadErrors(StreamReader reader)
    {
        var error = new StringBuilder();
        var buffer = new char[1024];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            error.Append(buffer, 0, count);
            if (error.Length > 8192) error.Remove(0, error.Length - 8192);
        }
        return error.ToString();
    }

    private static async Task ReadProgress(StreamReader reader, double duration, IProgress<string> progress)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var micros))
                progress?.Report($"Exporting MP4 with audio… {Math.Clamp(micros / 1000000d / duration * 100, 0, 100):F0}%");
    }
}
