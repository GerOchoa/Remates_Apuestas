# Remates — sistema de apuestas por remate (Calcuta)

Sistema para un hipódromo: se configuran las carreras y sus caballos, se
venden remates (pozos) con el precio de cada caballo, se imprimen los
boletos, se carga el sport y se pagan los ganadores y los reintegros.

Reemplaza la base de Access original. Las reglas de negocio salieron del
análisis de esa base, que quedó documentado en
[`docs/reverse-engineering-mdb.md`](docs/reverse-engineering-mdb.md).

---

## Arrancar el sistema

**En la PC del hipódromo:** doble clic en `iniciar.bat`. Se abre una
ventana negra (dejala abierta: cerrarla apaga el sistema) y el navegador
con la aplicación.

**En las otras terminales** (los otros vendedores, la pagadora): abrir el
navegador y entrar a la dirección `http://LA-IP-DE-LA-PC:5000` que
aparece en la ventana negra y en la sección *Configuración*. No hay que
instalar nada en esas máquinas.

### La primera vez, en una PC con el SDK de .NET 8

```
publicar-windows.bat
```

Eso deja una carpeta `publicado` con un único `Remates.exe` que ya trae
todo adentro. Copiando `publicado` e `iniciar.bat` a la PC del hipódromo,
ahí no hace falta instalar .NET ni ninguna base de datos.

### Código de uso

La primera vez que se abre el sistema pide un **código de uso**
(`XXXX-XXXX`). Sin login todavía — es la forma liviana de este MVP de
dejar el sistema andando por un tiempo determinado. Lo genera el
desarrollador con una herramienta aparte (ver [`docs/generar-codigos-de-uso.md`](docs/generar-codigos-de-uso.md))
y no se puede fabricar desde la propia aplicación. El código queda
guardado en `datos/licencia.json` y sobrevive a un "Reiniciar datos"
(es de la instalación, no de la jornada).

---

## Cómo se usa

### 1. Configuración (Alt+6)

Nombre del hipódromo, **código de jornada** (es el prefijo del número de
boleto: con `192` los boletos salen `192-000001`), fecha, retención por
defecto y las **fichas** de carga rápida.

También, más abajo, cómo imprime **esta terminal** en particular: por el
navegador (de siempre, sirve con cualquier impresora instalada en
Windows), directo a una **impresora térmica** por RAW/ESC-POS sin
diálogo de por medio, o **repartido por caja/vendedor** (ver más abajo).
Esta preferencia es del navegador de cada PC — dos terminales pueden
tener cada una su propia impresora sin pisarse.

El ticket térmico lleva ahora un **código de barras CODE128** con el
número de boleto (para escanearlo en la pagadora) y deja más margen
antes de cortar el papel, para que no se pierda la última línea de
texto en impresoras que cortan muy al filo (se probó y se ajustó con
una impresora **Seiton** real).

#### Impresoras por caja/vendedor

Cuando se configuran **3 cajas/vendedoras**, cada una con su impresora
térmica propia, se puede elegir el modo **"Repartido por caja"**: cada
boleto sale automáticamente por la impresora de la caja que le
corresponde según el **caballo** jugado —

- Caja 1: caballos 1, 4, 7, 10, 13…
- Caja 2: caballos 2, 5, 8, 11, 14…
- Caja 3: caballos 3, 6, 9, 12, 15…

Si un remate tiene caballos de varias cajas, el ticket sale repartido:
cada caja imprime sólo los boletos de sus caballos. Esta configuración
(impresora de cada caja, y la opción de emergencia de abajo) es
**global**, no por terminal — se guarda una sola vez para todo el
sistema en Configuración.

Por si una de las 3 impresoras falla, hay una **impresora de
emergencia**: se elige una caja (1, 2 ó 3) y, mientras esté activada,
**todo** lo que se imprime sale por la impresora de esa caja, sin
importar el caballo. Se desactiva volviendo esa opción a "ninguna".

### 2. Cargar las carreras (Alt+3)

Una carrera por vez: número, nombre y la lista de caballos, un caballo
por línea con el formato `número nombre`:

```
1 Relámpago
2 Tormenta
3 Cometa
```

El botón **Generar** carga de una los números 1 al N si todavía no están
los nombres.

### 3. Vender remates (Alt+1)

Es la pantalla principal. Se arma el **pozo completo** y recién ahí se
graba todo junto:

1. Escribí el número de caballo → **Enter** salta al precio.
2. Escribí el precio (o tocá las fichas, que **suman**) → **Enter** carga
   el caballo y deja listo el siguiente.
3. Repetí para cada caballo. Si repetís un caballo, **se reescribe** su
   precio (no hace falta borrarlo antes).
4. **F2** graba el remate, imprime los boletos y deja la pantalla limpia
   para el pozo siguiente.

Los **números de boleto** quedan grandes en pantalla después de grabar, y
además se pueden buscar siempre desde *Boletos*.

### 4. Correcciones (Alt+2)

- Buscar cualquier boleto por su número, ver el detalle, **reimprimirlo**
  o **anularlo**.
- **Anular un pozo entero** desde la lista de remates (los boletos ya
  pagados nunca se tocan).

### 5. Retirar y reingresar caballos (Alt+3)

En el detalle de la carrera, cada caballo tiene su botón:

- **Retirar**: deja de estar disponible y todo boleto ya vendido sobre él
  pasa a **reintegro del 100%, sin comisión**.
- **Reingresar**: lo vuelve a poner en juego y **deshace** esos
  reintegros (salvo los que ya se hayan cobrado).

### 6. Sport y liquidación (Alt+3)

Se carga el resultado oficial: **1° obligatorio, 2° a 6° opcionales**
(hasta 6 puestos, igual que el sport de la cancha). El sistema liquida
**de una vez todos los pozos** de esa carrera, y en cada pozo paga al
boleto del **mejor puesto que tenga jugada ahí** — no hace falta que
haya boleto sobre el 1°: si nadie compró el 1° pero sí el 2°, cobra el
2°; si tampoco, se sigue probando hasta el 6°. Sólo si ninguno de los
puestos cargados tiene boleto en ese pozo se reintegra todo sin comisión
(nadie ganó ahí). Si el resultado se cargó mal, se puede **borrar el
sport** y volver a cargarlo, siempre que todavía no se haya pagado
ningún boleto de esa carrera.

### 7. Pagadora (Alt+4)

Se escribe el número de boleto, **Enter**, y la pantalla dice en grande
si **COBRA** y cuánto. **F2** confirma el pago, y automáticamente se abre
para imprimir un **comprobante de pago** (para el cajero — el ticket
original ya se lo llevó el apostador). Un boleto pagado no se puede
volver a pagar ni anular.

### 8. Reportes (Alt+5)

Elegís una **jornada** — la actual (en curso) o cualquiera archivada — y
un **alcance**: toda la reunión o una carrera puntual. **Ver / imprimir
reporte** abre una página lista para imprimir o guardar como PDF, con
el detalle de pozos, comisiones, pagos y boletos.

Si el alcance elegido es **una carrera puntual**, aparecen además dos
botones para el formato angosto (ticket, 80mm): **"Ver como ticket"**
abre el mismo reporte en una página lista para imprimir por el
navegador, e **"Imprimir por térmica"** lo manda directo, en ESC/POS,
a la impresora térmica configurada para esta terminal.

**Exportar CSV (Excel)** baja, para ese mismo alcance, un archivo con un
boleto por fila (número, carrera, remate, caballo, importe, retención,
estado, a cobrar, motivo, vendedor y fechas) listo para abrir en Excel:
separador `;`, decimales con coma y con acentos que se ven bien de
entrada, sin tocar ninguna opción de importación.

Cada vez que se reinicia para arrancar una jornada nueva, la jornada que
se cierra queda **archivada sola** (es el mismo respaldo automático de
siempre) y aparece en la lista de "Jornadas archivadas" para sacarle
reportes cuando haga falta, sin tener que guardar nada aparte.

---

## Atajos de teclado

| Atajo | Qué hace |
|---|---|
| `Alt+1` … `Alt+6` | Cambiar de sección |
| `Enter` | Pasar de caballo a precio, y cargar la jugada |
| `Ctrl+1` … `Ctrl+9` | Sumar la ficha 1ª, 2ª, … al precio |
| `F2` | Grabar el remate (en Venta) / pagar (en Pagadora) |
| `F3` | Ir a buscar un boleto |
| `F5` | Actualizar la lista de boletos |
| `Supr` | Sacar del pozo el caballo seleccionado |
| `Esc` | Limpiar los campos de carga |

---

## Las reglas de plata, en criollo

- **Pozo** = suma de lo apostado a cada caballo del remate.
- **Comisión del hipódromo** = pozo × retención.
- **Cobra el ganador** = pozo − comisión.
- La comisión se redondea a 2 decimales y el resto va entero al ganador,
  así **las dos partes suman siempre el pozo exacto**: no se pierde ni se
  inventa un peso por redondeo.
- **Caballo retirado**: devuelve el 100% de lo apostado, sin comisión, y
  esa plata **sale del pozo** (el ganador cobra sobre lo que quedó).
- **Queda un solo caballo en juego**: ese boleto también cobra el 100%
  sin comisión (no hubo competencia real).
- **Se paga al mejor puesto jugado**: si nadie compró el caballo que
  salió 1°, cobra el que salió 2° (si tiene boleto en ese pozo), y así
  hasta el 6°. Sólo si ninguno de los 6 tiene boleto ahí, se devuelve
  todo el pozo sin comisión.

Cada remate puede tener **su propia retención**, y en una misma carrera
puede haber **muchos remates**, uno atrás del otro.

---

## Los datos

Se guardan en archivos, en la carpeta `datos` al lado del programa:

| Archivo | Qué es |
|---|---|
| `datos/estado.json` | Todo el estado actual |
| `datos/bitacora.jsonl` | Una línea por operación (auditoría) |
| `datos/respaldos/` | Copias automáticas con fecha y hora |

No hace falta instalar ninguna base de datos. Cada guardado es **atómico**
(se escribe un archivo temporal y recién cuando está completo reemplaza al
definitivo), así que un corte de luz nunca deja el archivo a medio
escribir.

**Para arrancar una jornada nueva**: *Configuración → Reiniciar datos*.
Pide escribir `REINICIAR` para confirmar y **guarda un respaldo antes de
borrar**. Ese es el botón que faltaba cuando la base se llenó de datos de
prueba.

**Para volver atrás**: cerrar el sistema, copiar el archivo que quieras de
`datos/respaldos/` encima de `datos/estado.json` y volver a arrancar.

---

## Cómo está hecho

| Proyecto | Qué hace |
|---|---|
| `src/Remates.Dominio` | Las reglas de negocio, en C# puro y sin dependencias |
| `src/Remates.Almacen` | Guardado en archivos, atómico, con bitácora y respaldos |
| `src/Remates.Servidor` | El servidor web (API + la pantalla en `wwwroot` + ESC/POS + CSV) |
| `src/Remates.GeneradorDeCodigos` | Herramienta aparte para generar códigos de uso (no se distribuye) |
| `src/Remates.Tests` | Pruebas del dominio, el almacén, ESC/POS y la exportación CSV |
| `pruebas/` | Pruebas de la API y de la pantalla, con navegador real |

No usa ningún paquete de NuGet ni de npm: sólo lo que trae .NET 8. Eso
hace que compile y corra en cualquier lado sin depender de internet.

### Correr las pruebas

```
dotnet run --project src/Remates.Tests            # dominio, almacén, ESC/POS y CSV
node pruebas/formato.test.js                      # los números de la pantalla
dotnet run --project src/Remates.Servidor -- --puerto=5055 --sin-navegador --datos=/tmp/datos-prueba
node pruebas/api.test.js                          # la API de punta a punta
node pruebas/pantalla.test.js                     # la pantalla con un navegador real
```

Las dos últimas **reinician los datos** del servidor al que apuntan (y se
generan su propio código de uso de prueba si hace falta): usar siempre
una instancia de prueba, nunca la del hipódromo.

### Opciones al arrancar

```
Remates.exe --puerto=5000 --datos=C:\Remates\datos --sin-navegador
```

---

## ¿Hay que compilar cada vez?

No. `publicar-windows.bat` se corre **una sola vez** (en cualquier PC con
el SDK de .NET 8 e internet, no tiene que ser la del hipódromo) y deja
lista la carpeta `publicado` con `Remates.exe` adentro. De ahí en más,
esa carpeta **es** el programa: se copia a la PC del hipódromo junto con
`iniciar.bat` y se usa así, sin instalar nada más, sin SDK, sin internet
y sin volver a compilar — para siempre, hasta que haya una versión nueva
del sistema para actualizar (mismo paso: publicar una vez, copiar la
carpeta encima).

`iniciar.bat` primero busca esa carpeta `publicado`; sólo si no la
encuentra intenta correr desde el código fuente con `dotnet run` (eso sí
requiere el SDK instalado, y es más lento) — un plan B, no lo normal.

## Qué falta / próximos pasos

- Usuario y contraseña por terminal (hoy la terminal se identifica por el
  nombre que se le pone en Configuración; el código de uso es un candado
  para todo el sistema, no todavía por persona).
- Migrar los datos históricos de la base de Access.
- Si algún día el volumen lo justifica, cambiar el almacenamiento en
  archivos por PostgreSQL: sólo hay que reemplazar `Remates.Almacen`. El
  esquema ya diseñado quedó guardado en
  [`docs/db-postgresql-referencia`](docs/db-postgresql-referencia).

  dotnet run --project src/Remates.GeneradorDeCodigos -- fecha o dias
