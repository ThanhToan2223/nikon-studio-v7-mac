@echo off
chcp 65001 >nul
title Làm mới Avalonia XAML & Xóa gạch đỏ IDE
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0lam_moi_ide.ps1"
pause
