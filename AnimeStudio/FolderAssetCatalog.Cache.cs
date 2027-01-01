using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    public sealed partial class FolderAssetCatalog
    {
        /// <summary>
        /// Append-only metadata checkpoints, one committed frame per source file.
        /// No Unity objects, payloads or whole-folder asset arrays are cached in RAM.
        /// </summary>
        private sealed class ScanCache : IDisposable
        {
            private const int Magic = 0x31435341; // ASC1; bump when metadata interpretation changes.
            private const int DigestSize = 32;
            private readonly FileStream stream;
            private readonly BinaryReader input;
            private readonly BinaryWriter output;
            private readonly Dictionary<string, Frame> frames = new(StringComparer.OrdinalIgnoreCase);
            private readonly byte[] buffer = new byte[65536];
            private bool usable = true;
            private bool closed;
            private record Frame(long Start, long End, FileStamp Stamp);
            internal readonly record struct FileStamp(long Length, long Modified);

            public static FileStamp? Stamp(string source)
            {
                try
                {
                    var info = new FileInfo(source);
                    return info.Exists ? new(info.Length, info.LastWriteTimeUtc.Ticks) : null;
                }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            }

            public static ScanCache Open(string root, string folder, Game game, bool includeHidden, CancellationToken token, string unityVersion = null)
            {
                if (string.IsNullOrEmpty(root)) return null;
                ScanCache cache = null;
                try
                {
                    // Stream configuration into the hash, including container-name mappings
                    // and decryption keys. Neither keys nor an extra copy of Paths is stored.
                    using var hash = SHA256.Create();
                    using (var crypto = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
                    using (var signature = new BinaryWriter(crypto, Encoding.UTF8))
                    {
                        signature.Write(Magic);
                        signature.Write(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant());
                        signature.Write(Newtonsoft.Json.JsonConvert.SerializeObject(game));
                        // The previous loader cached publisher-wrapped PGR bundles as
                        // empty resource files. Re-index those sources after recognizing the header.
                        if (game.Type is GameType.PGR_GLB_KR or GameType.PGR_CN_JP_TW ||
                            game is UnityCNGame cn && cn.Key.Name.StartsWith("Punishing Gray Raven", StringComparison.OrdinalIgnoreCase))
                            signature.Write("PGRPublisherHeader:1");
                        if (game.Type == GameType.YiRenZhiXia) signature.Write("YiRenContainer:4");
                        signature.Write(includeHidden);
                        if (!string.IsNullOrEmpty(unityVersion)) signature.Write("UnityVersion:" + unityVersion);
                        if (game.Type.IsGISubGroup() && !string.IsNullOrEmpty(ResourceIndex.Fingerprint)) signature.Write("AssetIndex:" + ResourceIndex.Fingerprint);
                        foreach (var type in Enum.GetValues<ClassIDType>())
                        {
                            signature.Write((int)type);
                            signature.Write(type.CanParse());
                            signature.Write(type.CanExport());
                        }
                        foreach (var pair in AssetsHelper.Paths)
                        {
                            token.ThrowIfCancellationRequested();
                            signature.Write(pair.Key);
                            signature.Write(pair.Value ?? string.Empty);
                        }
                    }
                    var key = Convert.ToHexString(hash.Hash);
                    Directory.CreateDirectory(root);
                    cache = new ScanCache(Path.Combine(root, key + ".cache"));
                    cache.ReadFrames(token);
                    return cache;
                }
                catch (Exception e) when (IsCacheError(e))
                {
                    cache?.Dispose();
                    Logger.Warning("Folder metadata cache unavailable; scanning source files: " + e.Message);
                    return null;
                }
                catch { cache?.Dispose(); throw; }
            }

            private ScanCache(string path)
            {
                // A second process can still index normally while this cache is in use.
                stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 65536);
                input = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
                output = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            }

            private void ReadFrames(CancellationToken token)
            {
                if (stream.Length < sizeof(int) || input.ReadInt32() != Magic)
                {
                    stream.SetLength(0);
                    stream.Position = 0;
                    output.Write(Magic);
                    output.Flush();
                }
                long goodEnd = sizeof(int);
                while (stream.Position < stream.Length)
                {
                    token.ThrowIfCancellationRequested();
                    var start = stream.Position;
                    try
                    {
                        var length = input.ReadInt64();
                        if (length < DigestSize + 1 + 2 * sizeof(long) || length > stream.Length - stream.Position) break;
                        var end = stream.Position + length;
                        stream.Position += DigestSize;
                        // Bound the untrusted frame header before allocating its path.
                        var bytes = input.Read7BitEncodedInt();
                        if (bytes < 0 || bytes > 32768 || bytes > end - stream.Position - 2 * sizeof(long)) break;
                        var source = Encoding.UTF8.GetString(input.ReadBytes(bytes));
                        var stamp = new FileStamp(input.ReadInt64(), input.ReadInt64());
                        frames[source] = new Frame(start, end, stamp);
                        stream.Position = goodEnd = end;
                    }
                    catch (Exception e) when (IsCacheError(e)) { break; }
                }
                // Interrupted writes have a zero length until the whole frame is committed.
                // Preserve every earlier checkpoint and discard only the incomplete tail.
                stream.SetLength(goodEnd);
                stream.Position = goodEnd;
            }

            public bool TryRestore(FolderAssetCatalog target, string source, FileStamp stamp, CancellationToken token)
            {
                if (!usable || !frames.TryGetValue(source, out var frame) || frame.Stamp != stamp) return false;
                var initialCount = target.TotalCount;
                var initialByte = target.data.Position;
                var initialAnimationCount = target.animationCandidateCount;
                var initialAnimationBytes = target.animationCandidates?.Length ?? 0;
                var initialTypes = target.types.ToArray();
                try
                {
                    stream.Position = frame.Start + sizeof(long);
                    var digest = input.ReadBytes(DigestSize);
                    var bodyStart = stream.Position;
                    var actual = HashRange(bodyStart, frame.End - bodyStart, token);
                    if (!CryptographicOperations.FixedTimeEquals(digest, actual))
                        throw new InvalidDataException("Damaged folder metadata checkpoint.");
                    using var body = new BoundedStream(stream, bodyStart, frame.End - bodyStart, leaveOpen: true);
                    using var fields = new BinaryReader(body, Encoding.UTF8);
                    if (fields.ReadString() != source || new FileStamp(fields.ReadInt64(), fields.ReadInt64()) != stamp)
                        throw new InvalidDataException("Folder metadata source changed.");
                    var loaded = fields.ReadBoolean();
                    var cabCount = fields.ReadInt32();
                    if (cabCount < 0 || cabCount > body.Length / 9) throw new InvalidDataException("Invalid CAB count.");
                    var locations = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < cabCount; i++) locations.Add(fields.ReadString(), fields.ReadInt64());
                    var count = fields.ReadInt32();
                    if (count < 0 || count > body.Length / 36) throw new InvalidDataException("Invalid asset count.");
                    for (int i = 0; i < count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        target.Append(new AssetEntry
                        {
                            Name = fields.ReadString(), Container = fields.ReadString(), Source = fields.ReadString(),
                            SerializedFileName = fields.ReadString(), PathID = fields.ReadInt64(),
                            Type = (ClassIDType)fields.ReadInt32(), SerializedSize = fields.ReadInt64(), Offset = fields.ReadInt64()
                        });
                        fields.ReadInt32(); // Reassign row IDs when files were added or removed.
                    }
                    if (body.Position != body.Length) throw new InvalidDataException("Unexpected metadata checkpoint size.");
                    foreach (var cab in locations) target.cabs.TryAdd(cab.Key, (source, cab.Value));
                    if (loaded) target.LoadedFiles++; else target.SkippedFiles++;
                    return true;
                }
                catch (Exception e) when (IsCacheError(e))
                {
                    // A damaged cache is optional. Roll back rows before scanning the original.
                    target.writer.Flush(); target.indexWriter.Flush();
                    target.data.SetLength(initialByte); target.data.Position = initialByte;
                    target.index.SetLength((long)initialCount * sizeof(long)); target.index.Position = target.index.Length;
                    target.TotalCount = initialCount;
                    target.types.Clear(); target.types.UnionWith(initialTypes);
                    if (target.animationCandidates != null)
                    {
                        target.animationCandidates.SetLength(initialAnimationBytes);
                        target.animationCandidates.Position = initialAnimationBytes;
                    }
                    target.animationCandidateCount = initialAnimationCount;
                    frames.Remove(source);
                    return false;
                }
            }

            public void Save(string source, FileStamp stamp, bool loaded, Dictionary<string, long> cabs,
                FileStream assets, long firstByte, int count, CancellationToken token)
            {
                if (!usable) return;
                var assetsEnd = assets.Position;
                try
                {
                    stream.Position = stream.Length;
                    var start = stream.Position;
                    output.Write(0L);
                    output.Write(new byte[DigestSize]);
                    var bodyStart = stream.Position;
                    output.Write(source); output.Write(stamp.Length); output.Write(stamp.Modified);
                    output.Write(loaded); output.Write(cabs.Count);
                    foreach (var pair in cabs) { output.Write(pair.Key); output.Write(pair.Value); }
                    output.Write(count); output.Flush();
                    assets.Position = firstByte;
                    Copy(assets, stream, assetsEnd - firstByte, token);
                    var end = stream.Position;
                    stream.Flush();
                    var digest = HashRange(bodyStart, end - bodyStart, token);
                    stream.Position = start + sizeof(long);
                    output.Write(digest); output.Flush();
                    stream.Position = start;
                    output.Write(end - start - sizeof(long)); output.Flush();
                    stream.Position = end;
                    frames[source] = new Frame(start, end, stamp);
                }
                catch (Exception e) when (IsCacheError(e))
                {
                    usable = false;
                    Logger.Warning("Folder metadata cache write failed; indexing continues: " + e.Message);
                }
                finally { assets.Position = assetsEnd; }
            }

            public void Compact(string[] files, CancellationToken token)
            {
                if (!usable) return;
                var live = files.Where(frames.ContainsKey).Select(f => frames[f]).ToArray();
                var liveBytes = live.Sum(f => f.End - f.Start);
                if (stream.Length < 128L * 1024 * 1024 || stream.Length <= 2 * liveBytes) return;
                var temporary = stream.Name + ".compact";
                try
                {
                    // Copy all live frames to a sibling before touching the old file.
                    // The cache is closed by the caller immediately after Build completes.
                    using (var compact = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 65536))
                    {
                        using (var header = new BinaryWriter(compact, Encoding.UTF8, leaveOpen: true)) header.Write(Magic);
                        foreach (var frame in live)
                        {
                            stream.Position = frame.Start;
                            Copy(stream, compact, frame.End - frame.Start, token);
                        }
                        compact.Flush();
                    }
                    // Windows cannot replace an open cache. Dispose its handle first;
                    // atomic rename leaves the original intact on failure/interruption.
                    Dispose();
                    usable = false;
                    File.Move(temporary, stream.Name, overwrite: true);
                }
                catch (Exception e) when (IsCacheError(e)) { Logger.Warning("Folder cache compaction skipped: " + e.Message); }
                finally
                {
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (Exception e) when (IsCacheError(e)) { }
                }
            }

            private byte[] HashRange(long start, long length, CancellationToken token)
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                stream.Position = start;
                while (length > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var size = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                    if (size == 0) throw new EndOfStreamException();
                    hash.AppendData(buffer, 0, size);
                    length -= size;
                }
                return hash.GetHashAndReset();
            }

            private void Copy(Stream source, Stream destination, long length, CancellationToken token)
            {
                while (length > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var size = source.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                    if (size == 0) throw new EndOfStreamException();
                    destination.Write(buffer, 0, size);
                    length -= size;
                }
            }

            private static bool IsCacheError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException;
            public void Dispose()
            {
                if (closed) return;
                closed = true;
                output.Dispose(); input.Dispose(); stream.Dispose();
            }
        }
    }
}
