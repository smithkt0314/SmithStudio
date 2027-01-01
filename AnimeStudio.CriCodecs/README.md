# CriCodecs HCA / USM recovery bridge

`build.ps1` reads the local `C:\P4\Tool\CriCodecs` repository and builds a small
x64 native library for HCA and USM key recovery. No Python runtime is needed by the app.

The installed MSVC 19.44 cannot compile the current upstream C++26 reflection code.
The script stages revision `8a352b6e13285f75d80ca3c07c5da5fe222acafe`
(`635d596^`) into `artifacts/cricodecs-native/source`. In the staged
`utilities/numeric.hpp`, `consteval T` helper qualifiers become `constexpr T`.
Staged USM `flat_map`/`flat_set` containers become ordered `map`/`set`, and
`is_video_chunk`/`float_to_pcm16` helpers change from `constexpr` to `inline`.
These changes support MSVC 19.44; recovery, crypto and parsing algorithms are unchanged.
The user's original CriCodecs checkout is never modified.

HCA recovery uses two workers and a cooperative stop token. At most three sampled
compressed HCA streams are staged by the managed finder, then deleted when the
operation ends. Candidates are independently checked using vgmstream's decoder;
failed or inconclusive candidates cannot be applied to the selected track.

HCA type-56 uses a low-56-bit key; recovered values need not preserve an
unobservable original high byte. AWB subkeys are passed separately. Short or
silent audio can remain inconclusive. Applying a result affects only the selected
preview track and its `Export this track (WAV)` action, not the source game files.

USM recovery uses the same `usm::recover_key` function as the upstream CLI.
The source container is memory mapped, not demuxed into RAM. Candidates are
checked by FFmpeg decoding with corrupt-frame rejection at the beginning, middle and end, then the
first passing result is offered in the preview key box. The user presses
`Apply key` to reopen the preview. Statistical scores alone do not apply keys.
Validation staging is sequential and cleaned up after each candidate.

The upstream USM recovery function has no cooperative stop token. Switching
assets cancels result application and remaining validation; an active native
recovery call finishes in the background before releasing its mapped input.
Short clips may not provide enough evidence for recovery even when a known key works.
