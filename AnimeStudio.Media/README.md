# Video preview backend

`AnimeStudio.Utility/UsmVideoSource.cs` follows the CRID chunk layout, padding rules,
and video/ADX masking in the local `C:/P4/Tool/CriCodecs` checkout:
`CriCodecs/src/usm/{usm_container.hpp,usm_reader.cpp,usm_crypto.cpp}` and CriStudio's
`src/main_window/preview_video.cpp`. Reference revision:
`6abffa88f8cc2f27290305a4f2a231adb3535ea0`. No upstream files are modified.

The adapter stages the first @SFV and @SFA compressed streams in a unique temporary
directory. Normal copy buffers are 64 KiB; keyed chunks have a 32 MiB limit.
VP8/VP9 IVF remains intact. H.264/MPEG elementary streams are timestamped by an
FFmpeg stream-copy remux on disk, following CriStudio's playback preparation.
Decoded video is never cached as a whole file. `video.c` has two decoding threads,
the codec's reference frames, and one aligned BGRA conversion buffer; its rows are
copied into one managed frame and the WinForms display bitmap. The aligned buffer
prevents swscale SIMD writes from overwriting the managed heap (verified by a
568-pixel-wide canary-buffer regression). Audio uses bounded vgmstream/FMOD callbacks.

Supports Play/Pause/Stop, looping, volume, and timestamp/keyframe based seeking.
Loose videos and Unity VideoClip/MovieTexture/recognized video TextAssets use the
same preview. Loose-file Convert/Raw export preserves the original container.
PGR profiles use the CRI key in vgmstream's `src/meta/hca_keys.h`; a 64-bit hex key
can be overridden per video. Other games require their correct key when encrypted.
Star Rail profiles (or paths under StarRail_Data) select a bundled per-file key
from media/keys/hkrpg_keys.json. Method-2 videos use AES-128-CTR with the nonce
from that file's VIDEO_HDRINFO and a per-chunk frame-time counter. AES video keys
and 64-bit audio/mask keys are handled separately. The snapshot's provenance is
recorded in media/keys/UPSTREAM.txt. This is an offline snapshot, not a guarantee
for future game versions or every video variant.
SFSH variants, alpha-plane composition and selection of secondary video/audio
streams are not implemented. Audio codecs unsupported by vgmstream leave video
playback available with an explicit audio-unavailable message.

The Unity preview timeline uses absolute click/drag seeking. Decoder operations
are serialized and stale seek requests are discarded; an exhausted audio channel
is recreated when seeking or replaying. MP4/AAC audio unsupported by vgmstream
falls back to an owned PCM WAV on disk through the bundled FFmpeg, with bounded
RAM and cancellation/cleanup. Matching same-directory audio sidecars connect
automatically. Connect audio accepts standalone audio and vgmstream-supported
banks, with a track selector and synchronized seek/pause/replay.
Auto-connect also remembers explicitly chosen loose-video audio paths and bank
track indices in the existing per-user settings directory. Both source files'
lengths and modification times must still match; changed PCK track indices are
never reused blindly. Forget link removes this metadata. Opening a workspace
does not open any remembered video or audio. The toolbar scrolls when required
and workspace header heights follow their actual controls rather than a fixed
pixel height, including larger fonts/DPI.
ZZZ USMs commonly contain video only. With the full StreamingAssets catalog open,
the preview reads the matching original Unity audio timeline, selects the installed
language (Korean preferred), and resolves its timed Wwise events through bank v135
HIRC, streamed PCK tables and BNK DIDX/DATA. One-second event trigger clips do not
truncate posted sounds. Required stems are decoded sequentially to owned temporary
files and mixed on disk, with event delays/volume and synchronized preview seeking.
Timeline lookup metadata is weakly cached per catalog; no asset payload is retained.
Without a timeline, an exact existing `Play_<video-name>` event can supply SFX/BGM,
with an explicit missing-voice-timeline note. Comic/page videos whose story commands
remain unresolved are identified as such. Saved manual links and embedded audio
take precedence. Game DSP plugins, dynamic game-state scheduling and unsupported
containers are not recreated; DSP omissions and unresolved audio are shown in the UI.

`tests/AnimeStudio.VideoPlaybackChecks` exercises the actual WinForms preview with
non-audible FMOD output: AAC PCM, absolute click/drag, rapid seek ordering, stopped
audio recovery, synchronized external audio, looping, real ZZZ IVF and cleanup.

Build from a shared FFmpeg SDK:

```powershell
./AnimeStudio.Media/build.ps1 -FFmpegRoot <unpacked-FFmpeg-SDK>
```

The packaged LGPL FFmpeg runtime is from BtbN/FFmpeg-Builds:
https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n9.0-latest-win64-lgpl-shared-9.0.zip
Actual version: `n9.0.2-39-g7adfbe40dc-20261030`.
Build scripts/source: https://github.com/BtbN/FFmpeg-Builds
FFmpeg source: https://github.com/FFmpeg/FFmpeg/commit/7adfbe40dc
The unmodified DLLs remain replaceable; their license is shipped in `media/`.

Verification: `AnimeStudio.MemoryChecks.exe video-check [--key <hex>] <files...>`.
Checks first/successive frames, timestamps, seek/replay, bounded memory, audio,
catalog classification, cancellation and temporary-file cleanup. `keys-check`
checks the five bundled upstream key tables and exact key values/source lines.

USM key recovery: AnimeStudio.CriCodecs wraps the upstream `usm::recover_key`
function. See AnimeStudio.CriCodecs/README.md for compiler compatibility details.
Preview candidates are decoded at three positions before being offered for
Apply key; rejected-data counters disqualify damaged candidates.
The native player uses AV_EF_CAREFUL rather than aborting on minor CRI H.264
metadata errors. Corrupt frames and invalid packets are bounded, never cached.
`AnimeStudio.MemoryChecks.exe usm-key-check <4a0c...usm>` verifies upstream
recovery, full 2,284-frame playback through EOF, opening frames, replay,
wrong-key rejection, cancellation and temporary-file cleanup for the reported file.

`AnimeStudio.MemoryChecks.exe sr-media-check <StarRail StreamingAssets>` checks
the reported CS_ChapLoop05_Act0190 video through EOF, a method-2 AES video with
seek, Wwise PCK range decoding, WAV export, and external-media map round trips.
