# Publishes Release single-file build to: SecretSearch\Deploy\win-x64\
# Requires: Node.js (npm), WebView2 Runtime on target PC.
# Run:  .\publish-deploy.ps1   (from SecretSearch folder)

$ErrorActionPreference = 'Stop'
$ProjectDir = $PSScriptRoot
$OutDir = Join-Path $ProjectDir 'Deploy\win-x64'

Write-Host "Publishing to: $OutDir" -ForegroundColor Cyan

$publishDirArg = $OutDir.TrimEnd('\') + [IO.Path]::DirectorySeparatorChar

dotnet publish (Join-Path $ProjectDir 'SecretSearch.csproj') `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishDir="$publishDirArg"

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$exe = Join-Path $OutDir 'SecretSearch.exe'
if (-not (Test-Path $exe)) {
    Write-Error "Missing output: $exe"
}

# Оставляем в папке только .exe (pdb/xml/wwwroot не нужны для single-file)
Get-ChildItem -LiteralPath $OutDir -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Extension -in '.pdb', '.xml' } |
    Remove-Item -Force -ErrorAction SilentlyContinue
$www = Join-Path $OutDir 'wwwroot'
if (Test-Path -LiteralPath $www) {
    Remove-Item -LiteralPath $www -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "Done. Single-file output:" -ForegroundColor Green
Write-Host "  $exe" -ForegroundColor White
Write-Host ""
Write-Host "Copy only SecretSearch.exe to other PCs (WebView2 Runtime required)." -ForegroundColor DarkGray
