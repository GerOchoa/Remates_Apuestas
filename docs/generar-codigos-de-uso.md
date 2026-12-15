# Generar códigos de uso (sólo para el desarrollador)

El sistema no tiene login todavía — el MVP para controlar por cuánto
tiempo puede usarse una instalación es un **código de uso** con fecha de
vencimiento, firmado offline. Este documento es para quien mantiene el
código (Ger), no para el operador del hipódromo.

## Cómo se genera

Con el SDK de .NET 8 instalado, desde la raíz del repositorio:

```
dotnet run --project src/Remates.GeneradorDeCodigos -- 30
```

El número son los días de vigencia desde hoy. También se puede pasar una
fecha exacta:

```
dotnet run --project src/Remates.GeneradorDeCodigos -- 2026-12-31
```

Sin argumentos, pregunta interactivamente. En los dos casos imprime el
código (`XXXX-XXXX`) y la fecha hasta la que vale — eso es lo que se le
manda al cliente para que lo escriba en la pantalla de activación.

## Cómo funciona (para no perder el hilo si hay que tocarlo)

Vive en `src/Remates.Dominio/CodigoDeUso.cs`. El código no es más que una
fecha de vencimiento (dos bytes, días desde el 1/1/2026) más una firma
`HMAC-SHA256` truncada a 3 bytes, todo codificado en Base32 (alfabeto de
Crockford, 32 caracteres — ojo si se lo toca: un alfabeto de menos de 32
caracteres revienta con `IndexOutOfRangeException` en algunos códigos sí
y en otros no, fue un bug real durante el desarrollo).

La validación (`CodigoDeUso.Validar`) no necesita internet ni ningún
servidor: sólo recalcula la firma con el mismo secreto y la compara. Por
eso el código se puede repartir por WhatsApp, mail, lo que sea, y
funciona en cualquier PC sin conexión.

**Limitación a propósito, para que quede clara:** la firma es simétrica
— el secreto vive adentro del propio ejecutable (`Remates.exe`). Alguien
que lo desarme con las herramientas correctas podría encontrar el
secreto y generar códigos propios. Para esta etapa (ponerle un tiempo de
prueba a una instalación, no una licencia comercial a prueba de todo)
alcanza. El día que haga falta más, esto se reemplaza por un login de
verdad contra un servidor.

Cambiar el secreto (`Secreto` en `CodigoDeUso.cs`) invalida **todos** los
códigos ya entregados — sólo hacerlo si hace falta y avisando que hay que
generar y mandar códigos nuevos.

## Por qué es una herramienta aparte

`Remates.GeneradorDeCodigos` no lo referencia `Remates.Servidor`, no lo
copia `publicar-windows.bat` y no hay ningún botón ni endpoint en la
aplicación que genere códigos. Así, quien tenga la aplicación (el
cliente) no tiene forma de generarse códigos propios sin vencimiento.
