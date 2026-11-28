param(
    [switch]$Zip,
    [switch]$SelfContained,
    [string]$DotnetPath = 'dotnet'
)

$ErrorActionPreference = 'Stop'

if (-not (Get-Command $DotnetPath -ErrorAction SilentlyContinue)) {
    throw "dotnet SDK not found: $DotnetPath (install .NET 10 SDK or pass -DotnetPath)"
}

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\WinuiClicker.csproj'
$bin = Join-Path $root 'src\bin\Release\net10.0-windows10.0.19041.0\win-x64'
$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'app'

Write-Host '==> Building...' -ForegroundColor Cyan
$buildArgs = @('build', $project, '-c', 'Release', '-r', 'win-x64')
if ($SelfContained) {
    $buildArgs += '-p:SelfContained=true'
    $buildArgs += '-p:WindowsAppSDKSelfContained=true'
}
& $DotnetPath @buildArgs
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
    $zipName = if ($SelfContained) { 'QingDian-win-x64-selfcontained.zip' } else { 'QingDian-win-x64.zip' }
    $zipFile = Join-Path $dist $zipName
    if (Test-Path $zipFile) {
        Remove-Item $zipFile -Force
    }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zipFile -Force
    Write-Host "==> Packed: $zipFile" -ForegroundColor Green
}
