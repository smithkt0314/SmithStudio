using System;
using System.IO;
using System.Runtime.InteropServices;

namespace AnimeStudio
{
    internal static class NativeMediaLibraries
    {
        private static readonly object gate = new();
        private static bool initialized;
        public static void Initialize()
        {
            lock (gate)
            {
                if (initialized) return;
                NativeLibrary.SetDllImportResolver(typeof(NativeMediaLibraries).Assembly, (name, assembly, flags) =>
                    name is "vgmstream/AnimeStudio.Vgmstream.dll" or "media/AnimeStudio.Video.dll" or "cricodecs/AnimeStudio.CriCodecs.dll"
                        ? NativeLibrary.Load(Path.Combine(Path.GetDirectoryName(assembly.Location), name.Replace('/', Path.DirectorySeparatorChar)),
                            assembly, DllImportSearchPath.SafeDirectories | DllImportSearchPath.UseDllDirectoryForDependencies)
                        : IntPtr.Zero);
                initialized = true;
            }
        }
    }
}
