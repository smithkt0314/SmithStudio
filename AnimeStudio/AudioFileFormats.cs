using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AnimeStudio
{
    public static class AudioFileFormats
    {
        // AssetMap already stores a signed bundle offset; -1 means unknown.
        // -2 identifies loose media without changing the existing wire schema.
        public const long ExternalMapOffset = -2;
        private static HashSet<string> extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".wav", ".ogg", ".mp3", ".flac", ".wem", ".bnk", ".hca", ".adx", ".acb", ".awb", ".fsb", ".fsb5", ".at9", ".xma", ".opus", ".dsp", ".vag", ".aif", ".aiff", ".xwma" };
        private static readonly HashSet<string> ambiguous = new(StringComparer.OrdinalIgnoreCase)
        { ".bin", ".dat", ".bytes", ".asset", ".assets", ".resource", ".ress", ".bundle", ".ab", ".uab", ".unity3d", ".blk", ".block", ".pck", ".bank", ".map", ".json", ".txt", ".xml", ".zip", ".pak", ".uasset", "" };
        private static HashSet<string> userExtensions = new(StringComparer.OrdinalIgnoreCase);
        public static void SetUserExtensions(string text)
        {
            var next = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in (text ?? "").Split(new[] { ' ', ',', ';', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string ext = "." + part.Trim().TrimStart('*', '.');
                if (ext.Length < 2 || ext.Length > 20 || ext[1..].Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
                    throw new ArgumentException("확장자는 .wem 또는 *.wem 형식으로 입력하세요: " + part);
                next.Add(ext);
            }
            userExtensions = next;
        }
        public static void AddExtensions(IEnumerable<string> names)
        {
            var next = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
            foreach (var name in names)
            {
                var ext = "." + name.TrimStart('.');
                if (!ambiguous.Contains(ext)) next.Add(ext);
            }
            extensions = next;
        }
        public static bool IsAudioPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path);
            // PCK is shared by unrelated engines; even an explicit extension
            // setting must preserve the Wwise signature check.
            if (ext.Equals(".pck", StringComparison.OrdinalIgnoreCase)) return WwisePackage.HasHeader(path);
            return extensions.Contains(ext) || userExtensions.Contains(ext);
        }
        public static AssetEntry ExternalMapEntry(string path)
        {
            var type = VideoFileFormats.IsVideoPath(path) ? ClassIDType.VideoClip : IsAudioPath(path) ? ClassIDType.AudioClip : (ClassIDType?)null;
            return type.HasValue ? new AssetEntry { Source = Path.GetFullPath(path), Name = Path.GetFileName(path),
                Container = Path.GetDirectoryName(Path.GetFullPath(path)), SerializedFileName = "@external", Type = type.Value,
                SerializedSize = new FileInfo(path).Length, Offset = ExternalMapOffset } : null;
        }
        public static string DetectExtension(ReadOnlySpan<byte> data)
        {
            if (data.Length >= 12 && (data[..4].SequenceEqual("RIFF"u8) || data[..4].SequenceEqual("RIFX"u8)) && data.Slice(8, 4).SequenceEqual("WAVE"u8)) return ".wav";
            if (data.Length < 4) return null;
            if (data[..3].SequenceEqual("FSB"u8) && data[3] is >= (byte)'1' and <= (byte)'5') return ".fsb";
            if (data[..4].SequenceEqual("OggS"u8)) return ".ogg";
            if (data[..4].SequenceEqual("AFS2"u8)) return ".awb";
            if (data[..4].SequenceEqual("BKHD"u8)) return ".bnk";
            if (data[..4].SequenceEqual("AKPK"u8)) return ".pck";
            if ((data[0] & 0x7f) == 'H' && (data[1] & 0x7f) == 'C' && (data[2] & 0x7f) == 'A' && (data[3] & 0x7f) == 0) return ".hca";
            if (data[0] == 0x80 && data[1] == 0 && data.Length > 7 && data[5] == 18 && data[6] == 4) return ".adx";
            return null;
        }
    }
}
