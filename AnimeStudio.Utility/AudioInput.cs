using System;
using System.IO;
using System.Threading;

namespace AnimeStudio
{
    public sealed class AudioInput : IDisposable
    {
        public string Path { get; }
        private readonly string temporaryDirectory;
        private readonly object gate = new();
        private int references = 1;
        private AudioInput(string path, string temporary = null) { Path = path; temporaryDirectory = temporary; }
        public static AudioInput FromFile(string path) => new(System.IO.Path.GetFullPath(path));
        public static AudioInput FromClip(AudioClip clip, CancellationToken token = default) => Stage(
            clip.Name + new AudioClipConverter(clip).GetExtensionName(), stream => clip.m_AudioData.CopyTo(stream, token));
        public static AudioInput FromResource(string name, ResourceReader resource, CancellationToken token = default) =>
            Stage(name, stream => resource.CopyTo(stream, token));
        public static AudioInput FromBytes(string name, byte[] bytes, CancellationToken token = default) => Stage(name, stream =>
        {
            for (int position = 0; position < bytes.Length; position += 64 * 1024)
            { token.ThrowIfCancellationRequested(); stream.Write(bytes, position, Math.Min(64 * 1024, bytes.Length - position)); }
        });
        public static AudioInput FromTextAsset(TextAsset text, CancellationToken token = default) => FromBytes(
            "audio" + (AudioFileFormats.DetectExtension(text.m_Script) ?? System.IO.Path.GetExtension(text.Name)), text.m_Script, token);
        private static AudioInput Stage(string name, Action<Stream> write)
        {
            var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AnimeStudio-Audio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var path = System.IO.Path.Combine(directory, "audio" + System.IO.Path.GetExtension(name));
            try { using (var stream = File.Create(path)) write(stream); return new AudioInput(path, directory); }
            catch { File.Delete(path); Directory.Delete(directory); throw; }
        }
        public AudioInput Retain()
        {
            lock (gate) { if (references == 0) throw new ObjectDisposedException(nameof(AudioInput)); references++; return this; }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (references == 0 || --references > 0) return;
                if (temporaryDirectory == null || !Directory.Exists(temporaryDirectory)) return;
                File.Delete(Path); Directory.Delete(temporaryDirectory);
            }
        }
    }
}
