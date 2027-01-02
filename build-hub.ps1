param(
    [string]$FModelSource = 'C:\P4\Tool\FModel',
    [switch]$SkipUnityBuild
)
$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
& (Join-Path $repo 'AnimeStudio.Yuna.Native\build.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Yuna converter build failed' }
$output = Join-Path $repo 'dist\StudioHub'
$stage = Join-Path $repo 'AnimeStudio.Hub\obj\FModelSource'

function Copy-SourceTree([string]$source, [string]$destination) {
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    & robocopy $source $destination /E /XD bin obj .git .vs .idea /XF '*.user' /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Source copy failed: $source" }
}
function Replace-Once([string]$path, [string]$before, [string]$after) {
    $content = [IO.File]::ReadAllText($path)
    if ([regex]::Matches($content, [regex]::Escape($before)).Count -ne 1) {
        throw "FModel integration point changed: $path ($before)"
    }
    [IO.File]::WriteAllText($path, $content.Replace($before, $after))
}

if (-not (Test-Path -LiteralPath (Join-Path $FModelSource 'FModel\FModel.csproj'))) { throw 'FModel source not found.' }
foreach ($process in Get-Process -ErrorAction SilentlyContinue) {
    if ($process.Path -and $process.Path.StartsWith($output + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Close the running StudioHub and its workspaces before rebuilding.'
    }
}
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $output, $stage | Out-Null
# Keep the source checkout read-only. All integration edits and build intermediates live here.
foreach ($folder in 'FModel', 'CUE4Parse\CUE4Parse', 'CUE4Parse\CUE4Parse-Conversion', 'Snooper\Editor', 'Snooper\Snooper') {
    Copy-SourceTree (Join-Path $FModelSource $folder) (Join-Path $stage $folder)
}
foreach ($folder in '', 'CUE4Parse', 'Snooper') {
    $sourceDir = Join-Path $FModelSource $folder
    $targetDir = Join-Path $stage $folder
    foreach ($file in Get-ChildItem -LiteralPath $sourceDir -File | Where-Object { $_.Extension -in '.props', '.targets' -or $_.Name -in 'LICENSE', 'NOTICE', 'README.md' }) {
        Copy-Item -LiteralPath $file.FullName -Destination $targetDir -Force
    }
}
Get-ChildItem -LiteralPath (Join-Path $repo 'integration\FModel') -Filter '*.cs' -File |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $stage ('FModel\' + $_.Name)) -Force }
Copy-Item -LiteralPath (Join-Path $repo 'AnimeStudio\SpineInputSettings.cs') -Destination (Join-Path $stage 'FModel\SpineInputSettings.cs') -Force
$app = Join-Path $stage 'FModel\App.xaml.cs'
Replace-Once $app '        var createMe = false;' "        StudioBootstrap.Apply();`r`n        var createMe = false;"
Replace-Once $app '        SnooperViewModel.Instance.Dispose();' "        StudioVideoPreview.CloseAll();`r`n        SnooperViewModel.Instance.Dispose();"
$settings = Join-Path $stage 'FModel\Settings\UserSettings.cs'
$settingsText = [IO.File]::ReadAllText($settings)
if ([regex]::Matches($settingsText, 'public static readonly string FilePath = (.+);').Count -ne 2) { throw 'FModel settings integration point changed.' }
$settingsText = [regex]::Replace($settingsText, 'public static readonly string FilePath = (.+);', 'public static readonly string FilePath = StudioBootstrap.SettingsPath($1);')
[IO.File]::WriteAllText($settings, $settingsText)
$window = Join-Path $stage 'FModel\MainWindow.xaml.cs'
Replace-Once $window '        InitializeComponent();' "        InitializeComponent();`r`n        Loaded += (_, _) => StudioSpineInput.Attach(this);"
if ([IO.File]::ReadAllText($window).Contains('await _applicationView.UpdateProvider(true);')) {
    Replace-Once $window '        await _applicationView.UpdateProvider(true);' "        await _applicationView.UpdateProvider(true);`r`n        StudioBootstrap.ShowPackages();"
} else {
    # Newer FModel loads the provider through ReloadAes(), which replaced UpdateProvider(true).
    Replace-Once $window '        await _applicationView.ReloadAes();' "        await _applicationView.ReloadAes();`r`n        StudioBootstrap.ShowPackages();"
}
$tabs = Join-Path $stage 'FModel\ViewModels\TabControlViewModel.cs'
Replace-Once $tabs 'public class TabItem : ViewModel' 'public partial class TabItem : ViewModel'
Replace-Once $tabs '            _images.Clear();' "            CloseVideo();`r`n            _images.Clear();"
Replace-Once $tabs '        set => SetProperty(ref _selectedTab, value);' "        set { if (ReferenceEquals(_selectedTab, value)) return; _selectedTab?.VideoPreview?.Pause(); SetProperty(ref _selectedTab, value); }"
Replace-Once $tabs '            _tabItems.Remove(tabToDelete);' "            tabToDelete.CloseVideo(tabClosed: true);`r`n            _tabItems.Remove(tabToDelete);"
Replace-Once $tabs '                _tabItems.Remove(t);' "                t.CloseVideo(tabClosed: true);`r`n                _tabItems.Remove(t);"
Replace-Once $tabs '            _tabItems.Clear();' "            foreach (var item in _tabItems) item.CloseVideo(tabClosed: true);`r`n            _tabItems.Clear();"
$parser = Join-Path $stage 'FModel\ViewModels\CUE4ParseViewModel.cs'
Replace-Once $parser '        switch (entry.Extension)' @'
        if (updateUi && bulk == EBulkType.None && StudioSpineInput.TryOpen(entry, Provider, cancellationToken)) return;
        switch (entry.Extension)
'@
Replace-Once $parser '            case "uasset":' @'
            case "mp4":
            case "MP4":
            case "usm":
            case "USM":
            {
                if (updateUi && bulk == EBulkType.None)
                    TabControl.SelectedTab.OpenVideo(entry, Provider, cancellationToken);
                break;
            }
            case "uasset":
'@
$resources = Join-Path $stage 'FModel\Views\Resources\Resources.xaml'
$xaml = [IO.File]::ReadAllText($resources)
$anchor = '                    </Grid>' + "`r`n" + '                    <DataTemplate.Triggers>'
if (-not $xaml.Contains($anchor)) { $anchor = '                    </Grid>' + "`n" + '                    <DataTemplate.Triggers>' }
# Anchor the video overlay to this tab template, leaving image and text templates intact.
$gridEnd = $xaml.IndexOf($anchor, $xaml.IndexOf('x:Key="GameFilesTabControl"'))
if ($gridEnd -lt 0) { throw 'FModel content template integration point changed.' }
$videoXaml = @'
                        <ContentControl Grid.ColumnSpan="3" Grid.RowSpan="2" Panel.ZIndex="10"
                                        HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch"
                                        DataContext="{Binding SelectedItem, ElementName=TabControlName}"
                                        Content="{Binding VideoPreview}"
                                        Visibility="{Binding HasVideo, Converter={StaticResource BoolToVisibilityConverter}}" />
'@
$xaml = $xaml.Insert($gridEnd, $videoXaml + "`r`n")
[IO.File]::WriteAllText($resources, $xaml)
# Native decompression comes from the same local FModel build, not from another engine's DLLs.
$native = Get-ChildItem -LiteralPath (Join-Path $FModelSource 'CUE4Parse\CUE4Parse-Natives\bin') -Recurse -Filter CUE4Parse-Natives.dll |
    Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
if (-not $native) { throw 'Build CUE4Parse-Natives in FModel first; its matching native library is required.' }
$nativeOut = Join-Path $stage 'CUE4Parse\CUE4Parse-Natives\bin\Release'
New-Item -ItemType Directory -Force -Path $nativeOut | Out-Null
Copy-Item -LiteralPath $native.FullName -Destination $nativeOut -Force

Push-Location $repo
try {
    dotnet publish (Join-Path $stage 'FModel\FModel.csproj') -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -p:CUE4PARSE_SKIP_NATIVE=true -p:NuGetAudit=false -p:RestoreDisableParallel=true -m:1 -o (Join-Path $output 'Unreal') --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'FModel integrated build failed.' }
    # Share only the native audio decoder; Unity managed/native rendering stays isolated.
    Copy-SourceTree (Join-Path $repo 'AnimeStudio.Libraries\vgmstream') (Join-Path $output 'Unreal\vgmstream')
    $ffmpegOut = Join-Path $output 'Unreal\ffmpeg'
    New-Item -ItemType Directory -Force -Path $ffmpegOut | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $repo 'ThirdParty\FFmpeg\bin') -File |
        Where-Object { $_.Name -eq 'ffmpeg.exe' -or $_.Extension -eq '.dll' } |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $ffmpegOut -Force }
    foreach ($name in 'LICENSE.txt', 'COPYING.GPLv3', 'UPSTREAM.txt') {
        Copy-Item -LiteralPath (Join-Path $repo ('AnimeStudio.Libraries\media\' + $name)) -Destination $ffmpegOut -Force
    }
    @{ Protocol = 1; DynamicKeys = $true; Source = [IO.Path]::GetFullPath($FModelSource); Game = 'GAME_WutheringWaves' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'Unreal\studio-bridge.json') -Encoding utf8
    $licenses = Join-Path $output 'Unreal\Licenses'
    New-Item -ItemType Directory -Force -Path $licenses | Out-Null
    foreach ($entry in @{ FModel = ''; CUE4Parse = 'CUE4Parse'; Snooper = 'Snooper' }.GetEnumerator()) {
        foreach ($name in 'LICENSE', 'NOTICE') {
            $license = Join-Path (Join-Path $FModelSource $entry.Value) $name
            if (Test-Path -LiteralPath $license) { Copy-Item -LiteralPath $license -Destination (Join-Path $licenses ($entry.Key + '-' + $name + '.txt')) -Force }
        }
    }
    Get-ChildItem -LiteralPath (Join-Path $repo 'integration\FModel') -Filter '*.cs' -File |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $licenses -Force }
    Copy-Item -LiteralPath (Join-Path $repo 'AnimeStudio\SpineInputSettings.cs') -Destination $licenses -Force
    if (-not $SkipUnityBuild) {
        dotnet publish AnimeStudio.GUI -c Release -f net10.0-windows --self-contained false -p:NuGetAudit=false -p:RestoreDisableParallel=true -m:1 -o (Join-Path $output 'Unity') --nologo -v minimal
        if ($LASTEXITCODE -ne 0) { throw 'AnimeStudio build failed.' }
        $unityExe = Join-Path $output 'Unity\AnimeStudio.GUI.exe'
        $profileManifest = Join-Path $output 'Unity\game-profiles.json'
        $profileProcess = Start-Process -FilePath $unityExe -ArgumentList @('--write-game-profiles', ('"' + $profileManifest + '"')) -WindowStyle Hidden -Wait -PassThru
        if ($profileProcess.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $profileManifest)) { throw 'Unity game profile metadata export failed.' }
    } elseif (-not (Test-Path -LiteralPath (Join-Path $output 'Unity\AnimeStudio.GUI.exe'))) {
        Copy-Item -Path (Join-Path $repo 'dist\Layout-Only\*') -Destination (New-Item -ItemType Directory -Force -Path (Join-Path $output 'Unity')).FullName -Recurse -Force
    }
    dotnet publish AnimeStudio.Hub -c Release --self-contained false -p:RestoreDisableParallel=true -m:1 -o $output --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'Hub build failed.' }
    foreach ($oldName in 'AnimeStudio.Hub.exe', 'AnimeStudio.Hub.dll', 'AnimeStudio.Hub.deps.json', 'AnimeStudio.Hub.runtimeconfig.json') {
        $oldFile = Join-Path $output $oldName
        if (Test-Path -LiteralPath $oldFile) { Remove-Item -LiteralPath $oldFile -Force }
    }
    Copy-Item -LiteralPath (Join-Path $repo 'integration\README.md') -Destination (Join-Path $output 'README.md') -Force
    Write-Host "Ready: $output\SmithStudio.exe" -ForegroundColor Green
} finally { Pop-Location }
