@echo off
setlocal
cd /d "%~dp0"

set "MSBUILD="
if exist "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe" (
    set "MSBUILD=C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe"
    goto :do_build
)

set "VSWHERE=%CommonProgramFiles(x86)%\..\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" goto :try_fx
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe"`) do set "MSBUILD=%%i"
if defined MSBUILD goto :do_build

:try_fx
if exist "%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" (
    set "MSBUILD=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
)

:do_build
if not defined MSBUILD (
    echo [ERROR] MSBuild.exe not found.
    if "%~1"=="--nopause" exit /b 1
    pause
    exit /b 1
)

:: Rebuild NativeOcr bridge DLL if Roslyn csc and NativeOcr sources are present
for %%D in ("%MSBUILD%") do set "MSB_DIR=%%~dpD"
if exist "%MSB_DIR%Roslyn\csc.exe" if exist "NativeOcr\PolyfillsAndBridge.cs" if exist "ocr\SkiaSharp.dll" (
    echo Building ocr\FloatNote.NativeOcr.dll ...
    "%MSB_DIR%Roslyn\csc.exe" /target:library /optimize+ /unsafe+ /langversion:latest /nullable:annotations /nologo ^
        /out:"ocr\FloatNote.NativeOcr.dll" ^
        /r:"%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\mscorlib.dll" ^
        /r:"%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\System.dll" ^
        /r:"%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\System.Core.dll" ^
        /r:"%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\System.Numerics.dll" ^
        /r:"%ProgramFiles(x86)%\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades\netstandard.dll" ^
        /r:"ocr\Clipper2Lib.dll" ^
        /r:"ocr\SkiaSharp.dll" ^
        /r:"ocr\Microsoft.ML.OnnxRuntime.dll" ^
        /r:"ocr\System.Memory.dll" ^
        /r:"ocr\System.Buffers.dll" ^
        /r:"ocr\System.Numerics.Vectors.dll" ^
        /r:"ocr\System.Runtime.CompilerServices.Unsafe.dll" ^
        "NativeOcr\*.cs"
)

echo Building FloatNote.exe ...
"%MSBUILD%" "FloatNote.csproj" /t:Rebuild /p:Configuration=Release /v:minimal /nologo
if errorlevel 1 (
    echo.
    echo [FAILED] Build failed.
    if "%~1"=="--nopause" exit /b 1
    pause
    exit /b 1
)

echo.
echo [SUCCESS] Output: %CD%\FloatNote.exe
if "%~1"=="--nopause" exit /b 0
pause
