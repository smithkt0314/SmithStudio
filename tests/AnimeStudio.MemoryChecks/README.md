# Memory regression checks

Run from the repository root with the .NET 9 SDK:

```powershell
dotnet run --project tests/AnimeStudio.MemoryChecks -c Release
```

The dependency-free console checks construct synthetic UnityFS bundles and verify
memory/disk byte equivalence, seek boundaries, independent node lifetimes, failure
cleanup, the retained-buffer budget, and cleanup on Clear. Failures exit with code 1
and are caught so they do not create Windows application error dialogs.

To scan a complete local PGR installation, verify disk searches and random reads,
then exercise lazy texture decode/export, mesh data, Animator hierarchy references,
animation, sprites and text assets:

```powershell
dotnet run --project tests/AnimeStudio.MemoryChecks -c Release -- '<path to PGR_Data/StreamingAssets>' catalog
```

This reads game files without modifying them. The catalog and decompressed bundle
files are temporary and removed on disposal. Progress includes process memory.
No game assets are included in the test project.

PGR publisher-header and regional-key checks against a local installation:

```powershell
dotnet run --project tests/AnimeStudio.MemoryChecks -c Release -- pgr-inspect '<path to PGR_Data/StreamingAssets>'
dotnet run --project tests/AnimeStudio.MemoryChecks -c Release -- pgr-bundle-check '<path to PGR_Data/StreamingAssets>'
```

These verify the `HARUINKUROGAME` 32-byte wrapper without copying bundle payloads,
encrypted-sample selection, existing regional keys, node byte equality, stream
lifetime, malformed headers, mixed encrypted/plain catalog loading, and cached lazy reopening.

Original ZZZ cutscene audio against a local installation (the second path is the
bundle containing `C025_EP010_Timeline` in that installation):

```powershell
dotnet run --project tests/AnimeStudio.MemoryChecks -c Release -- zzz-audio-check '<StreamingAssets>' '<timeline bundle.blk>'
```

This checks Korean track selection, original event start times, streamed and
BNK-contained voices, video-only reopening through existing folder metadata,
explicit partial-connection reporting, complete PCM duration, seeking, and cleanup.
The video-only case requires an existing folder checkpoint for this installation.
`zzz-audio-inspect '<StreamingAssets>'` audits every installed video with a cached
timeline; it reports complete, partial and unresolved connections separately.

Folder checkpoint regressions (synthetic bundles, no game install required):

```powershell
dotnet run --project tests/AnimeStudio.MemoryChecks -- cache-only
```

These verify metadata/CAB equivalence, lazy payload loading, incremental file changes,
configuration invalidation, damaged/incomplete checkpoints, compaction, concurrent or
unwritable cache fallback, clip candidate reconstruction and cancellation/resume.
To measure an actual PGR folder with no cache, first cache creation and a warm cache:

```powershell
dotnet run --project tests/AnimeStudio.MemoryChecks -- cache-benchmark '<path to PGR_Data/StreamingAssets>'
```

The benchmark compares every metadata row and resolved CAB location, loads a real mesh
from the warm catalog, and reports elapsed time, sampled private memory and total
managed allocations. Its cache is isolated under `artifacts/`; source files are read-only.

The synthetic checks also exercise browsing a partial catalog while its worker is
still scanning: committed row/CAB visibility, parser lease handoff to lazy preview,
stable filtered/sorted snapshots, row identity, scan resumption and preview after cancellation.
Persistent binding signatures can be checked against a real PGR fixture containing
`BoardAct1004`:

```powershell
dotnet run --project tests/AnimeStudio.MemoryChecks -- binding-cache-check '<fixture StreamingAssets>'
```

This copies only the clip's source bundle to a disposable artifacts folder and tests
reopening catalogs, cache hits with the source bundle exclusively locked, fresh
rejection of a different Animator, signature corruption/source timestamp invalidation,
shared decryption-key restoration and unwritable-cache fallback. The input fixture is unchanged.

For the existing real-PGR inspection cache, the `shader-inspect environment export-clips` mode finds compatible clips without changing the catalog view, writes a base FBX plus two separate clip FBXs, and verifies skipping existing files. Run the built apphost (with `AnimeStudio.FBXNative.dll` alongside it) for native FBX checks. `tests/check_separate_fbx.py` reimports the three files with Blender and verifies unit scale and isolated animation takes; `tests/check_fbx_units.py` checks root scale and character dimensions.

ZZZ Ellen integration regression (read-only game sources listed by a `CatalogAsset[]` JSON fixture):

```powershell
.\artifacts\ZzzAnimationChecks\AnimeStudio.MemoryChecks.exe zzz-animation-check artifacts\ellen-cache-rows.json
```

This checks both Ellen Animator variants, NapLodController separate meshes and face morphs,
Controller-free discovery, outfit/camera exclusions, source-attached export hash aliases,
and attack/idle/UI clips with fully bound transforms and morphs. It samples real skinned
vertices to reject static/invalid output, and checks recovery after a missing source.
The executable directory must contain the matching, rebuilt `AnimeStudio.ACL.ZZZV2.dll`
(sized-buffer ABI version 2). Rebuild the native `AnimeStudio.ACL.ZZZV2.vcxproj` in Release/x64
before building the managed projects after changing its ABI.
