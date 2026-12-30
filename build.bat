@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo .NET Framework の C# コンパイラが見つかりません。
    exit /b 1
)

if not exist build mkdir build
if not exist dist mkdir dist

echo [1/4] Default detector unit tests
"%CSC%" -nologo -codepage:65001 -optimize+ -target:exe -out:build\DetectorTests.exe -reference:System.dll -reference:System.Core.dll src\FloodDetector.cs tests\DetectorTests.cs || exit /b 1
build\DetectorTests.exe || exit /b 1

echo [2/4] Learned detector unit tests
"%CSC%" -nologo -codepage:65001 -optimize+ -target:exe -out:build\LearnedDetectorTests.exe -reference:System.dll -reference:System.Core.dll -reference:System.Runtime.Serialization.dll src\FloodDetector.cs src\LearningModel.cs src\LearnedDetector.cs tests\LearnedDetectorTests.cs || exit /b 1
build\LearnedDetectorTests.exe || exit /b 1

echo [3/4] Keyboard hook smoke test (no input is suppressed)
"%CSC%" -nologo -codepage:65001 -optimize+ -target:exe -out:build\HookSmokeTests.exe -reference:System.dll -reference:System.Core.dll -reference:System.Drawing.dll -reference:System.Windows.Forms.dll src\KeyboardHook.cs tests\HookSmokeTests.cs || exit /b 1
build\HookSmokeTests.exe || exit /b 1

echo [4/4] Build K2FloodGuard.exe
"%CSC%" -nologo -codepage:65001 -optimize+ -target:winexe -win32manifest:src\app.manifest -out:dist\K2FloodGuard.exe -reference:System.dll -reference:System.Core.dll -reference:System.Drawing.dll -reference:System.Windows.Forms.dll -reference:System.Runtime.Serialization.dll src\AssemblyInfo.cs src\FloodDetector.cs src\LearningModel.cs src\LearnedDetector.cs src\KeyboardHook.cs src\GuardApplicationContext.cs src\Program.cs || exit /b 1

copy /y LICENSE dist\LICENSE.txt >nul || exit /b 1
copy /y README.md dist\README.md >nul || exit /b 1

echo.
echo Build complete: %CD%\dist\K2FloodGuard.exe
