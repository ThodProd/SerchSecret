param([string]$ProjectPath)

# Find csproj file
if ($ProjectPath) {
    $proj = Get-Item $ProjectPath -ErrorAction SilentlyContinue
} else {
    $proj = Get-ChildItem -Filter "*.csproj" | Select-Object -First 1
}

if (-not $proj) { 
    Write-Host "ERROR: .csproj file not found!" -ForegroundColor Red
    Read-Host "Press Enter to exit..."
    exit 1 
}

$projectDir = Split-Path $proj.FullName -Parent

Write-Host "=== Single EXE Publish ===" -ForegroundColor Green
Write-Host "Project: $($proj.Name)" -ForegroundColor Cyan
Write-Host "Folder: $projectDir" -ForegroundColor Cyan

# Create folders
New-Item -ItemType Directory -Force -Path "$projectDir\Deploy\x64" | Out-Null
New-Item -ItemType Directory -Force -Path "$projectDir\Deploy\x86" | Out-Null

# Build x64
Write-Host "`nBuilding x64 (64-bit)..." -ForegroundColor Yellow
dotnet publish $proj.FullName -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -o "$projectDir\Deploy\x64"

# Build x86
Write-Host "`nBuilding x86 (32-bit)..." -ForegroundColor Yellow
dotnet publish $proj.FullName -c Release -r win-x86 --self-contained true -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -o "$projectDir\Deploy\x86"

Write-Host "`nDONE!" -ForegroundColor Green
Write-Host "64-bit EXE: $projectDir\Deploy\x64\SecretSearch.exe" -ForegroundColor White
Write-Host "32-bit EXE: $projectDir\Deploy\x86\SecretSearch.exe" -ForegroundColor White
Write-Host "`nBoth files are single EXE and can run on any Windows PC without .NET installed." -ForegroundColor Cyan

Read-Host "`nPress Enter to finish..."