param(
    [switch]$Zip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'WinuiClicker.csproj'
$bin = Join-Path $root 'bin\Release\net10.0-windows10.0.19041.0\win-x64'
$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'app'

Write-Host '==> 编译' -ForegroundColor Cyan
& dotnet build $project -c Release -r win-x64
if ($LASTEXITCODE -ne 0) { throw "编译失败（exit $LASTEXITCODE）" }

Write-Host '==> 收集产物' -ForegroundColor Cyan
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $out -Force | Out-Null
Copy-Item (Join-Path $bin '*') $out -Recurse -Force
Get-ChildItem $out -Recurse -Filter '*.pdb' | Remove-Item -Force

$size = [math]::Round((Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 2)
Write-Host "==> 完成：$out（$size MB）" -ForegroundColor Green

if ($Zip) {
    $zip = Join-Path $dist 'QingDian-win-x64.zip'
    Remove-Item $zip -Force -ErrorAction SilentlyContinue
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -Force
    Write-Host "==> 已打包：$zip" -ForegroundColor Green
}
