@echo off
chcp 65001 > nul
title Remates - generar version para produccion

rem ---------------------------------------------------------------------
rem  Genera la carpeta "publicado". Se ejecuta UNA vez, en una PC con el
rem  SDK de .NET 8 y con internet.
rem
rem  Despues, copiar la carpeta "publicado" junto con "iniciar.bat" a la
rem  PC del hipodromo y ejecutar ahi iniciar.bat.
rem ---------------------------------------------------------------------

cd /d "%~dp0"

echo.
echo  [1/2] Intentando generar un unico Remates.exe con todo adentro
echo        (esa version no necesita .NET instalado en la PC destino).
echo.

dotnet publish src\Remates.Servidor -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:RestoreConfigFile=NuGet.publicar.config ^
  -o publicado

if not errorlevel 1 (
    echo.
    echo  LISTO. Quedo la carpeta "publicado" con Remates.exe adentro.
    echo  Esa PC no necesita tener .NET instalado.
    echo.
    pause
    exit /b 0
)

echo.
echo  No se pudo generar la version autocontenida (suele ser por falta de
echo  internet para bajar el runtime de Windows).
echo.
echo  [2/2] Generando la version liviana. Esta SI necesita el
echo        "Runtime de .NET 8" instalado en la PC donde va a correr:
echo        https://dotnet.microsoft.com/download/dotnet/8.0
echo.

dotnet publish src\Remates.Servidor -c Release -o publicado

if errorlevel 1 (
    echo.
    echo  Fallo la compilacion. Revisa que este instalado el SDK de .NET 8.
    pause
    exit /b 1
)

echo.
echo  LISTO. Quedo la carpeta "publicado".
echo  Acordate de instalar el Runtime de .NET 8 en la PC del hipodromo.
echo.
pause
