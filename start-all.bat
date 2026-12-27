@echo off
title HoReCa ERP Launcher
chcp 65001 > nul
powershell -ExecutionPolicy Bypass -File "%~dp0start-all.ps1"
pause
