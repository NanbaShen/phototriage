@echo off
title GitHub Login
set "PATH=D:\Tools\gh\bin;%PATH%"
set "HTTP_PROXY=http://127.0.0.1:7890"
set "HTTPS_PROXY=http://127.0.0.1:7890"
set "NO_PROXY=127.0.0.1,localhost,::1"
echo.
echo ================================================
echo    GitHub authorization
echo ================================================
echo.
echo  1. A 8-digit code appears below (like ABCD-1234)
echo  2. Browser opens github.com/login/device
echo  3. Paste the code, click green Authorize button
echo.
echo ------------------------------------------------
echo.
gh auth login --hostname github.com --git-protocol https --web --skip-ssh-key
if errorlevel 1 goto failed
echo OK> "D:\PhotoTriage\.auth_ok"
echo.
echo ------------------------------------------------
echo    Login OK. You can close this window now.
echo ------------------------------------------------
pause
exit /b
:failed
echo FAIL> "D:\PhotoTriage\.auth_fail"
echo.
echo ------------------------------------------------
echo    Login failed. Tell me the error above.
echo ------------------------------------------------
pause
