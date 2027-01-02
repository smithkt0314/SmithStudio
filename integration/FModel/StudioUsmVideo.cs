using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace FModel;

// FModel's MediaElement cannot read CRI USM or the VP9 IVF elementary stream
// inside it. Extract the @SFV track and convert it to H.264 MP4 before the
// existing video preview opens it.
internal sealed class StudioUsmVideo : IDisposable
{
    private readonly string directory;
    public string VideoPath { get; private set; }

    private StudioUsmVideo(string directory) => this.directory = directory;

    internal static StudioUsmVideo Prepare(string path, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        input.ReadExactly(magic);
        input.Position = 0;
        if (!magic.SequenceEqual("CRID"u8))
        {
            if (magic.SequenceEqual("SFSH"u8))
                throw new NotSupportedException("SFSH USM 변형은 아직 지원하지 않습니다.");
            throw new InvalidDataException("CRID USM 파일이 아닙니다.");
        }

        var result = new StudioUsmVideo(Path.Combine(Path.GetTempPath(), "AnimeStudio-FModel-USM", Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(result.directory);
            var raw = Path.Combine(result.directory, "video.bin");
            ExtractVideo(input, raw, token);
            var extension = DetectExtension(raw);
            if (extension == ".mp4")
            {
                var existing = Path.Combine(result.directory, "video.mp4");
                File.Move(raw, existing);
                result.VideoPath = existing;
                return result;
            }
            var output = Path.Combine(result.directory, "video.mp4");
            Transcode(raw, extension, output, token);
            result.VideoPath = output;
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static void ExtractVideo(FileStream input, string outputPath, CancellationToken token)
    {
        var header = new byte[32];
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var videoChannel = -1;
        try
        {
            using var output = File.Create(outputPath);
            while (input.Position < input.Length)
            {
                token.ThrowIfCancellationRequested();
                input.ReadExactly(header);
                var chunkStart = input.Position - header.Length;
                ReadOnlySpan<byte> kind = header.AsSpan(0, 4);
                long chunkSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
                var offset = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(8, 2));
                var padding = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(10, 2));
                var end = checked(chunkStart + 8 + chunkSize);
                var start = checked(chunkStart + 8 + offset);
                var payloadLength = end - start - padding;
                if (chunkSize < 24 || offset < 24 || end > input.Length || payloadLength < 0)
                    throw new InvalidDataException("USM 청크가 잘렸거나 지원하지 않는 암호화 형식입니다.");
                var isVideo = kind.SequenceEqual("@SFV"u8);
                var isStream = (BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(14, 2)) & 3) == 0;
                var channel = header[12];
                if (isStream && isVideo && videoChannel < 0) videoChannel = channel;
                if (isStream && isVideo && channel == videoChannel && payloadLength > 0)
                {
                    input.Position = start;
                    var remaining = payloadLength;
                    while (remaining > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        var count = (int)Math.Min(remaining, buffer.Length);
                        input.ReadExactly(buffer, 0, count);
                        output.Write(buffer, 0, count);
                        remaining -= count;
                    }
                }
                input.Position = end;
            }
            if (output.Length == 0)
                throw new InvalidDataException("USM에서 재생 가능한 @SFV 영상 트랙을 찾지 못했습니다.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string DetectExtension(string path)
    {
        var header = new byte[32];
        int read;
        using (var file = File.OpenRead(path)) read = file.Read(header, 0, header.Length);
        if (read < 12) throw new InvalidDataException("USM 영상 트랙이 너무 짧습니다.");
        if (header.AsSpan(0, 4).SequenceEqual("DKIF"u8)) return ".ivf";
        if (header.AsSpan(4, 4).SequenceEqual("ftyp"u8)) return ".mp4";
        if (header.AsSpan(0, 4).SequenceEqual("RIFF"u8) && header.AsSpan(8, 4).SequenceEqual("AVI "u8)) return ".avi";
        var nal = -1;
        if (header.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 0, 0, 1 })) nal = header[4] & 0x1F;
        else if (header.AsSpan(0, 3).SequenceEqual(new byte[] { 0, 0, 1 })) nal = header[3] & 0x1F;
        if (nal is 32 or 33 or 34) return ".hevc";
        if (nal >= 0) return ".h264";
        return ".bin";
    }

    private static void Transcode(string raw, string extension, string output, CancellationToken token)
    {
        var assembly = Path.GetDirectoryName(typeof(StudioUsmVideo).Assembly.Location)!;
        var tool = new[] { Path.Combine(assembly, "ffmpeg", "ffmpeg.exe"), Path.Combine(assembly, "media", "ffmpeg.exe") }
            .FirstOrDefault(File.Exists) ??
            throw new FileNotFoundException("USM 변환에 필요한 ffmpeg.exe를 찾지 못했습니다.", Path.Combine(assembly, "ffmpeg", "ffmpeg.exe"));
        var encoders = extension == ".h264" ? new[] { "copy", "libopenh264", "h264_mf" } : new[] { "libopenh264", "h264_mf" };
        var errors = new List<string>();
        foreach (var encoder in encoders)
        {
            token.ThrowIfCancellationRequested();
            try { if (File.Exists(output)) File.Delete(output); }
            catch (IOException) { }
            var arguments = new List<string> { "-hide_banner", "-v", "error", "-nostdin", "-y", "-i", raw, "-map", "0:v:0" };
            if (encoder == "copy") arguments.AddRange(new[] { "-c:v", "copy" });
            else arguments.AddRange(new[] { "-c:v", encoder, "-b:v", "8M", "-pix_fmt", "yuv420p" });
            arguments.AddRange(new[] { "-movflags", "+faststart", "-an", output });
            var result = Run(tool, arguments, token);
            if (result.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 0) return;
            errors.Add($"{encoder}: {(string.IsNullOrWhiteSpace(result.Error) ? "ffmpeg failed" : result.Error.Trim())}");
        }
        throw new InvalidDataException("USM 영상을 MP4로 변환하지 못했습니다. " + string.Join(" | ", errors));
    }

    private static (int ExitCode, string Error) Run(string tool, IReadOnlyList<string> arguments, CancellationToken token)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(tool)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            },
        };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.Start();
        var error = new StringBuilder();
        process.ErrorDataReceived += (_, data) =>
        {
            if (data.Data == null || error.Length >= 4096) return;
            error.AppendLine(data.Data[..Math.Min(data.Data.Length, 4096 - error.Length)]);
        };
        process.BeginErrorReadLine();
        using (token.Register(() =>
        {
            try { process.Kill(true); }
            catch (InvalidOperationException) { }
        }))
        {
            process.WaitForExit();
        }
        token.ThrowIfCancellationRequested();
        return (process.ExitCode, error.ToString());
    }

    public void Dispose()
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;
        try { Directory.Delete(directory, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
