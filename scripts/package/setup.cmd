@echo off
rem TraceLoop setup (current user). Runs setup.ps1 next to this file. Use "setup.cmd remove" to undo.
if /i "%~1"=="remove" (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1" -Remove
) else (
  powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1"
)
