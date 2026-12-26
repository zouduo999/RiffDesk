[CmdletBinding()]
param([switch]$Test,[switch]$AudioTest)
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'src'
$vendor = Join-Path $PSScriptRoot 'vendor'
$out = Join-Path $PSScriptRoot 'build\RiffDesk'
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { throw 'Install Microsoft .NET Framework 4.8 on 64-bit Windows.' }
$speech = (Get-ChildItem "$env:windir\Microsoft.NET\assembly\GAC_MSIL\System.Speech" -Recurse -Filter System.Speech.dll | Select-Object -First 1).FullName
$refs = @('/nologo','/optimize+','/codepage:65001','/platform:x64',"/win32manifest:$source\app.manifest",
    "/reference:$speech",'/reference:System.Runtime.Serialization.dll','/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll','/reference:System.Xml.Linq.dll','/reference:System.IO.Compression.dll',
    '/reference:System.IO.Compression.FileSystem.dll','/reference:netstandard.dll',
    "/reference:$vendor\NAudio.Core.dll","/reference:$vendor\NAudio.WinMM.dll")
$files = @(Get-ChildItem -LiteralPath $source -File -Filter '*.cs' | ForEach-Object FullName)
New-Item -Type Directory -Force -Path $out | Out-Null
$icon = Join-Path $PSScriptRoot 'build\RiffDesk.ico'
& "$PSScriptRoot\scripts\make-icon.ps1" -OutputPath $icon
& $csc "/win32icon:$icon" /target:winexe "/out:$out\RiffDesk.exe" @refs @files
if ($LASTEXITCODE) { throw 'RiffDesk build failed.' }
Copy-Item -LiteralPath "$vendor\NAudio.Core.dll","$vendor\NAudio.WinMM.dll","$source\RiffDesk.exe.config" -Destination $out
Get-ChildItem -LiteralPath "$PSScriptRoot\engine" -Filter '*.py' -File | Copy-Item -Destination $out
foreach ($item in 'LICENSE','README.md','licenses','scripts','docs','Install-Audio.cmd') {
    $p = Join-Path $PSScriptRoot $item
    if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination $out -Recurse -Force }
}
Write-Host "Built $out\RiffDesk.exe"
if ($Test) {
    $checks = Join-Path $PSScriptRoot 'build\Checks.exe'
    & $csc /target:exe "/out:$checks" /main:RiffDesk.Checks @refs @files "$PSScriptRoot\tests\Checks.cs"
    if ($LASTEXITCODE) { throw 'Test build failed.' }
    foreach ($dll in 'NAudio.Core.dll','NAudio.WinMM.dll') {
        $to = Join-Path "$PSScriptRoot\build" $dll
        if (!(Test-Path -LiteralPath $to) -or (Get-FileHash -LiteralPath $to).Hash -ne (Get-FileHash -LiteralPath "$vendor\$dll").Hash) {
            Copy-Item -LiteralPath "$vendor\$dll" -Destination $to
        }
    }
    & $checks
    if ($LASTEXITCODE) { throw 'Checks failed.' }
}
if ($AudioTest) {
    $flow = Join-Path $out 'Workflow.exe'
    & $csc /target:exe "/out:$flow" /main:RiffDesk.Workflow @refs @files "$PSScriptRoot\tests\Workflow.cs"
    if ($LASTEXITCODE) { throw 'Audio workflow test build failed.' }
    & $flow
    if ($LASTEXITCODE) { throw 'Audio workflow check failed.' }
}
