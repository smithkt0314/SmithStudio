using AnimeStudio;
using System.Text;

internal static class PgrBundleChecks
{
    internal static void Run(string root)
    {
        static void Check(bool yes, string text) { if(!yes) throw new Exception(text); Console.WriteLine("PASS PGR: " + text); }
        var game = GameManager.GetGameByType(GameType.PGR_CN_JP_TW);
        var folder = Path.Combine(root, "resource", "matrix");
        string plain = Path.Combine(folder,"00016e7c6ad52556.uab"), encrypted = Path.Combine(folder,"2942621a2c4fb2c0.uab");
        Check(PgrBundleProbe.FindKeySample(new[]{plain, encrypted})==encrypted,"automatic regional-key probe prefers an encrypted bundle over the first plain bundle");
        Check(PgrBundleProbe.FindKeySample(new[]{plain})==plain,"unencrypted-only folder still has a usable sample");
        var bytes = File.ReadAllBytes(plain);
        using(var stream = new MemoryStream(bytes))
        {
            var original = new FileReader(plain,stream);
            Check(original.FileType==FileType.ResourceFile,"reproduces unrecognized publisher header before preprocessing");
            using(var normalized = original.PreProcessing(game))
            {
                Check(normalized.FileType==FileType.BundleFile && normalized.Length==bytes.Length-32 && normalized.BaseStream is BoundedStream,"publisher header is removed using a bounded stream without copying the bundle");
                UnityCN.SetKey(((UnityCNGame)game).Key);
                var bundle = new BundleFile(normalized,game,0);
                using var reference = new FileReader(plain,new MemoryStream(bytes,32,bytes.Length-32));
                var expected = new BundleFile(reference,game,0);
                try
                {
                    Check(bundle.fileList.Count==expected.fileList.Count,"same number of serialized/resource nodes as a stripped reference");
                    for(int i=0;i<bundle.fileList.Count;i++)
                        Check(System.Security.Cryptography.SHA256.HashData(bundle.fileList[i].stream).SequenceEqual(System.Security.Cryptography.SHA256.HashData(expected.fileList[i].stream)),"decompressed node bytes match reference " + i);
                }
                finally { foreach(var n in bundle.fileList)n.stream.Dispose();foreach(var n in expected.fileList)n.stream.Dispose(); }
            }
            Check(!stream.CanRead,"disposing the replacement closes the original source stream");
        }
        using(var reader = new FileReader("plain.uab",new MemoryStream(bytes,32,bytes.Length-32)))
            Check(ReferenceEquals(reader,reader.PreProcessing(game)),"existing UnityFS bundles are unchanged");
        foreach (int size in new[]{32,40})
        {
            var corrupt = new MemoryStream(new byte[size]); corrupt.Write("HARUINKUROGAME"u8);corrupt.Position=0;
            var reader = new FileReader("broken.uab",corrupt);
            bool failed=false;try { reader.PreProcessing(game); }catch(InvalidDataException){failed=true;}
            Check(failed && !corrupt.CanRead,"reject malformed publisher headers and close their streams, size="+size);
        }
        string work = Path.GetFullPath("artifacts/pgr-bundle-check/net" + Environment.Version.Major);Directory.CreateDirectory(work);
        var sources=Directory.GetFiles(folder,"*.uab");
        sources = sources.Where((_,i)=>i%Math.Max(1,sources.Length/160)==0).Concat(new[]{plain,encrypted})
            .Concat(Directory.GetFiles(Path.Combine(root,"resource","launch"),"*.uab")).Distinct().ToArray();
        int rows;
        using(var catalog = new FolderAssetCatalog(game))
        {
            catalog.BuildSources(sources,false,CancellationToken.None,cacheDirectory:Path.Combine(work,"cache"));rows=catalog.TotalCount;
            Check(rows>sources.Length && catalog.FailedFiles==0,$"actual mixed encrypted/plain folder sample: files={sources.Length}, assets={rows}, failed={catalog.FailedFiles}");
            using var session = new CatalogAssetSession(catalog);
            foreach(var source in new[]{plain,encrypted})
            {
                var entry=catalog.FindAssets(a=>a.Source==source && a.Type is ClassIDType.TextAsset or ClassIDType.Material or ClassIDType.Mesh or ClassIDType.Texture2D,1).First();
                var obj=session.Load(entry);
                Check(obj.type==entry.Type && obj.m_PathID==entry.PathID,"selected asset parses through normal catalog session: "+entry.Name+" / "+entry.Type);
            }
        }
        using(var catalog = new FolderAssetCatalog(game))
        {
            catalog.BuildSources(sources,false,CancellationToken.None,cacheDirectory:Path.Combine(work,"cache"));
            Check(catalog.TotalCount==rows && catalog.CachedFiles==sources.Length && catalog.ScannedFiles==0,"second scan restores corrected metadata cache");
            using var session=new CatalogAssetSession(catalog);var entry=catalog.Read(0);Check(session.Load(entry)!=null,"cached source offsets reopen the same asset");
        }
    }
    internal static void Inspect(string root)
    {
        Logger.Default = new ConsoleLogger(); Logger.Flags = LoggerEvent.Error | LoggerEvent.Warning;
        var samples = new Dictionary<(int, uint), string>();
        foreach (string folder in new[] { "resource/matrix", "resource/launch" })
        {
            var files = Directory.GetFiles(Path.Combine(root, folder), "*.uab");
            foreach (var path in files.Where((_, i) => i % Math.Max(1, files.Length / 100) == 0))
            {
                using var source = File.OpenRead(path); var header = new byte[160]; int n = source.Read(header);
                int offset = header.AsSpan(0,n).IndexOf("UnityFS\0"u8); if (offset < 0) continue;
                using var view = new MemoryStream(header, offset, n-offset);
                using var r = new EndianBinaryReader(view); r.ReadStringToNull(); r.ReadUInt32(); r.ReadStringToNull(); r.ReadStringToNull();
                r.ReadInt64(); r.ReadUInt32(); r.ReadUInt32(); uint flags = r.ReadUInt32();
                samples.TryAdd((offset,flags), path);
            }
        }
        foreach (var ((offset, flags),path) in samples)
        {
            Console.WriteLine($"SAMPLE offset={offset} flags={flags:X} {path}");
            foreach (var key in UnityCNManager.GetDefaultKeys().Where(e=>e[0].StartsWith("PGR")))
            {
                UnityCN.SetKey(key[2]); var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1],key[2]));
                try
                {
                    using var file = File.OpenRead(path);
                    using var reader = new FileReader(path, new BoundedStream(file, offset, file.Length-offset, leaveOpen:true));
                    var bundle = new BundleFile(reader, game, 0);
                    try { Console.WriteLine($"KEY {key[0]} PASS nodes={bundle.fileList.Count} unity={bundle.m_Header.unityRevision}"); }
                    finally { foreach (var node in bundle.fileList) node.stream.Dispose(); }
                }
                catch(Exception error) { Console.WriteLine($"KEY {key[0]} FAIL {error.GetType().Name}: {error.Message.Replace('\n',' ').Replace('\r',' ')}"); }
            }
        }
    }
}
