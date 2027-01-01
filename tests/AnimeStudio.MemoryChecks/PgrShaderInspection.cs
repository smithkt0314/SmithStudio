using AnimeStudio;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using SharpGen.Runtime;

// Read-only investigation tool. All dumps are written under artifacts, never into the game.
static class PgrShaderInspection
{
    public static void Run(string[] args)
    {
        var output = Path.GetFullPath("artifacts/pgr-original-shaders");
        Directory.CreateDirectory(output);
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        var game = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(game.Key);
        using var catalog = new FolderAssetCatalog(game);
        var cache = Path.GetFullPath("artifacts/memory-check/animation-catalog-cache");
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        if (!File.Exists(Path.Combine(cache, "complete")) || File.ReadAllText(Path.Combine(cache, "folder")) != Path.GetFullPath(args[0]))
            throw new InvalidOperationException("Build the real-data catalog snapshot first using animation-materials mode.");
        foreach (var name in new[] { "data", "index" })
        {
            var stream = (FileStream)typeof(FolderAssetCatalog).GetField(name, flags)!.GetValue(catalog)!;
            using var input = File.OpenRead(Path.Combine(cache, name)); input.CopyTo(stream);
        }
        var count = int.Parse(File.ReadAllText(Path.Combine(cache, "complete")));
        typeof(FolderAssetCatalog).GetProperty(nameof(FolderAssetCatalog.TotalCount))!.SetValue(catalog, count);
        typeof(FolderAssetCatalog).GetProperty(nameof(FolderAssetCatalog.Count))!.SetValue(catalog, count);
        var cabs = (Dictionary<string, (string Source, long Offset)>)typeof(FolderAssetCatalog).GetField("cabs", flags)!.GetValue(catalog)!;
        var options = new JsonSerializerOptions { IncludeFields = true };
        foreach (var pair in JsonSerializer.Deserialize<Dictionary<string, (string Source, long Offset)>>(File.ReadAllText(Path.Combine(cache, "cabs")), options)!) cabs.Add(pair.Key, pair.Value);
        if (args.Length > 2 && args[2] == "spine") { SpineInspection.Run(catalog); return; }
        if (args.Length > 2 && args[2] == "environment") { PgrEnvironmentInspection.Run(catalog, args.Skip(3).ToArray()); return; }
        catalog.Filter("", ClassIDType.Shader, CancellationToken.None);
        Console.WriteLine($"CATALOG assets={count} shaders={catalog.Count} cabs={cabs.Count}");
        using var inventory = new StreamWriter(Path.Combine(output, "shader-inventory.tsv"));
        inventory.WriteLine("Name\tContainer\tSource\tCAB\tPathID\tBytes");
        var entries = new List<CatalogAsset>();
        for (int i = 0; i < catalog.Count; i++)
        {
            var entry = catalog.Read(i);
            inventory.WriteLine($"{entry.Name}\t{entry.Container}\t{entry.Source}\t{entry.SerializedFileName}\t{entry.PathID}\t{entry.SerializedSize}");
            var match = args.Length > 2 ? args[2] : "Character-Variant";
            if (entry.Name.Contains(match, StringComparison.OrdinalIgnoreCase) || entry.Container.Contains(match, StringComparison.OrdinalIgnoreCase)) entries.Add(entry);
        }
        Console.WriteLine($"MATCHED shaders={entries.Count}");
        using var session = new CatalogAssetSession(catalog);
        if (args.Length > 2 && args[2] == "selected-model")
        {
            catalog.Filter("R3KalieninaMd010031", ClassIDType.Animator, CancellationToken.None);
            var animator = (Animator)session.Load(catalog.Read(0));
            _ = new ModelConverter(animator, new ModelConverter.Options { game = game, previewMaterials = true,
                exportMaterials = false, convertTextures = false, materials = new(),
                uvs = Enumerable.Range(0, 8).ToDictionary(i => "UV" + i, i => (i == 0, 0)), texs = new() }, Array.Empty<AnimationClip>());
            entries.Clear();
            foreach (var material in session.Manager.assetsFileList.SelectMany(f => f.Objects).OfType<Material>().ToArray())
                if (material.m_Shader.TryGet(out var shader))
                    entries.Add(new(shader.Name, "", shader.assetsFile.originalPath, shader.assetsFile.fileName, shader.m_PathID, ClassIDType.Shader, shader.byteSize, 0));
            Console.WriteLine($"SELECTED MODEL shaderReferences={entries.Count}");
        }
        var inspected = new HashSet<string>();
        foreach (var entry in entries)
        {
            var shader = (Shader)session.Load(entry);
            if (!inspected.Add(shader.Name)) continue;
            var name = string.Concat(shader.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var raw = shader.GetRawData();
            File.WriteAllBytes(Path.Combine(output, name + ".asset.bin"), raw);
            var sb = new StringBuilder();
            sb.AppendLine($"NAME {shader.Name}\nSOURCE {entry.Source}\nCAB {entry.SerializedFileName}\nPATHID {entry.PathID}\nVERSION {string.Join('.', shader.version)}\nRAW {raw.Length}\nPLATFORMS {string.Join(',', shader.platforms ?? Array.Empty<ShaderCompilerPlatform>())}\nBLOB {shader.compressedBlob?.Length ?? -1}\nTYPEHASH {Convert.ToHexString(shader.serializedType.m_OldTypeHash)}");
            if (shader.serializedType.m_Type?.m_Nodes is { } nodes)
                File.WriteAllLines(Path.Combine(output, name + ".typetree.txt"), nodes.Select(n => new string(' ', n.m_Level) + n.m_Type + " " + n.m_Name));
            if (shader.compressedBlob?.Length > 0) File.WriteAllBytes(Path.Combine(output, name + ".compressed.bin"), shader.compressedBlob);
            foreach (var sub in shader.m_ParsedForm.m_SubShaders)
            foreach (var pass in sub.m_Passes)
            {
                sb.AppendLine($"PASS {pass.m_Name} state={pass.m_State.m_Name} tags={string.Join(';', pass.m_Tags.tags)}");
                foreach (var (stage, program) in new[] { ("VS", pass.progVertex), ("PS", pass.progFragment), ("GS", pass.progGeometry), ("HS", pass.progHull), ("DS", pass.progDomain) })
                {
                    sb.AppendLine($" {stage} editor={program.m_SubPrograms?.Count ?? -1} playerGroups={program.m_PlayerSubPrograms?.Count ?? -1}");
                    foreach (var p in program.m_SubPrograms ?? new()) sb.AppendLine($"  EDITOR blob={p.m_BlobIndex} type={p.m_GpuProgramType}");
                    foreach (var group in program.m_PlayerSubPrograms ?? new()) foreach (var p in group) sb.AppendLine($"  PLAYER blob={p.m_BlobIndex} type={p.m_GpuProgramType} keywords={string.Join(',', p.m_KeywordIndices)}");
                }
            }
            File.WriteAllText(Path.Combine(output, name + ".summary.txt"), sb.ToString());
            Console.WriteLine(sb.ToString());
            DumpPrograms(shader, Path.Combine(output, name));
            if (inspected.Count >= (args.Length > 3 ? int.Parse(args[3]) : 12)) break;
        }
        var dataRoot = Directory.GetParent(Path.GetFullPath(args[0]))!.FullName;
        File.WriteAllLines(Path.Combine(output, "candidate-files.tsv"), Directory.EnumerateFiles(dataRoot, "*", SearchOption.AllDirectories)
            .Where(p => !p.EndsWith(".uab", StringComparison.OrdinalIgnoreCase))
            .Select(p => $"{new FileInfo(p).Length}\t{p}"));
        Console.WriteLine($"OUTPUT {output}");
    }

    static void DumpPrograms(Shader shader, string path)
    {
        for (int platform = 0; platform < shader.platforms.Length; platform++)
        {
            ShaderProgram program = null;
            var folder = path + "." + shader.platforms[platform];
            Directory.CreateDirectory(folder);
            var usedBlobs = shader.m_ParsedForm.m_SubShaders.SelectMany(s => s.m_Passes)
                .SelectMany(p => new[] { p.progVertex, p.progFragment, p.progGeometry, p.progHull, p.progDomain })
                .SelectMany(p => p.m_PlayerSubPrograms ?? new()).SelectMany(g => g)
                .Where(p => shader.platforms[platform] == ShaderCompilerPlatform.D3D11
                    ? p.m_GpuProgramType is ShaderGpuProgramType.DX11VertexSM40 or ShaderGpuProgramType.DX11VertexSM50 or ShaderGpuProgramType.DX11PixelSM40 or ShaderGpuProgramType.DX11PixelSM50
                    : p.m_GpuProgramType is ShaderGpuProgramType.GLES3 or ShaderGpuProgramType.GLES31 or ShaderGpuProgramType.GLES31AEP)
                .Select(p => p.m_BlobIndex).ToHashSet();
            for (int segment = 0; segment < shader.offsets[platform].Length; segment++)
            {
                var bytes = new byte[shader.decompressedLengths[platform][segment]];
                var written = LZ4.Instance.Decompress(shader.compressedBlob.AsSpan((int)shader.offsets[platform][segment], (int)shader.compressedLengths[platform][segment]), bytes);
                if (written != bytes.Length) throw new InvalidDataException("Shader LZ4 length mismatch");
                File.WriteAllBytes(Path.Combine(folder, $"segment-{segment}.bin"), bytes);
                using var reader = new EndianBinaryReader(new MemoryStream(bytes), EndianType.LittleEndian);
                program ??= new ShaderProgram(reader, shader);
                for (int i = 0; i < program.entries.Length; i++)
                {
                    var entry = program.entries[i];
                    if (entry.Segment != segment || !usedBlobs.Contains((uint)i)) continue;
                    using var entryReader = new EndianBinaryReader(new MemoryStream(bytes.AsSpan(entry.Offset, entry.Length).ToArray()), EndianType.LittleEndian);
                    program.m_SubPrograms[i] = new ShaderSubProgram(entryReader, false);
                }
            }
            using var index = new StreamWriter(Path.Combine(folder, "programs.tsv"));
            index.WriteLine("Index\tType\tBytes\tKeywords\tNativeValidation");
            for (int i = 0; i < program.m_SubPrograms.Length; i++)
            {
                var sub = program.m_SubPrograms[i];
                if (sub == null) continue;
                var code = sub.m_ProgramCode;
                var file = Path.Combine(folder, $"{i:D3}-{sub.m_ProgramType}");
                File.WriteAllBytes(file + ".program.bin", code);
                var validation = "not tested";
                var dxbc = code.AsSpan().IndexOf("DXBC"u8);
                if (dxbc >= 0)
                {
                    var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(dxbc + 24));
                    var executable = code.AsSpan(dxbc, length).ToArray();
                    File.WriteAllBytes(file + ".dxbc", executable);
                    var pinned = GCHandle.Alloc(executable, GCHandleType.Pinned);
                    try
                    {
                        using var disassembly = Compiler.Disassemble(pinned.AddrOfPinnedObject(), new PointerUSize((ulong)executable.Length), DisasmFlags.None, "");
                        File.WriteAllText(file + ".asm.txt", disassembly.AsString());
                    }
                    finally { pinned.Free(); }
                    validation = D3DShaderProbe.Validate(executable, sub.m_ProgramType);
                }
                else if (sub.m_ProgramType is ShaderGpuProgramType.GLES3 or ShaderGpuProgramType.GLES31 or ShaderGpuProgramType.GLES31AEP)
                    File.WriteAllText(file + ".glsl", Encoding.UTF8.GetString(code));
                index.WriteLine($"{i}\t{sub.m_ProgramType}\t{code.Length}\t{string.Join(',', sub.m_Keywords)}\t{validation}");
            }
            Console.WriteLine($"EXTRACTED {shader.platforms[platform]} programs={program.m_SubPrograms.Count(p => p != null)} path={folder}");
        }
    }
}

static class D3DShaderProbe
{
    [DllImport("d3d11.dll", CallingConvention = CallingConvention.StdCall)]
    static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, out nint device, out uint featureLevel, out nint context);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int CreateShader(nint device, [In] byte[] bytecode, nuint size, nint linkage, out nint shader);
    public static string Validate(byte[] bytecode, ShaderGpuProgramType type)
    {
        if (type is not (ShaderGpuProgramType.DX11VertexSM40 or ShaderGpuProgramType.DX11VertexSM50 or ShaderGpuProgramType.DX11PixelSM40 or ShaderGpuProgramType.DX11PixelSM50)) return "unsupported probe stage";
        var hr = D3D11CreateDevice(0, 1, 0, 0, 0, 0, 7, out var device, out var level, out var context);
        var backend = "hardware";
        if (hr < 0) { backend = "WARP"; hr = D3D11CreateDevice(0, 5, 0, 0, 0, 0, 7, out device, out level, out context); }
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            var vertex = type is ShaderGpuProgramType.DX11VertexSM40 or ShaderGpuProgramType.DX11VertexSM50;
            var vtable = Marshal.ReadIntPtr(device);
            var create = Marshal.GetDelegateForFunctionPointer<CreateShader>(Marshal.ReadIntPtr(vtable, (vertex ? 12 : 15) * IntPtr.Size));
            hr = create(device, bytecode, (nuint)bytecode.Length, 0, out var shader);
            if (shader != 0) Marshal.Release(shader);
            if (hr < 0) throw new InvalidOperationException($"Native shader creation failed: 0x{hr:X8}");
            return $"PASS original bytecode Create{(vertex ? "Vertex" : "Pixel")}Shader {backend} FL=0x{level:X}";
        }
        finally { if (context != 0) Marshal.Release(context); if (device != 0) Marshal.Release(device); }
    }
}
