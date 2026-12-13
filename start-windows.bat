@echo off
chcp 65001 >nul
title Profile Extruder
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-windows.ps1"
pause
