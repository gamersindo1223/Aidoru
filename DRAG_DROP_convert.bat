@echo off
rem Drag & drop: drop .cysp files (or folders) onto this window icon.
rem Converts each .cysp to a usable .skel (Spine 2.1.27C container unpack).
cd /d "%~dp0"
python -I tools\drop_convert.py %*
