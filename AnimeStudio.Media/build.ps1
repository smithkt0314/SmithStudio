param([string]$FFmpegRoot = "$PSScriptRoot\..\ThirdParty\FFmpeg")
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$sdk = (Resolve-Path -LiteralPath $FFmpegRoot).Path
$buildDir = Join-Path $repo 'artifacts\video-native'
& cmake -S $PSScriptRoot -B $buildDir -G 'Visual Studio 17 2022' -A x64 "-DFFMPEG_ROOT=$sdk"
if ($LASTEXITCODE -ne 0) { throw 'Video CMake configure failed' }
& cmake --build $buildDir --config Release --parallel 2
if ($LASTEXITCODE -ne 0) { throw 'Video native build failed' }
$destination = Join-Path $repo 'AnimeStudio.Libraries\media'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
function Copy-ChangedMediaFile([string]$file) {
    $target = Join-Path $destination (Split-Path $file -Leaf)
    if (!(Test-Path -LiteralPath $target) -or (Get-FileHash -LiteralPath $file).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
        Copy-Item -LiteralPath $file -Destination $target
    }
}
Copy-ChangedMediaFile (Join-Path $buildDir 'Release\AnimeStudio.Video.dll')
foreach ($name in @('*.dll')) {
    Get-ChildItem -LiteralPath (Join-Path $sdk 'bin') -Filter $name | ForEach-Object { Copy-ChangedMediaFile $_.FullName }
}
Copy-ChangedMediaFile (Join-Path $sdk 'LICENSE.txt')
Copy-ChangedMediaFile (Join-Path $sdk 'bin\ffmpeg.exe')
