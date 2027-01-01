# PGR original shader checks

This console tool creates an invisible OpenGL 4.3 context. It does not launch or modify the game.

The `camera` mode runs without a GPU context and checks preservation of the original camera pose/FOV, movement direction, normalized diagonal speed, Shift acceleration, orbit radius, pitch limits, model framing and speed limits. It links the GUI's actual `PreviewCamera.cs`.

```powershell
dotnet build tests/AnimeStudio.ShaderProbe/AnimeStudio.ShaderProbe.csproj -c Release -o artifacts/OriginalRenderChecks -m:1
dotnet artifacts/OriginalRenderChecks/AnimeStudio.ShaderProbe.dll render
```

`render` loads the copied real model/clip fixture at `artifacts/animation-material-fixture/PGR_Data/StreamingAssets`. Create or refresh that fixture with the MemoryChecks `animation-materials R3KalieninaMd010031` mode against the user's installed PGR folder. The probe compiles and uses the exact `OriginalPreviewRenderer.cs` used by the GUI; shader sources are extracted from fixture bundles at runtime, not loaded from investigation dumps.

It checks all six materials, five shared original color programs, original material/texture bindings, CPU skinning with 95 bone tracks and nine morph curves, animated tangent validity, three nonempty distinct GPU-rendered frames, absence of GL errors and program reuse across playback. The PNGs are written to `artifacts/original-preview/frame-*.png`.

The lobby fixture is refreshed with MemoryChecks `<StreamingAssets> shader-inspect environment preview` (its inspection metadata cache must already exist). The render checks also cover the original Bloom/FXAA/LUT chain, animated shadows, identical-frame stability, the UiMain3d background, six static Cinemachine cameras, custom lightmaps/shadowmasks, original reflection cubemap and the floor receiver. GameObject export is disabled in the catalog to exercise the normal GUI configuration. `original-lobby-scene.png` shows the composed result.

Without `render`, the existing investigation mode compares original ES 300 and desktop GLSL 430 headers across the program dumps in `artifacts/pgr-original-shaders` (or a supplied directory). Expected ES portability failures are reported separately; any desktop-mode compile/link failure makes the tool exit unsuccessfully.
