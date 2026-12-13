# 编译 WindowStudio AutoCAD .NET 插件。
#
# 本机已验证存在的工具链：
#   Roslyn csc  : C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe
#   MSBuild     : C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe
#   AutoCAD SDK : D:\program\CAD_PROGREAM\AutoCAD 2020\{acmgd,acdbmgd,accoremgd}.dll
#   .NET Fx     : 4.8.10008
#
# 没有 Visual Studio 时退回 in-box csc.exe（只支持 C# 5）。注意：本项目用了字符串内插之外的
# 现代语法不多，但 `/langversion:latest` 与 `/codepage:65001` 两个开关 in-box csc 也认，
# 所以理论上能编；但 in-box csc 写工作区文件曾被沙箱拒绝过，建议优先用 Roslyn。
#
# **`/codepage:65001` 不能省**：源文件是 UTF-8，少了这个开关 csc 会按系统 ANSI 代码页(936)读，
# 中文字符串会变乱码（命令行提示、报告全花）。
#
# 用法：
#   .\build.ps1                      # 编到 .\build\WindowStudio.dll
#   .\build.ps1 -OutDir "C:\tmp"     # 编到别处
#   .\build.ps1 -Deploy              # 编完顺便装到 %APPDATA% 的 Autoloader 目录（免手打 NETLOAD）

param(
    [string]$AcadDir = "D:\program\CAD_PROGREAM\AutoCAD 2020",
    [string]$OutDir  = "",
    [switch]$Deploy
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrEmpty($OutDir)) { $OutDir = Join-Path $PSScriptRoot "build" }

$roslyn = "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe"
$inbox  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$csc    = if (Test-Path $roslyn) { $roslyn } else { $inbox }
Write-Host "compiler: $csc"

foreach ($dll in @("acmgd.dll", "acdbmgd.dll", "accoremgd.dll")) {
    if (-not (Test-Path (Join-Path $AcadDir $dll))) {
        throw "AutoCAD 托管程序集缺失: $AcadDir\$dll"
    }
}

# 全部源文件：src\*.cs（命令层）、src\Core\*.cs（纯 C# 内核，不依赖 AutoCAD）、src\Cad\*.cs（CAD 适配）
$sources = Get-ChildItem -Path (Join-Path $PSScriptRoot "src") -Filter *.cs -Recurse |
    Sort-Object FullName | ForEach-Object { $_.FullName }
if ($sources.Count -eq 0) { throw "没找到任何源文件" }
Write-Host "sources: $($sources.Count) 个"
$sources | ForEach-Object { Write-Host "  $($_.Substring($PSScriptRoot.Length + 1))" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$refs = @("acmgd.dll", "acdbmgd.dll", "accoremgd.dll") |
    ForEach-Object { "/r:$AcadDir\$_" }

& $csc /nologo /target:library /langversion:latest /codepage:65001 /preferreduilang:en-US `
    /out:"$OutDir\WindowStudio.dll" `
    $refs `
    $sources

if ($LASTEXITCODE -ne 0) { throw "编译失败 (exit $LASTEXITCODE)" }
$dll = Join-Path $OutDir "WindowStudio.dll"
Write-Host "OK -> $dll ($((Get-Item $dll).Length) bytes)"

if ($Deploy) {
    # 装到 Autoloader 目录：AutoCAD 启动时自动加载，用户不需要每次 NETLOAD。
    # **绝不能直接从工作区 NETLOAD** —— .NET Framework 把工作区当成远程位置，
    # 会以 NotSupportedException / loadFromRemoteSources 拒绝加载（已实测）。
    $plugins = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins"
    $bundle  = Join-Path $plugins "WindowStudio.bundle"
    $dest    = Join-Path $bundle "Contents\Windows"
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item $dll (Join-Path $dest "WindowStudio.dll") -Force
    Copy-Item (Join-Path $PSScriptRoot "WindowStudio.bundle\PackageContents.xml") $bundle -Force
    Write-Host "已部署 -> $dest\WindowStudio.dll"
    Write-Host "重启 AutoCAD 生效。"
}
