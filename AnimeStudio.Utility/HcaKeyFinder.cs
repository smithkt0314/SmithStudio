using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AnimeStudio
{
    public sealed class HcaKeyProbe : IDisposable
    {
        private const string Library = "vgmstream/AnimeStudio.Vgmstream.dll";
        static HcaKeyProbe() => NativeMediaLibraries.Initialize();
        [StructLayout(LayoutKind.Sequential)]
        public struct SourceInfo { public ulong AutomaticKey; public uint Subkey; public int Encrypted, TrackCount, TrackIndex; }
        private sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public Handle(IntPtr value) : base(true) => SetHandle(value);
            protected override bool ReleaseHandle() { as_vgm_close(handle); return true; }
        }
        private readonly Handle handle;
        public SourceInfo Info { get; }
        public HcaKeyProbe(string path, int track = 1)
        {
            var pointer = as_hca_open(Path.GetFullPath(path), track, out var info);
            if (pointer == IntPtr.Zero && Path.GetExtension(path).Equals(".acb", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.ChangeExtension(path, ".awb"))) pointer = as_hca_open(Path.ChangeExtension(path, ".awb"), track, out info);
            if (pointer == IntPtr.Zero) throw new NotSupportedException("선택한 트랙은 지원되는 HCA가 아닙니다. 외부 AWB를 쓰는 ACB는 대응하는 AWB도 필요합니다.");
            handle = new Handle(pointer); Info = info;
        }
        public int Test(ulong key) => as_hca_test(handle, key, Info.Subkey);
        public void CopyTo(string path, CancellationToken token)
        {
            using var output = File.Create(path);
            var buffer = new byte[64 * 1024]; long offset = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int count = as_hca_bytes(handle, offset, buffer, buffer.Length);
                if (count == 0) break;
                if (count < 0 || count > buffer.Length) throw new InvalidDataException("HCA 스트림을 읽지 못했습니다.");
                output.Write(buffer, 0, count); offset += count;
            }
        }
        public void Dispose() => handle.Dispose();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr as_hca_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int index, out SourceInfo info);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_vgm_close(IntPtr handle);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int as_hca_test(Handle handle, ulong key, uint subkey);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int as_hca_bytes(Handle handle, long offset, [Out] byte[] buffer, int size);
    }

    public static class HcaKeyFinder
    {
        public sealed record Candidate(ulong Key, string Origin, string Game, int DecodeScore, int Passed, int Failed, int Inconclusive, float? RecoveryScore, uint UnknownBits)
        {
            public bool CanApply => DecodeScore > 0;
            public string Validation => $"{Passed} pass / {Failed} fail / {Inconclusive} unknown";
        }
        public sealed record Result(IReadOnlyList<Candidate> Candidates, string Message, uint Subkey, int TracksTested);
        public static Result Find(string path, int track, IProgress<string> progress, CancellationToken token, bool deep = false,
            IEnumerable<VgmKeyEntry> knownKeys = null)
        {
            var probes = new List<HcaKeyProbe>();
            try
            {
                progress?.Report("HCA 스트림과 AWB 서브키 확인 중…"); token.ThrowIfCancellationRequested();
                var selected = new HcaKeyProbe(path, track); probes.Add(selected);
                token.ThrowIfCancellationRequested();
                if (selected.Info.Encrypted == 0) return new(Array.Empty<Candidate>(), "이 트랙은 HCA type-56 암호화가 없어 별도 키가 필요하지 않습니다.", selected.Info.Subkey, 1);
                int count = selected.Info.TrackCount;
                foreach (int index in new[] { 1, count / 2 + 1, count }.Distinct().Where(i => i != track).Take(2))
                {
                    token.ThrowIfCancellationRequested();
                    try { var probe = new HcaKeyProbe(path, index); if (probe.Info.Encrypted != 0) probes.Add(probe); else probe.Dispose(); }
                    catch (NotSupportedException) { }
                }
                var rows = new List<Candidate>();
                Candidate Validate(ulong key, string origin, string game, float? recovery = null, uint unknown = 0)
                {
                    int passed = 0, failed = 0, blank = 0, first = -1;
                    for (int i = 0; i < probes.Count; i++)
                    {
                        token.ThrowIfCancellationRequested(); int score = probes[i].Test(key);
                        if (i == 0) first = score;
                        if (score > 0) passed++; else if (score < 0) failed++; else blank++;
                    }
                    return new(key, origin, game, first, passed, failed, blank, recovery, unknown);
                }
                if (!deep)
                {
                    var known = (knownKeys ?? VgmKeyCatalog.Load(Path.Combine(AppContext.BaseDirectory, "vgmstream", "keys")))
                        .Where(k => k.Format == "HCA" && k.NumericKey.HasValue)
                        .DistinctBy(k => k.NumericKey.Value & 0x00FFFFFFFFFFFFFFUL).ToArray();
                    int i = 0;
                    foreach (var key in known)
                    {
                        token.ThrowIfCancellationRequested();
                        if (i++ % 25 == 0) progress?.Report($"알려진 HCA 키 검사 {i:N0} / {known.Length:N0}…");
                        int score = selected.Test(key.NumericKey.Value);
                        if (score > 0) rows.Add(Validate(key.NumericKey.Value, "Known key", key.Game));
                    }
                }
                if (rows.Count == 0)
                {
                    progress?.Report("CriCodecs 심층 복구 중… (복구 결과는 실제 디코딩으로 다시 검증합니다)");
                    string directory = Path.Combine(Path.GetTempPath(), "AnimeStudio-HcaKeys-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(directory);
                    try
                    {
                        var paths = new List<string>();
                        for (int i = 0; i < probes.Count; i++) { string target = Path.Combine(directory, $"track-{i}.hca"); probes[i].CopyTo(target, token); paths.Add(target); }
                        foreach (var key in CriHcaRecovery.Recover(paths.ToArray(), probes.Select(p => (ushort)p.Info.Subkey).ToArray(), token))
                        {
                            var candidate = Validate(key.Key, "CriCodecs recovery", "Recovered low-56 key", key.Score, key.UnknownBits);
                            rows.Add(candidate);
                        }
                    }
                    finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
                }
                rows = rows.OrderByDescending(c => c.CanApply).ThenBy(c => c.Failed).ThenByDescending(c => c.Passed)
                    .ThenBy(c => c.DecodeScore > 0 ? c.DecodeScore : int.MaxValue).Take(10).ToList();
                string message = rows.Any(c => c.CanApply)
                    ? "선택 트랙에서 디코딩을 통과한 후보입니다. 점수는 1에 가까울수록 좋습니다. 다른 트랙의 검증 결과도 확인하세요."
                    : "확정할 키를 찾지 못했습니다. 무음·짧은 음원은 판별이 어려울 수 있습니다. 검증을 통과하지 않은 후보는 적용할 수 없습니다.";
                return new(rows, message, selected.Info.Subkey, probes.Count);
            }
            finally { foreach (var probe in probes) probe.Dispose(); }
        }
    }

    internal static class CriHcaRecovery
    {
        private const string Library = "cricodecs/AnimeStudio.CriCodecs.dll";
        [StructLayout(LayoutKind.Sequential)]
        internal struct Candidate { public ulong Key; public float Score; public uint Sources, Evidence, UnknownBits, Equivalents; }
        private sealed class Job : SafeHandleZeroOrMinusOneIsInvalid
        {
            public Job() : base(true) { SetHandle(as_cri_job_create()); if (IsInvalid) throw new OutOfMemoryException(); }
            protected override bool ReleaseHandle() { as_cri_job_free(handle); return true; }
        }
        internal static Candidate[] Recover(string[] paths, ushort[] subkeys, CancellationToken token)
        {
            NativeMediaLibraries.Initialize();
            using var job = new Job();
            using var registration = token.Register(() => as_cri_job_cancel(job));
            var nativePaths = paths.Select(Marshal.StringToCoTaskMemUTF8).ToArray();
            try
            {
                token.ThrowIfCancellationRequested();
                var output = new Candidate[10]; var error = new byte[4096];
                int count = as_cri_hca_recover(job, nativePaths, subkeys, paths.Length, output, output.Length, error, error.Length);
                token.ThrowIfCancellationRequested();
                if (count < 0) throw new InvalidDataException("CriCodecs 키 복구: " + Encoding.UTF8.GetString(error).TrimEnd('\0'));
                return output[..count];
            }
            finally { foreach (var pointer in nativePaths) Marshal.FreeCoTaskMem(pointer); }
        }
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr as_cri_job_create();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_cri_job_cancel(Job job);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void as_cri_job_free(IntPtr job);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int as_cri_hca_recover(Job job, IntPtr[] paths, ushort[] subkeys, int count, [Out] Candidate[] candidates, int capacity, byte[] error, int length);
    }
}
