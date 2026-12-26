[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\build.ps1" -Test
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$bin = Join-Path $PSScriptRoot 'build\RiffDesk'
$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$file = Join-Path $dist 'RiffDesk-0.1.0-windows-x64.zip'
$temp = Join-Path $dist ([guid]::NewGuid().ToString('N') + '.tmp')
$files = [ordered]@{
    'RiffDesk.exe' = "$bin\RiffDesk.exe"
    'RiffDesk.exe.config' = "$PSScriptRoot\src\RiffDesk.exe.config"
    'NAudio.Core.dll' = "$PSScriptRoot\vendor\NAudio.Core.dll"
    'NAudio.WinMM.dll' = "$PSScriptRoot\vendor\NAudio.WinMM.dll"
}
$static = @('LICENSE','README.md','Install-Audio.cmd','docs/audio.md','docs/studio.png',
    'licenses/README.md','licenses/NAudio.txt','licenses/Demucs-LICENSE.txt','licenses/BasicPitch-LICENSE.txt',
    'scripts/install-audio.ps1','scripts/fetch_models.py','scripts/requirements.txt','scripts/check_audio.py')
foreach ($name in $static) { $files.Add($name, (Join-Path $PSScriptRoot $name)) }
foreach ($script in (Get-ChildItem -LiteralPath "$PSScriptRoot\engine" -Filter '*.py' -File | Sort-Object Name)) {
    $files.Add($script.Name, $script.FullName)
}
try {
    $archive = [IO.Compression.ZipFile]::Open($temp,[IO.Compression.ZipArchiveMode]::Create,[Text.Encoding]::UTF8)
    try {
        foreach ($name in $files.Keys) {
            $path = $files[$name]
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing file: $name" }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$path,"RiffDesk/$name") | Out-Null
        }
    }finally{ $archive.Dispose() }
    if ([IO.File]::Exists($file)) { [IO.File]::Replace($temp,$file,$null) } else { [IO.File]::Move($temp,$file) }
    Get-FileHash -LiteralPath $file -Algorithm SHA256 | Format-List Hash,Path
}finally{
    if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
}
