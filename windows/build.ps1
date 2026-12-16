# Build a self-contained win-x64 folder and zip it.
# Requires the .NET 8 SDK. Does not install machine-wide software.
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$proj = Join-Path $root "LiveSubtitle\LiveSubtitle.csproj"
$dist = Join-Path $root "dist"
$stage = Join-Path $dist "LiveSubtitle"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
& dotnet publish $proj -c Release -r win-x64 --self-contained true -o $stage -p:DebugType=none -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
foreach ($doc in "..\LICENSE", "..\THIRD_PARTY_NOTICES.md", "THIRD-PARTY-LICENSES.txt") {
    Copy-Item (Join-Path $root $doc) $stage
}
$zip = Join-Path $dist "LiveSubtitle-win-x64.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
Write-Output "zip=LiveSubtitle-win-x64.zip"
