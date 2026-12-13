@echo off
rem ============================================================================
rem  WindowStudio AutoCAD plugin build script (cmd version)
rem
rem  Why a .cmd and not just build.ps1: this machine's group policy FORBIDS
rem  running PowerShell scripts ("running scripts is disabled on this system";
rem  the ExecutionPolicy comes from GPO, so -ExecutionPolicy Bypass cannot
rem  override it). .cmd is not subject to ExecutionPolicy, so this is the only
rem  one-click build route on this box. build.ps1 is kept for machines that
rem  do allow scripts.
rem
rem  NOTE: this file is deliberately ASCII-only. cmd.exe reads batch files
rem  using the active OEM code page (936/GBK here), so a UTF-8 file with
rem  Chinese comments gets mis-parsed and the build breaks. Do not add
rem  non-ASCII characters to this file. (Chinese docs live in README.md.)
rem
rem  Usage:
rem    build.cmd            -> .\build\WindowStudio.dll
rem    build.cmd deploy     -> also install into
rem                            %APPDATA%\Autodesk\ApplicationPlugins\WindowStudio.bundle
rem
rem  Two compiler switches that must not be removed:
rem    /codepage:65001         sources are UTF-8; without it csc reads them as
rem                            GBK and every Chinese string literal is garbage
rem    /preferreduilang:en-US  English compiler errors (Chinese errors get
rem                            mangled on the way back through the console)
rem ============================================================================
setlocal

set "ACAD=D:\program\CAD_PROGREAM\AutoCAD 2020"
set "CSC=C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe"
if not exist "%CSC%" set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "ROOT=%~dp0"

if not exist "%CSC%" (
  echo [ERROR] C# compiler not found
  exit /b 1
)
if not exist "%ACAD%\acmgd.dll" (
  echo [ERROR] AutoCAD managed assemblies not found in %ACAD%
  exit /b 1
)

if not exist "%ROOT%build" mkdir "%ROOT%build"

echo compiler: %CSC%
echo out     : %ROOT%build\WindowStudio.dll

"%CSC%" /nologo /target:library /langversion:latest /codepage:65001 /preferreduilang:en-US ^
  /out:"%ROOT%build\WindowStudio.dll" ^
  /r:"%ACAD%\acmgd.dll" /r:"%ACAD%\acdbmgd.dll" /r:"%ACAD%\accoremgd.dll" /r:"%ACAD%\acdbmgdbrep.dll" ^
  "%ROOT%src\WindowStudio.cs" ^
  "%ROOT%src\Core\AssetModel.cs" ^
  "%ROOT%src\Core\Materials.cs" ^
  "%ROOT%src\Core\ColorHex.cs" ^
  "%ROOT%src\Core\Classify.cs" ^
  "%ROOT%src\Core\AssetPolicy.cs" ^
  "%ROOT%src\Core\Json.cs" ^
  "%ROOT%src\Core\AssetJson.cs" ^
  "%ROOT%src\Core\Report.cs" ^
  "%ROOT%src\Core\CutPlanner.cs" ^
  "%ROOT%src\Core\QuadCutMath.cs" ^
  "%ROOT%src\Core\SliceMath.cs" ^
  "%ROOT%src\Core\PartBuilder.cs" ^
  "%ROOT%src\Core\MemberModel.cs" ^
  "%ROOT%src\Core\ProfileSimplify.cs" ^
  "%ROOT%src\Core\Contour.cs" ^
  "%ROOT%src\Core\FacePaint.cs" ^
  "%ROOT%src\Cad\ContourExtract.cs" ^
  "%ROOT%src\Cad\ColorUtil.cs" ^
  "%ROOT%src\Cad\FacePainter.cs" ^
  "%ROOT%src\Cad\AssetCommands.cs" ^
  "%ROOT%src\Cad\MemberStore.cs" ^
  "%ROOT%src\Cad\MemberCommands.cs" ^
  "%ROOT%src\Cad\QuadFaceUi.cs" ^
  "%ROOT%src\Cad\SliceCutUi.cs" ^
  "%ROOT%src\Cad\ViewCommands.cs" ^
"%ROOT%src\Cad\TypeCommands.cs"

if errorlevel 1 (
  echo.
  echo [BUILD FAILED]
  exit /b 1
)
echo OK -^> %ROOT%build\WindowStudio.dll

rem ---------------------------------------------------------------------------
rem Manifest gate (added 2026-12-12 after WS_VOID shipped as "unknown command").
rem
rem Every [CommandMethod("X")] in the sources must also appear in
rem WindowStudio.bundle\PackageContents.xml as a Command Local="X" entry.
rem Autoloader's LoadOnCommandInvocation only loads this DLL for the commands
rem that are declared there, so a missing line means the user types the command
rem and only gets "unknown command WS_X" - while the DLL itself is fine.
rem
rem ManifestCheck.exe is rebuilt on every run (it is tiny) so a stale checker
rem can never silently pass. It reads the real command list out of the compiled
rem DLL by reflection, so it catches both "added a command, forgot the manifest"
rem and plain typos.
rem ---------------------------------------------------------------------------
set "CHK=%ROOT%tests\ManifestCheck.exe"
"%CSC%" /nologo /target:exe /langversion:latest /codepage:65001 /preferreduilang:en-US ^
  /out:"%CHK%" "%ROOT%tests\ManifestCheck.cs" >nul
if errorlevel 1 (
  echo [ERROR] could not build ManifestCheck.exe
  exit /b 1
)
"%CHK%" "%ROOT%build\WindowStudio.dll" "%ROOT%WindowStudio.bundle\PackageContents.xml" "%ACAD%"
if errorlevel 1 (
  echo.
  echo [MANIFEST GATE FAILED] a command registered in the DLL is missing from
  echo   %ROOT%WindowStudio.bundle\PackageContents.xml
  echo Add the missing Command Local line there and build again.
  exit /b 1
)

rem ---------------------------------------------------------------------------
rem Optional deploy step.
rem
rem Written with "goto" instead of an "if (...) " block on purpose: inside a
rem parenthesised block cmd expands %VAR% when it PARSES the block, i.e. before
rem any line in it runs, so %TARGET%/%BUNDLE% come out empty and the copy goes
rem to "\Contents\Windows\..." - which failed with "path not found" on the
rem first attempt. Separate lines do not have that problem.
rem
rem WHY EVERY DEPLOY GOES INTO A FRESH FOLDER:
rem AutoCAD keeps every assembly it has loaded locked for the lifetime of the
rem process, so once it has read WindowStudio.dll that exact file can never be
rem overwritten while AutoCAD is open - the copy fails with
rem   "The process cannot access the file because it is being used by another
rem    process."
rem So instead of making the user close AutoCAD before every build, each deploy
rem lands in a brand new WindowStudio_<N>.bundle (all new files, nothing
rem locked), and every other WindowStudio*.bundle has its PackageContents.xml
rem renamed to PackageContents.xml.disabled so the Autoloader stops seeing it.
rem The manifest content never has to change, because inside a bundle the DLL
rem path is always ./Contents/Windows/WindowStudio.dll.
rem Old bundles are safe to delete once AutoCAD has been closed.
rem
rem NEVER NETLOAD straight from the workspace: .NET Framework classifies the
rem workspace as a remote location and refuses to load (NotSupportedException
rem / loadFromRemoteSources) - verified experimentally.
rem ---------------------------------------------------------------------------
if /i not "%~1"=="deploy" goto :no_deploy

set "AP=%APPDATA%\Autodesk\ApplicationPlugins"
if "%APPDATA%"=="" set "AP=%USERPROFILE%\AppData\Roaming\Autodesk\ApplicationPlugins"

set /a N=0
for /d %%D in ("%AP%\WindowStudio*.bundle") do set /a N+=1
set /a N+=1
set "TARGET=%AP%\WindowStudio_%N%.bundle"

if not exist "%TARGET%\Contents\Windows" mkdir "%TARGET%\Contents\Windows"
if not exist "%TARGET%\Contents\Help" mkdir "%TARGET%\Contents\Help"
copy /y "%ROOT%WindowStudio.bundle\PackageContents.xml" "%TARGET%\PackageContents.xml" >nul
copy /y "%ROOT%WindowStudio.bundle\Contents\Help\readme.htm" "%TARGET%\Contents\Help\readme.htm" >nul
copy /y "%ROOT%build\WindowStudio.dll" "%TARGET%\Contents\Windows\WindowStudio.dll"
if errorlevel 1 (
  echo [DEPLOY FAILED] could not write to %TARGET%
  exit /b 1
)
echo deployed -^> %TARGET%\Contents\Windows\WindowStudio.dll

rem Exactly one WindowStudio bundle may be active, otherwise AutoCAD sees the
rem same command names defined twice.
for /d %%D in ("%AP%\WindowStudio*.bundle") do call :ws_disable_other "%%D"
echo Restart AutoCAD to take effect.
goto :no_deploy

:ws_disable_other
if /i "%~1"=="%TARGET%" goto :eof
if not exist "%~1\PackageContents.xml" goto :eof
ren "%~1\PackageContents.xml" "PackageContents.xml.disabled" 2>nul
if errorlevel 1 (
  echo [WARN] could not disable %~1 - close AutoCAD and redeploy
) else (
  echo disabled -^> %~1
)
goto :eof

:no_deploy
endlocal
