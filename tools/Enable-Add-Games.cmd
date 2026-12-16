@echo off
echo Allow your Windows account to host Arcadary Add Games on HTTP port 8080.
echo This changes the Windows HTTP reservation only. Firewall rules stay unchanged.
choice /M "Request administrator approval"
if errorlevel 2 exit /b 1
rem Capture the player's SID before elevation, even if a different admin approves.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "$ErrorActionPreference='Stop'; $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value; $p=Start-Process -FilePath ([Environment]::SystemDirectory+'\netsh.exe') -Verb RunAs -Wait -PassThru -ArgumentList ('http add urlacl url=http://*:8080/ sddl=D:(A;;GX;;;'+$sid+')'); exit $p.ExitCode"
if errorlevel 1 (
  echo Setup failed or was cancelled. Check existing HTTP reservations for port 8080.
  pause
  exit /b 1
)
echo Close and reopen Add Games in Arcadary.
pause
