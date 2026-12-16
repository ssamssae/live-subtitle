# Play a wav at real time through --test-file. Does not change system volume.
param(
    [Parameter(Mandatory = $true)][string]$Wav
)
$ErrorActionPreference = "Stop"
$exe = Join-Path $PSScriptRoot "dist\LiveSubtitle\LiveSubtitle.exe"
if (-not (Test-Path $exe)) { Write-Error "Build first: windows/build.ps1" }
& $exe --debug --test-file $Wav
exit $LASTEXITCODE
