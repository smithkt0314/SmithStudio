using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AnimeStudio
{
    public sealed partial class FolderAssetCatalog
    {
        // UnityCN and StringCache are shared by the legacy parser. Hold this lease
        // across the entire GUI operation, including lazy conversion on the UI thread.
        private static readonly SemaphoreSlim parserAccess = new(1, 1);
        public static async Task<IDisposable> PauseScanningAsync(CancellationToken token = default)
        {
            await parserAccess.WaitAsync(token).ConfigureAwait(false);
            return new ScanLease();
        }
        private static IDisposable AcquireScanAccess(CancellationToken token)
        {
            parserAccess.Wait(token);
            return new ScanLease();
        }
        private sealed class ScanLease : IDisposable
        {
            private int released;
            public void Dispose() { if (Interlocked.Exchange(ref released, 1) == 0) parserAccess.Release(); }
        }

        private readonly byte[] publishBuffer = new byte[65536];
        private void PublishBatch(FolderAssetCatalog batch, CancellationToken token)
        {
            batch.writer.Flush(); batch.indexWriter.Flush(); batch.animationCandidates?.Flush();
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (batch.TotalCount > int.MaxValue - TotalCount) throw new InvalidDataException("Too many catalog assets.");
                // Never reuse a UI read/filter cursor as an append cursor.
                data.Position = data.Length; index.Position = index.Length;
                batch.data.Position = batch.index.Position = 0;
                if (batch.animationCandidates != null) batch.animationCandidates.Position = 0;
                using var offsets = new BinaryReader(batch.index, System.Text.Encoding.UTF8, leaveOpen: true);
                using var clips = batch.animationCandidates == null ? null
                    : new BinaryReader(batch.animationCandidates, System.Text.Encoding.UTF8, leaveOpen: true);
                long clipAddress = batch.animationCandidateCount > 0 ? clips.ReadInt64() : -1;
                int clipIndex = 0;
                long start = batch.TotalCount > 0 ? offsets.ReadInt64() : 0;
                Span<byte> addressBytes = stackalloc byte[sizeof(long)];
                for (int i = 0; i < batch.TotalCount; i++)
                {
                    // A file is committed atomically; cancellation is observed between files.
                    var end = i + 1 < batch.TotalCount ? offsets.ReadInt64() : batch.data.Length;
                    var destination = data.Position;
                    indexWriter.Write(destination);
                    long remaining = end - start - sizeof(int);
                    while (remaining > 0)
                    {
                        var size = batch.data.Read(publishBuffer, 0, (int)Math.Min(publishBuffer.Length, remaining));
                        if (size == 0) throw new EndOfStreamException();
                        data.Write(publishBuffer, 0, size); remaining -= size;
                    }
                    batch.data.Position += sizeof(int);
                    writer.Write(TotalCount++);
                    if (start == clipAddress)
                    {
                        animationCandidates ??= CreateFile("animation-candidates");
                        animationCandidates.Position = animationCandidates.Length;
                        BinaryPrimitives.WriteInt64LittleEndian(addressBytes, destination);
                        animationCandidates.Write(addressBytes);
                        animationCandidateCount++;
                        clipAddress = ++clipIndex < batch.animationCandidateCount ? clips.ReadInt64() : -1;
                    }
                    start = end;
                }
                writer.Flush(); indexWriter.Flush(); animationCandidates?.Flush();
                foreach (var cab in batch.cabs) cabs.TryAdd(cab.Key, cab.Value);
                types.UnionWith(batch.types);
                LoadedFiles = batch.LoadedFiles; FailedFiles = batch.FailedFiles;
                SkippedFiles = batch.SkippedFiles; CachedFiles = batch.CachedFiles; ScannedFiles = batch.ScannedFiles;
                if (ReferenceEquals(view, index)) Count = TotalCount;
                // A filtered/sorted view is a stable snapshot. Search again to include
                // newly completed files, avoiding repeated whole-folder O(n²) scans.
            }
            batch.data.SetLength(0); batch.data.Position = 0;
            batch.index.SetLength(0); batch.index.Position = 0;
            batch.TotalCount = batch.Count = 0;
            batch.cabs.Clear(); batch.types.Clear();
            if (batch.animationCandidates != null) { batch.animationCandidates.SetLength(0); batch.animationCandidates.Position = 0; }
            batch.animationCandidateCount = 0;
            token.ThrowIfCancellationRequested();
        }
    }
}
