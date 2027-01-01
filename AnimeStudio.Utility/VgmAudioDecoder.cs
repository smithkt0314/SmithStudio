using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AnimeStudio
{
    public sealed class VgmAudioDecoder : IDisposable
    {
        private const string Library = "vgmstream/AnimeStudio.Vgmstream.dll";
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void LogCallback(int level, [MarshalAs(UnmanagedType.LPUTF8Str)] string message);
        private static readonly LogCallback logCallback = (_, message) => { try { Logger.Debug("[vgmstream] " + message.TrimEnd()); } catch { } };
        static VgmAudioDecoder() { NativeMediaLibraries.Initialize(); as_vgm_set_log(logCallback); }
        [StructLayout(LayoutKind.Sequential)]
        public struct AudioInfo
        {
            public long Samples, LoopStart, LoopEnd;
            public int Channels, SampleRate, SubsongCount, SubsongIndex, HasLoop;
            public double Duration => (double)Samples / SampleRate;
        }
        private sealed class DecoderHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public DecoderHandle(IntPtr pointer) : base(true) => SetHandle(pointer);
            protected override bool ReleaseHandle() { as_vgm_close(handle); return true; }
        }
        private readonly DecoderHandle handle;
        private readonly object gate = new();
        private bool disposed;
        public AudioInfo Info { get; }
        public string Description { get; }
        public string StreamName { get; }
        public bool IsPackage { get; }
        public sealed record Track(int Index, string Name, double Duration, int Channels, int SampleRate);
        public Track GetTrack() => new(Math.Max(1, Info.SubsongIndex), StreamName, Info.Duration, Info.Channels, Info.SampleRate);

        // Opening a subsong reads headers, never PCM. Only one temporary decoder is alive.
        public static void ReadTracks(string path, int count, Action<Track> receive, CancellationToken token = default)
        {
            if (WwisePackage.HasHeader(path))
            {
                var package = WwisePackage.Read(path, token);
                for (int i = 0; i < package.Tracks.Length; i++) { token.ThrowIfCancellationRequested(); receive(new(i + 1, package.Tracks[i].Name, 0, 0, 0)); }
                return;
            }
            for (int index = 1; index <= count; index++)
            {
                token.ThrowIfCancellationRequested();
                using var decoder = new VgmAudioDecoder(path, index);
                token.ThrowIfCancellationRequested();
                receive(decoder.GetTrack());
            }
        }
        public VgmAudioDecoder(string path, int subsong = 0, ulong? hcaKey = null)
        {
            var source = Path.GetFullPath(path);
            WwisePackage.Track packageTrack = null;
            AudioInfo info; IntPtr pointer;
            if (WwisePackage.HasHeader(source))
            {
                IsPackage = true;
                var package = WwisePackage.Read(source);
                if (package.Tracks.Length == 0) throw new NotSupportedException("이 PCK에는 내장 음원이 없습니다. 이벤트/설정 전용 뱅크는 재생할 수 없으며 대응하는 Streamed/Music/음성 PCK가 필요합니다.");
                int index = subsong == 0 ? 1 : subsong;
                if (index < 1 || index > package.Tracks.Length) throw new ArgumentOutOfRangeException(nameof(subsong));
                packageTrack = package.Tracks[index - 1];
                pointer = as_vgm_open_slice(source, packageTrack.Offset, packageTrack.Length, out info);
                info.SubsongCount = package.Tracks.Length; info.SubsongIndex = index;
            }
            else pointer = hcaKey.HasValue ? as_vgm_open_key(source, subsong, hcaKey.Value, out info) : as_vgm_open(source, subsong, out info);
            if (pointer == IntPtr.Zero && Path.GetExtension(source).Equals(".acb", StringComparison.OrdinalIgnoreCase))
            {
                var waveBank = Path.ChangeExtension(source, ".awb");
                if (File.Exists(waveBank)) pointer = hcaKey.HasValue ? as_vgm_open_key(waveBank, subsong, hcaKey.Value, out info) : as_vgm_open(waveBank, subsong, out info);
                if (pointer == IntPtr.Zero) throw new NotSupportedException("ACB의 내장 음원을 읽지 못했습니다. 음원이 없는 큐 시트라면 대응하는 AWB가 필요합니다. AWB 파일을 직접 선택하거나 같은 이름으로 ACB 옆에 두세요. 암호화된 음원은 해당 키도 필요할 수 있습니다.");
            }
            if (pointer == IntPtr.Zero) throw new NotSupportedException("vgmstream이 이 오디오를 읽지 못했습니다. 지원 포맷과 필요한 동반 파일·키를 확인해 주세요.");
            handle = new DecoderHandle(pointer);
            try
            {
                if (info.Channels <= 0 || info.Channels > 256 || info.SampleRate <= 0 || info.Samples <= 0)
                    throw new InvalidDataException("Invalid audio format or empty stream.");
                Info = info;
                var text = new byte[4096];
                as_vgm_describe(handle, text, text.Length);
                var end = Array.IndexOf(text, (byte)0);
                Description = Encoding.UTF8.GetString(text, 0, end >= 0 ? end : text.Length);
                Array.Clear(text);
                as_vgm_name(handle, text, text.Length);
                end = Array.IndexOf(text, (byte)0);
                StreamName = Encoding.UTF8.GetString(text, 0, end >= 0 ? end : text.Length);
                if (packageTrack != null) { StreamName = packageTrack.Name; Description += $"\nWwise PCK: {info.SubsongIndex}/{info.SubsongCount}, media {packageTrack.Id}, offset {packageTrack.Offset}, size {packageTrack.Length}"; }
            }
            catch { handle.Dispose(); throw; }
        }
        public static string[] GetExtensions()
        {
            var pointer = as_vgm_extensions(out var count);
            if (count < 0 || count > 10000 || pointer == IntPtr.Zero) return Array.Empty<string>();
            var names = new List<string>(count);
            for (var i = 0; i < count; i++)
                if (Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(pointer, i * IntPtr.Size)) is { } name) names.Add(name);
            return names.ToArray();
        }
        public int Read(IntPtr pcm, int frames)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(frames);
            if (frames == 0) return 0;
            if (pcm == IntPtr.Zero) throw new ArgumentNullException(nameof(pcm));
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                var count = as_vgm_read(handle, pcm, frames);
                if (count < 0 || count > frames) throw new InvalidDataException("vgmstream decode failed.");
                return count;
            }
        }
        public unsafe int Read(Span<byte> pcm)
        {
            fixed (byte* buffer = pcm) return Read((IntPtr)buffer, pcm.Length / (Info.Channels * 2));
        }
        public void Seek(long sample)
        {
            lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); as_vgm_seek(handle, Math.Clamp(sample, 0, Info.Samples)); }
        }
        public void ExportWave(string destination, CancellationToken token = default, bool overwrite = false)
        {
            var path = Path.GetFullPath(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var staging = path + ".partial-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Position = 80;
                    var pcm = new byte[Math.Max(64 * 1024 / (Info.Channels * 2), 1) * Info.Channels * 2];
                    Seek(0);
                    long bytes = 0;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        var frames = Read(pcm);
                        if (frames == 0) break;
                        var count = checked(frames * Info.Channels * 2);
                        output.Write(pcm, 0, count); bytes += count;
                    }
                    output.Position = 0;
                    Span<byte> header = stackalloc byte[80]; header.Clear();
                    var rf64 = bytes > uint.MaxValue - 72L;
                    (rf64 ? "RF64"u8 : "RIFF"u8).CopyTo(header);
                    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], rf64 ? uint.MaxValue : (uint)(bytes + 72));
                    "WAVE"u8.CopyTo(header[8..]); (rf64 ? "ds64"u8 : "JUNK"u8).CopyTo(header[12..]);
                    BinaryPrimitives.WriteInt32LittleEndian(header[16..], 28);
                    if (rf64)
                    {
                        BinaryPrimitives.WriteInt64LittleEndian(header[20..], bytes + 72);
                        BinaryPrimitives.WriteInt64LittleEndian(header[28..], bytes);
                        BinaryPrimitives.WriteInt64LittleEndian(header[36..], bytes / (Info.Channels * 2));
                    }
                    "fmt "u8.CopyTo(header[48..]); BinaryPrimitives.WriteInt32LittleEndian(header[52..], 16);
                    BinaryPrimitives.WriteInt16LittleEndian(header[56..], 1);
                    BinaryPrimitives.WriteInt16LittleEndian(header[58..], (short)Info.Channels);
                    BinaryPrimitives.WriteInt32LittleEndian(header[60..], Info.SampleRate);
                    BinaryPrimitives.WriteInt32LittleEndian(header[64..], checked(Info.SampleRate * Info.Channels * 2));
                    BinaryPrimitives.WriteInt16LittleEndian(header[68..], (short)(Info.Channels * 2));
                    BinaryPrimitives.WriteInt16LittleEndian(header[70..], 16);
                    "data"u8.CopyTo(header[72..]); BinaryPrimitives.WriteUInt32LittleEndian(header[76..], rf64 ? uint.MaxValue : (uint)bytes);
                    output.Write(header); output.Flush();
                }
                token.ThrowIfCancellationRequested();
                File.Move(staging, path, overwrite);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
        public void Dispose() { lock (gate) { if (disposed) return; disposed = true; handle.Dispose(); } }
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.UseDllDirectoryForDependencies)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr as_vgm_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int subsong, out AudioInfo info);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr as_vgm_open_key([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int subsong, ulong key, out AudioInfo info);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr as_vgm_open_slice([MarshalAs(UnmanagedType.LPUTF8Str)] string path, long offset, long length, out AudioInfo info);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_vgm_set_log(LogCallback callback);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_vgm_close(IntPtr handle);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int as_vgm_read(DecoderHandle handle, IntPtr pcm, int frames);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_vgm_seek(DecoderHandle handle, long frame);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int as_vgm_describe(DecoderHandle handle, byte[] text, int length);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_vgm_name(DecoderHandle handle, byte[] text, int length);
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.UseDllDirectoryForDependencies)]
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr as_vgm_extensions(out int count);
    }
}
