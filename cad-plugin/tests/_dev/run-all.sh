#!/usr/bin/env bash
# 在 Linux / macOS 上跑四个离线测试套件（只有内核层，不需要 AutoCAD、不需要 Windows）。
#
#   ./run-all.sh              # 报告写到 tests/_dev/out/
#   ./run-all.sh /tmp/reports # 指定输出目录
#
# 前提：装了 .NET 8 SDK（`dotnet --version` 能打出来）。首次会 restore，需要网络。
set -uo pipefail
cd "$(dirname "$0")"

outdir="${1:-./out}"
mkdir -p "$outdir"

fail=0
for t in CoreTests ContourTests MemberTests ProfileSimplifyTests; do
  printf '\n========== %s ==========\n' "$t"
  # -- 之后的参数原样传给测试程序：它把 *-report.txt 写到 args[0] 目录
  if ! dotnet run --project "./$t.Dev.csproj" -c Release -v minimal -- "$outdir"; then
    fail=1
  fi
done

printf '\n'
if [ "$fail" -ne 0 ]; then
  echo "FAIL：至少一个套件没过，往上翻找第一个 FAIL"
  exit 1
fi
echo "ALL PASS：四个套件全过"
