@echo off
setlocal
pushd "%~dp0" || exit /b 1
where py >nul 2>nul
if errorlevel 1 goto python
py -3 Build\bootstrap.py %*
goto done
:python
python Build\bootstrap.py %*
:done
set "status=%errorlevel%"
popd
exit /b %status%
