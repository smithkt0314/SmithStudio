param([string]$Source = 'C:\P4\Tool\vgmstream')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$buildDir = Join-Path $repo 'artifacts\vgmstream-native'
$imports = Join-Path $buildDir 'imports'
New-Item -ItemType Directory -Path $imports -Force | Out-Null
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$visualStudio = & $vswhere -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1
$toolVersion = Get-ChildItem -LiteralPath (Join-Path $visualStudio 'VC\Tools\MSVC') -Directory | Sort-Object Name -Descending | Select-Object -First 1
$nativeTools = Join-Path $toolVersion.FullName 'bin\Hostx64\x64'
# The checkout includes DLLs but not import libraries. Generate them from those exact DLL exports.
$codecDlls = @{ 'libvorbis'='libvorbis.dll'; 'libmpg123-0'='libmpg123-0.dll'; 'avcodec'='avcodec-vgmstream-63.dll'; 'avformat'='avformat-vgmstream-63.dll'; 'avutil'='avutil-vgmstream-61.dll'; 'swresample'='swresample-vgmstream-7.dll'; 'libcelt-0061'='libcelt-0061.dll'; 'libcelt-0110'='libcelt-0110.dll'; 'libspeex-1'='libspeex-1.dll' }
foreach ($codec in $codecDlls.Keys) {
    $dll = Join-Path $Source ('ext_libs\dll-x64\' + $codecDlls[$codec])
    $exports = & (Join-Path $nativeTools 'dumpbin.exe') /nologo /exports $dll
    if ($LASTEXITCODE -ne 0) { throw "Cannot read codec exports: $codec" }
    $names = foreach ($line in $exports) { if ($line -match '^\s+\d+\s+[0-9a-fA-F]+\s+[0-9a-fA-F]+\s+(\S+)') { $Matches[1] } }
    $definition = Join-Path $imports "$codec.def"
    @("LIBRARY $($codecDlls[$codec])", 'EXPORTS', $names) | Set-Content -LiteralPath $definition -Encoding ascii
    & (Join-Path $nativeTools 'lib.exe') /nologo /machine:x64 "/def:$definition" "/out:$(Join-Path $imports "$codec.lib")"
    if ($LASTEXITCODE -ne 0) { throw "Cannot build codec import library: $codec" }
}
& cmake -S $PSScriptRoot -B $buildDir -G 'Visual Studio 17 2022' -A x64 "-DVGMSTREAM_SOURCE=$Source"
if ($LASTEXITCODE -ne 0) { throw 'vgmstream CMake configure failed' }
& cmake --build $buildDir --config Release --parallel 4
if ($LASTEXITCODE -ne 0) { throw 'vgmstream native build failed' }
$destination = Join-Path $repo 'AnimeStudio.Libraries\vgmstream'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $buildDir 'Release\AnimeStudio.Vgmstream.dll') -Destination $destination
Get-ChildItem -LiteralPath (Join-Path $Source 'ext_libs\dll-x64') -Filter '*.dll' | Copy-Item -Destination $destination
$licenses = Join-Path $destination 'licenses'
$keys = Join-Path $destination 'keys'
New-Item -ItemType Directory -Path $keys -Force | Out-Null
foreach ($name in @('hca_keys.h','adx_keys.h','ahx_keys.h','fsb_keys.h','bnsf_keys.h')) {
    Copy-Item -LiteralPath (Join-Path $Source "src\meta\$name") -Destination $keys
}
New-Item -ItemType Directory -Path $licenses -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $Source 'COPYING') -Destination (Join-Path $licenses 'vgmstream.COPYING')
Get-ChildItem -LiteralPath (Join-Path $Source 'ext_libs\licenses') -File | Copy-Item -Destination $licenses
$revision = & git -C $Source rev-parse HEAD
@("Source: $Source", 'Upstream: https://github.com/vgmstream/vgmstream', "Revision: $revision", 'Built from local sources; no upstream sources modified.', 'Native bridge source: AnimeStudio.Vgmstream/bridge.c', 'Codec DLLs are the upstream checkout bundled x64 dependencies. See licenses/.') | Set-Content -LiteralPath (Join-Path $destination 'UPSTREAM.txt') -Encoding utf8
