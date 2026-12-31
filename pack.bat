@echo off
setlocal
cd /d "%~dp0"

echo [1/2] Building FloatNote ...
call "%~dp0build.bat" --nopause
if errorlevel 1 (
    echo [FAILED] Build failed.
    if "%~1"=="--nopause" exit /b 1
    pause
    exit /b 1
)

echo [2/2] Packing portable green zip archive ...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
    "$root = (Get-Location).Path;" ^
    "$stageRoot = Join-Path $root 'obj\stage_portable';" ^
    "$stage = Join-Path $stageRoot 'FloatNote';" ^
    "$zipName = [regex]::Unescape('FloatNote_\u514D\u5B89\u88C5\u7EFF\u8272\u7248.zip');" ^
    "$zipOut = Join-Path $root $zipName;" ^
    "if (Test-Path (Join-Path $root 'FloatNote_Portable_Win64.zip')) { Remove-Item (Join-Path $root 'FloatNote_Portable_Win64.zip') -Force };" ^
    "if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force };" ^
    "if (Test-Path $zipOut) { Remove-Item $zipOut -Force };" ^
    "New-Item -ItemType Directory -Force -Path $stage | Out-Null;" ^
    "Copy-Item (Join-Path $root 'FloatNote.exe') (Join-Path $stage 'FloatNote.exe') -Force;" ^
    "Copy-Item (Join-Path $root 'ocr') (Join-Path $stage 'ocr') -Recurse -Force;" ^
    "Add-Type -AssemblyName System.IO.Compression.FileSystem;" ^
    "[System.IO.Compression.ZipFile]::CreateFromDirectory($stageRoot, $zipOut, [System.IO.Compression.CompressionLevel]::Optimal, $false);" ^
    "Remove-Item $stageRoot -Recurse -Force;" ^
    "$item = Get-Item $zipOut;" ^
    "Write-Host ('[SUCCESS] Zip created: ' + $item.FullName + ' (' + [math]::Round($item.Length / 1MB, 2) + ' MB)')"

if "%~1"=="--nopause" exit /b 0
pause
