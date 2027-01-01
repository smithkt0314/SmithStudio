# vgmstream integration

The native bridge builds the public API of the user's local vgmstream checkout, without modifying that checkout. It forces PCM16 output, disables endless source looping, and exposes bounded reads, seeks, metadata and subsongs. FMOD remains the playback output; native PCM callbacks avoid whole-clip buffers. Export writes WAV/RF64 incrementally.

Build from the repository root in PowerShell with Visual Studio 2022 C++ Build Tools and CMake installed:

```powershell
./AnimeStudio.Vgmstream/build.ps1 -Source C:/P4/Tool/vgmstream
```

The script generates x64 import libraries from the checkout's bundled codec DLL exports, builds `bridge.c` plus vgmstream sources, and copies the decoder, codec DLLs, licenses and source revision into `AnimeStudio.Libraries/vgmstream/`. The Utility project copies that directory into application outputs. It enables Vorbis, MPEG, FFmpeg, G.722.1, G.719, ATRAC9, CELT and Speex support. No dependency downloads or source-tree writes are needed. `bridge.c` resets the decoder before seeks to handle the current public API's decode-end latch after EOF.

Upstream source: https://github.com/vgmstream/vgmstream

Wwise AKPK .pck files are indexed by AnimeStudio/WwisePackage.cs. Direct WEM
entries and embedded BNK DIDX/DATA entries become track descriptors. The native
as_vgm_open_slice API exposes a bounded view of the original file as a WEM
stream, so selecting a track does not copy or decode the whole package. Metadata
is inspected for the selected track; other rows initially show their media,
language and bank IDs. Banks containing only events and no embedded audio are
reported explicitly. A generic non-AKPK .pck remains outside this audio path.

Distribution includes the checkout's `COPYING`, bundled codec license texts and `UPSTREAM.txt`. The external codec DLLs are dynamically linked. Keep the entire `vgmstream/` directory with the executable.

Validation command (use the apphost so the existing FMOD loader resolves its directory correctly):

```powershell
./artifacts/VgmAudioChecks/AnimeStudio.MemoryChecks.exe audio-check <optional-game-audio-paths>
```
