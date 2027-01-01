using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace FModel;

// The same native decoder as the Unity workspace, without loading its managed dependencies.
internal static class StudioWaveDecoder
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AudioInfo
    {
        public long Samples, LoopStart, LoopEnd;
        public int Channels, SampleRate, SubsongCount, SubsongIndex, HasLoop;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int subsong, out AudioInfo info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Read(IntPtr handle, IntPtr pcm, int frames);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Close(IntPtr handle);
    private sealed class Api
    {
        // Keep the module loaded while these delegates or decoder handles exist.
        private readonly IntPtr module = NativeLibrary.Load(Path.Combine(Path.GetDirectoryName(typeof(Api).Assembly.Location)!,
            "vgmstream", "AnimeStudio.Vgmstream.dll"), typeof(Api).Assembly,
            DllImportSearchPath.SafeDirectories | DllImportSearchPath.UseDllDirectoryForDependencies);
        public readonly Open Open;
        public readonly Read Read;
        public readonly Close Close;
        public Api()
        {
            Open = Marshal.GetDelegateForFunctionPointer<Open>(NativeLibrary.GetExport(module, "as_vgm_open"));
            Read = Marshal.GetDelegateForFunctionPointer<Read>(NativeLibrary.GetExport(module, "as_vgm_read"));
            Close = Marshal.GetDelegateForFunctionPointer<Close>(NativeLibrary.GetExport(module, "as_vgm_close"));
        }
    }
    private static readonly Lazy<Api> Decoder = new(() => new Api());

    internal static StudioVideoFile Decode(string source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var api = Decoder.Value;
        var handle = api.Open(source, 0, out var info);
        if (handle == IntPtr.Zero) throw new InvalidDataException("Wwise 오디오를 디코딩하지 못했습니다.");
        StudioVideoFile output = null;
        try
        {
            if (info.SampleRate <= 0 || info.Channels is < 1 or > 8 || info.Samples <= 0 ||
                info.Samples > (uint.MaxValue - 36L) / (info.Channels * 2))
                throw new InvalidDataException("프리뷰에서 지원하지 않는 오디오 길이 또는 형식입니다.");
            output = StudioVideoFile.Create(".wav");
            using var stream = new FileStream(output.FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new BinaryWriter(stream);
            writer.Write("RIFF"u8); writer.Write(0); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((short)1); writer.Write((short)info.Channels); writer.Write(info.SampleRate);
            writer.Write(checked(info.SampleRate * info.Channels * 2)); writer.Write((short)(info.Channels * 2));
            writer.Write((short)16); writer.Write("data"u8); writer.Write(0);
            var pcm = new byte[16384 * info.Channels * 2];
            var pin = GCHandle.Alloc(pcm, GCHandleType.Pinned);
            try
            {
                long remaining = info.Samples;
                while (remaining > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var frames = api.Read(handle, pin.AddrOfPinnedObject(), (int)Math.Min(16384, remaining));
                    if (frames <= 0 || frames > Math.Min(16384, remaining)) throw new InvalidDataException("Wwise PCM 읽기가 중단되었습니다.");
                    stream.Write(pcm, 0, frames * info.Channels * 2);
                    remaining -= frames;
                }
            }
            finally { pin.Free(); }
            token.ThrowIfCancellationRequested();
            var size = checked((uint)(stream.Length - 44));
            stream.Position = 4; writer.Write(size + 36);
            stream.Position = 40; writer.Write(size);
            return output;
        }
        catch { output?.Dispose(); throw; }
        finally { api.Close(handle); }
    }
}
