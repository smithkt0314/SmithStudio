using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AnimeStudio.Yuna;

public sealed record YunaEntry(string Path, long Offset, long Size, string? LooseSource = null, long Modified = 0)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Type => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public string SizeText => Size >= 1048576 ? $"{Size / 1048576.0:N1} MiB" : $"{Size / 1024.0:N1} KiB";
}

public sealed record YunaProgress(long Completed, long Total, int Files);

/// <summary>Read-only, bounded-window reader for Yuna PLPcK and split data.pack~N archives.</summary>
public sealed class YunaPackage : IDisposable
{
    private sealed record Part(string Path, long Start, long Length, long Modified, FileStream File);
    private readonly List<Part> parts = [];
    private readonly Dictionary<string, YunaEntry> entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly byte[] key = CreateKey();
    private bool disposed;
    public string Source { get; }
    public long Length { get; private set; }
    public bool Encrypted { get; private set; }
    public bool Cached { get; private set; }
    public IReadOnlyCollection<YunaEntry> Entries => entries.Values;
    public YunaEntry? FindEntry(string path) => entries.GetValueOrDefault(path);
    public int PartCount => parts.Count;
    private YunaPackage(string path) => Source = path;

    public static string ResolveSource(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        if (File.Exists(path))
        {
            int split = path.LastIndexOf(".pack~", StringComparison.OrdinalIgnoreCase);
            return split >= 0 ? path[..(split + 5)] : path;
        }
        foreach (string suffix in new[] { "data.pack", "appdata/cznlive/data.pack", "bin/appdata/cznlive/data.pack", "appdata/prod/data.pack", "bin/appdata/prod/data.pack" })
        {
            string candidate = System.IO.Path.Combine(path, suffix.Replace('/', System.IO.Path.DirectorySeparatorChar));
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Yuna data.pack을 찾지 못했습니다. 설치 폴더 또는 data.pack을 선택하세요.", path);
    }

    public static YunaPackage Open(string path, CancellationToken token = default, IProgress<YunaProgress>? progress = null, string? cacheDirectory = null)
    {
        var package = new YunaPackage(ResolveSource(path));
        try
        {
            package.OpenParts(token);
            Span<byte> magic = stackalloc byte[5]; package.ReadAt(0, magic);
            if (magic.SequenceEqual(new byte[] { 0x71, 0x40, 0xBD, 0x73, 0x93 })) package.Encrypted = true;
            else if (!magic.SequenceEqual("PLPcK"u8)) throw new InvalidDataException("지원하지 않는 Yuna 패키지 헤더입니다.");
            cacheDirectory ??= System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnimeStudio", "YunaCatalog-v1");
            string fingerprint = string.Join("\n", package.parts.Select(p => $"{p.Path}|{p.Length}|{p.Modified}"));
            string cache = System.IO.Path.Combine(cacheDirectory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(package.Source))) + ".index");
            if (!package.Restore(cache, fingerprint, token))
            {
                package.Scan(token, progress);
                package.ValidateSources();
                package.Save(cache, fingerprint, token);
            }
            else package.Cached = true;
            package.MergeLooseFiles(token);
            token.ThrowIfCancellationRequested();
            progress?.Report(new(package.Length, package.Length, package.entries.Count));
            return package;
        }
        catch { package.Dispose(); throw; }
    }

    private void MergeLooseFiles(CancellationToken token)
    {
        string directory = System.IO.Path.GetDirectoryName(Source)!;
        var roots = new[] { System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, "../..", "bundle.unpacked")), System.IO.Path.Combine(directory, "data.unpacked") };
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.EnumerateFiles(root, "*", options))
            {
                token.ThrowIfCancellationRequested(); string name;
                try { name = NormalizePath(System.IO.Path.GetRelativePath(root, path)); }
                catch (ArgumentException) { continue; }
                var file = new FileInfo(path);
                entries[name] = new(name, 0, file.Length, file.FullName, file.LastWriteTimeUtc.Ticks);
            }
        }
    }

    private void OpenParts(CancellationToken token)
    {
        var paths = new SortedDictionary<int, string> { [0] = Source };
        foreach (string candidate in Directory.EnumerateFiles(System.IO.Path.GetDirectoryName(Source)!, System.IO.Path.GetFileName(Source) + "~*"))
        {
            string tail = candidate[(Source.Length + 1)..];
            if (int.TryParse(tail, out int number) && number > 0 && number < 1000) paths.Add(number, candidate);
        }
        int expected = 0;
        foreach (var (number, path) in paths)
        {
            token.ThrowIfCancellationRequested();
            if (number != expected) throw new FileNotFoundException($"분할 패키지가 빠져 있습니다: {Source}~{expected}");
            expected++;
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.RandomAccess);
            if (file.Length == 0) { file.Dispose(); throw new InvalidDataException("빈 Yuna 패키지 조각: " + path); }
            parts.Add(new(path, Length, file.Length, File.GetLastWriteTimeUtc(path).Ticks, file));
            Length = checked(Length + file.Length);
        }
    }

    private static byte[] CreateKey()
    {
        var result = new byte[129]; uint state = 0x24D1C;
        for (int i = 0; i < result.Length; i++) { state = unchecked(state * 0x41C64E6D) & 0x7FFFFFFF; result[i] = (byte)(state >> 16); }
        return result;
    }
    private void Transform(Span<byte> bytes, long offset)
    {
        if (!Encrypted) return;
        int phase = (int)(offset % key.Length);
        for (int i = 0; i < bytes.Length; i++) { bytes[i] ^= key[phase]; if (++phase == key.Length) phase = 0; }
    }
    private void ReadAt(long offset, Span<byte> output)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (offset < 0 || output.Length > Length - offset) throw new EndOfStreamException("Yuna 패키지 범위를 벗어났습니다.");
        foreach (var part in parts)
        {
            if (offset >= part.Start + part.Length) continue;
            long local = offset - part.Start;
            int count = (int)Math.Min(output.Length, part.Length - local);
            int done = 0;
            while (done < count)
            {
                int read = RandomAccess.Read(part.File.SafeFileHandle, output.Slice(done, count - done), local + done);
                if (read == 0) throw new EndOfStreamException("Yuna 패키지 조각이 잘렸습니다.");
                done += read;
            }
            offset += count; output = output[count..];
            if (output.Length == 0) return;
        }
    }

    private void Scan(CancellationToken token, IProgress<YunaProgress>? progress)
    {
        var window = new byte[1024 * 1024]; long windowStart = -1; int windowSize = 0;
        Span<byte> header = stackalloc byte[15]; Span<byte> pathBytes = stackalloc byte[255];
        long cursor = Encrypted ? 4 : 0, reportAt = 0;
        while (cursor < Length)
        {
            token.ThrowIfCancellationRequested();
            if (cursor >= reportAt) { progress?.Report(new(cursor, Length, entries.Count)); reportAt = cursor + 16 * 1024 * 1024; }
            if (cursor < windowStart || cursor >= windowStart + windowSize)
            {
                windowStart = cursor; windowSize = (int)Math.Min(window.Length, Length - cursor);
                ReadAt(cursor, window.AsSpan(0, windowSize)); Transform(window.AsSpan(0, windowSize), cursor);
            }
            int relative = (int)(cursor - windowStart);
            int found = window.AsSpan(relative, windowSize - relative).IndexOf((byte)2);
            if (found < 0) { cursor = windowStart + windowSize; continue; }
            long marker = cursor + found; cursor = marker + 1;
            long start = marker - 4;
            if (start < 0 || start > Length - header.Length) continue;
            ReadAt(start, header); Transform(header, start);
            uint containerSize = BinaryPrimitives.ReadUInt32LittleEndian(header);
            int pathSize = header[5]; uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[6..]);
            if (pathSize == 0 || (ulong)pathSize + size + 19 != containerSize) continue;
            long dataOffset = start + header.Length + pathSize;
            if (dataOffset > Length || size > Length - dataOffset) continue;
            var name = pathBytes[..pathSize]; ReadAt(start + header.Length, name); Transform(name, start + header.Length);
            string path;
            try { path = NormalizePath(new UTF8Encoding(false, true).GetString(name)); }
            catch (Exception e) when (e is ArgumentException or DecoderFallbackException) { continue; }
            if (!path.Contains('.') && !path.Contains('/')) continue;
            entries[path] = new(path, dataOffset, size); // Last archive record replaces an earlier revision.
            if (entries.Count > 2_000_000) throw new InvalidDataException("Yuna 패키지 파일 수가 제한을 초과했습니다.");
            cursor = Encrypted ? start + 4L + containerSize : dataOffset + size;
        }
        if (entries.Count == 0) throw new InvalidDataException("Yuna 패키지에서 파일 레코드를 찾지 못했습니다.");
    }

    public static string NormalizePath(string path)
    {
        path = path.Replace('\\', '/');
        if (path.Length is 0 or > 2048 || path.StartsWith('/') || path.Contains(':') || path.Any(c => c < 32)) throw new ArgumentException("잘못된 Yuna 파일 경로입니다.");
        foreach (string segment in path.Split('/'))
        {
            if (segment is "" or "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.') || segment.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("안전하지 않은 Yuna 파일 경로입니다.");
            string stem = segment.Split('.')[0].ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '0' and <= '9')
                throw new ArgumentException("예약된 Yuna 파일 이름입니다.");
        }
        return path;
    }

    public void ValidateSources()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        foreach (var part in parts)
        {
            var info = new FileInfo(part.Path);
            if (!info.Exists || info.Length != part.Length || info.LastWriteTimeUtc.Ticks != part.Modified)
                throw new IOException("게임 패키지가 변경되었습니다. 패키지를 다시 열어 주세요.");
        }
    }

    public byte[] Read(YunaEntry entry, int maximumBytes = 64 * 1024 * 1024, CancellationToken token = default)
    {
        if (entry.Size > maximumBytes) throw new NotSupportedException("프리뷰 크기 제한을 초과합니다. 원본 추출을 사용하세요.");
        return ReadPrefix(entry, checked((int)entry.Size), token);
    }
    public byte[] ReadPrefix(YunaEntry entry, int maximumBytes, CancellationToken token = default)
    {
        ValidateEntry(entry);
        if (maximumBytes < 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        byte[] output = new byte[(int)Math.Min(entry.Size, maximumBytes)];
        using var loose = entry.LooseSource == null ? null : new FileStream(entry.LooseSource, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        for (int done = 0; done < output.Length;)
        {
            token.ThrowIfCancellationRequested(); int count = Math.Min(65536, output.Length - done);
            var bytes = output.AsSpan(done, count);
            if (loose != null) loose.ReadExactly(bytes);
            else { ReadAt(entry.Offset + done, bytes); Transform(bytes, entry.Offset + done); }
            done += count;
        }
        token.ThrowIfCancellationRequested(); ValidateEntry(entry); return output;
    }
    private void ValidateEntry(YunaEntry entry)
    {
        ValidateSources();
        if (!entries.TryGetValue(entry.Path, out var actual) || actual != entry) throw new ArgumentException("현재 패키지의 파일이 아닙니다.");
        if (entry.LooseSource != null)
        {
            var file = new FileInfo(entry.LooseSource);
            if (!file.Exists || file.Length != entry.Size || file.LastWriteTimeUtc.Ticks != entry.Modified)
                throw new IOException("외부 Yuna 파일이 변경되었습니다. 패키지를 다시 열어 주세요.");
        }
    }
    public void CopyTo(YunaEntry entry, Stream output, CancellationToken token = default)
    {
        ValidateEntry(entry);
        byte[] buffer = new byte[65536]; long position = entry.Offset, remaining = entry.Size;
        using var loose = entry.LooseSource == null ? null : new FileStream(entry.LooseSource, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested(); int count = (int)Math.Min(buffer.Length, remaining);
            var bytes = buffer.AsSpan(0, count);
            if (loose != null) loose.ReadExactly(bytes);
            else { ReadAt(position, bytes); Transform(bytes, position); }
            output.Write(bytes);
            position += count; remaining -= count;
        }
        token.ThrowIfCancellationRequested(); ValidateEntry(entry);
    }
    public bool Export(YunaEntry entry, string directory, CancellationToken token = default)
        => WriteExport(directory, entry.Path, output => CopyTo(entry, output, token), token);

    public static bool WriteExport(string directory, string relativePath, Action<Stream> write, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string root = System.IO.Path.GetFullPath(directory).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, NormalizePath(relativePath).Replace('/', System.IO.Path.DirectorySeparatorChar)));
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("추출 경로가 대상 폴더를 벗어납니다.");
        if (File.Exists(target)) return false;
        string parent = System.IO.Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(root);
        string current = System.IO.Path.TrimEndingDirectorySeparator(root);
        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("링크 폴더에는 추출할 수 없습니다.");
        foreach (string segment in System.IO.Path.GetRelativePath(root, parent).Split(System.IO.Path.DirectorySeparatorChar))
        {
            if (segment == ".") continue;
            current = System.IO.Path.Combine(current, segment);
            if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("링크 폴더에는 추출할 수 없습니다.");
            Directory.CreateDirectory(current);
        }
        string pending = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)) write(output);
            token.ThrowIfCancellationRequested(); File.Move(pending, target); return true;
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private bool Restore(string path, string fingerprint, CancellationToken token)
    {
        try
        {
            using var stream = File.OpenRead(path); using var r = new BinaryReader(stream);
            if (stream.Length < 40 || stream.Length > 256 * 1024 * 1024) return false;
            long bodyLength = stream.Length - 32;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65536]; long left = bodyLength;
            while (left > 0) { token.ThrowIfCancellationRequested(); int bytesRead = stream.Read(buffer, 0, (int)Math.Min(left, buffer.Length)); if (bytesRead == 0) return false; hash.AppendData(buffer, 0, bytesRead); left -= bytesRead; }
            var digest = new byte[32]; stream.ReadExactly(digest);
            if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), digest)) return false;
            stream.Position = 0;
            string Text(int maximum)
            {
                int count = r.Read7BitEncodedInt();
                if (count < 0 || count > maximum || count > bodyLength - stream.Position) throw new InvalidDataException();
                return new UTF8Encoding(false, true).GetString(r.ReadBytes(count));
            }
            if (r.ReadInt32() != 0x314E5559 || Text(1024 * 1024) != fingerprint) return false;
            int count = r.ReadInt32(); if (count < 1 || count > 2_000_000 || count > stream.Length / 18) return false;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested(); string name = NormalizePath(Text(8192)); long offset = r.ReadInt64(), size = r.ReadInt64();
                if (offset < 0 || size < 0 || offset > Length || size > Length - offset || !entries.TryAdd(name, new(name, offset, size))) throw new InvalidDataException();
            }
            if (stream.Position != bodyLength) throw new InvalidDataException();
            ValidateSources(); return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException) { entries.Clear(); return false; }
    }
    private void Save(string path, string fingerprint, CancellationToken token)
    {
        string pending = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            using (var output = new BinaryWriter(File.Create(pending)))
            {
                output.Write(0x314E5559); output.Write(fingerprint); output.Write(entries.Count);
                foreach (var entry in entries.Values) { token.ThrowIfCancellationRequested(); output.Write(entry.Path); output.Write(entry.Offset); output.Write(entry.Size); }
            }
            byte[] digest;
            using (var input = File.OpenRead(pending)) digest = SHA256.HashData(input);
            using (var output = new FileStream(pending, FileMode.Append, FileAccess.Write)) output.Write(digest);
            token.ThrowIfCancellationRequested(); File.Move(pending, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Optional metadata cache. */ }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var part in parts) part.File.Dispose();
        parts.Clear(); entries.Clear();
    }
}
