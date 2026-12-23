param([switch]$Zip)
$ErrorActionPreference = 'Stop'
$app = Join-Path $PSScriptRoot 'dist\循环录屏'
$ffmpeg = (Get-Command ffmpeg.exe -CommandType Application | Select-Object -First 1).Source
$ffmpegRoot = Split-Path (Split-Path $ffmpeg)
$licenses = Join-Path $app 'licenses'
$project = Join-Path $PSScriptRoot 'src\LoopRecorder.csproj'

dotnet publish $project -c Release -r win-x64 --self-contained true -o $app -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
New-Item -ItemType Directory -Path $licenses -Force | Out-Null
Copy-Item -LiteralPath $ffmpeg -Destination (Join-Path $app 'ffmpeg.exe') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '使用说明.txt') -Destination $app -Force
Copy-Item -LiteralPath (Join-Path $ffmpegRoot 'LICENSE') -Destination (Join-Path $licenses 'FFmpeg-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $ffmpegRoot 'README.txt') -Destination (Join-Path $licenses 'FFmpeg-README.txt') -Force

$assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src\obj\project.assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json
function Find-RuntimePackage([string]$prefix) {
    $name = $assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like "$prefix/*" } | Select-Object -First 1
    if (-not $name) {
        $name = $assets.targets.'net8.0-windows7.0/win-x64'.PSObject.Properties.Name | Where-Object { $_ -like "$prefix/*" } | Select-Object -First 1
    }
    foreach ($root in $assets.packageFolders.PSObject.Properties.Name) {
        if ($name) {
            $path = Join-Path $root $name
            if (Test-Path -LiteralPath $path) { return $path }
        }
        $version = $assets.project.frameworks.'net8.0-windows7.0'.downloadDependencies | Where-Object { $_.name -eq $prefix } | Select-Object -First 1
        if ($version) {
            $folder = Join-Path $root ($prefix + '\' + $version.version.Trim('[]').Split(',')[0])
            if (Test-Path -LiteralPath $folder) { return $folder }
        }
    }
    throw "Runtime package not found: $prefix"
}
$core = Find-RuntimePackage 'Microsoft.NETCore.App.Runtime.win-x64'
$desktop = Find-RuntimePackage 'Microsoft.WindowsDesktop.App.Runtime.win-x64'
Copy-Item -LiteralPath (Join-Path $core 'LICENSE.TXT') -Destination (Join-Path $licenses 'DotNet-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $desktop 'LICENSE') -Destination (Join-Path $licenses 'WPF-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $core 'THIRD-PARTY-NOTICES.TXT') -Destination $licenses -Force
$mit = (Get-Content -LiteralPath (Join-Path $core 'LICENSE.TXT') -Raw -Encoding UTF8).Replace('.NET Foundation and Contributors','Mark Heath 2023')
@('NAudio.Core and NAudio.Wasapi 2.2.1','https://github.com/naudio/NAudio','',$mit) | Set-Content -LiteralPath (Join-Path $licenses 'NAudio-LICENSE.txt') -Encoding UTF8

if ($Zip) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = Join-Path $PSScriptRoot 'dist\循环录屏-win-x64.zip'
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive }
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $archive, [IO.Compression.CompressionLevel]::Fastest, $true, [Text.Encoding]::UTF8)
    Get-Item -LiteralPath $archive | Select-Object FullName, Length
}
