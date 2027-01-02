using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Pak.Objects;

namespace FModel;

internal sealed class StudioVideoFile : IDisposable
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "AnimeStudio-FModel-Video", Environment.ProcessId.ToString());
    private static readonly ConcurrentDictionary<string, byte> Pending = new(StringComparer.OrdinalIgnoreCase);
    internal const int ChunkSize = 1024 * 1024;
    public string FilePath { get; }
    private int disposed;

    private StudioVideoFile(string path) { FilePath = path; Pending.TryAdd(path, 0); }

    internal static StudioVideoFile Create(string extension)
    {
        Directory.CreateDirectory(Root);
        return new StudioVideoFile(Path.Combine(Root, Guid.NewGuid().ToString("N") + extension));
    }

    internal static StudioVideoFile Extract(GameFile entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entry.Size <= 0) throw new InvalidDataException("영상 파일이 비어 있습니다.");
        var video = Create("." + entry.Extension.ToLowerInvariant());
        try
        {
            using (var destination = new FileStream(video.FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536))
            {
                if (entry is FPakEntry)
                {
                    // CUE4Parse's range extraction also handles WuWa's partially encrypted PAK entries.
                    // Never materialize the entire movie as a byte array.
                    for (long offset = 0; offset < entry.Size;)
                    {
                        token.ThrowIfCancellationRequested();
                        var count = (int)Math.Min(ChunkSize, entry.Size - offset);
                        var bytes = entry.Read(new FByteBulkDataHeader(default, count, (uint)count, offset, default));
                        if (bytes.Length != count) throw new InvalidDataException("영상 범위 읽기 결과가 요청한 크기와 다릅니다.");
                        destination.Write(bytes);
                        offset += count;
                    }
                }
                else
                {
                    using var source = entry.CreateReader();
                    var buffer = new byte[ChunkSize];
                    while (source.Position < source.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        var count = source.Read(buffer, 0, (int)Math.Min(buffer.Length, source.Length - source.Position));
                        if (count <= 0) throw new EndOfStreamException("영상 파일을 끝까지 읽지 못했습니다.");
                        destination.Write(buffer, 0, count);
                    }
                }
                token.ThrowIfCancellationRequested();
                if (destination.Length != entry.Size) throw new InvalidDataException("영상 파일 크기가 일치하지 않습니다.");
            }
            if (entry.Extension.Equals("usm", StringComparison.OrdinalIgnoreCase))
            {
                StudioUsmVideo usm = null;
                try
                {
                    usm = StudioUsmVideo.Prepare(video.FilePath, token);
                    var output = Create(".mp4");
                    try { File.Copy(usm.VideoPath, output.FilePath, true); }
                    catch { output.Dispose(); throw; }
                    return output;
                }
                finally
                {
                    usm?.Dispose();
                    video.Dispose();
                }
            }
            return video;
        }
        catch { video.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (TryDelete(FilePath)) return;
        // Media Foundation can release its file handle on the render thread just after Close().
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(100).ConfigureAwait(false);
                if (TryDelete(FilePath)) return;
            }
        });
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            Pending.TryRemove(path, out _);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static void Cleanup()
    {
        foreach (var path in Pending.Keys) TryDelete(path);
        try { Directory.Delete(Root); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
