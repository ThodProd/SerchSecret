@echo off
setlocal

set "ROOT_DIR=%~dp0"
set "PROJECT_FILE=%ROOT_DIR%SecretSearch\SecretSearch.csproj"
set "DEPLOY_DIR=%ROOT_DIR%Deploy"
set "PUBLISH_DIR=%DEPLOY_DIR%\_publish_tmp"
set "APP_NAME=SecretSearch.exe"
set "RID=win-x64"

echo ==========================================
echo   SecretSearch Single-File Deploy
echo ==========================================
echo Root: %ROOT_DIR%
echo Project: %PROJECT_FILE%
echo Runtime: %RID%
echo.

if not exist "%PROJECT_FILE%" (
    echo [ERROR] Project file not found:
    echo         %PROJECT_FILE%
    goto :fail
)

where dotnet >nul 2>&1
if errorlevel 1 (
    echo [ERROR] dotnet SDK not found in PATH.
    goto :fail
)

if not exist "%DEPLOY_DIR%" mkdir "%DEPLOY_DIR%"
if exist "%PUBLISH_DIR%" rmdir /s /q "%PUBLISH_DIR%"
mkdir "%PUBLISH_DIR%" >nul 2>&1

echo [1/3] Publish single-file exe...
dotnet publish "%PROJECT_FILE%" ^
  -c Release ^
  -r %RID% ^
  --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:DebugType=None ^
  -p:DebugSymbols=false ^
  -o "%PUBLISH_DIR%"
if errorlevel 1 (
    echo [ERROR] Publish failed.
    goto :fail
)

echo [2/3] Copy exe to Deploy...
copy /Y "%PUBLISH_DIR%\%APP_NAME%" "%DEPLOY_DIR%\%APP_NAME%" >nul
if errorlevel 1 (
    echo [ERROR] Failed to copy %APP_NAME% to Deploy.
    goto :fail
)

echo [3/3] Cleanup temporary publish folder...
if exist "%PUBLISH_DIR%" rmdir /s /q "%PUBLISH_DIR%"

echo.
echo [OK] Deploy completed successfully.
echo      %DEPLOY_DIR%\%APP_NAME%
echo      Self-contained single-file build (%RID%).
echo      NOTE: for 32-bit Windows, change RID to win-x86 in this script.
echo.
goto :done

:fail
echo.
echo [FAIL] Deploy aborted.
echo.

:done
if /I not "%~1"=="--no-pause" pause
exit /b %ERRORLEVEL%
