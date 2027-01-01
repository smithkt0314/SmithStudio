param([string]$Source = 'C:\P4\Tool\CriCodecs')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$buildDir = Join-Path $repo 'artifacts\cricodecs-native'
# The installed MSVC supports C++23. Use the checkout's last pre-reflection
# revision (same recovery API) without altering the user's current sources.
$compat = Join-Path $buildDir 'source'
New-Item -ItemType Directory -Path $compat -Force | Out-Null
$revision = & git -C $Source rev-parse '8a352b6e13285f75d80ca3c07c5da5fe222acafe'
& git -C $Source archive --format=tar "--output=$(Join-Path $buildDir 'source.tar')" $revision CriCodecs/src
if ($LASTEXITCODE -ne 0) { throw 'Cannot stage compatible CriCodecs sources' }
& tar -xf (Join-Path $buildDir 'source.tar') -C $compat
if ($LASTEXITCODE -ne 0) { throw 'Cannot unpack CriCodecs sources' }
# MSVC 19.44 lacks immediate-function propagation through if consteval.
# Keep the same numeric implementation; relax only the staged helper qualifiers.
$numericPath = Join-Path $compat 'CriCodecs\src\utilities\numeric.hpp'
$numericSource = [System.IO.File]::ReadAllText($numericPath).Replace('consteval T', 'constexpr T')
[System.IO.File]::WriteAllText($numericPath, $numericSource)
# MSVC 19.44 has no C++23 flat_map/flat_set; preserve ordered lookup semantics
# in staged USM sources using the standard node-based containers.
foreach ($relative in @('usm\usm_container.hpp', 'usm\usm_reader.cpp')) {
    $compatPath = Join-Path $compat "CriCodecs\src\$relative"
    $compatSource = [System.IO.File]::ReadAllText($compatPath).Replace('<flat_map>', '<map>').Replace('std::flat_map', 'std::map').Replace('<flat_set>', '<set>').Replace('std::flat_set', 'std::set')
    [System.IO.File]::WriteAllText($compatPath, $compatSource)
}
$usmRecoveryPath = Join-Path $compat 'CriCodecs\src\usm\usm_key_recovery.cpp'
$usmRecoverySource = [System.IO.File]::ReadAllText($usmRecoveryPath).Replace('constexpr bool is_video_chunk', 'inline bool is_video_chunk')
[System.IO.File]::WriteAllText($usmRecoveryPath, $usmRecoverySource)
$wavPath = Join-Path $compat 'CriCodecs\src\wav\wav_container.cpp'
$wavSource = [System.IO.File]::ReadAllText($wavPath).Replace('constexpr int16_t float_to_pcm16', 'inline int16_t float_to_pcm16')
[System.IO.File]::WriteAllText($wavPath, $wavSource)
& cmake -S $PSScriptRoot -B $buildDir -G 'Visual Studio 17 2022' -A x64 "-DCRICODECS_SOURCE=$compat"
if ($LASTEXITCODE -ne 0) { throw 'CriCodecs configure failed' }
& cmake --build $buildDir --config Release --parallel 2
if ($LASTEXITCODE -ne 0) { throw 'CriCodecs native build failed' }
$destination = Join-Path $repo 'AnimeStudio.Libraries\cricodecs'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $buildDir 'Release\AnimeStudio.CriCodecs.dll') -Destination $destination
@("Source: $Source", "Revision: $revision", 'Upstream HCA and USM recovery/crypto/parser sources. Staged MSVC 19.44 compatibility edits: numeric helpers consteval T to constexpr T; USM flat_map/flat_set to ordered map/set; is_video_chunk and float_to_pcm16 constexpr to inline. Recovery/masking algorithms unchanged. Original checkout untouched. Bridge/build source: AnimeStudio.CriCodecs/.') | Set-Content -LiteralPath (Join-Path $destination 'UPSTREAM.txt') -Encoding utf8
