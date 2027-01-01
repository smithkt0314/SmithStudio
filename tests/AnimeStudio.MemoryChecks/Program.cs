using AnimeStudio;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

try
{
if (args.Length > 0 && args[0] == "spine-input-check") { SpineInputChecks.Run(); return; }
if (args.Length > 1 && args[0] == "zzz-audio-inspect") { ZzzAudioChecks.Inspect(args[1], args.Length > 2 ? args[2] : null); return; }
if (args.Length > 2 && args[0] == "zzz-audio-check") { ZzzAudioChecks.Run(args[1], args[2]); return; }
if (args.Length > 1 && args[0] == "pgr-inspect") { PgrBundleChecks.Inspect(args[1]); return; }
if (args.Length > 1 && args[0] == "pgr-bundle-check") { PgrBundleChecks.Run(args[1]); return; }
if (args.Length > 1 && args[0] == "zzz-animation-check") { ZzzAnimationChecks.Run(args[1]); return; }
if (args.Length > 1 && args[0] == "avatar-check") { foreach (var path in args[1..]) AvatarChecks.Run(path); return; }
if (args.Length > 2 && args[0] == "avatar-dependency-check") { AvatarChecks.Dependencies(args[1..]); return; }
if (args.Length > 0 && args[0] == "audio-check") { AudioChecks.Run(args[1..]); return; }
if (args.Length > 0 && args[0] == "video-check") { VideoChecks.Run(args[1..]); return; }
if (args.Length > 0 && args[0] == "keys-check") { VgmKeyChecks.Run(); return; }
if (args.Length > 0 && args[0] == "hca-key-check") { HcaKeyChecks.Run(args[1..]); return; }
if (args.Length > 0 && args[0] == "unitycn-recovery-check") { UnityCNKeyRecoveryChecks.Run(); return; }
if (args.Length > 0 && args[0] == "yiren-container-check") { YiRenContainerChecks.Run(); return; }
if (args.Length > 1 && args[0] == "usm-key-check") { UsmKeyChecks.Run(args[1]); return; }
if (args.Length > 1 && args[0] == "sr-media-check") { StarRailMediaChecks.Run(args[1]); return; }
if (args.Length > 1 && args[0] == "zzz-video-check") { ZzzVideoChecks.Run(args[1]); return; }
if (args.Length > 2 && args[0] == "unified-game") { UnifiedCatalogChecks.Smoke(Enum.Parse<GameType>(args[1]), args[2..]); return; }
if (args.Length > 0 && args[0] == "spine-composition-inspect") { SpineCompositionChecks.Inspect(); return; }
if (args.Length > 0 && args[0] == "spine-composition-check") { SpineCompositionChecks.Run(); return; }
if (args.Length > 0 && args[0] == "spine-export-check")
{
    SpineExportChecks.Run();
    return;
}
if (args.Length > 0 && args[0] == "spine-check")
{
    SpinePreviewChecks.Run();
    return;
}
if (args.Length > 1 && args[0] == "cache-benchmark")
{
    FolderCatalogCacheChecks.Benchmark(args[1]);
    return;
}
if (args.Length > 1 && args[0] == "binding-cache-check")
{
    PersistentBindingChecks.Run(args[1]);
    return;
}
if (args.Length > 1 && args[1] == "shader-inspect")
{
    PgrShaderInspection.Run(args);
    return;
}
var game = new Game(GameType.Normal, "Unity");
var testTemp = Path.GetFullPath("artifacts/memory-check/temp-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(testTemp);
Environment.SetEnvironmentVariable("TMP", testTemp);
Environment.SetEnvironmentVariable("TEMP", testTemp);
var folder = Path.GetFullPath("artifacts/memory-check/fixtures/buffers");
Directory.CreateDirectory(folder);
var baselineTemp = Directory.GetFiles(Path.GetTempPath(), "AnimeStudio-*").ToHashSet();
string[] NewTemps() => Directory.GetFiles(Path.GetTempPath(), "AnimeStudio-*").Where(p => !baselineTemp.Contains(p)).ToArray();
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

byte[] MakeBundle(string prefix, bool invalid = false, byte[] serialized = null)
{
    var payloads = new[] { serialized ?? Enumerable.Repeat((byte)65, 1024 * 1024).ToArray(), Enumerable.Repeat((byte)66, 1024 * 1024).ToArray() };
    var totalSize = (uint)payloads.Sum(p => p.Length);
    using var info = new MemoryStream();
    void U32(Stream s, uint n) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, n); s.Write(b); }
    void I64(Stream s, long n) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, n); s.Write(b); }
    void Str(Stream s, string t) { s.Write(Encoding.UTF8.GetBytes(t)); s.WriteByte(0); }
    info.Write(new byte[16]); U32(info, 1); U32(info, totalSize); U32(info, totalSize); info.Write(new byte[2]); U32(info, 2);
    for (int i = 0; i < 2; i++) { I64(info, invalid && i == 1 ? 999999999 : i == 0 ? 0 : payloads[0].Length); I64(info, payloads[i].Length); U32(info, 0); Str(info, prefix + i + ".resS"); }
    using var result = new MemoryStream();
    Str(result, "UnityFS"); U32(result, 6); Str(result, "5.x.x"); Str(result, "2019.4.0f1");
    var sizePos = result.Position; I64(result, 0); U32(result, (uint)info.Length); U32(result, (uint)info.Length); U32(result, 0x40);
    result.Write(info.ToArray());
    foreach (var payload in payloads) result.Write(payload);
    result.Position = sizePos; I64(result, result.Length);
    return result.ToArray();
}

var bytes = MakeBundle("fixture");
BundleFile Load(long budget) { using var reader = new FileReader("fixture.uab", new MemoryStream(bytes)); return new BundleFile(reader, game, budget); }
var memory = Load(long.MaxValue);
var disk = Load(0);
Check(memory.InMemorySize == 2 * 1024 * 1024 && disk.InMemorySize == 0, "Backing budget");
Check(NewTemps().Length == 1, "Temp backing alive after constructor");
for (int i = 0; i < 2; i++)
{
    Check(disk.fileList[i].stream is BoundedStream, "Disk node must stay on disk");
    Check(SHA256.HashData(memory.fileList[i].stream).SequenceEqual(SHA256.HashData(disk.fileList[i].stream)), "Node bytes differ");
}
disk.fileList[0].stream.Dispose();
disk.fileList[1].stream.Position = 0;
Check(disk.fileList[1].stream.ReadByte() == 66, "Sibling lifetime");
disk.fileList[1].stream.Seek(-1, SeekOrigin.End);
Check(disk.fileList[1].stream.ReadByte() == 66 && disk.fileList[1].stream.ReadByte() == -1, "Bounded EOF");
disk.fileList[1].stream.Dispose();
foreach (var f in memory.fileList) f.stream.Dispose();
Check(NewTemps().Length == 0, "Delete temp on final close");
try { using var reader = new FileReader("invalid.uab", new MemoryStream(MakeBundle("bad", true))); _ = new BundleFile(reader, game, 0); throw new Exception("Expected failure"); }
catch (ArgumentOutOfRangeException) { }
Check(NewTemps().Length == 0, "Delete temp on malformed directory");
for (int i = 0; i < 2; i++) File.WriteAllBytes(Path.Combine(folder, i + ".uab"), MakeBundle("manager" + i));
var manager = new AssetsManager { Game = game, SkipProcess = true, BundleMemoryBudget = 2 * 1024 * 1024 };
manager.LoadFolder(folder);
var retainedField = typeof(AssetsManager).GetField("retainedBundleMemoryBytes", BindingFlags.Instance | BindingFlags.NonPublic)!;
Check(manager.ResourceFileCount == 4, "LoadFolder cached resource count");
Check((long)retainedField.GetValue(manager)! <= manager.BundleMemoryBudget, "Aggregate memory budget");
Check(NewTemps().Length == 1, "LoadFolder spilled excess bundle");
manager.Clear();
Check((long)retainedField.GetValue(manager)! == 0 && NewTemps().Length == 0, "Clear resets budget and removes temps");
Console.WriteLine("PASS: memory/disk byte equality, seek/EOF, sibling lifetime, temp cleanup, malformed node cleanup, LoadFolder budget, Clear");

byte[] MakeSerializedText(ClassIDType fixtureType = ClassIDType.TextAsset, string fixtureName = "PortableFixture")
{
    using var payload = new MemoryStream();
    using var body = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true);
    var name = Encoding.UTF8.GetBytes(fixtureName);
    body.Write(name.Length); body.Write(name);
    while (payload.Position % 4 != 0) body.Write((byte)0);
    var text = Encoding.UTF8.GetBytes("catalog lazy text fixture");
    body.Write(text.Length); body.Write(text);
    using var metadata = new MemoryStream();
    using var meta = new BinaryWriter(metadata, Encoding.UTF8, leaveOpen: true);
    meta.Write(Encoding.UTF8.GetBytes("2018.4.0f1\0"));
    meta.Write((int)BuildTarget.StandaloneWindows64); meta.Write(false); meta.Write(1);
    meta.Write((int)fixtureType); meta.Write(false); meta.Write((short)-1); meta.Write(new byte[16]);
    meta.Write(1);
    while ((20 + metadata.Position) % 4 != 0) meta.Write((byte)0);
    meta.Write(42L); meta.Write(0u); meta.Write((uint)payload.Length); meta.Write(0);
    meta.Write(0); meta.Write(0); meta.Write((byte)0);
    using var result = new MemoryStream();
    var offset = (20 + metadata.Length + 15) / 16 * 16;
    Span<byte> header = stackalloc byte[20]; header.Clear();
    BinaryPrimitives.WriteUInt32BigEndian(header, (uint)metadata.Length);
    BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)(offset + payload.Length));
    BinaryPrimitives.WriteUInt32BigEndian(header[8..], 17);
    BinaryPrimitives.WriteUInt32BigEndian(header[12..], (uint)offset);
    result.Write(header); result.Write(metadata.ToArray());
    while (result.Position < offset) result.WriteByte(0);
    result.Write(payload.ToArray());
    return result.ToArray();
}

var catalogFixture = Path.GetFullPath("artifacts/memory-check/fixtures/catalog");
Directory.CreateDirectory(catalogFixture);
File.WriteAllBytes(Path.Combine(catalogFixture, "fixture.uab"), MakeBundle("catalog", serialized: MakeSerializedText()));
if (args.Length > 0 && args[0] == "unified-check")
{
    UnifiedCatalogChecks.Run(Path.Combine(catalogFixture, "fixture.uab"), MakeBundle("OtherCab", serialized: MakeSerializedText(fixtureName: "OtherFixture")));
    return;
}
using (var catalog = new FolderAssetCatalog(game))
{
    catalog.Build(catalogFixture, false, CancellationToken.None);
    Check(catalog.Count == 1 && catalog.FailedFiles == 0, "Portable catalog fixture");
    var entry = catalog.Read(0);
    Check(entry.Name == "PortableFixture" && entry.PathID == 42 && entry.Type == ClassIDType.TextAsset, "Catalog row identity");
    using var session = new CatalogAssetSession(catalog);
    var loaded = session.Load(entry);
    Check(loaded is TextAsset text && Encoding.UTF8.GetString(text.m_Script) == "catalog lazy text fixture", "Lazy catalog payload");
    Check(session.Manager.assetsFileList.Sum(f => f.Objects.Count) == 1, "Only selected object parsed");
    Check(ReferenceEquals(loaded, session.Load(entry)), "Same object reference reused");
    catalog.Filter("missing", null, CancellationToken.None);
    Check(catalog.Count == 0, "Empty disk filter");
    Check(catalog.Read(0, filtered: false) == entry && catalog.Count == 0,
        "All-assets export reads original index without changing an empty filter");
    try { catalog.Read(0); throw new Exception("Expected filtered row bounds"); }
    catch (ArgumentOutOfRangeException) { }
    catalog.Filter("Portable", ClassIDType.TextAsset, CancellationToken.None);
    Check(catalog.Count == 1 && catalog.Read(0) == entry, "Disk text/type filter");
    catalog.Filter("", null, CancellationToken.None);
    using var canceled = new CancellationTokenSource(); canceled.Cancel();
    try { catalog.Filter("Portable", null, canceled.Token); throw new Exception("Expected cancellation"); }
    catch (OperationCanceledException) { }
    Check(catalog.Count == 1 && catalog.Read(0) == entry, "Filter canceled without losing results");
    session.Dispose();
    try { session.Load(entry); throw new Exception("Expected disposed session"); }
    catch (ObjectDisposedException) { }
}
Check(NewTemps().Length == 0 && Directory.GetDirectories(testTemp, "AnimeStudio-catalog-*").Length == 0, "Catalog files and directory removed");
Check(!Logger.Silent && !AnimeStudio.Progress.Silent, "Logging/progress flags restored");
using (var catalog = new FolderAssetCatalog(game))
{
    using var canceled = new CancellationTokenSource(); canceled.Cancel();
    try { catalog.Build(catalogFixture, false, canceled.Token); throw new Exception("Expected canceled scan"); }
    catch (OperationCanceledException) { }
}
Check(!Logger.Silent && !AnimeStudio.Progress.Silent, "Canceled scan restores flags");
var mapEntry = new AssetEntry { Name = "map", Source = "bundle", Container = "asset", PathID = 1,
    Type = ClassIDType.TextAsset, SerializedFileName = "CAB", SerializedSize = 123 };
var mapBytes = MessagePack.MessagePackSerializer.Serialize(new AssetMap { GameType = GameType.Normal, AssetEntries = new() { mapEntry } });
var mapRoundTrip = MessagePack.MessagePackSerializer.Deserialize<AssetMap>(mapBytes);
Check(mapRoundTrip.AssetEntries[0].Name == "map" && mapRoundTrip.AssetEntries[0].SerializedFileName == null, "Existing AssetMap schema preserved");
Check(!typeof(AssetEntry).GetProperties().Any(p => p.Name is "SerializedFileName" or "SerializedSize"), "Existing browser property columns preserved");
Console.WriteLine("PASS: portable disk catalog, filtering/cancellation, lazy text payload, reference identity, disposal and flag restoration");

var multiFixture = Path.GetFullPath("artifacts/memory-check/fixtures/multiple-types-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(multiFixture);
File.WriteAllBytes(Path.Combine(multiFixture, "a.uab"), MakeBundle("first", serialized: MakeSerializedText()));
File.WriteAllBytes(Path.Combine(multiFixture, "b.uab"), MakeBundle("second", serialized: MakeSerializedText()));
// Catalog filtering only reads the named-object metadata; this fixture does not
// claim to contain a complete Material payload and is never parsed as one.
File.WriteAllBytes(Path.Combine(multiFixture, "c.uab"), MakeBundle("material",
    serialized: MakeSerializedText(ClassIDType.Material, "MaterialFixture")));
using (var catalog = new FolderAssetCatalog(game))
{
    catalog.Build(multiFixture, false, CancellationToken.None);
    Check(catalog.Count == 3, "Multiple-type catalog fixture");
    var originals = Enumerable.Range(0, catalog.TotalCount).Select(i => catalog.Read(i)).ToArray();
    Check(originals.Select(a => a.Index).SequenceEqual(Enumerable.Range(0, 3)), "Stable original catalog row IDs");
    Check(originals.Where(a => a.Type == ClassIDType.TextAsset).Select(a => a.Index).Distinct().Count() == 2,
        "Duplicate name/PathID in different bundles retains distinct selection identities");
    catalog.FilterTypes("", new[] { ClassIDType.TextAsset, ClassIDType.Material }, CancellationToken.None);
    Check(catalog.Count == 3, "Multiple type filters use OR");
    catalog.FilterTypes("Portable", new[] { ClassIDType.TextAsset, ClassIDType.Material }, CancellationToken.None);
    Check(catalog.Count == 2 && Enumerable.Range(0, 2).All(i => catalog.Read(i).Type == ClassIDType.TextAsset),
        "Text search combines with multiple types using AND");
    catalog.FilterTypes("", new[] { ClassIDType.Material }, CancellationToken.None);
    var material = originals.Single(a => a.Type == ClassIDType.Material);
    Check(catalog.Count == 1 && catalog.Read(0).Index == material.Index, "Original row identity survives filter reordering");
    catalog.FilterTypes("missing", new[] { ClassIDType.Material }, CancellationToken.None);
    foreach (var asset in originals)
        Check(catalog.Read(asset.Index, filtered: false) == asset, "Hidden selected assets remain readable from the original index");
    catalog.FilterTypes("", Array.Empty<ClassIDType>(), CancellationToken.None);
    Check(catalog.Count == 3, "No checked types means all types");
}
Check(NewTemps().Length == 0 && Directory.GetDirectories(testTemp, "AnimeStudio-catalog-*").Length == 0,
    "Multiple-type catalog temp cleanup");
Console.WriteLine("PASS: multiple type union/search, stable selection identities, duplicate names/PathIDs and hidden-row export reads");
LiveCatalogChecks.Run(game, multiFixture);

var cacheRoot = Path.GetFullPath("artifacts/memory-check/cache-tests-" + Guid.NewGuid().ToString("N"));
var cacheFixture = Path.Combine(cacheRoot, "sources");
Directory.CreateDirectory(cacheFixture);
foreach (var source in Directory.GetFiles(multiFixture)) File.Copy(source, Path.Combine(cacheFixture, Path.GetFileName(source)));
FolderAssetCatalog CachedCatalog(bool hidden = false, IProgress<CatalogProgress> report = null)
{
    var result = new FolderAssetCatalog(game);
    try { result.Build(cacheFixture, hidden, CancellationToken.None, report, cacheRoot); return result; }
    catch { result.Dispose(); throw; }
}
CatalogAsset[] cacheExpected;
using (var cold = CachedCatalog())
{
    Check(cold.CachedFiles == 0 && cold.ScannedFiles == 3, "Cold cache scans all sources");
    cacheExpected = Enumerable.Range(0, cold.TotalCount).Select(i => cold.Read(i)).ToArray();
}
var cacheFile = Directory.GetFiles(cacheRoot, "*.cache").Single();
using (var warm = CachedCatalog())
{
    Check(warm.CachedFiles == 3 && warm.ScannedFiles == 0, "Warm cache avoids all source decoding");
    Check(Enumerable.Range(0, warm.TotalCount).Select(i => warm.Read(i)).SequenceEqual(cacheExpected), "Cached rows preserve metadata and row IDs");
    foreach (var asset in cacheExpected)
        Check(warm.TryGetSource(asset.SerializedFileName, out var source, out var offset) && source == asset.Source && offset == asset.Offset,
            "Cached CAB resolution");
    using var session = new CatalogAssetSession(warm);
    var textEntry = cacheExpected.First(a => a.Type == ClassIDType.TextAsset);
    Check(session.Load(textEntry) is TextAsset text && Encoding.UTF8.GetString(text.m_Script) == "catalog lazy text fixture", "Cached catalog lazy payload/export source");
}
File.WriteAllBytes(Path.Combine(cacheFixture, "b.uab"), MakeBundle("second", serialized: MakeSerializedText(fixtureName: "ChangedFixture")));
using (var changed = CachedCatalog())
{
    Check(changed.ScannedFiles == 1 && changed.CachedFiles == 2, "Only changed file is decoded");
    Check(changed.FindAssets(a => a.Name == "ChangedFixture", 10).Count == 1, "Changed metadata replaces prior checkpoint");
}
File.Delete(Path.Combine(cacheFixture, "a.uab"));
File.WriteAllBytes(Path.Combine(cacheFixture, "d.uab"), MakeBundle("fourth", serialized: MakeSerializedText(fixtureName: "AddedFixture")));
using (var added = CachedCatalog())
{
    Check(added.CachedFiles == 2 && added.ScannedFiles == 1 && added.Count == 3, "Added file scanned, removed file absent");
    Check(Enumerable.Range(0, added.Count).Select(i => added.Read(i).Index).SequenceEqual(Enumerable.Range(0, 3)), "Mixed cached/new rows get fresh contiguous IDs");
}
using (var hidden = CachedCatalog(hidden: true)) Check(hidden.CachedFiles == 0, "Display-all setting invalidates incompatible cache");
AssetsHelper.Paths.Add(ulong.MaxValue, "cache-test-container");
using (var paths = CachedCatalog()) Check(paths.CachedFiles == 0, "Container name mapping invalidates cache");
AssetsHelper.Paths.Remove(ulong.MaxValue);
using (var corrupt = new FileStream(cacheFile, FileMode.Open, FileAccess.ReadWrite))
{
    // Damage the newest live b.uab frame, leaving source headers readable.
    using var headers = new BinaryReader(corrupt, Encoding.UTF8, leaveOpen: true);
    corrupt.Position = sizeof(int);
    long digestPosition = 0;
    while (corrupt.Position < corrupt.Length)
    {
        var frameStart = corrupt.Position;
        var end = frameStart + sizeof(long) + headers.ReadInt64();
        corrupt.Position += 32;
        if (Path.GetFileName(headers.ReadString()) == "b.uab") digestPosition = frameStart + sizeof(long);
        corrupt.Position = end;
    }
    Check(digestPosition != 0, "Found live checkpoint to damage");
    corrupt.Position = digestPosition;
    var value = corrupt.ReadByte();
    corrupt.Position = digestPosition;
    corrupt.WriteByte((byte)(value ^ 0xff));
}
using (var repaired = CachedCatalog()) Check(repaired.CachedFiles == 2 && repaired.ScannedFiles == 1, "Damaged checkpoint re-scans only its source");
using (var repaired = CachedCatalog()) Check(repaired.CachedFiles == 3 && repaired.ScannedFiles == 0, "Replacement checkpoint remains reusable");
using (var tail = new FileStream(cacheFile, FileMode.Append)) tail.Write(new byte[65]);
using (var recovered = CachedCatalog()) Check(recovered.CachedFiles == 3 && recovered.ScannedFiles == 0, "Interrupted frame tail preserves previous checkpoints");
// Exercise the live-frame compaction path without manufacturing 128 MiB of assets.
var scanCacheType = typeof(FolderAssetCatalog).GetNestedType("ScanCache", BindingFlags.NonPublic)!;
var openedCache = scanCacheType.GetMethod("Open")!.Invoke(null, new object[] { cacheRoot, cacheFixture, game, false, CancellationToken.None, string.Empty })!;
using ((IDisposable)openedCache)
{
    var packedStream = (FileStream)scanCacheType.GetField("stream", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(openedCache)!;
    packedStream.SetLength(129L * 1024 * 1024); // Model space occupied by obsolete checkpoints.
    scanCacheType.GetMethod("Compact")!.Invoke(openedCache, new object[] { Directory.GetFiles(cacheFixture), CancellationToken.None });
}
Check(new FileInfo(cacheFile).Length < 1024 * 1024, "Obsolete cache space is reclaimed");
using (var compacted = CachedCatalog()) Check(compacted.CachedFiles == 3 && compacted.Count == 3, "Compacted cache preserves all live checkpoints");
using (var locked = new FileStream(cacheFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
using (var fallback = CachedCatalog()) Check(fallback.CachedFiles == 0 && fallback.Count == 3, "Concurrent cache writer falls back safely");
var invalidRoot = Path.Combine(cacheRoot, "not-a-directory"); File.WriteAllText(invalidRoot, "blocked");
using (var fallback = new FolderAssetCatalog(game))
{
    fallback.Build(cacheFixture, false, CancellationToken.None, cacheDirectory: invalidRoot);
    Check(fallback.CachedFiles == 0 && fallback.Count == 3, "Unwritable cache falls back to original scan");
}
// Save a completed first file, then interrupt before file 2; resuming must skip it.
var resumeCache = Path.Combine(cacheRoot, "resume");
using (var stop = new CancellationTokenSource())
using (var partial = new FolderAssetCatalog(game))
{
    try
    {
        partial.Build(cacheFixture, false, stop.Token, new CatalogReporter(p => stop.Cancel()), resumeCache);
        throw new Exception("Expected canceled cached scan");
    }
    catch (OperationCanceledException) { }
}
using (var resumed = new FolderAssetCatalog(game))
{
    resumed.Build(cacheFixture, false, CancellationToken.None, cacheDirectory: resumeCache);
    Check(resumed.CachedFiles == 1 && resumed.ScannedFiles == 2 && resumed.Count == 3, "Canceled scan resumes from completed source checkpoints");
}
TypeFlags.SetType(ClassIDType.Material, false, false);
try { using var changedOptions = CachedCatalog(); Check(changedOptions.CachedFiles == 0, "Type parsing/export flags invalidate cache"); }
finally { TypeFlags.SetTypes(null); }
File.WriteAllBytes(Path.Combine(cacheFixture, "clip.uab"), MakeBundle("clip", serialized: MakeSerializedText(ClassIDType.AnimationClip, "FixtureClip")));
using (var extended = CachedCatalog()) Check(extended.ScannedFiles == 1 && extended.CachedFiles == 3, "New animation file added to cached folder");
using (var animationCache = CachedCatalog())
{
    Check(animationCache.CachedFiles == 4, "Animation metadata restored from cache");
    var candidateCount = (int)typeof(FolderAssetCatalog).GetField("animationCandidateCount", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(animationCache)!;
    Check(candidateCount == 1, "Cached AnimationClip rebuilds binding-search candidate index");
}
Check(NewTemps().Length == 0 && Directory.GetDirectories(testTemp, "AnimeStudio-catalog-*").Length == 0, "Cached scan releases active metadata and bundle streams");
Console.WriteLine("PASS: cold/warm metadata equivalence, CAB/lazy payload, change/add/delete, option/mapping invalidation, corruption/torn-tail recovery, locked/unwritable fallback and cancellation resume");
if (args.Length > 0 && args[0] == "cache-only") return;

// Seed metadata directly so the merge test covers hundreds of thousands of rows
// without generating or decoding hundreds of thousands of Unity bundles.
using (var catalog = new FolderAssetCatalog(game))
{
    const int sortCount = 270019; // More than 32 runs of 8192 keys: two merge passes.
    var append = typeof(FolderAssetCatalog).GetMethod("Append", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var expected = new List<CatalogAsset>(sortCount);
    var fixtureTypes = new[] { ClassIDType.Texture2D, ClassIDType.Animator, ClassIDType.Material };
    for (int i = 0; i < sortCount; i++)
    {
        var asset = new AssetEntry
        {
            Name = (i % 4) switch { 0 => "alpha", 1 => "ALPHA", 2 => "Zulu", _ => "beta" },
            Container = "container/" + (i % 17), Source = "source/" + (i % 23), SerializedFileName = "CAB",
            PathID = i == 0 ? long.MinValue : i == 1 ? long.MaxValue : i % 101 - 50,
            Type = fixtureTypes[i % fixtureTypes.Length], SerializedSize = (i % 11) * 100L, Offset = 0
        };
        append.Invoke(catalog, new object[] { asset });
        expected.Add(new CatalogAsset(asset.Name, asset.Container, asset.Source, asset.SerializedFileName,
            asset.PathID, asset.Type, asset.SerializedSize, asset.Offset, i));
    }
    foreach (var field in new[] { "writer", "indexWriter" })
        ((BinaryWriter)typeof(FolderAssetCatalog).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(catalog)!).Flush();
    typeof(FolderAssetCatalog).GetProperty(nameof(FolderAssetCatalog.Count))!.SetValue(catalog, sortCount);
    var catalogDirectory = (string)typeof(FolderAssetCatalog).GetField("directory", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(catalog)!;
    var sortWatch = Stopwatch.StartNew();
    catalog.Sort(CatalogSortColumn.PathID, false, CancellationToken.None);
    var numericOrder = expected.OrderBy(a => a.PathID).ThenBy(a => a.Index).Select(a => a.Index).ToArray();
    Check(Enumerable.Range(0, sortCount).All(i => catalog.Read(i).Index == numericOrder[i]),
        "Multi-pass numeric sort across all pages, signed Int64 extremes and stable ties");
    Check(catalog.Read(0).PathID == long.MinValue && catalog.Read(sortCount - 1).PathID == long.MaxValue,
        "PathID is compared numerically without overflow");
    var selectedIds = new[] { numericOrder[0], numericOrder[500], numericOrder[10001] };
    foreach (var id in selectedIds)
        Check(catalog.Read(id, filtered: false) == expected[id], "Sorted selection identities still read the original rows");
    var filesBeforeCancel = Directory.GetFiles(catalogDirectory).OrderBy(p => p).ToArray();
    using (var cancelSort = new CancellationTokenSource())
    {
        var stopWhenStarted = Task.Run(() =>
        {
            var timeout = Stopwatch.StartNew();
            while (Directory.GetFiles(catalogDirectory, "sort-*").Length == 0 && timeout.ElapsedMilliseconds < 5000)
                Thread.Sleep(1);
            cancelSort.Cancel();
        });
        try { catalog.Sort(CatalogSortColumn.Source, true, cancelSort.Token); throw new Exception("Expected mid-sort cancellation"); }
        catch (OperationCanceledException) { }
        stopWhenStarted.GetAwaiter().GetResult();
    }
    Check(Directory.GetFiles(catalogDirectory).OrderBy(p => p).SequenceEqual(filesBeforeCancel), "Canceled sort removes scratch files");
    Check(catalog.SortColumn == CatalogSortColumn.PathID && !catalog.SortDescending
        && catalog.Read(500).Index == numericOrder[500], "Canceled sort preserves previous order and header state");
    Console.WriteLine($"PASS: {sortCount:N0}-row external merge sort, cross-page identities, signed numeric bounds and in-flight cancellation ({sortWatch.Elapsed.TotalSeconds:F1}s)");

    // Keep a smaller filtered set for exhaustive per-column/direction comparisons.
    catalog.FilterTypes("source/2", null, CancellationToken.None);
    var subset = expected.Where(a => a.Source.Contains("source/2")).ToArray();
    Check(catalog.Read(0).Index == subset.OrderBy(a => a.PathID).ThenBy(a => a.Index).First().Index,
        "Filtering reapplies the active sort");
    foreach (var column in Enum.GetValues<CatalogSortColumn>())
    foreach (var descending in new[] { false, true })
    {
        catalog.Sort(column, descending, CancellationToken.None);
        IOrderedEnumerable<CatalogAsset> ordered;
        if (column is CatalogSortColumn.PathID or CatalogSortColumn.SerializedSize)
        {
            Func<CatalogAsset, long> key = column == CatalogSortColumn.PathID ? a => a.PathID : a => a.SerializedSize;
            ordered = descending ? subset.OrderByDescending(key) : subset.OrderBy(key);
        }
        else
        {
            Func<CatalogAsset, string> key = column switch
            {
                CatalogSortColumn.Name => a => a.Name, CatalogSortColumn.Container => a => a.Container,
                CatalogSortColumn.Type => a => a.Type.ToString(), _ => a => a.Source
            };
            ordered = descending ? subset.OrderByDescending(key, StringComparer.OrdinalIgnoreCase)
                : subset.OrderBy(key, StringComparer.OrdinalIgnoreCase);
        }
        var order = ordered.ThenBy(a => a.Index).Select(a => a.Index).ToArray();
        Check(catalog.Count == order.Length && Enumerable.Range(0, order.Length).All(i => catalog.Read(i).Index == order[i]),
            $"{column} {(descending ? "descending" : "ascending")}, all rows including page boundaries");
    }
    using (var canceled = new CancellationTokenSource())
    {
        canceled.Cancel();
        var before = catalog.Read(0);
        try { catalog.FilterTypes("source/1", null, canceled.Token); throw new Exception("Expected canceled sorted filter"); }
        catch (OperationCanceledException) { }
        Check(catalog.Count == subset.Length && catalog.Read(0) == before, "Canceled sorted filter preserves results");
    }
    catalog.FilterTypes("missing", null, CancellationToken.None);
    catalog.Sort(CatalogSortColumn.Name, true, CancellationToken.None);
    Check(catalog.Count == 0, "Sorting empty results");
    catalog.FilterTypes("source/2", null, CancellationToken.None);
    Check(catalog.Count == subset.Length && catalog.SortColumn == CatalogSortColumn.Name && catalog.SortDescending,
        "Sort survives empty results and subsequent filter changes");
}
Check(Directory.GetDirectories(testTemp, "AnimeStudio-catalog-*").Length == 0, "Sort views and scratch files removed on catalog disposal");
Console.WriteLine("PASS: all six columns/both directions, numeric sizes, type display names, case-insensitive stable ties, filtered/empty sorting and cleanup");

var animationRoot = new ImportedFrame { Name = "Model", LocalPosition = new Vector3(3, 0, 0), LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
var animationBone = new ImportedFrame { Name = "Bone", LocalPosition = new Vector3(1, 0, 0), LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
animationRoot.AddChild(animationBone);
var animationMesh = new ImportedMesh { Path = animationRoot.Path, VertexList = new()
{
    new ImportedVertex { Vertex = new Vector3(2, 0, 0), Normal = new Vector3(0, 1, 0), Weights = new[] { 1f }, BoneIndices = new[] { 0 } },
    new ImportedVertex { Vertex = new Vector3(2, 0, 0), Normal = new Vector3(0, 1, 0) }
// Serialized Unity matrix elements are read into the imported row-vector layout.
}, BoneList = new() { new ImportedBone { Path = animationBone.Path, Matrix = new Matrix4x4(new float[] {
    1, 0, 0, -1, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }) } } };
var animationScene = new TestImported { RootFrame = animationRoot, MeshList = new() { animationMesh } };
var player = new ModelAnimationPlayer(animationScene);
void Near(System.Numerics.Vector3 value, float x, float y, float z, string description)
    => Check(System.Numerics.Vector3.Distance(value, new(x, y, z)) < 0.0001f, description + ": " + value);
Near(player.Positions[0], 5, 0, 0, "Bind pose uses inverse bind and parent world transform");
Near(player.Positions[1], 5, 0, 0, "Rigid mesh follows its transform");
// Exercise the actual reader layout with both rotation and translation. A
// translation-only synthetic column-vector matrix masked the old transpose bug.
var rotatedRoot = new ImportedFrame { Name = "Rotated", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
var rotatedBone = new ImportedFrame { Name = "Bone", LocalPosition = new Vector3(1, 2, 0),
    LocalRotation = new Quaternion(0, 0, MathF.Sqrt(0.5f), MathF.Sqrt(0.5f)), LocalScale = Vector3.One };
rotatedRoot.AddChild(rotatedBone);
using (var bindBytes = new MemoryStream())
{
    using (var writer = new BinaryWriter(bindBytes, Encoding.UTF8, leaveOpen: true))
        foreach (var value in new float[] { 0, 1, 0, -2, -1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 1 }) writer.Write(value);
    bindBytes.Position = 0;
    using var reader = new EndianBinaryReader(bindBytes, EndianType.LittleEndian);
    var mesh = new ImportedMesh { Path = rotatedRoot.Path, VertexList = new() {
        new ImportedVertex { Vertex = new Vector3(2, 3, 0), Normal = new Vector3(0, 1, 0), Weights = new[] { 1f }, BoneIndices = new[] { 0 } } },
        BoneList = new() { new ImportedBone { Path = rotatedBone.Path, Matrix = reader.ReadMatrix() } } };
    var rotatedPlayer = new ModelAnimationPlayer(new TestImported { RootFrame = rotatedRoot, MeshList = new() { mesh } });
    Near(rotatedPlayer.Positions[0], 2, 3, 0, "Serialized rotated/translated inverse bind reconstructs source mesh");
    Near(rotatedPlayer.Normals[0], 0, 1, 0, "Serialized inverse bind restores source normals");
    var track = new ImportedAnimationKeyframedTrack { Path = rotatedBone.Path };
    track.Rotations.Add(new(0, Quaternion.Zero));
    rotatedPlayer.SetAnimation(new() { Name = "Unrotate", TrackList = new() { track } });
    Near(rotatedPlayer.Positions[0], 2, 1, 0, "Animated pose composes with serialized inverse bind in row-vector order");
}
var translatedTrack = new ImportedAnimationKeyframedTrack { Path = animationBone.Path };
translatedTrack.Translations.Add(new(2, new Vector3(5, 0, 0)));
translatedTrack.Translations.Add(new(0, new Vector3(1, 0, 0))); // Unsorted input.
var partialTrack = new ImportedAnimationKeyframedTrack { Path = "Other/Bone" };
partialTrack.Translations.Add(new(0, Vector3.Zero));
player.SetAnimation(new() { Name = "Translate", TrackList = new() { translatedTrack } });
Check(player.MatchedTracks == 1 && player.UnmatchedTracks == 0 && player.Duration == 2, "Clip binding compatibility and duration");
Check(!player.TrySetAnimation(new() { Name = "PartlyWrong", TrackList = new() { translatedTrack, partialTrack } }, out _)
    && player.ClipName == "Translate", "Partial skeleton matches are rejected without changing the current clip");
player.Sample(1);
Near(player.Positions[0], 7, 0, 0, "Animation interpolation and skin weights");
Near(player.Positions[1], 5, 0, 0, "Unanimated channel retains bind pose");
var positionsBefore = player.Positions;
var normalsBefore = player.Normals;
for (int i = 0; i < 100; i++) player.Sample(i / 100f);
Check(ReferenceEquals(positionsBefore, player.Positions) && ReferenceEquals(normalsBefore, player.Normals), "Playback reuses output arrays");
try { player.SetAnimation(new() { Name = "WrongSkeleton", TrackList = new() { partialTrack } }); throw new Exception("Expected incompatible animation"); }
catch (InvalidOperationException) { }
Check(player.ClipName == "Translate", "Incompatible clip preserves previous playable clip");
Check(!player.TrySetAnimation(new() { Name = "WrongSkeleton", TrackList = new() { partialTrack } }, out var mismatchReason)
    && mismatchReason.Contains("본 경로") && !mismatchReason.Contains("Humanoid") && player.ClipName == "Translate",
    "Wrong skeleton is an expected result and is not misclassified as Humanoid");
Check(!player.TrySetAnimation(new() { Name = "PropertiesOnly", TrackList = new(), PreviewUnsupportedReason = "재질 곡선만 있습니다." }, out var propertyReason)
    && propertyReason == "재질 곡선만 있습니다." && player.ClipName == "Translate", "No-transform clips retain their specific unsupported reason");
player.Sample(99); Near(player.Positions[0], 9, 0, 0, "Timeline clamps at clip end");
player.Sample(-1); Near(player.Positions[0], 5, 0, 0, "Timeline clamps at clip start");
var rotationTrack = new ImportedAnimationKeyframedTrack { Path = animationBone.Path };
rotationTrack.Rotations.Add(new(0, Quaternion.Zero));
rotationTrack.Rotations.Add(new(1, new Quaternion(0, 0, 1, 0)));
player.SetAnimation(new() { Name = "Rotate", TrackList = new() { rotationTrack } });
player.Sample(0.5f);
Near(player.Positions[0], 4, 1, 0, "Quaternion slerp and inverse bind convention");
Near(player.Normals[0], -1, 0, 0, "Skinned normals rotate with bones");
var eulerTrack = new ImportedAnimationKeyframedTrack { Path = animationBone.Path };
eulerTrack.EulerRotations.Add(new(3, new Vector3(0, 0, 90)));
player.SetAnimation(new() { Name = "EulerConstant", TrackList = new() { eulerTrack } });
Near(player.Positions[0], 4, 1, 0, "Constant Euler track with nonzero clip start");
animationRoot.LocalScale = new Vector3(2, 1, 1);
animationMesh.VertexList[1].Normal = new Vector3(1, 1, 0);
player.Sample(0);
Near(player.Normals[1], 1 / MathF.Sqrt(5), 2 / MathF.Sqrt(5), 0, "Inverse transpose normal under nonuniform parent scale");
animationRoot.LocalScale = Vector3.One;
var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
for (int i = 0; i < 1000; i++) player.Sample(i / 1000f);
Check(GC.GetAllocatedBytesForCurrentThread() - allocatedBefore < 1024, "No per-frame geometry/pose allocation");
animationRoot.AddChild(new ImportedFrame { Name = "Bone", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One });
var duplicatePlayer = new ModelAnimationPlayer(animationScene);
Check(duplicatePlayer.FrameCount == 3 && duplicatePlayer.DuplicatePaths == 1,
    "Duplicate sibling transform paths preserve the hierarchy and use first-match binding");
using (var catalog = new FolderAssetCatalog(game))
{
    catalog.Build(multiFixture, false, CancellationToken.None);
    catalog.FilterTypes("", new[] { ClassIDType.TextAsset }, CancellationToken.None,
        new[] { new CatalogAssetReference(catalog.Read(1).SerializedFileName.ToUpperInvariant(), 42) });
    Check(catalog.Count == 1 && catalog.Read(0).Index == 1, "Controller clip reference filters distinguish CAB and PathID");
    catalog.FilterTypes("", null, CancellationToken.None, Array.Empty<CatalogAssetReference>());
    Check(catalog.Count == 0, "Empty reference set matches no catalog entries");
}
Console.WriteLine("PASS: animation hierarchy/inverse bind skinning, interpolation/slerp, normals, clip compatibility, timeline clamping, allocation-free sampling and reference filtering");

var matchRoot = new ImportedFrame { Name = "HeroAlpha", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
var matchBone = new ImportedFrame { Name = "Spine", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
matchRoot.AddChild(matchBone);
var skeletonMatch = new AnimationSkeleton(matchRoot, "HeroAlpha");
Check(skeletonMatch.Matches(new(new[] { AnimationSkeleton.HashPath("Spine") }, Array.Empty<string>()), "Idle"), "Hashed bone paths match without a Controller");
Check(skeletonMatch.Matches(new(Array.Empty<uint>(), new[] { "Spine" }), "Run"), "Legacy relative paths match without a Controller");
Check(!skeletonMatch.Matches(new(new[] { AnimationSkeleton.HashPath("Door") }, Array.Empty<string>()), "Open"), "Unrelated skeleton excluded");
Check(!skeletonMatch.Matches(new(new[] { AnimationSkeleton.HashPath("Spine"), AnimationSkeleton.HashPath("OtherBone") }, Array.Empty<string>()), "Partial"), "All transform bindings must match");
Check(!skeletonMatch.Matches(new(new[] { 0u }, Array.Empty<string>()), "DoorOpen"), "Root-only unrelated clips excluded");
Check(skeletonMatch.Matches(new(new[] { 0u }, Array.Empty<string>()), "HeroAlpha_Idle"), "Root-only clip needs model identity");
Check(skeletonMatch.Matches(new(new[] { 0u }, Array.Empty<string>()), "Idle", linked: true), "Controller can disambiguate root-only clips");
Check(skeletonMatch.Matches(new(new[] { AnimationSkeleton.HashPath("HeroAlpha") }, Array.Empty<string>()), "Idle"), "Explicit model root hash is meaningful evidence");
Check(!skeletonMatch.Matches(new(Array.Empty<uint>(), Array.Empty<string>()), "HeroAlpha_Idle"), "Material/Humanoid-only/empty binding sets excluded");
var knownHashes = new Dictionary<uint, string> { [0] = "HeroAlpha" };
Check(!new AnimationSkeleton(matchRoot, "HeroAlpha", knownHashes).Matches(new(new[] { AnimationSkeleton.HashPath("Spine") }, Array.Empty<string>()), "Idle"), "Only hashes known by the model converter can match");
var genericRoot = new ImportedFrame { Name = "Root", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
Check(!new AnimationSkeleton(genericRoot, "Root").Matches(new(new[] { AnimationSkeleton.HashPath("Root") }, Array.Empty<string>()), "Root_DoorOpen"), "Generic root names cannot identify a model");
Check(!skeletonMatch.Matches(new(new[] { 0u }, Array.Empty<string>()), "Door_HeroAlpha_Open"), "An embedded name alone does not identify a root-only clip");
matchRoot.AddChild(new ImportedFrame { Name = "Spine", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One });
Check(!new AnimationSkeleton(matchRoot, "HeroAlpha").Matches(new(new[] { AnimationSkeleton.HashPath("Spine") }, Array.Empty<string>()), "Idle"), "Ambiguous duplicate bone paths excluded");
var partialRoot = new ImportedFrame { Name = "Rig", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
for (int i = 0; i < 20; i++)
    partialRoot.AddChild(new ImportedFrame { Name = "Bone" + i, LocalRotation = Quaternion.Zero, LocalScale = Vector3.One });
var partialSkeleton = new AnimationSkeleton(partialRoot, "Rig", allowMissingBindings: true);
var partialHashes = Enumerable.Range(0, 20).Select(i => AnimationSkeleton.HashPath("Rig/Bone" + i)).ToArray();
Check(partialSkeleton.Matches(new(partialHashes.Append(AnimationSkeleton.HashPath("Rig/MissingBone")).ToArray(), Array.Empty<string>()), "Idle"),
    "Small number of missing transform bindings tolerated for partial preview");
Check(!partialSkeleton.Matches(new(partialHashes.Concat(Enumerable.Range(0, 7)
    .Select(i => AnimationSkeleton.HashPath("Rig/Missing" + i))).ToArray(), Array.Empty<string>()), "Idle"),
    "Too many missing transform bindings rejected");
Check(!new AnimationSkeleton(partialRoot, "Rig").Matches(new(partialHashes
    .Append(AnimationSkeleton.HashPath("Rig/MissingBone")).ToArray(), Array.Empty<string>()), "Idle"), "Default strict clip matching remains unchanged");
var actorSkeleton = new AnimationSkeleton(partialRoot, "Hero_1234_low_rig", allowMissingBindings: true, matchActorIdentity: true);
var allBones = new AnimationClipBindings(partialHashes, Array.Empty<string>());
Check(actorSkeleton.Matches(allBones, "Idle", "assets/release/actor/1234_hero/animations/idle.anim"), "Same actor id clips match");
Check(!actorSkeleton.Matches(allBones, "Idle", "assets/release/actor/5678_other/animations/idle.anim"), "Different actor id clips are excluded");
Check(!actorSkeleton.Matches(allBones, "Idle", "assets/release/@artresource/actor/1234_other/animations/idle.anim"), "Same actor id with a different skin name is excluded");
Check(actorSkeleton.Matches(allBones, "Idle", "assets/release/@artresource/actor/1234_hero_lod1/animations/idle.anim"), "Same actor id with a matching skin name matches");
Check(actorSkeleton.Matches(allBones, "Idle", "assets/release/@artresource/actor/1234.anim"), "Actor id followed by a file extension still identifies the actor");
Check(!actorSkeleton.Matches(allBones, "upperLipA_L_tx", "assets/resources/facialanimation/actor/1234.asset"), "Body rigs do not receive facial pose clips");
var facialSkeleton = new AnimationSkeleton(partialRoot, "Hero_1234_low_facial_rig", allowMissingBindings: true, matchActorIdentity: true);
Check(facialSkeleton.Matches(allBones, "upperLipA_L_tx", "assets/resources/facialanimation/actor/1234.asset"), "Facial rigs accept their actor's facial animation clips");
Check(!facialSkeleton.Matches(allBones, "upperLipA_L_tx", "assets/resources/facialanimation/actor/5678.asset"), "Facial rigs reject other actors' facial animation clips");
Check(!actorSkeleton.Matches(allBones, "Idle", "assets/release/actor/0000_shared/animations/idle.anim"), "Shared 0000 clips are excluded from character rigs");
var sharedSkeleton = new AnimationSkeleton(partialRoot, "Base_0000_rig", allowMissingBindings: true, matchActorIdentity: true);
Check(sharedSkeleton.Matches(allBones, "Idle", "assets/release/actor/0000_shared/animations/idle.anim"), "0000 rigs keep shared clips");
Check(!actorSkeleton.Matches(allBones, "Idle", "assets/release/common/animations/idle.anim"), "Unidentified clips are excluded from character rigs");
Check(actorSkeleton.Matches(allBones, "Hero_1234_low_rig_idle", "assets/release/common/animations/idle.anim"), "Unidentified clips with model name identity still match");
Console.WriteLine("PASS: Controller-free strict bone matching, legacy/hash bindings, root-only safeguards, partial/empty/ambiguous exclusions");
var pgrRoot = new ImportedFrame { Name = "R3KalieninaMd010031", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One };
pgrRoot.AddChild(new ImportedFrame { Name = "Bip001", LocalRotation = Quaternion.Zero, LocalScale = Vector3.One });
var pgrSkeleton = new AnimationSkeleton(pgrRoot, pgrRoot.Name, requireIdentity: true);
var sharedBones = new AnimationClipBindings(new[] { AnimationSkeleton.HashPath("Bip001") }, Array.Empty<string>());
Check(!pgrSkeleton.Matches(sharedBones, "BoardAct1004", "assets/role/animation/r3biankamdcommon/boardact1004.anim"), "Identical PGR skeleton from another character is rejected");
Check(pgrSkeleton.Matches(sharedBones, "BoardAct1004", "assets/role/animation/r3kalieninamdcommon/boardact1004.anim"), "Same-character MdCommon clips remain compatible");
Check(!pgrSkeleton.Matches(sharedBones, "GenericIdle"), "Unowned generic PGR clip requires a Controller link");
Check(pgrSkeleton.Matches(sharedBones, "GenericIdle", linked: true), "Explicit Controller ownership supports differently named clips");
MaterialMorphChecks.Run(Check);

if (args.Length > 0)
{
    var files = Directory.GetFiles(args[0], "*.uab", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).Take(500).ToArray();
    UnityCNGame pgr = null;
    foreach (var key in UnityCNManager.GetDefaultKeys().Where(k => k[0].StartsWith("PGR")))
    {
        var candidate = new UnityCNGame(GameType.PGR_GLB_KR, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(candidate.Key);
        try
        {
            using var reader = new FileReader(files[0]);
            var probe = new BundleFile(reader, candidate, 0);
            foreach (var f in probe.fileList) f.stream.Dispose();
            pgr = candidate;
            Console.WriteLine("Detected PGR key: " + key[0]);
            break;
        }
        catch (Exception e) { Console.WriteLine(key[0] + ": " + e.Message.Split('\n')[0]); }
    }
    Check(pgr != null, "No built-in PGR key matched");
    if (args.Length > 1 && args[1] is "animation" or "animation-mismatch" or "animation-search" or "animation-pose" or "animation-materials")
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        pgr = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(pgr.Key);
        using var catalog = new FolderAssetCatalog(pgr);
        var watch = Stopwatch.StartNew();
        var cachePath = Path.GetFullPath("artifacts/memory-check/animation-catalog-cache");
        var dataField = (FileStream)typeof(FolderAssetCatalog).GetField("data", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(catalog)!;
        var indexField = (FileStream)typeof(FolderAssetCatalog).GetField("index", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(catalog)!;
        var cabField = (Dictionary<string, (string Source, long Offset)>)typeof(FolderAssetCatalog).GetField("cabs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(catalog)!;
        var jsonOptions = new System.Text.Json.JsonSerializerOptions { IncludeFields = true };
        if (File.Exists(Path.Combine(cachePath, "complete")) && File.ReadAllText(Path.Combine(cachePath, "folder")) == Path.GetFullPath(args[0]))
        {
            using (var input = File.OpenRead(Path.Combine(cachePath, "data"))) input.CopyTo(dataField);
            using (var input = File.OpenRead(Path.Combine(cachePath, "index"))) input.CopyTo(indexField);
            var count = int.Parse(File.ReadAllText(Path.Combine(cachePath, "complete")));
            typeof(FolderAssetCatalog).GetProperty(nameof(FolderAssetCatalog.TotalCount))!.SetValue(catalog, count);
            typeof(FolderAssetCatalog).GetProperty(nameof(FolderAssetCatalog.Count))!.SetValue(catalog, count);
            foreach (var pair in System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, (string Source, long Offset)>>(File.ReadAllText(Path.Combine(cachePath, "cabs")), jsonOptions)!)
                cabField.Add(pair.Key, pair.Value);
            Console.WriteLine($"ANIMATION INDEX restored test metadata cache: {count:N0} assets");
        }
        else
        {
            catalog.Build(args[0], false, CancellationToken.None, new CatalogReporter(p =>
            {
                if (p.CompletedFiles % 2000 == 1 || p.CompletedFiles == p.TotalFiles)
                    Console.WriteLine($"ANIMATION INDEX {p.CompletedFiles}/{p.TotalFiles} assets={p.Assets} seconds={watch.Elapsed.TotalSeconds:F1}");
            }));
            // Test-only snapshot lets converter iterations reuse the expensive scan.
            Directory.CreateDirectory(cachePath);
            dataField.Position = indexField.Position = 0;
            using (var output = File.Create(Path.Combine(cachePath, "data"))) dataField.CopyTo(output);
            using (var output = File.Create(Path.Combine(cachePath, "index"))) indexField.CopyTo(output);
            File.WriteAllText(Path.Combine(cachePath, "cabs"), System.Text.Json.JsonSerializer.Serialize(cabField, jsonOptions));
            File.WriteAllText(Path.Combine(cachePath, "folder"), Path.GetFullPath(args[0]));
            File.WriteAllText(Path.Combine(cachePath, "complete"), catalog.TotalCount.ToString());
        }
        catalog.Filter(args.Length > 2 ? args[2] : "", ClassIDType.Animator, CancellationToken.None);
        var animatorEntries = Enumerable.Range(0, Math.Min(32, catalog.Count)).Select(i => catalog.Read(i)).ToArray();
        foreach (var animatorEntry in animatorEntries)
        {
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ModelConverter model;
            var references = new List<CatalogAssetReference>();
            using (var session = new CatalogAssetSession(catalog))
            {
                var animator = (Animator)session.Load(animatorEntry);
                model = new ModelConverter(animator, new ModelConverter.Options { game = pgr, exportMaterials = false, convertTextures = false, previewMaterials = args[1] == "animation-materials",
                    materials = new(), uvs = Enumerable.Range(0, 8).ToDictionary(i => "UV" + i, i => (i == 0, 0)), texs = new() }, Array.Empty<AnimationClip>());
                if (animator.m_Controller.TryGet(out var runtime) && runtime is AnimatorController controller)
                    foreach (var pointer in controller.m_AnimationClips)
                    {
                        var cab = pointer.m_FileID == 0 ? controller.assetsFile.fileName
                            : controller.assetsFile.m_Externals[pointer.m_FileID - 1].fileName;
                        references.Add(new(cab, pointer.m_PathID));
                    }
                if (args[1] == "animation-materials")
                {
                    var maps = model.MaterialList.Select(m => m.Preview).SelectMany(m => new[] { m.Main, m.Normal, m.Mask, m.Emission, m.Pbr })
                        .Where(t => t != null).Select(t => t.Texture).Distinct().ToArray();
                    Check(model.MaterialList.Count > 0 && maps.Length > 0 && maps.All(t => t.Pixels?.Length == t.Width * t.Height * 4), "Real selected-model material textures decoded");
                    Check(maps.Sum(t => (long)t.Pixels.Length) <= 96L * 1024 * 1024, "Selected-model decoded texture budget");
                    Console.WriteLine($"PREVIEW MATERIALS count={model.MaterialList.Count} uniqueTextures={maps.Length} decodedBytes={maps.Sum(t=>(long)t.Pixels.Length)}");
                    Check(model.MaterialList.All(m=>m.Preview.OriginalShader!=null), "Real PGR materials extract the original color pass");
                    Check(model.MaterialList.All(m=>!m.Preview.OriginalShader.Source.Contains("_skinnedDualQuaternions")), "Original variants accept CPU animation/morph skinning without duplicate GPU skinning");
                    Check(model.MaterialList.Select(m=>m.Preview.OriginalShader).Distinct().Count()==5, "Six materials share the five original shader sources");
                    foreach(var texture in model.MaterialList.SelectMany(m=>m.Preview.SourceTextures).Select(p=>p.Value.Texture).Distinct())
                        Console.WriteLine($"ORIGINAL TEXTURE {texture.Name} srgb={texture.Srgb} bytes={texture.Pixels.Length}");
                    if (args.Contains("shader-dump")) foreach (var texture in maps)
                    {
                        Directory.CreateDirectory("artifacts/shader-inspection");
                        using var bitmap = ImageExtensions.CreateBitmapFromBgra(texture.Pixels, texture.Width, texture.Height);
                        using var output = File.Create("artifacts/shader-inspection/" + texture.Name + ".png");
                        bitmap.WriteToStream(output, ImageFormat.Png);
                    }
                    foreach (var m in model.MaterialList) Console.WriteLine($"PREVIEW SHADER {m.Name}: {m.Preview.ShaderName} -> {m.Preview.Profile}");
                    foreach (var mesh in model.MeshList)
                        Console.WriteLine($"PREVIEW UV {mesh.Path}: enabled={mesh.hasUV[0]} first={string.Join(',', mesh.VertexList[0].UV[0] ?? Array.Empty<float>())} material={mesh.SubmeshList[0].Material}");
                    foreach (var mat in session.Manager.assetsFileList.SelectMany(f => f.Objects).OfType<Material>().ToArray())
                    {
                        Console.WriteLine("MATERIAL " + mat.m_Name);
                        if (args.Contains("shader-dump") && mat.m_Name.EndsWith("Cloth") && mat.m_Shader.TryGet(out var shader))
                        {
                            foreach (var prop in shader.m_ParsedForm.m_PropInfo.m_Props)
                                Console.WriteLine($"SHADER PROP {prop.m_Name}: {prop.m_Description}");
                            Directory.CreateDirectory("artifacts/shader-inspection");
                            File.WriteAllText("artifacts/shader-inspection/cloth.shader.txt", shader.Convert());
                        }
                        foreach (var c in mat.m_SavedProperties.m_Colors) Console.WriteLine($" COLOR {c.Key}={c.Value.R},{c.Value.G},{c.Value.B},{c.Value.A}");
                        foreach (var f in mat.m_SavedProperties.m_Floats) Console.WriteLine($" FLOAT {f.Key}={f.Value}");
                        foreach (var t in mat.m_SavedProperties.m_TexEnvs)
                            if (t.Value.m_Texture.TryGet<Texture2D>(out var tex)) Console.WriteLine($" TEXTURE {t.Key}={tex.m_Name} {tex.m_Width}x{tex.m_Height} ST={t.Value.m_Scale.X},{t.Value.m_Scale.Y};{t.Value.m_Offset.X},{t.Value.m_Offset.Y}");
                    }
                    Console.WriteLine($"MORPHS {model.MorphList.Count} channels={model.MorphList.Sum(m=>m.Channels.Count)}");
                }
                foreach (var file in session.Manager.assetsFileList)
                    if (File.Exists(file.originalPath)) sources.Add(file.originalPath);
                model.DetachPreviewSources();
            }
            if (model.MeshList.Sum(m => m.VertexList.Count) == 0) continue;
            var sampler = new ModelAnimationPlayer(model);
            if (args[1] == "animation-materials")
            {
                Check(model.MaterialList.All(m=>m.Preview!=null), "Preview materials survive source detachment");
                var rest = sampler.Positions.ToArray(); var changed = false;
                for (int i=0; i<sampler.MorphChannels.Count; i++)
                {
                    sampler.ResetMorphWeights(); sampler.SetMorphWeight(i, 100); sampler.Sample(0);
                    changed |= rest.Where((v,j)=>System.Numerics.Vector3.Distance(v,sampler.Positions[j])>.00001f).Any();
                }
                Check(sampler.MorphChannels.Count > 0 && changed, "Real character morph targets change skinned vertices");
                catalog.Filter("boardact1004.anim", ClassIDType.AnimationClip, CancellationToken.None);
                var realClipEntry = Enumerable.Range(0, catalog.Count).Select(i=>catalog.Read(i)).First(e=>e.Container.Contains("r3kalieninamdcommon"));
                using (var clipSession = new CatalogAssetSession(catalog))
                {
                    var animation = model.ConvertPreviewAnimation((AnimationClip)clipSession.Load(realClipEntry));
                    sampler.ResetMorphWeights(); sampler.SetAnimation(animation); sampler.Sample(sampler.Duration / 2);
                    Console.WriteLine($"REAL ANIMATED MATERIAL MODEL clip={animation.Name} bones={sampler.MatchedTracks} morphCurves={sampler.MatchedMorphTracks}");
                    Check(sampler.MatchedTracks == 95 && sampler.UnmatchedTracks == 0, "Textured character still binds the original 95-track clip");
                    Check(sampler.MatchedMorphTracks == 9, "Real clip binds the nine facial morph curves");
                    var withoutMorphs = new ModelAnimationPlayer(model);
                    withoutMorphs.SetAnimation(new() { Name = "BonesOnly", TrackList = animation.TrackList.Select(t => new ImportedAnimationKeyframedTrack {
                        Path = t.Path, Translations = t.Translations, Rotations = t.Rotations, EulerRotations = t.EulerRotations, Scalings = t.Scalings }).ToList() });
                    var animatedMorphMotion = 0f;
                    for (int sample = 0; sample <= 16; sample++)
                    {
                        var time = sampler.Duration * sample / 16;
                        sampler.Sample(time); withoutMorphs.Sample(time);
                        for (int j = 0; j < sampler.Positions.Length; j++)
                            animatedMorphMotion = Math.Max(animatedMorphMotion, System.Numerics.Vector3.Distance(sampler.Positions[j], withoutMorphs.Positions[j]));
                    }
                    Check(animatedMorphMotion > .00001f, "Real facial curves deform vertices in addition to bone animation");
                    Console.WriteLine($"PASS: REAL ANIMATED MORPH maxDifferenceFromBonesOnly={animatedMorphMotion}");
                    foreach (var file in clipSession.Manager.assetsFileList)
                        if (File.Exists(file.originalPath)) sources.Add(file.originalPath);
                }
                sources.Add(realClipEntry.Source);
                var materialFixture = Path.GetFullPath("artifacts/animation-material-fixture/PGR_Data/StreamingAssets");
                Directory.CreateDirectory(materialFixture);
                foreach (var source in sources) File.Copy(source, Path.Combine(materialFixture, Path.GetFileName(source)), true);
                Console.WriteLine($"MATERIAL FIXTURE bundles={sources.Count}");
                Console.WriteLine($"PASS: REAL MATERIAL/MORPH model={animatorEntry.Name} materials={model.MaterialList.Count} morphChannels={sampler.MorphChannels.Count}");
                return;
            }
            if (args[1] == "animation-pose")
            {
                catalog.FilterTypes(args.Length > 3 ? args[3] : "BoardAct1004", new[] { ClassIDType.AnimationClip }, CancellationToken.None, references.Count > 0 ? references : null);
                Console.WriteLine($"POSE MODEL {animatorEntry.Name} container={animatorEntry.Container} meshes={model.MeshList.Count} frames={sampler.FrameCount} clips={catalog.Count}");
                foreach (var entry in Enumerable.Range(0, catalog.Count).Select(i => catalog.Read(i))
                    .Where(e => args.Length < 5 || e.Container.Contains(args[4], StringComparison.OrdinalIgnoreCase)).Take(8).ToArray())
                {
                    using var clipSession = new CatalogAssetSession(catalog);
                    var clip = (AnimationClip)clipSession.Load(entry);
                    var data = clip.m_MuscleClip?.m_Clip;
                    Console.WriteLine($"POSE CLIP {entry.Name} container={entry.Container} legacy={clip.m_Legacy} stream={data?.m_StreamedClip.curveCount} dense={data?.m_DenseClip.m_CurveCount} constant={data?.m_ConstantClip?.data.Length} acl={data?.m_ACLClip.CurveCount}");
                    var converted = model.ConvertPreviewAnimation(clip);
                    PoseDiagnostics.Run(model, converted);
                    foreach (var file in clipSession.Manager.assetsFileList)
                        if (File.Exists(file.originalPath)) sources.Add(file.originalPath);
                }
                sources.Add(animatorEntry.Source);
                var fixture = Path.GetFullPath("artifacts/animation-pose-fixture/PGR_Data/StreamingAssets");
                Directory.CreateDirectory(fixture);
                foreach (var source in sources) File.Copy(source, Path.Combine(fixture, Path.GetFileName(source)), true);
                return;
            }
            if (args[1] == "animation-search")
            {
                var skeleton = model.CreatePreviewSkeleton(animatorEntry.Name);
                var originalCount = catalog.Count;
                var originalFirst = catalog.Read(0);
                using (var cancel = new CancellationTokenSource())
                {
                    try
                    {
                        catalog.FindCompatibleAnimations(skeleton, null, cancel.Token, new AnimationReporter(p => { if (p.Completed > 0) cancel.Cancel(); }));
                        throw new Exception("Expected canceled binding scan");
                    }
                    catch (OperationCanceledException) { }
                    Check(catalog.Count == originalCount && catalog.Read(0) == originalFirst, "Canceled scan preserves the previous list");
                }
                var scanClock = Stopwatch.StartNew();
                var lastReport = 0L;
                var result = catalog.FindCompatibleAnimations(skeleton, null, CancellationToken.None, new AnimationReporter(p =>
                {
                    if (scanClock.ElapsedMilliseconds - lastReport > 5000 || p.Completed == p.Total)
                    {
                        lastReport = scanClock.ElapsedMilliseconds;
                        Console.WriteLine($"MATCH SCAN {p.Completed}/{p.Total} matches={p.Matches} cached={p.Cached} failed={p.Failed} privateMiB={Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0:F1}");
                    }
                }));
                Check(result.Matches > 0 && result.Failed == 0, "Real Controller-free search finds readable compatible clips");
                var entries = Enumerable.Range(0, catalog.Count).Select(i => catalog.Read(i)).ToArray();
                Check(animatorEntry.Name == "Gezi04" ? entries.Any(e => e.Name == "FxR3CibeizheAtk51Gezi04")
                    : entries.Any(e => e.Name == "BoardAct1004" && e.Container.Contains("r3kalieninamdcommon")), "Known matching real clip found without Controller references");
                Check(entries.All(e => !e.Name.Contains("1LCorridorB", StringComparison.OrdinalIgnoreCase)), "Scene-door clips excluded from real bird skeleton");
                foreach (var entry in entries)
                {
                    using var clipSession = new CatalogAssetSession(catalog);
                    var converted = model.ConvertPreviewAnimation((AnimationClip)clipSession.Load(entry));
                    Check(sampler.TrySetAnimation(converted, out var reason) && sampler.UnmatchedTracks == 0, "Every search result is fully playable: " + entry.Name + ": " + reason);
                }
                catalog.Sort(CatalogSortColumn.Name, true, CancellationToken.None);
                var cached = catalog.FindCompatibleAnimations(skeleton, null, CancellationToken.None);
                Check(cached.Matches == result.Matches && cached.Cached == cached.Inspected, "Second search uses the completed signature cache");
                catalog.FilterTypes("1LCorridorB", new[] { ClassIDType.AnimationClip }, CancellationToken.None, assetMask: cached.MatchingAssets);
                Check(catalog.Count == 0, "Text search cannot escape the compatible-clip filter");
                catalog.FilterTypes("", new[] { ClassIDType.AnimationClip }, CancellationToken.None, assetMask: cached.MatchingAssets);
                Check(catalog.Count == cached.Matches, "Compatible scope persists across search/reset/sort");
                Console.WriteLine($"PASS: REAL CONTROLLER-FREE SEARCH model={animatorEntry.Name} matches={result.Matches} inspected={result.Inspected} cachedSecond={cached.Cached} seconds={scanClock.Elapsed.TotalSeconds:F2}");
                catalog.Filter("E3SuperliboxMd010011P02", ClassIDType.Animator, CancellationToken.None);
                if (catalog.Count > 0)
                {
                    var weaponEntry = catalog.Read(0);
                    ModelConverter weapon;
                    using (var weaponSession = new CatalogAssetSession(catalog))
                    {
                        var weaponAnimator = (Animator)weaponSession.Load(weaponEntry);
                        Check(!weaponAnimator.m_Controller.TryGet(out _), "Original reported weapon has no Controller");
                        weapon = new ModelConverter(weaponAnimator, new ModelConverter.Options { game = pgr, exportMaterials = false, convertTextures = false,
                            materials = new(), uvs = Enumerable.Range(0, 8).ToDictionary(i => "UV" + i, i => (i == 0, 0)), texs = new() }, Array.Empty<AnimationClip>());
                        weapon.DetachPreviewSources();
                    }
                    var weaponResult = catalog.FindCompatibleAnimations(weapon.CreatePreviewSkeleton(weaponEntry.Name), null, CancellationToken.None);
                    Check(weaponResult.Cached == weaponResult.Inspected && weaponResult.Failed == 0, "Another skeleton reuses the binding cache");
                    var weaponPlayer = new ModelAnimationPlayer(weapon);
                    for (int i = 0; i < catalog.Count; i++)
                    {
                        var entry = catalog.Read(i);
                        Check(!entry.Name.Contains("1LCorridorB", StringComparison.OrdinalIgnoreCase), "Scene-door clip excluded from original weapon");
                        using var clipSession = new CatalogAssetSession(catalog);
                        var converted = weapon.ConvertPreviewAnimation((AnimationClip)clipSession.Load(entry));
                        Check(weaponPlayer.TrySetAnimation(converted, out var reason) && weaponPlayer.UnmatchedTracks == 0, "Weapon result is fully playable: " + entry.Name + ": " + reason);
                    }
                    Console.WriteLine($"PASS: ORIGINAL WEAPON NO CONTROLLER model={weaponEntry.Name} matches={weaponResult.Matches} cached={weaponResult.Cached}");
                }
                return;
            }
            if (args[1] == "animation-mismatch")
            {
                catalog.Filter("1LCorridorB_Open", ClassIDType.AnimationClip, CancellationToken.None);
                Check(catalog.Count > 0, "Real scene-door clip fixture exists");
                var clipEntry = catalog.Read(0);
                using var clipSession = new CatalogAssetSession(catalog);
                var clip = (AnimationClip)clipSession.Load(clipEntry);
                var converted = model.ConvertPreviewAnimation(clip);
                var pose = sampler.Positions.ToArray();
                Check(!sampler.TrySetAnimation(converted, out var reason), "Unrelated real weapon/scene-door clip is rejected without throwing");
                Check(reason.Contains("본 경로") && !reason.Contains("Humanoid"), "Real mismatched skeleton has an accurate diagnosis");
                Check(sampler.Positions.SequenceEqual(pose) && sampler.ClipName == null, "Rejected real clip preserves the model pose");
                Console.WriteLine($"PASS: REAL MISMATCH model={animatorEntry.Name} clip={clipEntry.Name} controllerRefs={references.Count} reason={reason}");
                return;
            }
            catalog.FilterTypes(references.Count > 0 ? "" : animatorEntry.Source, new[] { ClassIDType.AnimationClip }, CancellationToken.None,
                references.Count > 0 ? references : null);
            Console.WriteLine($"ANIMATION MODEL {animatorEntry.Name} container={animatorEntry.Container} meshes={model.MeshList.Count} bones={sampler.FrameCount} linked={references.Count} clips={catalog.Count}");
            var clipEntries = Enumerable.Range(0, Math.Min(50, catalog.Count)).Select(i => catalog.Read(i)).ToArray();
            foreach (var clipEntry in clipEntries)
            {
                try
                {
                    using var clipSession = new CatalogAssetSession(catalog);
                    var clip = (AnimationClip)clipSession.Load(clipEntry);
                    var converted = model.ConvertPreviewAnimation(clip);
                    sampler.SetAnimation(converted);
                    if (sampler.Duration <= 0) continue;
                    var initial = sampler.Positions.ToArray();
                    var maxDistance = 0f;
                    for (int sample = 1; sample <= 8; sample++)
                    {
                        sampler.Sample(sampler.Duration * sample / 8);
                        for (int i = 0; i < initial.Length; i++)
                        {
                            Check(float.IsFinite(sampler.Positions[i].X) && float.IsFinite(sampler.Positions[i].Y) && float.IsFinite(sampler.Positions[i].Z), "Finite real animated vertices");
                            maxDistance = Math.Max(maxDistance, System.Numerics.Vector3.Distance(initial[i], sampler.Positions[i]));
                        }
                    }
                    if (maxDistance < 1e-5f) continue;
                    foreach (var file in clipSession.Manager.assetsFileList)
                        if (File.Exists(file.originalPath)) sources.Add(file.originalPath);
                    sources.Add(animatorEntry.Source); sources.Add(clipEntry.Source);
                    var fixture = Path.GetFullPath("artifacts/animation-fixture/PGR_Data/StreamingAssets");
                    Directory.CreateDirectory(fixture);
                    foreach (var source in sources) File.Copy(source, Path.Combine(fixture, Path.GetFileName(source)), true);
                    File.WriteAllText(Path.GetFullPath("artifacts/animation-fixture/selection.txt"), $"Animator={animatorEntry.Name}\nAnimationClip={clipEntry.Name}\nAnimatorContainer={animatorEntry.Container}\nClipContainer={clipEntry.Container}\n");
                    Console.WriteLine($"PASS: REAL ANIMATION model={animatorEntry.Name} clip={clipEntry.Name} duration={sampler.Duration:F3} bound={sampler.MatchedTracks} unmatched={sampler.UnmatchedTracks} vertices={initial.Length} maxMotion={maxDistance:F4} fixtureBundles={sources.Count}");
                    return;
                }
                catch (Exception e) { Console.WriteLine($"ANIMATION CLIP {clipEntry.Name}: {e.Message}"); }
            }
        }
        throw new Exception("No moving Animator/AnimationClip pair found among the real fixtures.");
    }
    if (args.Length > 1 && args[1] == "catalog")
    {
        var key = UnityCNManager.GetDefaultKeys().First(k => k[0] == "PGR_CN_JP_TW");
        pgr = new UnityCNGame(GameType.PGR_CN_JP_TW, new UnityCN.Entry(key[1], key[2]));
        UnityCNManager.SetKey(pgr.Key);
        var watch = Stopwatch.StartNew();
        using var catalog = new FolderAssetCatalog(pgr);
        var peakPrivate = 0L;
        var reports = new CatalogReporter(p =>
        {
            var memory = Process.GetCurrentProcess().PrivateMemorySize64;
            peakPrivate = Math.Max(peakPrivate, memory);
            if (p.CompletedFiles % 500 == 1 || p.CompletedFiles == p.TotalFiles)
                Console.WriteLine($"CATALOG {p.CompletedFiles}/{p.TotalFiles} assets={p.Assets} failed={p.FailedFiles} privateMiB={memory / 1048576.0:F1} peakMiB={peakPrivate / 1048576.0:F1} seconds={watch.Elapsed.TotalSeconds:F1}");
        });
        catalog.Build(args[0], includeHidden: false, CancellationToken.None, reports);
        var originalCount = catalog.Count;
        Check(originalCount > 0, "Empty full folder catalog");
        var first = catalog.Read(0);
        var last = catalog.Read(catalog.Count - 1);
        Check(catalog.TryGetSource(first.SerializedFileName, out var source, out _) && source == first.Source, "CAB location index");
        catalog.Filter(first.Name, first.Type, CancellationToken.None);
        Check(catalog.Count > 0 && catalog.Read(0).Type == first.Type, "Catalog search/type filter");
        catalog.Filter("does-not-exist-" + Guid.NewGuid(), null, CancellationToken.None);
        Check(catalog.Count == 0, "Catalog empty filter");
        catalog.Filter("", null, CancellationToken.None);
        Check(catalog.Count == originalCount && catalog.Read(0) == first && catalog.Read(catalog.Count - 1) == last, "Catalog reset/random access");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { catalog.Filter("", null, canceled.Token); throw new Exception("Expected canceled filter"); }
        catch (OperationCanceledException) { }
        Check(catalog.Count == originalCount && catalog.Read(0) == first, "Canceled filter preserves view");
        foreach (var type in new[] { ClassIDType.Texture2D, ClassIDType.Mesh, ClassIDType.Animator, ClassIDType.AnimationClip, ClassIDType.Sprite, ClassIDType.TextAsset })
        {
            catalog.Filter("", type, CancellationToken.None);
            Check(catalog.Count > 0, "Missing PGR fixture type " + type);
            var entry = catalog.Read(0);
            using var session = new CatalogAssetSession(catalog);
            var obj = session.Load(entry);
            Check(obj.type == type && obj.m_PathID == entry.PathID, "Lazy selected object identity");
            if (obj is Texture2D texture)
            {
                var raw = texture.image_data.GetData();
                Check(raw.Length > 0, "Lazy texture resource bytes");
                using var image = texture.ConvertToImage(true);
                Check(image != null && image.Width == texture.m_Width, "Lazy texture decoded preview");
                using var png = texture.ConvertToStream(ImageFormat.Png, true);
                Check(png != null && png.Length > 0, "Lazy texture converted export");
            }
            if (obj is Mesh mesh) Check(mesh.m_Vertices.Length > 0, "Lazy mesh vertices");
            if (obj is Animator animator)
            {
                Check(animator.m_GameObject.TryGet(out var go) && go.m_Transform != null, "Lazy Animator hierarchy");
                var stack = new Stack<Transform>();
                stack.Push(go.m_Transform);
                var seen = new HashSet<long>();
                var meshes = 0;
                while (stack.Count > 0)
                {
                    var transform = stack.Pop();
                    if (!seen.Add(transform.m_PathID)) continue;
                    Check(transform.m_GameObject.TryGet(out var childGo), "Lazy hierarchy GameObject");
                    if (childGo.m_SkinnedMeshRenderer?.m_Mesh.TryGet(out var skinned) == true) meshes++;
                    if (childGo.m_MeshFilter?.m_Mesh.TryGet(out var filtered) == true) meshes++;
                    foreach (var ptr in transform.m_Children) if (ptr.TryGet(out var child)) stack.Push(child);
                }
                Console.WriteLine($"LAZY MODEL transforms={seen.Count} meshes={meshes}");
            }
            Console.WriteLine($"LAZY {type} name={entry.Name} parsedObjects={session.Manager.assetsFileList.Sum(f => f.Objects.Count)} descriptorObjects={session.Manager.assetsFileList.Sum(f => f.m_Objects.Count)} bundles={session.Manager.assetsFileList.Count}");
        }
        catalog.Filter("", null, CancellationToken.None);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Console.WriteLine($"CATALOG COMPLETE files={catalog.LoadedFiles} skipped={catalog.SkippedFiles} failed={catalog.FailedFiles} assets={catalog.TotalCount} managedMiB={GC.GetTotalMemory(false) / 1048576.0:F1} privateMiB={Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0:F1} peakPrivateMiB={peakPrivate / 1048576.0:F1} seconds={watch.Elapsed.TotalSeconds:F1}");
        Console.WriteLine($"FIRST {first.Name} {first.Type} {first.Source}");
        Console.WriteLine($"LAST {last.Name} {last.Type} {last.Source}");
        Check(catalog.FailedFiles == 0, "Catalog contains failed Unity bundles");
        return;
    }
    var budget = args.Length > 1 ? long.Parse(args[1]) : 256L * 1024 * 1024;
    var errors = new List<string>();
    Logger.Default = new TestLogger(errors);
    Logger.Flags = LoggerEvent.Error;
    var actual = new AssetsManager { Game = pgr, BundleMemoryBudget = budget };
    var timer = Stopwatch.StartNew();
    actual.LoadFiles(files, mergeSplitAssets: false);
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    Console.WriteLine($"PGR bundles={files.Length} loadedCABs={actual.assetsFileList.Count} objects={actual.assetsFileList.Sum(f => f.Objects.Count)} sourceMiB={files.Sum(p => new FileInfo(p).Length) / 1048576.0:F1} retainedBuffersMiB={(long)retainedField.GetValue(actual)! / 1048576.0:F1} managedMiB={GC.GetTotalMemory(false) / 1048576.0:F1} privateMiB={Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0:F1} tempFiles={NewTemps().Length} seconds={timer.Elapsed.TotalSeconds:F1} errors={errors.Count}");
    foreach (var err in errors.Take(3)) Console.WriteLine(err);
    // Verify lazy resource access after bundle and input readers have been disposed.
    var textures = actual.assetsFileList.SelectMany(f => f.Objects).OfType<Texture2D>().Where(t => t.image_data.Size > 0).Take(3).ToArray();
    foreach (var texture in textures) Check(texture.image_data.GetData().Length == texture.image_data.Size, "PGR texture lazy read");
    Console.WriteLine($"PGR lazy texture reads: {textures.Length}");
    actual.Clear();
    Check(NewTemps().Length == 0, "PGR Clear temp cleanup");
    Check(errors.Count == 0, "PGR load errors");
}
}
catch (Exception e)
{
    Console.Error.WriteLine(e);
    Environment.ExitCode = 1;
}

class TestLogger(List<string> errors) : ILogger
{
    public void Log(LoggerEvent loggerEvent, string message) { if (loggerEvent == LoggerEvent.Error) errors.Add(message); }
}

class CatalogReporter(Action<CatalogProgress> report) : IProgress<CatalogProgress>
{
    public void Report(CatalogProgress value) => report(value);
}

class AnimationReporter(Action<AnimationSearchProgress> report) : IProgress<AnimationSearchProgress>
{
    public void Report(AnimationSearchProgress value) => report(value);
}

class TestImported : IImported
{
    public ImportedFrame RootFrame { get; set; }
    public List<ImportedMesh> MeshList { get; set; } = new();
    public List<ImportedMaterial> MaterialList { get; } = new();
    public List<ImportedTexture> TextureList { get; } = new();
    public List<ImportedKeyframedAnimation> AnimationList { get; } = new();
    public List<ImportedMorph> MorphList { get; } = new();
}
