#!/usr/bin/env bash
# 在 WSL / Linux 里启动（纯静态站点，无后端依赖）
set -e
cd "$(dirname "$0")/web"
PORT="${PORT:-8765}"
IP=$(hostname -I 2>/dev/null | awk '{print $1}')
echo "----------------------------------------"
echo " 型材 3D 工坊"
echo " Windows 浏览器打开: http://localhost:${PORT}"
[ -n "$IP" ] && echo " 局域网访问:        http://${IP}:${PORT}"
echo " Ctrl+C 停止"
echo "----------------------------------------"
exec python3 -m http.server "${PORT}" --bind 0.0.0.0
