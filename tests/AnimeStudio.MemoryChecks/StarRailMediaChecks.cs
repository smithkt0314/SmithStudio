using AnimeStudio;
using System.Security.Cryptography;
using System.Diagnostics;

internal static class StarRailMediaChecks
{
    internal static void Run(string root)
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS Star Rail media: " + message); }
        string video = Path.Combine(root, "Video/Windows/CS_ChapLoop05_Act0190.usm");
        Check(UsmKnownKeys.TryGet(video, null, out var key) && key == 0x0016B5BCC0B2B5B0, "file-specific USM key selected with game-folder scope");
        Check(!UsmKnownKeys.TryGet("CS_ChapLoop05_Act0190.usm", "PGR_GLB_KR", out _), "another game's matching filename does not borrow the Star Rail key");
        var recovered = UsmKeyFinder.Find(video);
        Check(recovered.Key == key && recovered.FramesChecked >= 24, "known file key passes beginning/middle/end verification before statistical recovery");
        using (var source = UsmVideoSource.Prepare(video, key))
        using (var decoder = new VideoDecoder(source.VideoPath))
        {
            int frames = 0; while (decoder.Read()) { if (++frames > 500) throw new Exception("unbounded decode"); }
            Check(frames == 301 && decoder.RejectedDataCount == 0, "reported USM plays all 301 frames without damaged data");
        }
        string aesVideo = Path.Combine(root, "Video/Windows/CS_Chap00_Act300_f.usm");
        if (File.Exists(aesVideo))
        {
            Check(UsmKnownKeys.TryGetAes(aesVideo, null, out _, out _), "AES key entry recognized separately from the 64-bit mask key");
            using var source = UsmVideoSource.Prepare(aesVideo);
            using var decoder = new VideoDecoder(source.VideoPath);
            int frames = 0; while (frames < 120 && decoder.Read()) frames++;
            Check(source.IsAes && frames == 120 && decoder.RejectedDataCount == 0, "AES USM decodes 120 frames with its own VIDEO_HDRINFO nonce");
            decoder.Seek(decoder.Info.Duration / 2); Check(decoder.Read() && decoder.RejectedDataCount == 0, "AES USM seeks to middle without damage");
        }
        string audioRoot = Path.Combine(root, "Audio/AudioPackage/Windows");
        string music = Path.Combine(audioRoot, "Music1.pck");
        var before = Process.GetCurrentProcess().PrivateMemorySize64;
        var bank = WwisePackage.Read(music);
        Check(bank.Tracks.Length > 10 && AudioFileFormats.IsAudioPath(music), "AKPK package classified and indexed as audio");
        using (var decoder = new VgmAudioDecoder(music))
        {
            Check(decoder.Info.SubsongCount == bank.Tracks.Length && decoder.Read(new byte[16384]) > 0, "PCK track decodes through a bounded range of the original file");
            var names = new List<VgmAudioDecoder.Track>(); VgmAudioDecoder.ReadTracks(music, bank.Tracks.Length, names.Add);
            Check(names.Count == bank.Tracks.Length && names.All(t => t.Name.Length > 0), "all package track names enumerated without opening all decoders");
        }
        using (var last = new VgmAudioDecoder(music, bank.Tracks.Length)) Check(last.Read(new byte[8192]) > 0, "last package track opens independently");
        string work = Path.GetFullPath("artifacts/sr-media-fixtures"); Directory.CreateDirectory(work);
        var entry = bank.Tracks[0]; string wem = Path.Combine(work, "reference.wem");
        using (var source = File.OpenRead(music)) using (var output = File.Create(wem))
        { source.Position = entry.Offset; byte[] buffer = new byte[65536]; long left = entry.Length; while (left > 0) { int count = source.Read(buffer, 0, (int)Math.Min(left, buffer.Length)); if (count == 0) throw new EndOfStreamException(); output.Write(buffer, 0, count); left -= count; } }
        using (var slice = new VgmAudioDecoder(music)) using (var extracted = new VgmAudioDecoder(wem))
        {
            byte[] a = new byte[16384], b = new byte[16384];
            Check(slice.Read(a) == extracted.Read(b) && a.SequenceEqual(b), "range decoder PCM exactly matches the independently extracted WEM");
            string wave = Path.Combine(work, "track.wav"); slice.ExportWave(wave, overwrite: true);
            Check(new FileInfo(wave).Length > 80, "package track exports to WAV");
        }
        string banks = Path.Combine(audioRoot, "Banks0.pck");
        var embedded = WwisePackage.Read(banks);
        Console.WriteLine($"Music1: {bank.Tracks.Length} tracks, Banks0: {embedded.Tracks.Length} embedded WEM tracks");
        if (embedded.Tracks.Length > 0) using (var decoder = new VgmAudioDecoder(banks)) Check(decoder.Read(new byte[8192]) > 0, "embedded BNK/DIDX media decodes without extracting its bank");
        using var catalog = new FolderAssetCatalog(new Game(GameType.Normal, "Unity"));
        catalog.BuildSources(new[] { music, video }, false, CancellationToken.None);
        Check(catalog.Count == 2 && Enumerable.Range(0, catalog.Count).Select(i => catalog.Read(i).Type).Contains(ClassIDType.AudioClip), "folder catalog includes PCK and USM");
        AudioFileFormats.SetUserExtensions("*.customaudio"); Check(AudioFileFormats.IsAudioPath("sound.customaudio"), "explicit custom audio extension classified");
        AudioFileFormats.SetUserExtensions(""); Check(!AudioFileFormats.IsAudioPath("archive.pck"), "arbitrary non-Wwise PCK is not hijacked");
        AssetsHelper.BuildAssetMap(new[] { music, video }, "sr-media-map", new Game(GameType.Normal, "Unity"), work, ExportListType.MessagePack).GetAwaiter().GetResult();
        using var mapped = new FolderAssetCatalog(new Game(GameType.Normal, "Unity"));
        using var map = new AssetMapStream(Path.Combine(work, "sr-media-map.map"));
        mapped.BuildMap(map, CancellationToken.None);
        Check(mapped.Count == 2 && mapped.FailedFiles == 0 && mapped.Read(0).IsExternal, "map build/import preserves external media without invoking the Unity parser");
        var growth = Process.GetCurrentProcess().PrivateMemorySize64 - before;
        Check(growth < 200L * 1024 * 1024, "package preview/export memory stays bounded: " + growth / 1024 + " KiB");
    }
}
