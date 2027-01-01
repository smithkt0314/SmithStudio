using System;
using System.Collections.Generic;
using System.IO;

namespace AnimeStudio
{
    public static class PgrBundleProbe
    {
        // An unencrypted first bundle cannot distinguish regional keys. Inspect
        // headers only until finding an encrypted bundle, then validate that key normally.
        public static string FindKeySample(IEnumerable<string> paths)
        {
            string fallback = null;
            foreach (string path in paths)
            {
                try
                {
                    using var source = new FileReader(path);
                    using var reader = ImportHelper.ParsePgrHeader(source);
                    if (reader.FileType != FileType.BundleFile) continue;
                    reader.ReadStringToNull(); reader.ReadUInt32(); reader.ReadStringToNull();
                    string revision = reader.ReadStringToNull();
                    reader.ReadInt64(); reader.ReadUInt32(); reader.ReadUInt32();
                    uint flags = reader.ReadUInt32();
                    fallback ??= path;
                    bool oldFlag = Version.TryParse(revision.Split('f', 'p', 'a', 'b', 'c')[0], out var version) &&
                        (version.Major < 2020 || version.Major == 2020 && version.Minor == 3 && version.Build <= 34 ||
                         version.Major == 2021 && version.Minor == 3 && version.Build <= 2 ||
                         version.Major == 2022 && version.Minor == 3 && version.Build <= 1);
                    if ((flags & ((oldFlag ? 0x200u : 0x400u) | 0x1000u)) != 0) return path;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException) { }
            }
            return fallback;
        }
    }
}
