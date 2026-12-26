[CmdletBinding()]
param([switch]$Lite, [switch]$Cuda, [switch]$Vst, [string]$Python)
$ErrorActionPreference = 'Stop'
$homeDir = Split-Path -Parent $PSScriptRoot
if (!(Test-Path -LiteralPath "$homeDir\RiffDesk.exe")) { $homeDir = Join-Path $homeDir 'build\RiffDesk' }
if (!(Test-Path -LiteralPath "$homeDir\RiffDesk.exe")) { throw 'Build RiffDesk first by running build.ps1.' }
$venv = Join-Path $homeDir '.venv'
$py = Join-Path $venv 'Scripts\python.exe'
if (!(Test-Path -LiteralPath $py)) {
    if (!$Python) {
        if (Get-Command py.exe -ErrorAction SilentlyContinue) {
            $Python = & py.exe -3.12 -c 'import sys; print(sys.executable)'
        }
        if (!$Python -and (Get-Command python.exe -ErrorAction SilentlyContinue)) {
            $Python = (Get-Command python.exe).Source
        }
    }
    if (!$Python) { throw 'Install 64-bit Python 3.12 from python.org, then run this installer again.' }
    & $Python -c "import sys, struct; assert sys.version_info[:2] == (3, 12) and struct.calcsize('P') == 8, 'Requires 64-bit Python 3.12.'"
    if ($LASTEXITCODE) { throw 'This installer requires 64-bit Python 3.12.' }
    & $Python -m venv $venv
    if ($LASTEXITCODE) { throw 'Cannot create the virtual environment. Extract RiffDesk to a writable folder.' }
}
function Invoke-RiffPython {
    & $py -B -X utf8 @args
    if ($LASTEXITCODE) { throw 'An installation step failed. Check the message above and retry.' }
}
$backend = if ($Cuda) { 'cu128' } else { 'cpu' }
$torch = 'torch==2.11.0+' + $backend
Invoke-RiffPython -m pip install --disable-pip-version-check --index-url "https://download.pytorch.org/whl/$backend" $torch
Invoke-RiffPython -m pip install --disable-pip-version-check -r "$PSScriptRoot\requirements.txt"
if ($Vst) { Invoke-RiffPython -m pip install --disable-pip-version-check 'pedalboard==0.9.26' }
Invoke-RiffPython -m pip check
$models = Join-Path $homeDir '扒谱组件'
if ($Lite) { Invoke-RiffPython "$PSScriptRoot\fetch_models.py" $models --lite }
else { Invoke-RiffPython "$PSScriptRoot\fetch_models.py" $models }
Invoke-RiffPython "$PSScriptRoot\check_audio.py" $homeDir
Write-Host '音频组件安装完成。可以离线打开 RiffDesk 进行分轨和扒谱。'
