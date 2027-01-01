$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$build = Join-Path $repo 'artifacts\yuna-native'
& cmake -S $PSScriptRoot -B $build -G 'Visual Studio 17 2022' -A x64
if ($LASTEXITCODE -ne 0) { throw 'Yuna converter configure failed' }
& cmake --build $build --config Release --parallel 2
if ($LASTEXITCODE -ne 0) { throw 'Yuna converter build failed' }
$destination = Join-Path $repo 'AnimeStudio.Yuna\native'
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item -LiteralPath (Join-Path $build 'Release\SmithStudio.YunaConvert.exe') -Destination $destination -Force
