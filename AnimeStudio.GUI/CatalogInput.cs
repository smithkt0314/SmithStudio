using System;
using System.IO;
using System.Linq;

namespace AnimeStudio.GUI
{
    internal sealed record CatalogInput(string[] Paths, string MapPath = null, string SourceRoot = null, string UnityVersion = null, AssetEntry[] Entries = null, string CabMapPath = null)
    {
        public string Location => MapPath ?? CabMapPath ?? (Paths?.Length == 1 ? Paths[0] : Path.GetDirectoryName(Paths?.FirstOrDefault() ?? string.Empty));
        public string Label => MapPath != null || CabMapPath != null ? Path.GetFileName(Location)
            : Paths.Length == 1 ? Path.GetFileName(Paths[0].TrimEnd('\\', '/')) : $"{Paths.Length:N0} source files";
        public bool IsPgrFolder => MapPath == null && Paths?.Length == 1 && Directory.Exists(Paths[0])
            && Path.GetFullPath(Paths[0]).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => p.Equals("PGR_Data", StringComparison.OrdinalIgnoreCase));

        public bool IsPetitPlanetFolder
        {
            get
            {
                if (MapPath != null || CabMapPath != null || Entries != null || Paths?.Length != 1 || !Directory.Exists(Paths[0]))
                    return false;
                var folder = new DirectoryInfo(Paths[0]);
                if (folder.Name.Equals("PetitPlanet_Data", StringComparison.OrdinalIgnoreCase))
                    folder = new DirectoryInfo(Path.Combine(folder.FullName, "StreamingAssets"));
                while (folder != null && !folder.Name.Equals("StreamingAssets", StringComparison.OrdinalIgnoreCase))
                    folder = folder.Parent;
                return folder?.Parent?.Name.Equals("PetitPlanet_Data", StringComparison.OrdinalIgnoreCase) == true
                    && File.Exists(Path.Combine(folder.FullName, "res_revision.json"))
                    && Directory.Exists(Path.Combine(folder.FullName, "AssetBundle", "blocks"));
            }
        }

        public bool SameSource(CatalogInput other) => other != null
            && string.Equals(MapPath, other.MapPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(CabMapPath, other.CabMapPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(SourceRoot, other.SourceRoot, StringComparison.OrdinalIgnoreCase)
            && UnityVersion == other.UnityVersion
            && (Paths ?? Array.Empty<string>()).SequenceEqual(other.Paths ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase)
            && (Entries ?? Array.Empty<AssetEntry>()).SequenceEqual(other.Entries ?? Array.Empty<AssetEntry>());
    }
}
