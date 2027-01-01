using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    public static class UsmKeyFinder
    {
        public sealed record Result(ulong Key, float RecoveryScore, int FramesChecked);
        // Runs upstream recover-key, then tests candidates on separate FFmpeg
        // decoder instances. Corrupt frames are rejected by the native bridge;
        // statistics alone never enable key application.
        public static Result Find(string path, CancellationToken token = default, IProgress<string> progress = null)
        {
            token.ThrowIfCancellationRequested();
            NativeMediaLibraries.Initialize();
            Result Validate(ulong key, float score)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"USM 후보 {key:X16} 프레임 검증 중…");
                try
                {
                    using var source = UsmVideoSource.Prepare(path, key, token);
                    using var decoder = new VideoDecoder(source.VideoPath);
                    int frames = 0;
                    void ReadFrames(int target)
                    {
                        for (int i = 0; i < target; i++) { token.ThrowIfCancellationRequested(); if (!decoder.Read()) break; frames++; }
                    }
                    ReadFrames(16);
                    if (frames == 0) return null;
                    if (decoder.Info.Duration > 2)
                    {
                        decoder.Seek(decoder.Info.Duration / 2); int before = frames; ReadFrames(8);
                        if (frames == before) return null;
                        decoder.Seek(Math.Max(0, decoder.Info.Duration - 1)); before = frames; ReadFrames(8);
                        if (frames == before) return null;
                    }
                    if (decoder.RejectedDataCount == 0) return new(key, score, frames);
                }
                catch (Exception failure) when (failure is InvalidDataException or NotSupportedException)
                { Logger.Debug($"USM key {key:X16} rejected: {failure.Message}"); }
                return null;
            }
            // Published per-file keys precede statistical recovery, but still
            // undergo the same independent frame validation.
            if (UsmKnownKeys.TryGet(path, null, out var known) && Validate(known, 0) is { } result) return result;
            var candidates = new CriHcaRecovery.Candidate[10]; var error = new byte[4096];
            progress?.Report("CriCodecs USM recover-key 실행 중…");
            int count = as_cri_usm_recover(Path.GetFullPath(path), candidates, candidates.Length, error, error.Length);
            token.ThrowIfCancellationRequested();
            if (count < 0) throw new InvalidDataException("USM 키 복구: " + Encoding.UTF8.GetString(error).TrimEnd('\0'));
            foreach (var candidate in candidates.Take(count).DistinctBy(c => c.Key))
                if (Validate(candidate.Key, candidate.Score) is { } found) return found;
            throw new InvalidDataException("복구 후보가 영상 프레임 검증을 통과하지 못했습니다. 짧은 영상이나 다른 USM 변형에서는 키를 확정하지 못할 수 있습니다.");
        }
        [DllImport("cricodecs/AnimeStudio.CriCodecs.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int as_cri_usm_recover([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            [Out] CriHcaRecovery.Candidate[] output, int capacity, byte[] error, int errorSize);
    }
}
