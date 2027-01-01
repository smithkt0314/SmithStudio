using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    // Values follow the folder browser's column order.
    public enum CatalogSortColumn { Name, Container, Type, PathID, SerializedSize, Source }

    public sealed partial class FolderAssetCatalog
    {
        private readonly record struct SortKey(long Address, int Index, string Text, long Number);

        public void Sort(CatalogSortColumn column, bool descending, CancellationToken cancellationToken)
        {
            if (!Enum.IsDefined(column)) throw new ArgumentOutOfRangeException(nameof(column));
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var sorted = SortAddresses(view, Count, column, descending, cancellationToken);
                if (!ReferenceEquals(view, index)) view.Dispose();
                view = sorted;
                SortColumn = column;
                SortDescending = descending;
            }
        }

        // Keep only a bounded batch of keys, then merge at most 32 runs at once.
        // Full CatalogAsset records and the original selection index stay on disk.
        private FileStream SortAddresses(FileStream addresses, int count, CatalogSortColumn column,
            bool descending, CancellationToken token)
        {
            const int batchLimit = 8192, textByteLimit = 4 * 1024 * 1024, fanIn = 32;
            token.ThrowIfCancellationRequested();
            var numeric = column is CatalogSortColumn.PathID or CatalogSortColumn.SerializedSize;
            var comparer = Comparer<SortKey>.Create((a, b) =>
            {
                var order = numeric ? a.Number.CompareTo(b.Number) : StringComparer.OrdinalIgnoreCase.Compare(a.Text, b.Text);
                // A tie always uses the original identity, even in descending order.
                return order == 0 ? a.Index.CompareTo(b.Index) : descending ? -order : order;
            });
            var typeNames = new Dictionary<ClassIDType, string>();
            var batch = new List<SortKey>(batchLimit);
            var runs = new List<(long Start, long End)>();
            var scratch = CreateFile("sort-" + Guid.NewGuid().ToString("N"));
            FileStream result = null;
            try
            {
                using (var input = new BinaryReader(addresses, Encoding.UTF8, leaveOpen: true))
                using (var output = new BinaryWriter(scratch, Encoding.UTF8, leaveOpen: true))
                {
                    addresses.Position = 0;
                    var textBytes = 0L;
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var address = input.ReadInt64();
                        data.Position = address;
                        var asset = ReadRecord();
                        var text = column switch
                        {
                            CatalogSortColumn.Name => asset.Name,
                            CatalogSortColumn.Container => asset.Container,
                            CatalogSortColumn.Source => asset.Source,
                            CatalogSortColumn.Type => typeNames.TryGetValue(asset.Type, out var name) ? name
                                : typeNames[asset.Type] = asset.Type.ToString(),
                            _ => string.Empty
                        };
                        batch.Add(new SortKey(address, asset.Index, text,
                            column == CatalogSortColumn.PathID ? asset.PathID : asset.SerializedSize));
                        textBytes += text.Length * 2L;
                        if (batch.Count < batchLimit && textBytes < textByteLimit && i + 1 < count) continue;
                        batch.Sort(comparer);
                        var start = scratch.Position;
                        foreach (var key in batch) WriteKey(output, key);
                        runs.Add((start, scratch.Position));
                        batch.Clear();
                        textBytes = 0;
                    }
                    output.Flush();
                }
                while (runs.Count > 1)
                {
                    token.ThrowIfCancellationRequested();
                    var merged = CreateFile("sort-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var mergedRuns = new List<(long Start, long End)>();
                        using var output = new BinaryWriter(merged, Encoding.UTF8, leaveOpen: true);
                        for (int start = 0; start < runs.Count; start += fanIn)
                        {
                            var readers = new List<BinaryReader>(fanIn);
                            try
                            {
                                var queue = new PriorityQueue<(BinaryReader Reader, long End), SortKey>(comparer);
                                for (int j = start; j < Math.Min(start + fanIn, runs.Count); j++)
                                {
                                    var stream = new FileStream(scratch.Name, FileMode.Open, FileAccess.Read,
                                        FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
                                    var runReader = new BinaryReader(stream, Encoding.UTF8);
                                    readers.Add(runReader);
                                    stream.Position = runs[j].Start;
                                    queue.Enqueue((runReader, runs[j].End), ReadKey(runReader));
                                }
                                var runStart = merged.Position;
                                while (queue.TryDequeue(out var run, out var key))
                                {
                                    token.ThrowIfCancellationRequested();
                                    WriteKey(output, key);
                                    if (run.Reader.BaseStream.Position < run.End)
                                        queue.Enqueue(run, ReadKey(run.Reader));
                                }
                                mergedRuns.Add((runStart, merged.Position));
                            }
                            finally { foreach (var runReader in readers) runReader.Dispose(); }
                        }
                        output.Flush();
                        runs = mergedRuns;
                    }
                    catch { merged.Dispose(); throw; }
                    scratch.Dispose();
                    scratch = merged;
                }
                // The final view contains only 8-byte record addresses.
                result = CreateFile("order-" + Guid.NewGuid().ToString("N"));
                using (var output = new BinaryWriter(result, Encoding.UTF8, leaveOpen: true))
                using (var input = new BinaryReader(scratch, Encoding.UTF8, leaveOpen: true))
                {
                    scratch.Position = 0;
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        output.Write(ReadKey(input).Address);
                    }
                    output.Flush();
                }
                token.ThrowIfCancellationRequested();
                return result;
            }
            catch { result?.Dispose(); throw; }
            finally { scratch.Dispose(); }

            void WriteKey(BinaryWriter output, SortKey key)
            {
                output.Write(key.Address);
                output.Write(key.Index);
                if (numeric) output.Write(key.Number); else output.Write(key.Text);
            }
            SortKey ReadKey(BinaryReader input)
            {
                var address = input.ReadInt64();
                var originalIndex = input.ReadInt32();
                return numeric ? new(address, originalIndex, string.Empty, input.ReadInt64())
                    : new(address, originalIndex, input.ReadString(), 0);
            }
        }
    }
}
