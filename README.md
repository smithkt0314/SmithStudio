# SmithStudio

## Asset extraction tool for unity games !

![image](https://github.com/user-attachments/assets/fc1decdc-a589-43a2-b965-2d8151d0975f)

SmithStudio builds on AnimeStudio to open Unity bundles and lets you browse, preview and export what's inside: textures, meshes, animations, audio, shaders, text assets and more. It handles the encrypted bundles used by Genshin Impact, Star Rail and Zenless Zone Zero, all of their others upcoming titles. Also works on a long list of other encrypted games and works fine on regular Unity games too.

It comes as a GUI and a CLI, both in the same download. The GUI is what you want if you're just looking for assets, the CLI is there for scripting and batch exports.

## Local Unity / Unreal / Yuna Hub

Run `dist/StudioHub/SmithStudio.exe` to select the Unity workspace (SmithStudio)
or the Unreal workspace (FModel). Unity supports searching game profiles and selecting versions/regions before launch. The Hub starts without loading assets. For
Wuthering Waves, select the `Client` folder and `GAME_WutheringWaves` profile.
The Yuna workspace reads Chaos Zero Nightmare's split DataPack archives and loose
resources, supports searchable multi-file extraction, and previews SCT/SCT2 images
with PNG export. SCSP exports Spine 3.8 JSON with matching atlas and PNG pages; DB exports JSON.
SCSP previews use the official Spine 3.8 runtime with textures, animation/skin selection,
playback controls, seeking, zoom and pan. DB has a JSON preview. FMOD playback and SSRA
archives are not supported yet. Unsupported SCSP event timelines fail explicitly. Yuna loads package metadata only after clicking Open.
Build the local package with `./build-hub.ps1 -FModelSource C:\P4\Tool\FModel`.
See [integration/README.md](integration/README.md) for settings, build inputs and scope.

---

# How do I download this ?

- **[.NET 10 Build (Recommended - Latest)](https://nightly.link/Escartem/AnimeStudio/workflows/build/master/AnimeStudio-net10.zip)** ✨
- **[.NET 9 Build (Stable)](https://nightly.link/Escartem/AnimeStudio/workflows/build/master/AnimeStudio-net9.zip)**

Both builds are Windows x64 only and need the matching [.NET Desktop Runtime](https://dotnet.microsoft.com/download/dotnet) installed. Unzip anywhere and run `AnimeStudio.GUI.exe` or `AnimeStudio.CLI.exe`.

---

# How do I use this ?

Pick your game in the game selector first, then load a file or a folder. This matters because each game has its own decryption, loading with the wrong one selected will either fail or give you garbage. There are over 50 entries in that list, including separate ones for closed beta versions, so take the one that matches the build your files come from.

From there, load a file or a folder, browse the list, and export what you want. Assets can be filtered by type, by name or by container path, and previewed before exporting for most types.

**Options → Select game profile…** (`Ctrl+Shift+G`) searches all game profiles by name, with optional categories and a version/variant picker when needed. The dialog restores the active profile, shows a selection summary, and validates custom UnityCN keys before applying them. Confirming the current profile keeps the workspace open; changing profiles resets it. Options groups game settings, asset loading, preview/display, export, appearance and diagnostics in separate submenus. Unity version overrides and UnityCN key management live under **Game settings**; leave the version override empty for automatic detection.

All supported game parsers now use the same disk-backed catalog for **Open folder**, **Open files**, drag/drop, file lists, **Maps → Open Asset Map** and **CAB Map → Load**. Game-specific keys and formats still use the selected game parser. Asset Maps retain their supplied names, containers and bundle offsets; JSON, uncompressed MessagePack, LZ4 block-array and older LZ4 single-block maps import as a stream, with decompressed data staged on disk. **Relocate sources** repairs moved Map inputs and rejects ambiguous filenames. **Compare Asset Maps** retains the comparison tool; its selected load/export actions feed the common catalog too. Animator Library entries remember whether their original input was a folder, file set or Map. PGR lobby settings remain game-specific.

Game audio uses a native **vgmstream** decoder alongside FMOD. Open loose audio files or folders and filter **AudioClip**; Unity AudioClips and recognizable audio stored in TextAssets use the same player. The preview has Play/Pause/Stop, seek, loop, volume, stream information and a numbered **Track** selector for banks. vgmstream supplies bounded PCM blocks directly to FMOD's streaming callbacks. Compressed Unity resources are staged on disk with a bounded copy, rather than loading the whole decoded clip into RAM. **Export this track…** writes the previewed vgmstream track to WAV; **Export selected / matching → Convert** converts all streams of each selected bank when audio conversion is enabled in Export settings. **Raw** preserves the original file. WAV export streams to disk, supports RF64 sizes and removes canceled partial files. An ACB without embedded audio needs its corresponding AWB: open the AWB directly, or place it beside the ACB under the same basename. Encrypted/unsupported variants can still require companion files or keys. The decoder and codec DLLs live in the `vgmstream/` folder beside the executable. Native build instructions and source provenance are in [AnimeStudio.Vgmstream](AnimeStudio.Vgmstream/README.md).

The desktop workspace provides **Open folder**, **Open files** and **Animator Library** shortcuts, with coordinated light/dark surfaces and a separate preview canvas. Search/type filters, preview actions and exports occupy distinct toolbar rows; actions wrap to the available width. List spacing and startup bounds follow Windows DPI. Hover over a catalog row to read its full name and container. Spine playback groups scene/animation/skin fields above transport and the timeline. Model preview keeps playback visible and places material, morph and lobby controls under **Render settings**.

Folders opened with **Load folder** show a disk-backed folder list on the left and the preview on the right in the same window. It scans and releases one bundle at a time, displays pages of 500 assets with a 128-row cache, and searches the entire on-disk index. Click any column header to sort the entire matching result ascending; click again for descending (▲/▼). PathID and serialized bytes use numeric order; text and type names use case-insensitive alphabetical order. Sorting uses bounded batches and disk merges, preserves saved selections, and remains active when filters change. Select an entry with one click or the arrow keys to preview it. Selection changes have a 200 ms delay; rapid changes cancel the previous load and keep only the latest selection. Ctrl/Shift select multiple entries; Ctrl+A selects the current page. Selection persists across pages, searches and type filters; **Clear selection** removes all saved selections. The selection counter shows the total and the number on the current page. The type menu accepts multiple checked types (OR), including **Spine** to isolate MonoBehaviours named `SkeletonData`/`SkeletonDataAsset` (without parsing payloads or rebuilding the metadata cache); **Apply filters** applies them together with the search text. With no checked type, all types are included. Only the focused selected asset and the references it uses are parsed for preview. **Export selected** exports all saved selections, including rows hidden by the current filter, while **Export matching** processes the entire search result, both in bounded batches. Selection uses one bit per catalog entry rather than retaining parsed assets. The main Export menu also uses the folder's selection/filter. Previous preview resources are released, and the temporary catalog is removed when the folder is closed or reset. The PGR key is checked against an actual bundle automatically.

Folder metadata checkpoints persist in `%LOCALAPPDATA%/AnimeStudio/FolderCatalog-v1`. Reopening a folder reuses completed files whose size and modification time match; only new/changed files are decoded. Cancellation preserves completed checkpoints. Removed files disappear and row IDs are reassigned; preview/export references and clip candidate addresses are rebuilt. Game/key, display-all, type flags and container-name mappings partition incompatible caches. Each checkpoint has an integrity digest; damaged checkpoints are re-scanned. Cache locking/write failures fall back to normal indexing. Obsolete frames are compacted when a cache exceeds 128 MiB and half its contents are obsolete. Small active bundles use a bounded 32 MiB buffer instead of decompressed temporary files; larger bundles still use disk. Progress shows cached/scanned files. The first scan remains necessary. Closing a folder removes its active temporary index, while metadata checkpoints remain for reuse; deleting the cache directory while the app is closed forces a fresh scan.

During scanning, completed files are published atomically to the live list. Search, type filters, sorting, paging, saved selections and click previews are available before completion. Preview/search operations pause parsing at file boundaries to protect shared parser state, then scanning resumes. A filtered/sorted view is a stable snapshot of completed assets; press **Search** again to include newly scanned files. **Stop scan** preserves completed rows and checkpoints; the partial list remains usable. While a foreground operation runs, **Cancel** cancels that operation. Whole-list clip searches and exports become available after scanning stops/completes. References not yet indexed produce a retry message; original lobby/environment discovery is deferred until the catalog is complete. **Preview selected** explicitly opens an Animator model even if automatic model preview is off. The scanner stages only one file's metadata on disk, then streams committed rows into the main index without constructing a second array of asset objects.

To preview animation, select an **Animator**, then click **Show clips** to load its model and find compatible clips. If automatic model preview is enabled, selecting the Animator loads the model immediately. Controller references (including overrides) restrict the candidates to linked clips. Without a Controller, PGR candidates must belong to the model's character family (including that family's `MdCommon` clips), or identify the model directly. Reusing the same skeleton in another character is insufficient. Every transform and morph binding must also resolve uniquely; root-only clips require model identity or a Controller link. The same checks apply to manually opened clips, and partial bone matches are rejected. Material-only and Humanoid-only clips are excluded. An empty result stays empty. Search, sorting and pagination stay within these results; **All assets** restores the full folder list.

The catalog collects clip addresses during indexing. Compatibility scans reject unrelated PGR ownership before opening bundles and skip bulk curve arrays using the serialized type layout. Binding signatures persist across restarts in `FolderCatalog-v1/AnimationBindings-v1`, partitioned by game/key and reader version. Each clip is validated against source size/modification time, object size/offset and a SHA-256 integrity digest. Completed readable signatures are saved atomically; failed reads are retried and cache failures fall back to source parsing. Animator ownership, bone uniqueness and morph compatibility are re-evaluated for each model, rather than persisting a match verdict. Legacy or unknown layouts use the complete parser. Scan buffers are bounded to 32 MiB per active bundle; session address caches use at most 16 MiB. Progress and **Cancel** are available; cancellation preserves the previous list and completed cache entries. Clicking a compatible clip keeps the Animator model and plays it. The preview includes Play/Pause, Stop, Loop, speed (0.1–4×), and a seek bar. Bind poses, parent transforms, bone weights, quaternion rotation and animated normals are applied to the mesh. Only the selected clip's keyframes are expanded, and pose/vertex arrays and GPU buffers are reused. Incompatible manual selections keep the current model and show a compatibility message without an application error. Humanoid muscle retargeting and Animator state-machine blending remain unsupported.

Animator previews render each submesh with its material, UVs and texture tiling/offset. Textures are decoded once for the selected model and shared across materials. Textures are capped at 2,048 pixels per side with a 96 MiB decoded cache budget; CPU pixel copies are released after GPU upload. Switching models deletes the previous model's GPU textures and original programs; changing clips reuses them. Alpha testing, blend factors, depth writing and culling follow the supported material properties.

**Original shader** is the default display mode. For PGR XCharacter variants, it reads the bundled Unity PlayerSubPrograms, extracts the original GLES `Vertex` color pass, and compiles its original shader calculations with a desktop GLSL 4.3 header. The original `_GPU_DQS_DISABLE` variant accepts vertices, normals and tangents after CPU animation/morph skinning. Material defaults and saved values bind directly; texture sRGB flags are retained. **Original: N/M** reports which draws use an original program. **Materials** shows the actual source hash, selected keywords, bound textures, texture defaults and any extraction/compile errors. Unsupported shaders fall back to **Approx material**; **Unlit textures** and **Normals** are also available for comparison. OpenGL 4.3 support is required by this preview build.

**Lobby lighting** loads PGR's original UI global-illumination presets (default `UiMain3d01`), including light, ambient, skin, toon-shadow and rim colors. **Preview light** multiplies the selected preset's intensity. **Shadows** renders animated geometry to a reusable 2048px depth map and supplies it to the original camera-forward shadow receiver. **Game post FX** executes the original Bloom and Uber shader programs with `UiCharacterPostProcessSO` exposure, contrast, Bloom, FXAA and LUT settings. The linear HDR scene uses RGBA16F targets, capped at 2048px per side. **Materials** lists profile provenance and source hashes. Settings are read from the loaded game's catalog without changing its list filter.

**Lobby background** loads the original `UiMain3d` prefab, its active meshes, custom baked lightmaps and shadow masks. Supported XScene forward programs execute their original shader code; unsupported background passes use baked-lightmap materials. **Original camera** selects one of six serialized Cinemachine lens/transform presets. The selected lighting preset supplies its original environment cubemap, retaining all faces, RGBM alpha and reflection mip levels. **Floor** adds a shadow receiver, or a grid floor when the background is disabled. Character spawning is performed by game scripts rather than the prefab: **Actor XYZ (m)** exposes the preview placement explicitly. Runtime Cinemachine timelines, effects, planar reflection passes and GPU DQS are not simulated. The GLES path may also differ from PC DirectX, so the result is not an identical in-game capture.

Use **Register Animator** on selected folder entries to add references to the separate **Animators** window. Registrations persist across restarts without keeping parsed models in memory. A single click loads that Animator into the main preview; a closed source folder is indexed again automatically. Removing a registration only changes the saved list.

The library also accepts double-click, Enter and **Preview selected**, including retries on the already selected row. It waits for a running folder operation before loading, discards stale queued folder previews, and reports missing meshes rather than claiming success.

The preview camera supports Unreal-style navigation: hold **RMB** and move the mouse to look, **RMB + WASD** to fly, **Q/E** to descend/ascend, and **Shift** to accelerate. **RMB + wheel** adjusts movement speed; the wheel alone dollies. **Alt + LMB** (or the existing LMB drag) orbits the focus point, **MMB** pans, and **F** frames the model with focus in the viewport. Manual input starts from the current original camera pose and unchecks **Original camera**; check it again to restore a game preset. Movement changes the camera, not model/export scale, and changing animation clips preserves the manual view.

Converting an Animator with **Export selected**, **Export matching**, or **Export Animator + clips…** opens a compatible-clip checklist. It uses the same ownership and skeleton checks as preview without changing browser filters, sorting or selections. The base Animator is saved without animation; checked clips are saved individually under `Animations/`, each with the model, skeleton and morphs. Only one clip is decoded at a time. Existing files are skipped unless **Overwrite existing files** is checked. FBX **Scale (1 = meters)** defaults to 1: Unity meters are declared as 100 centimeters per FBX unit, so Blender imports a root scale of 1 without shrinking the model.

BlendShape animation curves are bound by mesh path and channel name and applied before skinning. Renderer default weights, sparse targets, multiple in-between frames, normal/tangent deltas and combined channels are supported; scratch arrays are reused. The **Morph** selector and weight control can override an individual channel by checking **Override**. **Reset morphs** clears all overrides and restores animated/default weights. Compatible morph-only clips can also appear in **Show clips**.

Spine **4.3.x** skeletons have a dedicated 2D preview using the official Spine C# runtime. In a PGR folder, search `spine` or a skeleton name, then click its `SkeletonData` MonoBehaviour (or its skeleton/atlas TextAsset). Unity pointers resolve its atlas and material `_MainTex` pages; ambiguous ownership is rejected. Select an animation or setup pose, choose a skin, play/pause/stop, seek, loop and change speed. Wheel zooms, LMB/MMB drag pans and **F** fits the skeleton. Weighted/deformed meshes, constraints, draw order, clipping and normal/additive/multiply/screen blending use the runtime's poses. Texture uploads release CPU pixels; changing assets deletes the previous GPU pages, and steady pose sampling reuses its geometry buffers. The **Scene** selector composes skeletons referenced by the same original prefab, using hierarchy, transforms, tint and renderer sort order. Different prefab instances remain separate choices, and **Single** isolates the selected skeleton. Skeleton/atlas data and GPU pages are shared between scene choices. Runtime UI layout, UI masks, custom game shaders and event audio are not executed. Versions other than 4.3.x show an explicit unsupported-version message. See [Spine's licensing conditions](ThirdParty/Spine43/LICENSE) before use or redistribution.

Select a Spine `SkeletonData` MonoBehaviour, its `_Atlas` MonoBehaviour, skeleton TextAsset or atlas TextAsset and use **Convert → Export selected** to export its original `.json`/`.skel`, referenced `.atlas` files and full-resolution PNG pages together in a per-asset folder. Skeleton bytes and PNG page pixels are preserved; preview scale and texture limits are not applied. Non-PNG/nested atlas page names are normalized to safe PNG paths, with only the corresponding atlas page headers updated. Files are staged before publishing the complete folder; cancellation or decoding failure removes that staged export, and existing folders follow the normal duplicate/skip setting. `spine-export.json` records source version, Unity scale and atlas/page references. This is runtime data, not a `.spine` editor project: use the matching Spine Editor version, unpack the atlas images, **Import Data**, set the images directory and save a project. See the [official import guide](https://esotericsoftware.com/blog/Importing-skeleton-data). Raw/Dump/JSON export modes retain their existing Unity data behavior. Export preserves source data without the preview's 4.3.x posing restriction; actual export/reimport validation used PGR 4.3.23 JSON.

For big dumps there's the Asset Browser, it builds a map of everything in a game install so you can search it without loading the whole thing every time. Maps can be saved as message pack or json, relocated to a different install folder, and two of them can be loaded side by side to see what changed between versions.

The CLI takes the same options as flags, with an input and an output path :

```
AnimeStudio.CLI.exe <input> <output> --game GI --types Texture2D,Sprite --export_type convert
```

Useful flags are `--game`, `--types`, `--names` and `--containers` for filtering, `--group_assets` for the output folder layout, `--map_op` and `--map_type` for building asset maps, and `--silent` to keep it quiet. Run it without arguments for the full list.

The [official wiki](https://github.com/Escartem/AnimeStudio/wiki) goes into detail on all of this. If something isn't covered there, look at the [original tutorial by Modder4869](https://gist.github.com/Modder4869/0f5371f8879607eb95b8e63badca227e) or the [original readme](https://github.com/RazTools/Studio/blob/main/README.md). Otherwise [join the discord](https://discord.gg/fzRdtVh) and ask there !

---

# Building

You need Visual Studio 2022 with the C++ desktop workload and the .NET 9 and 10 SDKs.

`build.ps1` builds the GUI and the CLI for both frameworks and packages them into `dist`. That's the same script the CI runs, so if it works there it works locally. For day to day work `dotnet build AnimeStudio.GUI` is enough, the packaging step is only needed for a release.

The native libraries are not built by that script, they sit prebuilt in `AnimeStudio.Libraries` and only need rebuilding when you touch their sources. Each one is its own project in the solution and outputs straight into that folder :

| Project | Output | What it does |
| --- | --- | --- |
| `AnimeStudio.Ooz` | `AnimeStudio.Ooz.dll` | Kraken / Mermaid / Leviathan decompression |
| `AnimeStudio.FBXNative` | `AnimeStudio.FBXNative.dll` | FBX export, needs the Autodesk FBX SDK at exactly version 2020.3.7 installed |
| `AnimeStudio.HLSLDecompiler` | `AnimeStudio.HLSLDecompiler.dll` | Shader decompilation |
| `AnimeStudio.ACL.DB` / `.ZZZ` / `.SR` | `AnimeStudio.ACL.*.dll` | Animation decompression, one per ACL version |

They are all x64 only and excluded from the solution build, build them by hand when needed.

Contributions are welcome, whether it's a new game, a fix for an existing one or anything else. Open a PR and it'll get looked at.

---

# Contributors ✨

Thanks goes to these wonderful people :

<!-- ALL-CONTRIBUTORS-LIST:START - Do not remove or modify this section -->
<!-- prettier-ignore-start -->
<!-- markdownlint-disable -->
<table>
  <tbody>
    <tr>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/hrothgar234567"><img src="https://avatars.githubusercontent.com/u/215089974?v=4?s=100" width="100px;" alt="hrothgar234567"/><br /><sub><b>hrothgar234567</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=hrothgar234567" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/pulls?q=is%3Apr+reviewed-by%3Ahrothgar234567" title="Reviewed Pull Requests">👀</a> <a href="#ideas-hrothgar234567" title="Ideas, Planning, & Feedback">🤔</a> <a href="#question-hrothgar234567" title="Answering Questions">💬</a> <a href="#platform-hrothgar234567" title="Packaging/porting to new platform">📦</a> <a href="#security-hrothgar234567" title="Security">🛡️</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://soundcloud.com/eleiyas/"><img src="https://avatars.githubusercontent.com/u/16349939?v=4?s=100" width="100px;" alt="Elliot Bastiani"/><br /><sub><b>Elliot Bastiani</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Eleiyas" title="Code">💻</a> <a href="#ideas-Eleiyas" title="Ideas, Planning, & Feedback">🤔</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/yarik0chka"><img src="https://avatars.githubusercontent.com/u/64433879?v=4?s=100" width="100px;" alt="yarik0chka"/><br /><sub><b>yarik0chka</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=yarik0chka" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Ayarik0chka" title="Bug reports">🐛</a> <a href="#question-yarik0chka" title="Answering Questions">💬</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://www.youtube.com/c/Manashiku"><img src="https://avatars.githubusercontent.com/u/46613923?v=4?s=100" width="100px;" alt="manashiku"/><br /><sub><b>manashiku</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Manashiku" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AManashiku" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Razmoth"><img src="https://avatars.githubusercontent.com/u/32140579?v=4?s=100" width="100px;" alt="Razmoth"/><br /><sub><b>Razmoth</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Razmoth" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3ARazmoth" title="Bug reports">🐛</a> <a href="#ideas-Razmoth" title="Ideas, Planning, & Feedback">🤔</a> <a href="#research-Razmoth" title="Research">🔬</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Dimbreath"><img src="https://avatars.githubusercontent.com/u/1474840?v=4?s=100" width="100px;" alt="Dimbreath"/><br /><sub><b>Dimbreath</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3ADimbreath" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/LukeFZ"><img src="https://avatars.githubusercontent.com/u/17146677?v=4?s=100" width="100px;" alt="Luke"/><br /><sub><b>Luke</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3ALukeFZ" title="Bug reports">🐛</a> <a href="#security-LukeFZ" title="Security">🛡️</a></td>
    </tr>
    <tr>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/aelurum"><img src="https://avatars.githubusercontent.com/u/6244109?v=4?s=100" width="100px;" alt="VaDiM"/><br /><sub><b>VaDiM</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=aelurum" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://festivity.moe/"><img src="https://avatars.githubusercontent.com/u/77230051?v=4?s=100" width="100px;" alt="festivity"/><br /><sub><b>festivity</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=festivities" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/MiemieMethod"><img src="https://avatars.githubusercontent.com/u/40489495?v=4?s=100" width="100px;" alt="方法放寒假"/><br /><sub><b>方法放寒假</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=MiemieMethod" title="Code">💻</a> <a href="#platform-MiemieMethod" title="Packaging/porting to new platform">📦</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/jokelbaf"><img src="https://avatars.githubusercontent.com/u/60827680?v=4?s=100" width="100px;" alt="JokelBaf"/><br /><sub><b>JokelBaf</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=jokelbaf" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/formagGinoo"><img src="https://avatars.githubusercontent.com/u/67542068?v=4?s=100" width="100px;" alt="formagGino"/><br /><sub><b>formagGino</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=formagGinoo" title="Code">💻</a> <a href="#platform-formagGinoo" title="Packaging/porting to new platform">📦</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/hashblen"><img src="https://avatars.githubusercontent.com/u/62646051?v=4?s=100" width="100px;" alt="Hashblen"/><br /><sub><b>Hashblen</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Ahashblen" title="Bug reports">🐛</a> <a href="https://github.com/Escartem/AnimeStudio/commits?author=hashblen" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Sieluna"><img src="https://avatars.githubusercontent.com/u/88884784?v=4?s=100" width="100px;" alt="Sieluna"/><br /><sub><b>Sieluna</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Sieluna" title="Code">💻</a> <a href="#infra-Sieluna" title="Infrastructure (Hosting, Build-Tools, etc)">🚇</a></td>
    </tr>
    <tr>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/1004452714"><img src="https://avatars.githubusercontent.com/u/28773469?v=4?s=100" width="100px;" alt="DarkFlameMaster"/><br /><sub><b>DarkFlameMaster</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3A1004452714" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/SherkeyXD"><img src="https://avatars.githubusercontent.com/u/57581480?v=4?s=100" width="100px;" alt="SherkeyXD"/><br /><sub><b>SherkeyXD</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=SherkeyXD" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3ASherkeyXD" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/djpadbit"><img src="https://avatars.githubusercontent.com/u/9431263?v=4?s=100" width="100px;" alt="djpadbit"/><br /><sub><b>djpadbit</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=djpadbit" title="Code">💻</a> <a href="#platform-djpadbit" title="Packaging/porting to new platform">📦</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/tserj"><img src="https://avatars.githubusercontent.com/u/17748861?v=4?s=100" width="100px;" alt="tserj"/><br /><sub><b>tserj</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Atserj" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="http://momokko.moe"><img src="https://avatars.githubusercontent.com/u/78632509?v=4?s=100" width="100px;" alt="綾瀬桃桃"/><br /><sub><b>綾瀬桃桃</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AMomoko-Ayase" title="Bug reports">🐛</a> <a href="https://github.com/Escartem/AnimeStudio/commits?author=Momoko-Ayase" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/bbdd2729"><img src="https://avatars.githubusercontent.com/u/179790579?v=4?s=100" width="100px;" alt="bbdd"/><br /><sub><b>bbdd</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=bbdd2729" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/ihzgniqgnem"><img src="https://avatars.githubusercontent.com/u/161725897?v=4?s=100" width="100px;" alt="ihzgniqgnem"/><br /><sub><b>ihzgniqgnem</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Aihzgniqgnem" title="Bug reports">🐛</a> <a href="https://github.com/Escartem/AnimeStudio/commits?author=ihzgniqgnem" title="Code">💻</a></td>
    </tr>
    <tr>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Koko-boya"><img src="https://avatars.githubusercontent.com/u/53186299?v=4?s=100" width="100px;" alt="Koks"/><br /><sub><b>Koks</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=Koko-boya" title="Code">💻</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/xiaoding521234"><img src="https://avatars.githubusercontent.com/u/167662303?v=4?s=100" width="100px;" alt="xiaoding521234"/><br /><sub><b>xiaoding521234</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/commits?author=xiaoding521234" title="Code">💻</a> <a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3Axiaoding521234" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Melioli"><img src="https://avatars.githubusercontent.com/u/31974197?v=4?s=100" width="100px;" alt="Meliodas"/><br /><sub><b>Meliodas</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AMelioli" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/YinCQL"><img src="https://avatars.githubusercontent.com/u/71113782?v=4?s=100" width="100px;" alt="YinCQL"/><br /><sub><b>YinCQL</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AYinCQL" title="Bug reports">🐛</a></td>
      <td align="center" valign="top" width="14.28%"><a href="https://github.com/Hellyon"><img src="https://avatars.githubusercontent.com/u/33961650?v=4?s=100" width="100px;" alt="Ilyace Benjelloun"/><br /><sub><b>Ilyace Benjelloun</b></sub></a><br /><a href="https://github.com/Escartem/AnimeStudio/issues?q=author%3AHellyon" title="Bug reports">🐛</a></td>
    </tr>
  </tbody>
</table>

<!-- markdownlint-restore -->
<!-- prettier-ignore-end -->

<!-- ALL-CONTRIBUTORS-LIST:END -->

Contributions of any kind welcome!

---

# Credits

Anime Studio is a fork of [Studio](https://github.com/RazTools/Studio) by Razmoth, itself a fork of [AssetStudio](https://github.com/Perfare/AssetStudio) by Perfare. After Razmoth's repo was discontinued things started breaking as games evolved, and several forks appeared fixing different bits without ever merging back into each other. This one aims at being the place where those fixes live together. Most of what's here started in those two projects.

The native side is built on other people's work :

- [ooz](https://github.com/powzix/ooz) by powzix, through [zao's fork](https://github.com/zao/ooz) - Kraken decompression
- [FBX SDK](https://aps.autodesk.com/developer/overview/fbx-sdk) by Autodesk, wrapper based on Perfare's and hozuki's - FBX export
- [3Dmigoto](https://github.com/bo3b/3Dmigoto) and [HLSLcc](https://github.com/Unity-Technologies/HLSLcc) by Unity - shader decompilation
- [ACL](https://github.com/nfrechette/acl) and [RTM](https://github.com/nfrechette/rtm) by Nicholas Frechette, wrappers by Razmoth - animation decompression
- [FMOD Engine](https://www.fmod.com/) by Firelight Technologies - audio preview and export

FMOD is used under Firelight's free license for non commercial use, and the FBX SDK under Autodesk's terms. The official Spine C# runtime is distributed under the [Spine Runtimes License](ThirdParty/Spine43/LICENSE), with its source revision recorded in [UPSTREAM.txt](ThirdParty/Spine43/UPSTREAM.txt). Its integration/use and redistribution requirements include the Spine Editor licensing terms; it is not MIT. See each other dependency's license for details.

Media previews now list all subsongs with names/durations and retain only the selected audio decoder. Video previews support loose files and Unity VideoClip/MovieTexture/TextAsset data, including CRID USM decryption/demux based on CriCodecs. Controls include playback, pause/stop, looping, volume and seeking. See AnimeStudio.Media/README.md for supported paths, build and limitations.
Options → vgmstream key library… provides a searchable snapshot of the five upstream HCA/ADX/AHX/FSB/BNSF key tables, including exact declarations, source lines, hexadecimal/decimal values and copy actions. PGR/퍼니싱 aliases are supported. HCA keys can be applied explicitly to the open USM preview; their suitability for a particular USM must be checked.

HCA audio previews provide Find HCA key…: known keys are checked by the actual
vgmstream HCA decoder, followed by optional CriCodecs recovery and independent
candidate validation across up to three sampled tracks. AWB subkeys, inconclusive
results and decoder scores are displayed. Application is scoped to the selected
preview track and its WAV export. See AnimeStudio.CriCodecs/README.md.
The main workspace now includes a resizable bottom log pane with auto-scroll,
clear/copy and collapse controls. Managed output and native FFmpeg/vgmstream logs
are routed into a bounded queue and bounded visible text buffer.

The video preview includes Recover key… using CriCodecs USM recover-key.
Candidates are tested at the start, middle and end; any rejected/corrupt data
observed during validation disqualifies that candidate. A passing key is offered
for explicit Apply key. Short clips can remain inconclusive.
CRI H.264 metadata no longer triggers unconditional AV_EF_EXPLODE aborts. The
native decoder handles nonfatal metadata with AV_EF_CAREFUL, rejects corrupt
frames, and bounds recovery to 16 consecutive errors / 64 packets without output.
Video errors include the asset name and active key in the docked log.

Maps → Audio file extensions… configures additional loose-audio extensions for
folder scans and asset-map builds. Supported formats are included automatically;
custom extensions classify files but do not add codecs. Existing maps must be
rebuilt to include previously omitted files. Loose audio/video map entries use
the reserved bundle offset -2; the map field layout is unchanged.

Star Rail Wwise AKPK .pck packages list direct WEM and embedded bank tracks in
the audio preview, decode only the chosen track and export WAV incrementally.
Star Rail USM previews select bundled filename-specific mask/AES keys, with
per-file nonce handling for AES videos. Key data provenance and validation
commands are documented in AnimeStudio.Media/README.md and media/keys/UPSTREAM.txt.

ZZZ 2019.4 Avatar files contain both layouts, with and without an aligned optional
root-motion boolean. The parser validates the full bone-path table and human
description before accepting a layout, checking counts, strings and object bounds.
Catalog Animator previews use their catalog's dependency resolver before the
global CAB map. Regression commands:
`AnimeStudio.MemoryChecks.exe avatar-check <1928571458.blk> <2882844004.blk> <1261120134.blk>`
checks YiXuan/Norma/Summer Cat, both boolean values and malformed table counts;
`avatar-dependency-check <1261120134.blk> <2882844004.blk>` checks external and local
Norma Avatar resolution without a global map, then converts the preview geometry.
