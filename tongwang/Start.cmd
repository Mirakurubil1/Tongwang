@echo off
setlocal
chcp 65001 >nul
set "PYTHONUTF8=1"
pushd "%~dp0" || exit /b 1
py -3 -c "import sys, cryptography; sys.exit(sys.version_info < (3, 10))" >nul 2>&1
if not errorlevel 1 goto launcher
python -c "import sys, cryptography; sys.exit(sys.version_info < (3, 10))" >nul 2>&1
if not errorlevel 1 goto python
echo Install Python 3.10+ and cryptography, or open the bundled Tongwang desktop EXE.
set "chat_exit=1"
goto done

:launcher
py -3 -B node.py --open %*
set "chat_exit=%errorlevel%"
goto done

:python
python -B node.py --open %*
set "chat_exit=%errorlevel%"

:done
popd
if not "%chat_exit%"=="0" pause
exit /b %chat_exit%
