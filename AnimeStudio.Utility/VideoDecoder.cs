using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AnimeStudio
{
    public sealed class VideoDecoder : IDisposable
    {
        private const string Library = "media/AnimeStudio.Video.dll";
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void LogCallback(int level, [MarshalAs(UnmanagedType.LPUTF8Str)] string message);
        private static readonly LogCallback logCallback = (level, message) =>
        { try { if (level <= 16) Logger.Error("[FFmpeg] " + message.TrimEnd()); else Logger.Warning("[FFmpeg] " + message.TrimEnd()); } catch { } };
        static VideoDecoder() { NativeMediaLibraries.Initialize(); as_video_set_log(logCallback); }
        [StructLayout(LayoutKind.Sequential)]
        public struct VideoInfo { public int Width, Height; public double FrameRate, Duration; }
        private sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public Handle(IntPtr value) : base(true) => SetHandle(value);
            protected override bool ReleaseHandle() { as_video_close(handle); return true; }
        }
        private readonly Handle handle;
        private readonly object gate = new();
        private readonly byte[] error = new byte[1024];
        private bool disposed;
        public VideoInfo Info { get; }
        public byte[] Pixels { get; }
        public double Position { get; private set; }
        public ulong RejectedDataCount { get { lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); return as_video_rejected_data(handle); } } }
        public VideoDecoder(string path)
        {
            var pointer = as_video_open(Path.GetFullPath(path), out var info, error, error.Length);
            if (pointer == IntPtr.Zero) throw new NotSupportedException("영상 디코딩 실패: " + ErrorText());
            handle = new Handle(pointer);
            try { Info = info; Pixels = new byte[checked(info.Width * info.Height * 4)]; }
            catch { handle.Dispose(); throw; }
        }
        private string ErrorText() => Encoding.UTF8.GetString(error).TrimEnd('\0');
        public bool Read()
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                int result = as_video_read(handle, Pixels, checked(Info.Width * 4), out var pts, error, error.Length);
                if (result < 0) throw new InvalidDataException("영상 프레임 디코딩 실패: " + ErrorText() + " (USM 키 불일치, 손상된 스트림 또는 지원하지 않는 변형을 확인하세요.)");
                if (result == 0) return false;
                Position = pts; return true;
            }
        }
        public void Seek(double seconds)
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
                seconds = Math.Max(0, seconds);
                if (as_video_seek(handle, seconds, error, error.Length) < 0) throw new NotSupportedException("이 영상의 탐색을 지원하지 않습니다: " + ErrorText());
            }
        }
        public void Dispose() { lock (gate) { if (disposed) return; disposed = true; handle.Dispose(); } }
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr as_video_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out VideoInfo info, byte[] error, int length);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_video_close(IntPtr handle);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_video_set_log(LogCallback callback);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int as_video_read(Handle handle, [Out] byte[] pixels, int stride, out double pts, byte[] error, int length);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int as_video_seek(Handle handle, double seconds, byte[] error, int length);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern ulong as_video_rejected_data(Handle handle);
    }
}
