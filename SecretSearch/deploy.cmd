@echo off
setlocal

set "ROOT_DIR=%~dp0"
set "PROJECT_FILE=%ROOT_DIR%SecretSearch\SecretSearch.csproj"
set "DEPLOY_DIR=%ROOT_DIR%Deploy"
set "APP_NAME=SecretSearch.exe"

echo ==========================================
echo   SecretSearch Deploy Script
echo ==========================================
echo Root: %ROOT_DIR%
echo Project: %PROJECT_FILE%
echo.

if not exist "%PROJECT_FILE%" (
    echo [ERROR] Project file not found:
    echo         %PROJECT_FILE%
    exit /b 1
)

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [ERROR] dotnet SDK not found in PATH.
    exit /b 1
)

echo [1/4] Publish win-x64...
dotnet publish "%PROJECT_FILE%" -c Release -r win-x64
if errorlevel 1 (
    echo [ERROR] Publish failed for win-x64.
    exit /b 1
)

echo [2/4] Publish win-x86...
dotnet publish "%PROJECT_FILE%" -c Release -r win-x86
if errorlevel 1 (
    echo [ERROR] Publish failed for win-x86.
    exit /b 1
)

set "SRC_X64=%ROOT_DIR%SecretSearch\bin\Release\net8.0-windows\win-x64\%APP_NAME%"
set "SRC_X86=%ROOT_DIR%SecretSearch\bin\Release\net8.0-windows\win-x86\%APP_NAME%"
set "OUT_X64=%DEPLOY_DIR%\x64"
set "OUT_X86=%DEPLOY_DIR%\x86"

if not exist "%OUT_X64%" mkdir "%OUT_X64%"
if not exist "%OUT_X86%" mkdir "%OUT_X86%"

echo [3/4] Copy x64 executable...
copy /Y "%SRC_X64%" "%OUT_X64%\%APP_NAME%" >nul
if errorlevel 1 (
    echo [ERROR] Failed to copy x64 exe.
    exit /b 1
)

echo [4/4] Copy x86 executable...
copy /Y "%SRC_X86%" "%OUT_X86%\%APP_NAME%" >nul
if errorlevel 1 (
    echo [ERROR] Failed to copy x86 exe.
    exit /b 1
)

echo.
echo [OK] Deploy completed successfully.
echo      x64: %OUT_X64%\%APP_NAME%
echo      x86: %OUT_X86%\%APP_NAME%
echo.
exit /b 0
