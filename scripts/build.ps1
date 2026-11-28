param(
    [switch]$Zip
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'WinuiClicker.csproj'
$bin = Join-Path $root 'bin\Release\net10.0-windows10.0.19041.0\win-x64'
$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'app'

Write-Host '==> Building...' -ForegroundColor Cyan
& dotnet build $project -c Release -r win-x64
if ($LASTEXITCODE -ne 0) {
    throw "Build failed (exit $LASTEXITCODE)"
}

Write-Host '==> Collecting output...' -ForegroundColor Cyan
if (Test-Path $out) {
    Remove-Item $out -Recurse -Force
}
New-Item -ItemType Directory -Path $out -Force | Out-Null
Copy-Item (Join-Path $bin '*') $out -Recurse -Force
Get-ChildItem $out -Recurse -Filter '*.pdb' | Remove-Item -Force

$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("==> Done: {0} ({1:N2} MB)" -f $out, $size) -ForegroundColor Green

if ($Zip) {
    $zip = Join-Path $dist 'QingDian-win-x64.zip'
    if (Test-Path $zip) {
        Remove-Item $zip -Force
    }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -Force
    Write-Host "==> Packed: $zip" -ForegroundColor Green
}
