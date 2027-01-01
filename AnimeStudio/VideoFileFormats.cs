using System;
using System.IO;

namespace AnimeStudio
{
    public static class VideoFileFormats
    {
        public static bool IsVideoPath(string path) => Path.GetExtension(path)?.ToLowerInvariant() is
            ".usm" or ".sfd" or ".mp4" or ".m4v" or ".mov" or ".webm" or ".mkv" or ".avi" or ".wmv"
            or ".mpg" or ".mpeg" or ".m2v" or ".ivf" or ".ogv";
        public static string DetectExtension(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 12) return null;
            if (bytes[..4].SequenceEqual("CRID"u8) || bytes[..4].SequenceEqual("SFSH"u8)) return ".usm";
            if (bytes[..4].SequenceEqual("DKIF"u8)) return ".ivf";
            if (bytes.Slice(4, 4).SequenceEqual("ftyp"u8)) return ".mp4";
            if (bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("AVI "u8)) return ".avi";
            return null;
        }
    }
}
