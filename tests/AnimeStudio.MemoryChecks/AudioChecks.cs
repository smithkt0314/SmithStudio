using AnimeStudio;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal static class AudioChecks
{
    internal static void Run(string[] samples)
    {
        static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS audio: " + message); }
        var root = Path.GetFullPath("artifacts/audio-check/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var wave = Path.Combine(root, "한국어_音声_🎵.wav");
        const int frames = 48000;
        var pcm = new byte[frames * 4];
        for (int frame = 0; frame < frames; frame++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(frame * 4), (short)(frame % 2000 - 1000));
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(frame * 4 + 2), (short)(1000 - frame % 2000));
        }
        using (var writer = new BinaryWriter(File.Create(wave)))
        {
            writer.Write("RIFF"u8); writer.Write(36 + pcm.Length); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((short)1); writer.Write((short)2); writer.Write(48000); writer.Write(192000);
            writer.Write((short)4); writer.Write((short)16); writer.Write("data"u8); writer.Write(pcm.Length); writer.Write(pcm);
        }
        AudioFileFormats.AddExtensions(VgmAudioDecoder.GetExtensions());
        Check(AudioFileFormats.IsAudioPath(wave) && AudioFileFormats.IsAudioPath("music.wem") && !AudioFileFormats.IsAudioPath("bundle.dat"), "supported audio extensions do not hijack generic asset files");
        using (var decoder = new VgmAudioDecoder(wave))
        {
            Check(decoder.Info.Channels == 2 && decoder.Info.SampleRate == 48000 && decoder.Info.Samples == frames, "Unicode path and format metadata");
            var buffer = new byte[2048];
            using var decoded = new MemoryStream();
            while (decoder.Read(buffer) is var read && read > 0) decoded.Write(buffer, 0, read * 4);
            Check(decoded.ToArray().SequenceEqual(pcm), "bounded PCM reads match the source through EOF");
            decoder.Seek(12345); var count = decoder.Read(buffer);
            Check(count > 0 && buffer.AsSpan(0, count * 4).SequenceEqual(pcm.AsSpan(12345 * 4, count * 4)), "sample-accurate seek after EOF");
            decoder.ExportWave(Path.Combine(root, "converted.wav"));
            var converted = File.ReadAllBytes(Path.Combine(root, "converted.wav"));
            Check(converted.AsSpan(80).SequenceEqual(pcm) && BinaryPrimitives.ReadInt32LittleEndian(converted.AsSpan(76)) == pcm.Length, "WAV export contains exact PCM and sizes");
            using var reread = new VgmAudioDecoder(Path.Combine(root, "converted.wav"));
            Check(reread.Info.Samples == frames, "exported WAV reopens in vgmstream");
            var canceled = Path.Combine(root, "canceled.wav");
            try { decoder.ExportWave(canceled, new CancellationToken(true)); throw new Exception("expected cancellation"); }
            catch (OperationCanceledException) { }
            Check(!File.Exists(canceled) && !Directory.GetFiles(root, "*.partial-*").Any(), "canceled export removes incomplete files");
        }
        var fsb = Path.Combine(root, "two-tracks.fsb");
        var bank = new byte[60 + 16 + 128];
        "FSB5"u8.CopyTo(bank); BinaryPrimitives.WriteInt32LittleEndian(bank.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bank.AsSpan(8), 2); BinaryPrimitives.WriteInt32LittleEndian(bank.AsSpan(12), 16);
        BinaryPrimitives.WriteInt32LittleEndian(bank.AsSpan(20), 128); BinaryPrimitives.WriteInt32LittleEndian(bank.AsSpan(24), 2);
        for (int index = 0; index < 2; index++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bank.AsSpan(60 + index * 8), (32UL << 34) | ((ulong)index * 2 << 7) | (8UL << 1));
            for (int frame = 0; frame < 32; frame++) BinaryPrimitives.WriteInt16LittleEndian(bank.AsSpan(76 + index * 64 + frame * 2), (short)(index == 0 ? 1000 + frame : -1000 - frame));
        }
        File.WriteAllBytes(fsb, bank);
        var tracks = new List<VgmAudioDecoder.Track>();
        VgmAudioDecoder.ReadTracks(fsb, 2, tracks.Add);
        Check(tracks.Count == 2 && tracks.Select(t => t.Index).SequenceEqual(new[] { 1, 2 })
            && tracks.All(t => t.SampleRate == 44100 && t.Duration > 0), "all bank tracks enumerate metadata without PCM decoding");
        for (int index = 1; index <= 2; index++)
        {
            using var decoder = new VgmAudioDecoder(fsb, index);
            var data = new byte[64];
            Check(decoder.Info.SubsongCount == 2 && decoder.Info.SubsongIndex == index && decoder.Read(data) == 32
                && BinaryPrimitives.ReadInt16LittleEndian(data) == (index == 1 ? 1000 : -1000), "FSB bank selects correct subsong " + index);
        }
        var large = Path.Combine(root, "large-stream.wav");
        const int largeBytes = 256 * 1024 * 1024;
        using (var file = new FileStream(large, FileMode.Create, FileAccess.Write))
        {
            var header = File.ReadAllBytes(wave).AsSpan(0, 44).ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), largeBytes + 36);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), largeBytes);
            file.Write(header); file.SetLength(44L + largeBytes);
        }
        var process = Process.GetCurrentProcess(); process.Refresh(); var memoryBefore = process.PrivateMemorySize64;
        using (var decoder = new VgmAudioDecoder(large))
        {
            var buffer = new byte[4096]; decoder.Read(buffer);
            var allocations = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++) decoder.Read(buffer);
            allocations = GC.GetAllocatedBytesForCurrentThread() - allocations;
            process.Refresh(); var growth = process.PrivateMemorySize64 - memoryBefore;
            Check(growth < 32L * 1024 * 1024 && allocations < 128 * 1024,
                $"256 MiB input stays bounded: private growth={growth / 1024:N0} KiB, 2000 PCM reads allocate={allocations} bytes");
        }
        File.Delete(large);
        var adx = new byte[32 + 18 * 2];
        BinaryPrimitives.WriteUInt16BigEndian(adx, 0x8000); BinaryPrimitives.WriteUInt16BigEndian(adx.AsSpan(2), 28);
        adx[4] = 3; adx[5] = 18; adx[6] = 4; adx[7] = 1;
        BinaryPrimitives.WriteInt32BigEndian(adx.AsSpan(8), 44100); BinaryPrimitives.WriteInt32BigEndian(adx.AsSpan(12), 64);
        BinaryPrimitives.WriteInt16BigEndian(adx.AsSpan(16), 500); BinaryPrimitives.WriteUInt16BigEndian(adx.AsSpan(18), 0x0300);
        "(c)CRI"u8.CopyTo(adx.AsSpan(26)); File.WriteAllBytes(Path.Combine(root, "silence.adx"), adx);
        using (var decoder = new VgmAudioDecoder(Path.Combine(root, "silence.adx")))
        { var data = new byte[128]; Check(decoder.Read(data) == 64 && data.All(x => x == 0), "CRI ADX decodes through the native codec"); }
        var input = AudioInput.FromBytes("track.fsb", bank);
        var staged = input.Path;
        var lease = input.Retain(); input.Dispose();
        Check(File.Exists(staged), "export lease retains the compressed source after preview closes");
        lease.Dispose(); Check(!File.Exists(staged) && !Directory.Exists(Path.GetDirectoryName(staged)), "staged compressed input is removed on final release");
        using (var source = new MemoryStream(new byte[] { 9, 1, 2, 3, 8 }))
        using (var binary = new BinaryReader(source))
        {
            source.Position = 4; var resource = new ResourceReader(binary, 1, 3);
            using var output = new MemoryStream(); resource.CopyTo(output);
            Check(output.ToArray().SequenceEqual(new byte[] { 1, 2, 3 }) && source.Position == 4, "resource staging respects range and restores shared reader position");
        }
        using (var catalog = new FolderAssetCatalog(new Game(GameType.Normal, "Unity")))
        {
            catalog.BuildSources([wave, fsb, Path.Combine(root, "silence.adx")], false, CancellationToken.None);
            Check(catalog.TotalCount == 3 && Enumerable.Range(0, 3).All(i => catalog.Read(i, false) is { IsExternal: true, Type: ClassIDType.AudioClip }), "loose audio uses the common disk catalog without parsing payloads");
        }
        // Exercise the real FMOD stream callbacks without using an audio output device.
        Check(FMOD.Factory.System_Create(out var system) == FMOD.RESULT.OK, "FMOD system creation");
        try
        {
            system.setOutput(FMOD.OUTPUTTYPE.NOSOUND_NRT);
            Check(system.init(16, FMOD.INITFLAGS.STREAM_FROM_UPDATE, IntPtr.Zero) == FMOD.RESULT.OK, "FMOD no-output streaming initialization");
            using var decoder = new VgmAudioDecoder(wave);
            using var playback = new VgmAudioPlayback(system, decoder, FMOD.MODE.LOOP_OFF);
            Check(playback.Sound.getLength(out var length, FMOD.TIMEUNIT.MS) == FMOD.RESULT.OK && length == 1000, "stream duration is exposed to the existing player");
            system.playSound(playback.Sound, null, false, out var channel);
            for (int i = 0; i < 8; i++) system.update();
            channel.setPosition(500, FMOD.TIMEUNIT.MS);
            for (int i = 0; i < 8; i++) system.update();
            Check(playback.DecodeError == null, "FMOD read and seek callbacks stream PCM without errors");
            channel.stop();
        }
        finally { system.release(); }
        foreach (var sample in samples)
        {
            using var decoder = new VgmAudioDecoder(sample);
            var buffer = new byte[decoder.Info.Channels * 2 * 4096];
            var decoded = decoder.Read(buffer);
            Check(decoded > 0, "actual " + Path.GetFileName(sample) + $": {decoder.Info.SubsongCount} tracks, {decoder.Info.Channels}ch, {decoder.Info.SampleRate}Hz, first PCM={decoded} frames");
            if (Path.GetExtension(sample).Equals(".awb", StringComparison.OrdinalIgnoreCase))
            {
                var cue = Path.Combine(root, "external-cue.acb");
                File.WriteAllBytes(cue, "@UTF"u8.ToArray());
                File.Copy(sample, Path.ChangeExtension(cue, ".awb"));
                using var companion = new VgmAudioDecoder(cue);
                Check(companion.Info.SubsongCount == decoder.Info.SubsongCount && companion.Read(buffer) > 0,
                    "ACB without embedded audio opens the same-name external AWB");
            }
            if (decoder.Info.SubsongCount > 1)
            {
                using var last = new VgmAudioDecoder(sample, decoder.Info.SubsongCount);
                var tail = new byte[last.Info.Channels * 2 * 4096];
                Check(last.Read(tail) > 0, "actual bank last track decodes: " + last.Info.SubsongIndex);
            }
        }
        Console.WriteLine("AUDIO CHECKS PASSED " + root);
    }
}
