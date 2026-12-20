<#
    一键重建全部交付物（FreeCAD 无头 + 普通 Python 出图）

    用途：换一台电脑接管本工程时，用这一条命令验证"从头能不能跑出同样的东西"。

    用法（Windows PowerShell 5.1，注意本机没有 pwsh 7）：
        powershell -NoProfile -ExecutionPolicy Bypass -File docs\rebuild_all.ps1
        powershell -NoProfile -ExecutionPolicy Bypass -File docs\rebuild_all.ps1 -Root 'D:\cad-models'
        powershell -NoProfile -ExecutionPolicy Bypass -File docs\rebuild_all.ps1 -SkipPreviews
        powershell -NoProfile -ExecutionPolicy Bypass -File docs\rebuild_all.ps1 -Only 'frame-step4-columns'

    参数：
        -Root        工程根（默认 = 本脚本上一级目录）
        -FreeCADCmd  freecadcmd.exe 的完整路径（默认自动探测）
        -Python      独立 Python（numpy/Pillow/openpyxl），只用于出图（默认自动探测，找不到就跳过出图）
        -Only        只跑某个目录（调试用）
        -SkipPreviews  只建模，不出预览图/参数表

    成功判据：每个建模脚本日志里出现 `RESULT|OK|checks=N failed=0`，且 N 与下表一致。
#>
param(
    [string]$Root = '',
    [string]$FreeCADCmd = '',
    [string]$Python = '',
    [string]$Only = '',
    [switch]$SkipPreviews
)

$ErrorActionPreference = 'Stop'

if (-not $Root) { $Root = Split-Path -Parent $PSScriptRoot }
$Root = (Resolve-Path $Root).Path
Write-Host "工程根 : $Root"

# ---------- 定位 FreeCAD ----------
if (-not $FreeCADCmd) {
    $cand = @(
        (Join-Path $Root 'FreeCAD_26.3-Windows-x86_64\bin\freecadcmd.exe'),
        (Join-Path (Split-Path -Parent $Root) 'FreeCAD_26.3-Windows-x86_64\bin\freecadcmd.exe'),
        'C:\Program Files\FreeCAD 1.0\bin\freecadcmd.exe'
    )
    foreach ($c in $cand) { if (Test-Path $c) { $FreeCADCmd = $c; break } }
    if (-not $FreeCADCmd) {
        $cmd = Get-Command freecadcmd.exe -ErrorAction SilentlyContinue
        if ($cmd) { $FreeCADCmd = $cmd.Source }
    }
}
if (-not $FreeCADCmd -or -not (Test-Path $FreeCADCmd)) {
    throw "找不到 freecadcmd.exe。请用 -FreeCADCmd 指定，例如 -FreeCADCmd 'D:\FreeCAD\bin\freecadcmd.exe'（版本要求见 third_party/freecad/README.md）"
}
Write-Host "FreeCAD: $FreeCADCmd"

# ---------- 定位独立 Python（可选，只用于出图） ----------
if (-not $SkipPreviews -and -not $Python) {
    foreach ($c in @('python', 'python3')) {
        $cmd = Get-Command $c -ErrorAction SilentlyContinue
        if ($cmd) { $Python = $cmd.Source; break }
    }
}
if ($Python -and -not (Test-Path $Python)) { $Python = '' }
if (-not $SkipPreviews) {
    if ($Python) { Write-Host "Python : $Python" } else { Write-Host "Python : 未找到，跳过出图（预览图/参数表）" }
}

# ---------- 构建顺序（有依赖，别乱序） ----------
# Dir        脚本                         期望 checks   说明
$Steps = @(
    @{ dir = 'frame-6800x8000';                          script = 'build_frame.py';        checks = 37;  note = '框架1（外包 6800x8000）'; needs = '无' }
    @{ dir = 'frame-combined-6800x8000-2400x1200';       script = 'build_combined.py';     checks = 99;  note = '框架1 + 内框 2400x1200'; needs = '无' }
    @{ dir = 'frame-step3-main-braces';                  script = 'build_main_braces.py';  checks = 65;  note = '布局重排 + 4 主斜撑 v1'; needs = '无' }
    @{ dir = 'frame-step3-complete-assembly';            script = 'build_aligned_frames.py'; checks = 99; note = '总装 v1 的两框（供 v2/v3 引用）'; needs = '无' }
    @{ dir = 'frame-step3-complete-assembly';            script = 'build_full_assembly.py';  checks = 8;  note = '总装 v1（12 件）'; needs = '主斜撑 v1' }
    @{ dir = 'frame-step3-main-braces-v2';               script = 'build_main_braces.py';  checks = 97;  note = '主斜撑 v2（内凹 V 口）'; needs = '总装 v1 的 框架1_框架2_按第三步布置.FCStd + 主斜撑 v1' }
    @{ dir = 'frame-step3-complete-assembly-v2';         script = 'build_aligned_frames.py'; checks = 99; note = '总装 v2 的两框'; needs = '无' }
    @{ dir = 'frame-step3-complete-assembly-v2';         script = 'build_full_assembly.py';  checks = 10; note = '总装 v2（12 件）'; needs = '主斜撑 v2' }
    @{ dir = 'frame-step3-main-braces-v3';               script = 'build_main_braces.py';  checks = 121; note = '主斜撑 v3（V 口贯穿上表面）'; needs = '总装 v1 的 frames + 主斜撑 v1/v2（对账）' }
    @{ dir = 'frame-step3-complete-assembly-v3';         script = 'build_aligned_frames.py'; checks = 99; note = '总装 v3 的两框'; needs = '无' }
    @{ dir = 'frame-step3-complete-assembly-v3';         script = 'build_full_assembly.py';  checks = 11; note = '总装 v3（12 件）'; needs = '主斜撑 v3' }
    @{ dir = 'frame-step3-secondary';                    script = 'build_secondary.py';    checks = 196; note = '次斜撑 A16 + B10'; needs = '主斜撑 v3 params + 总装 v3 FCStd' }
    @{ dir = 'frame-step3-complete-assembly-38';         script = 'build_assembly_38.py';  checks = 50;  note = '38 件总装'; needs = '总装 v3 FCStd + 次斜撑 FCStd' }
    @{ dir = 'frame-step4-columns';                      script = 'build_columns.py';      checks = 43;  note = '第四步 4 根实心立柱'; needs = '38 件总装 FCStd（只读参考）' }
)

# ---------- FreeCAD 辅助步骤（生成预览要用的中间件，无 RESULT 校验行） ----------
$FreeCADPost = @(
    @{ dir = 'frame-step3-secondary'; script = 'export_ab_stl.py'; note = 'A/B 分类 STL（38 件预览着色用）' }
)

# ---------- 出图步骤（可选，普通 Python） ----------
$Previews = @(
    @{ dir = 'frame-6800x8000';                  script = 'make_preview.py' }
    @{ dir = 'frame-combined-6800x8000-2400x1200'; script = 'make_preview.py' }
    @{ dir = 'frame-step3-main-braces';          script = 'make_preview.py' }
    @{ dir = 'frame-step3-main-braces-v2';       script = 'make_preview.py' }
    @{ dir = 'frame-step3-main-braces-v3';       script = 'make_preview.py' }
    @{ dir = 'frame-step3-complete-assembly-38'; script = 'make_preview.py';  note = '38 件总装预览图' }
    @{ dir = 'frame-step3-complete-assembly-38'; script = 'make_piece_details.py'; note = '逐根设计参数（PNG/长图/PDF/CSV/XLSX）' }
    @{ dir = 'frame-step4-columns';              script = 'make_preview.py' }
)

function Read-LogText([string]$path) {
    if (-not (Test-Path $path)) { return '' }
    try { return [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::GetEncoding(936)) }
    catch { return [System.IO.File]::ReadAllText($path) }
}

$results = New-Object System.Collections.ArrayList
$failed = 0
$t0 = Get-Date

# 本次运行的临时日志放在系统临时目录，避免污染交付目录
$LogDir = Join-Path $env:TEMP 'cad-rebuild-logs'
if (-not (Test-Path $LogDir)) { New-Item -ItemType Directory -Path $LogDir | Out-Null }

function Find-ResultLine([string[]]$paths) {
    # 有的脚本会把 stdout 内部重定向到自己的工作日志（build_stdout.log / assembly_stdout.log），
    # 所以控制台重定向里可能什么都没有；这里把所有候选日志都扫一遍，取最后一个 RESULT 行。
    $found = $null
    foreach ($p in $paths) {
        if (-not (Test-Path $p)) { continue }
        $txt = Read-LogText $p
        foreach ($ln in ($txt -split "`r?`n")) {
            if ($ln -match 'RESULT\|') { $found = $ln }
        }
    }
    return $found
}

foreach ($s in $Steps) {
    if ($Only -and $s.dir -ne $Only) { continue }
    $work = Join-Path $Root $s.dir
    if (-not (Test-Path (Join-Path $work $s.script))) { Write-Host "跳过（缺脚本）: $($s.dir)\$($s.script)"; continue }
    $base = [System.IO.Path]::GetFileNameWithoutExtension($s.script)
    $tag  = ($s.dir -replace '[\\/:*?"<>|]', '_') + '_' + $base
    $out  = Join-Path $LogDir ($tag + '.out.log')
    $err  = Join-Path $LogDir ($tag + '.err.log')
    Write-Host ("--- {0}\{1}  ({2})" -f $s.dir, $s.script, $s.note)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $start = Get-Date
    $start.AddSeconds(-3) | Out-Null
    $p = Start-Process -FilePath $FreeCADCmd -ArgumentList @($s.script) -WorkingDirectory $work -Wait -PassThru `
        -RedirectStandardOutput $out -RedirectStandardError $err -WindowStyle Hidden
    $sw.Stop()
    $cands = @($out)
    $cands += (Get-ChildItem $work -Filter '*.log' -File -ErrorAction SilentlyContinue |
               Where-Object { $_.LastWriteTime -ge $start.AddSeconds(-3) } |
               ForEach-Object { $_.FullName })
    $line = Find-ResultLine $cands
    $n = $null
    if ($line -match 'checks=(\d+)') { $n = [int]$Matches[1] }
    $okLine = ($line -match 'RESULT\|OK') -and ($n -eq $s.checks)
    if ($okLine) { $state = 'OK' } else { $state = 'FAIL'; $failed++ }
    [void]$results.Add([pscustomobject]@{
        dir = $s.dir; script = $s.script; expect = $s.checks; got = $n
        state = $state; sec = [math]::Round($sw.Elapsed.TotalSeconds, 1); result = $line
    })
    Write-Host ("    {0}  checks={1} (期望 {2})  {3}s" -f $state, $n, $s.checks, [math]::Round($sw.Elapsed.TotalSeconds, 1))
}

if (-not $SkipPreviews -and $Python) {
    foreach ($fp in $FreeCADPost) {
        if ($Only -and $fp.dir -ne $Only) { continue }
        $work = Join-Path $Root $fp.dir
        if (-not (Test-Path (Join-Path $work $fp.script))) { continue }
        Write-Host ("--- {0}\{1}  ({2})" -f $fp.dir, $fp.script, $fp.note)
        $p = Start-Process -FilePath $FreeCADCmd -ArgumentList @($fp.script) -WorkingDirectory $work -Wait -PassThru `
            -RedirectStandardOutput (Join-Path $LogDir ("post_" + $fp.dir + ".out.log")) `
            -RedirectStandardError (Join-Path $LogDir ("post_" + $fp.dir + ".err.log")) -WindowStyle Hidden
        if ($p.ExitCode -ne 0) { Write-Host "    FAIL exit=$($p.ExitCode)"; $failed++ } else { Write-Host "    OK" }
    }

    foreach ($pv in $Previews) {
        if ($Only -and $pv.dir -ne $Only) { continue }
        $work = Join-Path $Root $pv.dir
        $path = Join-Path $work $pv.script
        if (-not (Test-Path $path)) { continue }
        Write-Host ("--- {0}\{1}  (出图)" -f $pv.dir, $pv.script)
        Push-Location $work
        try {
            & $Python -X utf8 $pv.script | Out-Null
            if ($LASTEXITCODE -ne 0) { Write-Host "    FAIL exit=$LASTEXITCODE"; $failed++ }
            else { Write-Host "    OK" }
        } finally { Pop-Location }
    }
}

Write-Host ''
Write-Host '================ 汇总 ================'
$results | Format-Table dir, script, expect, got, state, sec -AutoSize | Out-String -Width 200 | Write-Host
$el = [math]::Round(((Get-Date) - $t0).TotalSeconds, 1)
if ($failed -eq 0) {
    Write-Host "全部通过（$($results.Count) 个建模步骤）  总耗时 ${el}s"
    exit 0
} else {
    Write-Host "有 $failed 个步骤失败，看各目录 _rebuild_*.log"
    exit 1
}
