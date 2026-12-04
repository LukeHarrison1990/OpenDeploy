@echo off
rem Opens the OpenDeploy Console. To deploy as another account:
rem   runas /netonly /user:DOMAIN\deployadmin "%~f0"
start "" "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0Gui\OpenDeployConsole.ps1"
