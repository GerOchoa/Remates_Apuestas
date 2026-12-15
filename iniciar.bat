@echo off
chcp 65001 > nul
title Remates - sistema de apuestas por remate

rem ---------------------------------------------------------------------
rem  Arranca el sistema. Dejá esta ventana abierta mientras se usa:
rem  cerrarla apaga el sistema.
rem
rem  El navegador se abre solo. Las otras terminales entran desde su
rem  navegador con la direccion que aparece abajo (http://IP:80).
rem ---------------------------------------------------------------------

cd /d "%~dp0"

if exist "publicado\Remates.exe" (
    "publicado\Remates.exe" %*
    goto :fin
)

if exist "publicado\Remates.dll" (
    dotnet "publicado\Remates.dll" %*
    goto :fin
)

where dotnet > nul 2>&1
if errorlevel 1 (
    echo.
    echo  No se encontro .NET y tampoco la carpeta "publicado".
    echo.
    echo  Opcion 1: instalar el SDK de .NET 8 desde https://dotnet.microsoft.com/download
    echo  Opcion 2: pedir la version ya compilada ^(carpeta "publicado"^)
    echo.
    pause
    goto :fin
)

dotnet run --project src\Remates.Servidor -- --almacen=sql -c Release %*

:fin
echo.
echo  El sistema se detuvo.
pause
