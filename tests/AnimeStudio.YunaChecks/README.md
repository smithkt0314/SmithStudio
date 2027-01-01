# Yuna reader checks

Run from the repository root:

```powershell
dotnet run --project tests/AnimeStudio.YunaChecks -c Release -- 'E:\Game\Games\ChaosZeroNightmare'
```

Without an argument this uses synthetic plain and encrypted DataPack fixtures.
The suite covers split boundaries inside record headers, paths and payloads;
absolute XOR offsets; Unicode paths; original-byte export; existing-file handling;
preview size limits; cancellation; corrupt/changed checkpoint recovery; live source
changes; missing split pieces; traversal/reserved names; and loose-file precedence.

The optional installation argument is read-only. It verifies metadata loading,
real SCT decoding and PNG encoding, SCSP decompression, and an unchanged external
FMOD-bank header. Generated fixtures, small samples and caches stay under
`artifacts/YunaChecks`. No whole installation extraction occurs.

For the actual Hub workspace and existing Unity/Unreal regression checks:

```powershell
dotnet run --project tests/AnimeStudio.HubChecks -c Release -- 'E:\Game\Games\ChaosZeroNightmare'
```

This renders the Hub and Yuna workspace, validates empty startup, asynchronous
loading, single-click image preview, persistent multi-selection across searches,
and minimum window layout. Its windows are rendered offscreen.
