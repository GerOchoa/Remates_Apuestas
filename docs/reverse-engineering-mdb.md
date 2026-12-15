# Reverse Engineering — Sistema de Remates Hípicos (Base_Apuestas_P2.mdb)

**Fecha del análisis:** 27/08/2026
**Fuente:** `Base_Apuestas_P2.mdb` (Access Jet4, creada 29/01/2009, con actividad hasta 26/08/2026)
**Herramientas usadas:** `mdbtools` (mdb-schema, mdb-queries, mdb-export, mdb-sql) sobre el archivo real + análisis estadístico de los datos contenidos.

> Este documento distingue explícitamente dos tipos de afirmaciones:
> - 🔵 **HALLAZGO** = observado directamente en el esquema, el SQL de las queries o los datos reales.
> - 🟠 **INFERENCIA** = deducido con alta confianza combinando varios hallazgos, pero no leído literalmente byte a byte (ver limitaciones §1.2).
> - 🟢 **PROPUESTA** = recomendación mía para el rediseño, no algo que exista en la MDB.

---

## 0. Resumen ejecutivo

`Base_Apuestas_P2.mdb` es una aplicación Access 100% construida con **Tablas + Consultas + Macros + Formularios/Informes** — **no contiene un solo módulo VBA** (la lista de "Modules" está vacía). Toda la lógica de negocio vive en 54 consultas y 18 macros que encadenan queries de acción (append/update/delete/make-table) con nombres explícitamente numerados (`0001-...` a `0006-...`), lo que en la práctica documenta su propio orden de ejecución.

El dominio **no es apuesta parimutuel clásica**: es un **remate/calcuta** de caballos. Los apostadores pujan un importe por un caballo; al cierre de la ronda ("remate") se suma el total apostado (*pozo*), se descuenta una retención (comisión) configurable, y el importe neto se paga al boleto del caballo que salió **1er puesto** en los resultados oficiales ("Sport"). Esto lo confirmé matemáticamente contra los 1.041 registros históricos y los 184 pagos reales del archivo (ver §4.2).

Hallazgos críticos para el rediseño: el `BOLETO_ID` depende de un contador `AUTONUMBER` de Access cuyo comportamiento de reseteo (propio de Jet4) puede producir **boletos duplicados** si la tabla de trabajo llega a vaciarse por completo; no hay ninguna clave foránea declarada entre las 11 tablas de negocio (integridad referencial cero); la cancelación de un boleto es una edición manual y libre sobre la tabla histórica sin ningún candado que impida cancelar algo ya pagado o pagar algo ya cancelado; y toda la concurrencia depende del locking de archivo compartido de Jet sobre la LAN, sin transacciones reales.

La recomendación tecnológica es **C#/.NET 8 + WPF + PostgreSQL**, con la lógica de negocio aislada en una librería de dominio compartida, por sobre Python/PySide6, principalmente por confiabilidad transaccional, madurez de impresión en Windows y mejor ergonomía para desarrollo asistido por IA (ver §12).

---

## 1. Metodología y limitaciones

### 1.1 Qué se pudo extraer con certeza
- Esquema completo de las 11 tablas de negocio (campos, tipos, valores por defecto, índices, claves).
- SQL completo de las 54 consultas guardadas (con su tipo real: Select/Append/Update/Delete/Make-Table, deducido del campo `Flags` de `MSysObjects`).
- Inventario completo de objetos: tablas, consultas, macros, formularios, informes (por nombre y tipo).
- Los datos reales contenidos (1.041 boletos históricos, 184 pagos, 75 registros de caballos, 48 resultados de Sport, etc.), que permitieron **validar empíricamente las fórmulas de negocio** reconstruyendo cálculos y comparándolos contra los importes reales guardados.

### 1.2 Qué NO se pudo extraer (limitación técnica real, no negociable)
- **El código interno de las 18 macros.** Access (desde 2000) compila las acciones de macro a opcodes binarios que remiten a una tabla de acciones interna del propio motor `msaccess.exe`; no se guardan como texto en el archivo. `mdbtools` no los decodifica (no existe una herramienta de código abierto que lo haga de forma confiable sin tener Access instalado). Por lo tanto, la secuencia exacta de pasos dentro de cada macro (p. ej. `Nuevo_Remate`, `Guardar Registro`) es una **inferencia** a partir de: el nombre del macro, el nombre y contenido de las consultas numeradas que aparentan ser sus pasos, los valores por defecto de las tablas, y el patrón de los datos reales. Está marcada como tal en todo el documento.
- **El diseño visual y el `RecordSource` exacto de varios formularios/informes** (Access tampoco guarda esas propiedades como texto plano recuperable con `mdbtools`; algunas sí se pudieron leer, otras no).
- Algunas consultas con JOINs complejos (p. ej. `Pagos01`, `Pagos02`, `Control1_Caballos_Sin_Sport`) se reconstruyeron con la cláusula `FROM tabla1,tabla2` pero **sin la condición `ON`/`WHERE` de cruce**, porque `mdbtools` no logra reconstruir esa parte del formato binario de Jet4 en esta versión. En estos casos usé los datos reales para inferir la condición de cruce con alta confianza (ver §4.2), pero no es una lectura literal del SQL.

**Recomendación antes de escribir una sola línea de la nueva app:** si todavía hay una PC con Access disponible, abrir el diseñador de macros de `Nuevo_Remate` y `Guardar Registro` una sola vez y comparar contra la inferencia de este documento (§5). Es 15 minutos que eliminan la principal fuente de incertidumbre de todo este análisis.

---

## 2. Mapa del sistema actual

### 2.1 Inventario de objetos

| Tipo | Cantidad | Nombres |
|---|---|---|
| Tablas de negocio | 11 | `dbo_Caballos`, `Dbo_Carrera_Actual`, `dbo_Estado`, `Dbo_Impresiones`, `dbo_Remates`, `dbo_Remates_Historico`, `dbo_Sport`, `Errores de pegado`, `Switchboard Items`, `dbo_Pagos`, `dbo_Remate_Actual` |
| Tablas de sistema Access | 10 | `MSysObjects`, `MSysACEs`, `MSysQueries`, `MSysRelationships`, `MSysAccessObjects`, `MSysAccessXML`, `MSysNavPaneGroup*` (3), `MSysNameMap` |
| Consultas | 54 | ver §3.3 y anexo |
| Macros | 18 | ver §5 |
| Formularios | 14 | `Panel de control`, `Menu`, `Carga_Apuestas`, `Carga_Caballos`, `Carga Sport`, `Consulta_Sport`, `Impresion_T1`, `Impresion_T2`, `Impresion_T3`, `Pagos`, `Cancelacion`, `Reimpresion_Boletos`, `Z3-Reimprime_Boletos`, `Integridad de Datos` |
| Informes | 4 | `Consulta Boletos Cancelados`, `Listado Boletos Jugados`, `Listado de Boletos a Pagar`, `Listado de Boletos Pagos` |
| Módulos VBA | **0** | (confirmado — no existen) |

🔵 **HALLAZGO:** `MSysRelationships` no contiene ninguna relación entre tablas de negocio (sólo relaciones internas del panel de navegación de Access). **No hay una sola clave foránea declarada en toda la base.** Toda la integridad referencial actual es de facto/por convención, no está impuesta por el motor.

### 2.2 Los "nombres numerados" son la Rosetta Stone del sistema

Seis consultas están numeradas `0001-` a `0006-` con nombres descriptivos en español. Esto no es casualidad: es casi con certeza el propio autor documentando el orden de ejecución del cierre de un remate:

| # | Nombre | Tipo real (por `Flags`) | Qué hace |
|---|---|---|---|
| 0001 | `Cierra Remate_Al_Historico` | **Append** (Flags=72) | Copia todas las filas de `dbo_Remates` (la tabla de trabajo "abierta") a `dbo_Remates_Historico` |
| 0002 | `Cierra Remate_Limpia Tabla` | **Delete** (Flags=40) | Borra de `dbo_Remates` sólo las filas con `NRO_CARRERA <> 0` |
| 0003 | `Crea Ultimo Remate` | **Make-Table** (Flags=88) | Recrea `dbo_Remate_Actual` con `NRO_REUNION=192` fijo y `Ultimo = MAX(NRO_REMATE)+1` de histórico |
| 0004 | `Crea_Boleto_ID` | **Update** (Flags=48) | `dbo_Remates.BOLETO_ID = "P2-00" & [INDEX]` |
| 0005 | `Actualiza Carrea` (sic) | **Update** (Flags=48) | `dbo_Remates.NRO_CARRERA = Dbo_Carrera_Actual.CARRERA_ACTUAL` (cruce sin filtro → aplica a toda la tabla) |
| 0006 | `Actualiza Nro Remate` | **Update** (Flags=48) | `dbo_Remates.NRO_REMATE = dbo_Remate_Actual.Ultimo` (ídem) |

El tipo de cada consulta (Select/Append/Update/Delete/Make-Table) **no** viene en el SQL reconstruido por `mdbtools`: lo obtuve decodificando el campo `Flags` de `MSysObjects` (`Flags − (Flags mod 16)` da el tipo base según la enumeración estándar de DAO: 0=Select, 32=Delete, 48=Update, 64=Append, 80=MakeTable) y verificándolo contra el nombre y el propósito evidente de cada consulta. Esto es 🔵 hallazgo técnico, no está en ningún lado documentado dentro del archivo.

---

## 3. Modelo de datos detectado

### 3.1 Diagrama conceptual

```
Dbo_Carrera_Actual (singleton: carrera activa)      dbo_Remate_Actual (singleton: último Nº remate)
        │                                                     │
        └──────────────┬──────────────────────────────────────┘
                        ▼
                  dbo_Remates  ── (tabla de TRABAJO, sólo el remate abierto) ──┐
                        │  al cerrar remate (macro Nuevo_Remate):              │
                        │  0001 Append → 0002 Delete                          │
                        ▼                                                     │
              dbo_Remates_Historico  ◄── ledger append-only, fuente de verdad ─┘
                    │        │
        (por CABALLO)│        │(agrupado por REUNION+CARRERA+REMATE)
                    ▼        ▼
              dbo_Caballos   cálculo de pool → dbo_Pagos ◄── dbo_Sport (resultados, PUESTO=1 = ganador)
           (catálogo + habilitado/
            deshabilitado = "escrachado")

dbo_Estado (lookup Habilitado/Deshabilitado, texto libre, sin FK)
Dbo_Impresiones (mapa fijo CABALLO → TERMINAL_ID → USER, para las 3 impresoras de venta)
```

### 3.2 Tablas — detalle campo por campo

#### `dbo_Remates` — tabla de trabajo (remate/carrera en curso, no cerrado)
| Campo | Tipo | Default | Notas |
|---|---|---|---|
| `NRO_REUNION` | Double | **192** | 🔵 hardcodeado como default en 4 tablas distintas — ver riesgo §9.6 |
| `CABALLO` | Long | 0 | número de caballo participante |
| `IMPORTE` | Double | 0 | monto apostado |
| `RETENCION` | Double | **0.3** | tasa de comisión — 🔵 en los datos reales aparece 0.3, 0.25, 0.2 y 0.15 según la época → es editable a mano en el diseño de tabla, no es un parámetro de configuración real |
| `INDEX` | Long | — | **AUTONUMBER** (confirmado: `mdb-schema … mysql` lo emite como `auto_increment unique`). Es la única columna verdaderamente auto-generada de todo el sistema |
| `FECHA` | DateTime | `DateSerial(Year(Now()),Month(Now()),Day(Now()))` | fecha del día |
| `F_CARGA` | DateTime | `Now()` | timestamp de carga |
| `BOLETO_ID` | Text(50) | — | se completa **después** de guardar el registro, vía la query 0004 |
| `NRO_CARRERA` | Long | 0 | se completa vía query 0005 |
| `NRO_REMATE` | Long | 0 | se completa vía query 0006 |

Índices reales: `UNIQUE INDEX` sobre `INDEX`; índice simple (no único) sobre `BOLETO_ID`; **"PK"** compuesta sobre `(NRO_REUNION, CABALLO)` — 🔵 esto implica que en la tabla de trabajo **sólo puede existir una fila abierta por caballo a la vez** (consistente con la semántica de remate/calcuta: un caballo se "vende" una vez por ronda).

#### `dbo_Remates_Historico` — ledger append-only (fuente de verdad)
Mismos campos que `dbo_Remates` más `CANCELADO` (Boolean NOT NULL). `INDEX` aquí **no** es autonumber, es un entero plano copiado desde `dbo_Remates.INDEX` al archivar. PK compuesta: `(NRO_REUNION, NRO_CARRERA, NRO_REMATE, CABALLO, BOLETO_ID)`.

En los datos reales: **1.041 filas**, todas `NRO_REUNION=192`, `CANCELADO=0` (sin ningún caso cancelado en este snapshot), cubriendo 8 carreras. `NRO_REMATE` va de 1 a 183 **de forma continua a través de las 8 carreras** (carrera 1: remates 1–24; carrera 2: remates 25–44; … carrera 8: remates 162–182), lo cual confirma 🟠 que "remate" es un **contador global del día**, no algo que se reinicia por carrera: cada remate es una "tanda" o ronda de cierre que agrupa varias apuestas sobre varios caballos simultáneamente (24, 20, 23… rondas por carrera, cada una con varios boletos), y una misma carrera puede tener múltiples remates sucesivos mientras se sigue vendiendo antes de la largada.

#### `dbo_Pagos` — liquidación
| Campo | Tipo | Notas |
|---|---|---|
| `NRO_REUNION`,`NRO_CARRERA`,`NRO_REMATE`,`BOLETO_ID`,`CABALLO` | — | identifican el boleto ganador |
| `APUESTA` | Double | **importe neto a pagar** (ver fórmula §4.2) |
| `HIPODROMO` | Double | **comisión retenida** |
| `PAGADO` | Boolean NOT NULL | flag de pago efectuado |
| `ORIGEN` | Text(50) | `"PAGOS"` (pago normal), `"RETIRADOS"` (reintegro por caballo escrachado), `"UNICO"` (reintegro por quedar un solo caballo habilitado) |

PK compuesta: `(NRO_REUNION, NRO_CARRERA, NRO_REMATE, BOLETO_ID)`. En los datos reales: 184 filas — 180 `PAGADO=1/ORIGEN=PAGOS`, 3 `PAGADO=1/ORIGEN=RETIRADOS`, 1 `PAGADO=0/ORIGEN=PAGOS` (un pago pendiente real, es lo que muestra hoy la consulta `Boletos a Pagar`). Sin duplicados de `BOLETO_ID` en esta muestra.

#### `dbo_Caballos` — catálogo de participantes
`(Reunion, Carrera, Caballo, Estado)`, PK `(Reunion,Carrera,Caballo)`. `Estado` es texto libre (`"Habilitado"`/`"Deshabilitado"`, con variantes de mayúsculas en distintas queries — Access compara sin distinguir mayúsculas, así que funciona, pero es un olor a código). 75 filas en la muestra. `Deshabilitado` = caballo escrachado/retirado de la carrera.

#### `dbo_Sport` — resultados oficiales
`(NRO_CARRERA, PUESTO, CABALLO)`, PK `(NRO_CARRERA, PUESTO)`. **No tiene `NRO_REUNION`** — otra confirmación de que el sistema está pensado para una sola reunión activa a la vez. 48 filas (6 puestos × 8 carreras). El ganador de cada carrera es la fila con `PUESTO=1`.

#### `Dbo_Impresiones` — mapa fijo caballo→terminal→vendedor
`(CABALLO, TERMINAL_ID, USER)`, PK `(CABALLO)`. 20 filas, ciclando 1-2-3-1-2-3… → **cada terminal de venta imprime únicamente los boletos de un subconjunto fijo de números de caballo** (round-robin estático, precargado hasta el caballo 20). Ver §7.

#### `Dbo_Carrera_Actual` / `dbo_Remate_Actual` — singletons de configuración runtime
Una fila cada una: `(REUNION=192, CARRERA_ACTUAL=8)` y `(NRO_REUNION=192, Ultimo=183)` en el snapshot actual. Son los "punteros" que las queries 0005/0006 usan para timbrar cada nueva venta con la carrera y el remate vigentes.

#### `dbo_Estado` — lookup, 2 filas: `"Deshabilitado"`, `"Habilitado"`. Sin FK real hacia `dbo_Caballos.Estado`.

#### `Errores de pegado` y `Switchboard Items`
🔵 `Errores de pegado` ("errores de pegado" = restos de un Ctrl+V accidental) tiene 9 filas, todas fechadas 23/11/2014, dos de ellas completamente vacías. Es basura de desarrollo abandonada hace 12 años — candidata directa a **no migrar**. `Switchboard Items` tiene una sola fila por defecto: la navegación real de la app no usa el Switchboard Manager de Access, usa el formulario custom `Panel de control`.

### 3.3 Consultas — resumen por función

Las 54 consultas se agrupan claramente en 7 familias funcionales (detalle completo del SQL reconstruido en el Anexo A):

1. **Cierre de remate** (0001–0006, descriptas arriba).
2. **Venta / impresión de boleto**: `Participantes_Para_Boleto`, `Para_Impimir_Pozos`, `Impresion_T1/T2/T3` y sus subconsultas `~sq_c…` — arman el contenido del ticket (caballo, importe, pozo acumulado, a pagar estimado) filtrado por terminal.
3. **Cálculo de pagos**: `Pagos01` → `Pagos02` → `Pagos03_Determina_Importe Pagos` → `Pagos04_Retirados` → `Pagos05` → `Pagos06_Anexa Unico` (ver fórmula validada en §4.2).
4. **Integridad de datos**: `Control1_Caballos_Sin_Sport` (apuestas sobre caballos sin resultado cargado — bloqueante para pagar), `Sport Caballos Repetidos` (resultados duplicados).
5. **Cancelación / reimpresión**: `Consulta Boletos Cancelados`, `Elimina Apuestas` (delete físico paramétrico — riesgoso), `Z1-Reimpresiones - Participan`, `Z2-Agrupa_Importes_Reimpresion`, `Z3-Reimprime_Boletos`.
6. **Reportes / exportación contable**: `Exporta Venta_Pagos`, `Exporta_Reporte`, `Total_ Cancelados`, `Total_Pagos_Ret`, `Listado de Boletos a/Pagos`.
7. **Carga de datos maestros**: `Carga_Caballos`, `Caballos_Habilitados`, `Caballos por puesto`, `Consulta Caballos Con Sport`, `Carga Sport`.

---

## 4. Reglas de negocio detectadas

### 4.1 Generación e integridad de `BOLETO_ID`

🔵 **Fórmula exacta (query `0004-Crea_Boleto_ID`):** `BOLETO_ID = "P2-00" & [INDEX]`, donde `INDEX` es el autonumber de `dbo_Remates`. Es concatenación literal, **sin padding real** (no es `Format(INDEX,"0000")`): por eso en los datos reales conviven `P2-001` (index=1), `P2-0063` (index=63) y `P2-001032` (index=1032) — longitudes distintas. 🟠 Esto es un problema para código de barras/escaneo de tickets en la reimpresión.

🔴 **Riesgo crítico de integridad (hallazgo + inferencia combinados):** en Jet4 (el formato de este `.mdb`, confirmado con `mdb-ver` → `JET4`), un campo AutoNumber **reincide desde 1** si la tabla queda completamente vacía. La query `0002-Cierra Remate_Limpia Tabla` borra `dbo_Remates` sólo `WHERE NRO_CARRERA<>0` — es decir, **deja adrede** cualquier fila con `NRO_CARRERA=0` sin borrar. 🟠 Esto es casi con certeza una salvaguarda deliberada (o accidental que terminó funcionando como tal) para que la tabla nunca quede 100% vacía y el autonumber no se reinicie. Es frágil: si alguna vez la tabla se vacía por completo (limpieza manual, `Errores de pegado` sugiere que ya hubo intervenciones manuales en el pasado, compactación de la base, etc.), el próximo `INDEX` vuelve a 1 y **se generan `BOLETO_ID` duplicados de años anteriores** (`P2-001` ya existe en el histórico de 2002/2009). No hay ninguna restricción `UNIQUE` sobre el campo de texto `BOLETO_ID` en sí — sólo hay un índice no-único para búsqueda rápida. La unicidad real depende 100% de que el autonumber nunca se reinicie.

### 4.2 Cálculo de importes, pozo y retención (validado matemáticamente contra datos reales)

🔵 **Fórmula confirmada** reconstruyendo el pool desde `dbo_Remates_Historico` y comparándolo con `dbo_Pagos` real:

```
POZO(reunion,carrera,remate)     = SUM(IMPORTE)  de todas las apuestas de ese remate
COMISION ("HIPODROMO")           = POZO × RETENCION
A_PAGAR  ("APUESTA")             = POZO − COMISION  =  POZO × (1 − RETENCION)
BOLETO GANADOR                    = el boleto cuyo CABALLO tiene PUESTO = 1 en dbo_Sport para esa CARRERA
```

**Verificación con datos reales (carrera 1, remate 1):** boletos `P2-001..P2-004` con importes 500+500+500+500 = pozo 2000, retención 0.25 → comisión 500, a pagar 1500. El boleto ganador registrado es `P2-003` (caballo 3) con `APUESTA=1500, HIPODROMO=500` en `dbo_Pagos` — **coincide exactamente**. Repetido para remate 2 (pozo 3000, retención 0.25 → a pagar 2250, comisión 750; boleto ganador `P2-007`, `APUESTA=2250 HIPODROMO=750` en `dbo_Pagos`) — **coincide exactamente**. Esto confirma la fórmula con evidencia dura, no sólo por el nombre de las queries.

Sobre 184 pagos reales del archivo: total histórico pagado (`APUESTA`) = **$2.548.245**, total retenido (`HIPODROMO`) = **$1.002.855**.

### 4.3 Caballo escrachado / retirado (`Estado = "Deshabilitado"`)

🔵 Query `Pagos04_Retirados`: para apuestas **no canceladas** sobre un caballo **deshabilitado** en la carrera a procesar, se genera en `dbo_Pagos` un reintegro por el **importe original completo** (`IMPORTE`, sin descuento) con **comisión $0** y `ORIGEN="RETIRADOS"`. Es decir: si el caballo que compraste es retirado antes de correr, te devuelven la plata completa, sin que el hipódromo se quede con nada.

### 4.4 Regla del "único habilitado"

🔵 `Pagos05` cuenta, por remate, cuántas apuestas activas quedan sobre caballos habilitados. `Pagos06_Anexa Unico`: si ese conteo da **1** (sólo quedó un caballo en carrera, todos los demás escrachados), se reintegra el importe completo sin comisión, con `ORIGEN="UNICO"` — 🟠 lógica de "no hay competencia real, no corresponde retener comisión". Regla de negocio no evidente que hay que preservar explícitamente en el rediseño.

### 4.5 Estados de boletos y prevención de pagos duplicados (tal cual existe hoy)

🔵 No existe una columna "Estado" explícita en el boleto. El estado real es la combinación implícita de: ¿está en `dbo_Remates` (abierto) o en `dbo_Remates_Historico` (cerrado)? ¿`CANCELADO`? ¿tiene fila en `dbo_Pagos`? ¿`PAGADO`?

La prevención de doble pago se apoya en dos mecanismos, **ninguno robusto**:
1. La consulta `Boletos a Pagar` sólo lista `WHERE PAGADO=No` — es un filtro de UI, no una restricción de base de datos.
2. La PK compuesta de `dbo_Pagos` evita insertar dos veces la misma fila exacta — pero no evita que dos operadores marquen `PAGADO=Sí` "al mismo tiempo" sobre la misma fila ya existente sin chocar, porque Access/Jet con locking optimista por registro no serializa ese `UPDATE` como una transacción atómica de negocio (leer estado → decidir → escribir no está protegido).

🔴 **No encontré ninguna validación cruzada que impida cancelar un boleto ya pagado, ni pagar un boleto ya cancelado.** El formulario `Cancelacion` está atado directamente (`SELECT * FROM dbo_Remates_Historico`, sin filtro) a la tabla histórica completa — permite editar `CANCELADO` libremente sobre cualquier fila, sin cruce con `dbo_Pagos`. En los datos actuales no hay overlap entre cancelados y pagados (0 cancelados en esta muestra), así que el riesgo nunca se manifestó en los datos que tengo, pero **estructuralmente el candado no existe**.

---

## 5. Flujo funcional completo

🟠 Reconstruido combinando nombres de macro, las 6 queries numeradas, defaults de tabla y datos reales (ver limitación §1.2 — no leído del bytecode del macro).

```
1. CONFIGURACIÓN DEL DÍA
   Panel de control → Carga_Caballos (form): carga dbo_Caballos por Reunion/Carrera
   Carga Sport (form/macro "Carga Sport"): carga participantes en dbo_Sport si aplica
   Se fija Dbo_Carrera_Actual.CARRERA_ACTUAL (macro "Crea Carrera Actual" = Delete+Append
   sobre el singleton) al iniciar cada carrera.

2. VENTA (form Carga_Apuestas)
   Operador ingresa CABALLO + IMPORTE → macro "Guardar Registro":
     a) guarda la fila en dbo_Remates (dispara el AUTONUMBER de INDEX)
     b) corre 0005 (estampa NRO_CARRERA desde Dbo_Carrera_Actual)
     c) corre 0006 (estampa NRO_REMATE desde dbo_Remate_Actual.Ultimo)
     d) corre 0004 (genera BOLETO_ID = "P2-00"&INDEX)
     e) dispara Imprime_T_1 / T_2 / T_3 según a qué terminal está
        asignado ese CABALLO (tabla Dbo_Impresiones)

3. IMPRESIÓN DEL BOLETO (3 impresoras de venta)
   Cada terminal (1/2/3) imprime SÓLO los boletos de los caballos que
   tiene asignados en Dbo_Impresiones, mostrando además el pozo corriente
   (Para_Impimir_Pozos: SUM(IMPORTE) y SUM(IMPORTE*(1-RETENCION)) del
   remate abierto) — el apostador ve el pozo acumulado al momento de comprar.

4. CIERRE DE REMATE (macro Nuevo_Remate, disparado manual u operativamente
   cada cierta cantidad de ventas/tiempo — NO al final de cada carrera)
     0001 Append dbo_Remates → dbo_Remates_Historico
     0002 Delete dbo_Remates WHERE NRO_CARRERA<>0  (deja basura para
          evitar reset del autonumber)
     0003 Make-Table dbo_Remate_Actual = MAX(NRO_REMATE histórico)+1
   Puede haber MÚLTIPLES remates dentro de la misma carrera (confirmado:
   carrera 1 tuvo 24 remates, carrera 7 tuvo 32).

5. CARGA DE RESULTADOS (form Carga Sport / Consulta_Sport)
   dbo_Sport recibe PUESTO 1..6 por caballo y carrera.
   Controles previos: Control1_Caballos_Sin_Sport (apuestas sin resultado
   cargado) y Sport Caballos Repetidos (resultados duplicados) — corridos
   desde el form "Integridad de Datos" antes de habilitar el pago.

6. CÁLCULO DE PAGOS (macro "Procesa Pagos")
     Pagos01: por boleto, cruza historico+sport+caballos → PUESTO,
              IMPORTE*(1-RETENCION), IMPORTE*RETENCION
     Pagos02: agrupa por remate → APUESTA, HIPODROMO totales del pozo
     Pagos03: aparea el boleto ganador (PUESTO=1) con los totales → 
              inserta en dbo_Pagos (ORIGEN="PAGOS")
     Pagos04_Retirados: reintegra 100% a boletos de caballos escrachados
     Pagos05 + Pagos06_Anexa Unico: reintegra 100% si sólo queda 1
              caballo habilitado (sin comisión)

7. PAGO (form Pagos)
   Lista dbo_Pagos WHERE PAGADO=No ("Boletos a Pagar"). Operador de la
   pagadora busca el boleto, confirma (macro "Confirma Pagos" → 
   Actualiza_Pagos: UPDATE PAGADO=Sí), imprime comprobante en la
   impresora de pago.

8. CANCELACIÓN (form Cancelacion)
   Edición directa y manual de CANCELADO=Sí sobre dbo_Remates_Historico
   (macro "Confirma_Cancelaciones"). Sin cruce con dbo_Pagos.

9. REIMPRESIÓN (form Reimpresion_Boletos / Z3-Reimprime_Boletos)
   Reconstruye el ticket desde dbo_Remates_Historico (fuente durable,
   no la tabla de trabajo) agrupando importes con
   Z1-Reimpresiones-Participan / Z2-Agrupa_Importes_Reimpresion.

10. CIERRE DEL DÍA / EXPORTACIÓN CONTABLE
    Exporta Venta_Pagos / Exporta_Reporte hacia Excel u otro destino,
    excluyendo (poniendo en 0) apuestas canceladas o sobre caballos
    deshabilitados. Total_Pagos_Ret / Total_ Cancelados para
    conciliación. No hay evidencia de un proceso automático de purga
    de dbo_Remates_Historico entre reuniones — parece manual (por eso
    el histórico actual sólo tiene 1.041 filas de la reunión vigente,
    no años de datos).
```

---

## 6. Estados de boletos y prevención de duplicados — evaluación

| Mecanismo actual | Qué protege | Qué NO protege |
|---|---|---|
| `INDEX` autonumber único | Un `BOLETO_ID` no se repite **mientras el autonumber nunca resetee** | El reset del autonumber tras vaciado completo de tabla (§4.1) |
| PK compuesta en `dbo_Pagos` | No insertar dos filas de pago idénticas para el mismo boleto | Dos operadores editando `PAGADO` en la misma fila existente "al mismo tiempo" (no hay transacción/lock explícito) |
| Filtro `PAGADO=No` en la query de listado | Que la UI no muestre boletos ya pagados | Que alguien pague por otra vía (form de edición directa) un boleto ya pagado |
| Ninguno | — | Cancelar un boleto ya pagado, o pagar un boleto cancelado — **no hay cruce validado entre `CANCELADO` y `PAGADO` en ningún lado del sistema actual** |

---

## 7. Lógica de las 3 impresoras de venta y la de pago

🔵 **Venta:** `Dbo_Impresiones (CABALLO, TERMINAL_ID, USER)` es una tabla de **asignación estática pre-cargada**, no un cálculo dinámico: caballo 1→Terminal 1/Vendedor1, 2→T2/Vendedor2, 3→T3/Vendedor3, 4→T1/Vendedor1… round-robin de a 3, precargada hasta el caballo 20. Las queries `Impresion_T1/T2/T3` filtran `Dbo_Impresiones.TERMINAL_ID = N` para que cada terminal sólo vea (e imprima) los boletos de sus caballos asignados, y les agregan el pozo corriente (`Para_Impimir_Pozos`). 🟠 Esto implica que el operador de cada terminal físicamente sólo puede cargar ventas de "sus" caballos — probablemente para repartir la carga de trabajo entre 3 vendedores en paralelo sin pisarse. Es una tabla de configuración que **hay que mantener a mano** y que **tiene un límite duro de 20 caballos** precargados (una carrera con más de 20 participantes no tendría asignación, aunque en hípica real rara vez se supera ese número).

🔵 **Pago:** un único formulario/impresora, sin la lógica de reparto — coherente con "1 PC pagadora + 1 impresora" en la arquitectura objetivo.

---

## 8. Procesos de cierre e histórico

Ya cubiertos en el flujo (§5, pasos 4 y 10). Puntos a destacar:

- 🔵 El **histórico es append-only** por diseño (nunca se hace `UPDATE` sobre `dbo_Remates_Historico` salvo el flag `CANCELADO`, y nunca se borra salvo con la utilidad manual `Elimina Apuestas`, que borra por `NRO_REMATE` sin ningún respaldo/auditoría — riesgo, ver §9).
- 🔵 No hay un concepto de "cierre de jornada/reunión" que archive `dbo_Remates_Historico` a una tabla de años anteriores — la existencia de la tabla basura `Errores de pegado` con datos de 2014 sugiere que la limpieza entre reuniones se hace **a mano**, probablemente exportando a Excel primero (`Exporta_Reporte`) y borrando después.

---

## 9. Problemas y riesgos del diseño actual

1. **🔴 Reset de AutoNumber → colisión de `BOLETO_ID`.** El riesgo más serio del sistema (§4.1). Un simple vaciado total de `dbo_Remates` (accidental o durante mantenimiento) puede volver a generar `P2-001`, `P2-002`… ya usados, con el consiguiente riesgo de pagar dos veces boletos con el mismo identificador.
2. **🔴 Sin integridad referencial.** Cero FKs entre 11 tablas de negocio. Nada impide un `dbo_Pagos` apuntando a un `BOLETO_ID` que no existe en `dbo_Remates_Historico`, o un `dbo_Remates.CABALLO` que no está en `dbo_Caballos`.
3. **🔴 Cancelación sin candado cruzado con pago.** Form `Cancelacion` editando la tabla histórica sin filtro ni validación (§4.5, §6).
4. **🔴 Concurrencia basada en archivo compartido Jet sobre LAN.** Access/Jet sobre un `.mdb` compartido por red es célebre por corromperse ante cortes de energía/red a mitad de escritura, y su locking es pesimista a nivel de página, no transaccional a nivel de negocio — no hay forma de garantizar "leer estado, decidir, escribir" como unidad atómica sin código adicional (que aquí no existe, porque no hay VBA).
5. **🟠 `RETENCION` como `DEFAULT` de columna editado a mano.** Los valores reales (0.3, 0.25, 0.2, 0.15) sugieren que cada vez que cambia la comisión, alguien entra al diseño de tabla en Access y cambia el `DEFAULT` — no hay pantalla de configuración, no hay historial de cuándo cambió ni por qué.
6. **🟠 `NRO_REUNION=192` hardcodeado como default en 4 tablas distintas** (`dbo_Remates`, `Dbo_Carrera_Actual`, `dbo_Remate_Actual`, muestra de `dbo_Caballos`). El archivo `Errores de pegado` (de 2014) tiene `NRO_REUNION=77`, confirmando que el número de reunión sí cambia entre jornadas reales — pero el mecanismo para cambiarlo hoy es editar a mano el `DEFAULT` de cada tabla. Sistema pensado para **una sola reunión activa a la vez**, sin multi-tenant real.
7. **🟠 `BOLETO_ID` de longitud variable** sin padding (`P2-1` vs `P2-001032`), problemático para lectura óptica/código de barras en tickets impresos.
8. **🟠 `Elimina Apuestas`: delete físico paramétrico sin auditoría** sobre el histórico — cualquier error de tipeo en el parámetro borra un remate completo sin registro de quién ni cuándo.
9. **🟡 Texto libre para estados** (`"Habilitado"/"HABILITADO"/"habilitado"`, sin FK a `dbo_Estado`) — funciona hoy porque Access compara sin distinguir mayúsculas, pero es frágil ante portabilidad (PostgreSQL sí distingue mayúsculas por defecto) y ante nuevas variantes mal tipeadas.
10. **🟡 Objetos de desarrollo abandonados en producción**: `Errores de pegado`, `Temp`, `Macro1`, `Macro2`, `Test de Impresion`, `Crea Carrera Actual -Elimina` (probablemente una versión vieja reemplazada).
11. **🟡 Sin autenticación real.** `Dbo_Impresiones.USER` es sólo una etiqueta fija por terminal ("Vendedor1/2/3"), no un login — no hay trazabilidad confiable de qué persona operó cada venta o pago.
12. **🟡 Sin manejo de fallos de impresión.** No hay tabla de "intentos de impresión" ni estado de "impreso/no impreso" — si la impresora se traba a mitad de un ticket, no queda registro sistemático de si el cliente se llevó o no su comprobante (más allá de poder reimprimir manualmente desde el histórico, lo cual sí está bien resuelto — ver Fortalezas).
13. **🟡 Calidad de datos históricos**: la mayoría de `FECHA` en el histórico actual está fijada en `01/01/02` (fecha por defecto rota, probablemente por reloj del sistema mal configurado en algún momento de la vida del sistema), mientras que `F_CARGA` de las filas más recientes sí tiene timestamps reales (26/08/2026) — para migración de datos hay que preferir `F_CARGA` sobre `FECHA` como fecha confiable.

### Fortalezas a reconocer (no todo es para tirar)
- Separación **tabla de trabajo vs. histórico append-only** es un patrón sólido (staging + ledger), vale la pena conservar el concepto.
- La reimpresión lee siempre del histórico, no de estado transitorio — buen instinto de diseño.
- El reparto fijo de caballos por terminal evita colisiones de impresión entre vendedores sin necesitar coordinación en tiempo real.
- Las reglas de reintegro (escrachado, único habilitado) están bien pensadas y consistentemente aplicadas en los datos reales.

---

## 10. Qué migrar tal cual / qué rediseñar / qué eliminar

| Elemento | Decisión | Justificación |
|---|---|---|
| Jerarquía Reunión → Carrera → Remate | 🟢 Migrar el **concepto**, no la implementación (defaults hardcodeados → parámetro real de configuración) | Es coherente con el negocio y con los datos reales |
| Fórmula pozo/retención/pago | 🟢 Migrar tal cual, ya validada matemáticamente (§4.2) | Núcleo del negocio, probado contra datos reales |
| Reglas de reintegro (escrachado / único) | 🟢 Migrar tal cual | Bien definidas y consistentes |
| Reparto fijo caballo→terminal | 🟢 Migrar el concepto, rediseñar como tabla de configuración editable en UI (no hardcode a 20 caballos) | Concepto útil, implementación rígida |
| `BOLETO_ID = "P2-00"&INDEX` | 🔴 Rediseñar completo | Formato inconsistente + riesgo de colisión (§4.1); reemplazar por secuencia transaccional de PostgreSQL + formato fijo con padding, o identificador compuesto reunión-carrera-secuencial |
| Estados de boleto (implícitos) | 🔴 Rediseñar como máquina de estados explícita (`VENDIDO → CERRADO → GANADOR/PERDEDOR/REINTEGRO → PAGADO` / `CANCELADO`, con transiciones válidas restringidas por constraint) | Hoy es implícito y sin candados cruzados (§4.5, §6) |
| Tabla de trabajo vs. histórico (2 tablas físicas) | 🔴 Rediseñar como **una sola tabla** de boletos con columna `estado`, en vez de mover filas entre dos tablas | El "cierre de remate" puede ser un simple `UPDATE` de estado en PostgreSQL con transacción real, sin el riesgo de Append+Delete de Access |
| Integridad referencial | 🔴 Rediseñar con FKs reales, constraints `CHECK`, `UNIQUE` | Hoy no existe ninguna |
| Cancelación | 🔴 Rediseñar con validación transaccional (no permitir cancelar si `PAGADO`, no permitir pagar si `CANCELADO`) | Hoy no hay ningún candado (§4.5) |
| `Elimina Apuestas` (delete físico) | 🔴 Eliminar; reemplazar por anulación auditada (soft-delete con motivo y usuario) | Riesgo de pérdida de datos sin trazabilidad |
| `Errores de pegado`, `Temp`, `Macro1/2`, `Test de Impresion` | ⚫ Eliminar, no migrar | Basura de desarrollo sin valor de negocio |
| `Switchboard Items` | ⚫ Eliminar | No se usa (navegación real es un form custom) |
| Retención configurable por `DEFAULT` de columna | 🔴 Rediseñar como parámetro de configuración con historial (tabla de tasas vigentes por período) | Hoy se edita a mano sin trazabilidad |
| `NRO_REUNION` hardcodeado en defaults | 🔴 Rediseñar como parámetro de sesión/turno explícito, no default de tabla | Multi-reunión real sin editar esquema |
| Autenticación de operador | 🔴 Agregar (no existe) | Trazabilidad de venta/pago por persona |

---

## 11. Arquitectura destino recomendada

Sobre la base pedida (1 PC vendedora + 3 impresoras, 1 PC pagadora + 1 impresora, LAN compartida, alta confiabilidad ante concurrencia/cortes/fallas de impresión):

```
┌─────────────────────────┐        ┌─────────────────────────┐
│   PC VENDEDORA (WPF)     │        │   PC PAGADORA (WPF)      │
│  - 3 "puestos" lógicos   │        │  - Consulta boleto        │
│    (pueden ser 1 o varias│        │  - Pago con validación    │
│    ventanas/instancias)  │        │    transaccional           │
│  - Cola local de salida  │        │  - Cancelación auditada    │
│    (outbox) si se corta  │        │  - Cola local de salida    │
│    la red                │        │                             │
│  → Impresora 1,2,3       │        │  → Impresora de pago        │
└────────────┬─────────────┘        └────────────┬────────────┘
             │              LAN                    │
             └───────────────┬──────────────────────┘
                              ▼
                 ┌─────────────────────────┐
                 │   PostgreSQL (server)    │
                 │  - Transacciones ACID    │
                 │  - Constraints/FKs reales│
                 │  - Secuencias para       │
                 │    numeración de boleto  │
                 │  - Backups WAL continuos │
                 └─────────────────────────┘
```

Decisiones clave 🟢 (propuesta):

- **Una sola tabla de boletos** con estado explícito, en lugar de "tabla abierta + histórico". El cierre de remate pasa a ser un `UPDATE` transaccional de estado, no un Append+Delete.
- **Numeración de boleto por secuencia de PostgreSQL** (`SERIAL`/`IDENTITY`), con formato fijo de presentación (`REUNION-CARRERA-000123`), eliminando el riesgo de reset del §4.1. Cada boleto además lleva un `UUID` interno como clave primaria real, útil para reconciliar ventas hechas offline (ver más abajo) sin depender de que el número visible se asigne en el cliente.
- **Todo pago pasa por una transacción con `SELECT … FOR UPDATE`** sobre la fila del boleto: lee estado, valida (`VENDIDO/CERRADO` y no `PAGADO` ni `CANCELADO`), marca `PAGADO`, todo en una transacción serializada — imposible pagar dos veces la misma fila aunque dos cajeros aprieten "pagar" al mismo milisegundo. Constraint `CHECK` adicional como segunda barrera (defensa en profundidad).
- **Resiliencia ante corte de red/energía:** cada cliente WPF mantiene una cola local (SQLite embebido o archivo de outbox) donde la venta se graba localmente **antes** de intentar confirmarla contra PostgreSQL; si la conexión está caída, el ticket igual se puede imprimir con un número provisorio local claramente marcado y se sincroniza apenas vuelve la red, resolviendo el número definitivo del lado del servidor. Se recomienda UPS en ambas PCs y en el switch/router de la LAN como mitigación de hardware, no sólo de software.
- **Resiliencia ante falla de impresión:** tabla `intentos_impresion` (boleto, impresora, resultado, timestamp) para poder reimprimir con confianza sin re-cobrar, y para detectar impresoras caídas antes de que el vendedor se entere por las quejas de la fila.
- **Reparto caballo→terminal como tabla de configuración editable desde la propia app**, no una tabla precargada a mano en el motor de datos.
- Mantener la lógica de negocio (pool, retención, reintegros, máquina de estados) en una **librería de dominio única** (`Remates.Core`), referenciada tanto por la app vendedora como por la pagadora, para que ambas apliquen exactamente las mismas reglas y se puedan testear unitariamente sin UI.
- Empezar con **acceso directo cliente→PostgreSQL** (2 PCs, escala chica, no lo amerita); dejar la puerta abierta a insertar una API intermedia (ASP.NET Core) el día que haya más de una pagadora o acceso remoto, sin tener que reescribir la lógica de negocio porque ya está aislada en la librería de dominio.

---

## 12. Evaluación tecnológica: C#/.NET + WPF + PostgreSQL vs. Python/PySide6

| Criterio | C#/.NET 8 + WPF + PostgreSQL | Python + PySide6 |
|---|---|---|
| Transacciones/tipado fuerte en dinero | Tipado estático + `decimal` nativo, EF Core/Npgsql maduro para transacciones explícitas | Tipado dinámico, más chance de errores de tipo llegando a producción (crítico con dinero) |
| Impresión en Windows (ESC/POS, impresoras fiscales/ticket) | APIs nativas de Windows muy documentadas (`System.Printing`, RAW printing vía spooler), ecosistema comercial maduro para impresoras de tickets | Existen librerías (`python-escpos`) pero con soporte más parcial en Windows y menos integración nativa con el spooler |
| Empaquetado y despliegue en PCs de operadores no técnicos | MSIX/ClickOnce, actualización automática madura | PyInstaller es notoriamente frágil en Windows (falsos positivos de antivirus, tamaños grandes, dependencias nativas) |
| Concurrencia/async para la cola offline + sync | `async/await` + `Task` muy maduro, librerías como Polly para retry/circuit-breaker | `asyncio` funciona pero con más fricción en apps de escritorio con UI (GIL, threading con Qt) |
| Ecosistema de testing (unit + integración con Postgres) | xUnit/NUnit + Testcontainers .NET, muy usado en fintech | pytest + testcontainers-python, también viable pero ecosistema más chico para este nicho |
| Facilidad para desarrollo asistido por IA / vibe coding | Stack extremadamente representado en herramientas de IA, tipado estático ayuda a que el asistente (y el compilador) detecten errores temprano — menos "alucinaciones silenciosas" que compilan | También bien representado, pero el tipado dinámico hace que errores de un asistente de IA pasen desapercibidos hasta runtime, más riesgoso en código de dinero |
| Costo/curva de aprendizaje si el equipo no conoce ninguno de los dos | Similar; WPF tiene más superficie (XAML) que PySide6, pero con mejores tutoriales/documentación oficial | Sintaxis más simple, pero packaging/impresión terminan requiriendo igual esfuerzo |

**🟢 Recomendación: C#/.NET 8 + WPF + PostgreSQL.** Para una aplicación que maneja dinero real, con múltiples terminales, impresoras físicas y necesidad de resiliencia ante fallas de red/energía, el tipado fuerte, la madurez transaccional (Npgsql + EF Core o Dapper), la integración nativa con impresión en Windows y el despliegue más simple en PCs de punto de venta pesan más que la velocidad de prototipado de Python. Python/PySide6 sigue siendo una opción razonable para herramientas auxiliares (scripts de migración de datos, reportes ad hoc, dashboards internos), pero no para el núcleo transaccional de venta/pago.

---

## 13. Estrategia de migración

1. **Congelar cambios estructurales** en la MDB (no tocar esquema) mientras se construye el nuevo sistema; puede seguir operando en producción en paralelo.
2. **Validar con el operador real** las inferencias marcadas 🟠 de este documento (especialmente el orden exacto de `Nuevo_Remate` y `Guardar Registro`, y qué dispara exactamente el cierre de un remate — ¿tiempo, cantidad de ventas, decisión manual?).
3. **Migración de datos históricos** (script único, no recurrente): `dbo_Remates_Historico` + `dbo_Pagos` + `dbo_Caballos` + `dbo_Sport` → esquema nuevo en PostgreSQL, con reglas explícitas para: excluir `Errores de pegado`; preferir `F_CARGA` sobre `FECHA` donde `FECHA` sea el placeholder `01/01/02`; normalizar `Estado` a un enum; regenerar `BOLETO_ID` con el nuevo formato pero conservando el original como campo `boleto_id_legacy` para trazabilidad y auditoría contable.
4. **Corrida en paralelo (shadow mode)** durante al menos una jornada completa de remates: el sistema nuevo registra todo en modo sólo-lectura de la operación real (o en un ambiente de espejo), comparando sus cálculos de pozo/retención/pago contra los que produce la MDB en vivo, usando el propio caso validado en §4.2 como test de regresión.
5. **Corte (cutover)** en un día de bajo volumen, con la MDB accesible en modo sólo-lectura como respaldo de consulta histórica por un tiempo prudencial.
6. **Post-migración:** capacitación de operadores (venta, pago, cancelación, reimpresión), y un período de "hipercare" con soporte inmediato durante las primeras jornadas reales.

---

## 14. Estrategia de testing

Prioridad explícita en concurrencia, pagos duplicados, cortes y tickets, tal como fue pedido:

- **Pagos duplicados / concurrencia:** test de integración que dispara N pagos simultáneos (tareas en paralelo) contra el mismo `BOLETO_ID` y verifica que exactamente uno tenga éxito y los demás sean rechazados de forma controlada (no silenciosa); repetir el mismo test para "cancelar mientras se está pagando" y "pagar mientras se está cancelando".
- **Reconciliación financiera (golden master):** usar los casos reales validados en §4.2 (remate 1: pozo 2000, retención 0.25 → a pagar 1500/comisión 500 al boleto `P2-003`; remate 2: pozo 3000 → 2250/750 al `P2-007`) como fixtures de test unitario del motor de cálculo — si algún cambio futuro rompe estos números, el test falla.
- **Corte de energía:** matar el proceso cliente (y/o la conexión a PostgreSQL) a mitad de una transacción de venta y de una de pago; verificar que no queden boletos "fantasma" (venta sin ticket ni registro, o registro sin ticket) y que al reiniciar el cliente pueda retomar/reimprimir de forma segura.
- **Corte de red:** desconectar la LAN a mitad de una venta; verificar que la cola local no pierda el ticket, que no se generen números de boleto duplicados al reconectar, y que la reconciliación automática sea idempotente si el proceso de sync se reintenta.
- **Falla de impresión:** simular impresora sin papel/offline durante una venta ya cobrada; verificar que el sistema permite reimprimir sin volver a cobrar, y que queda registro del intento fallido.
- **Carga concurrente de 3 terminales de venta** simultáneas sobre el mismo remate, verificando que el cálculo del pozo agregado sea siempre consistente (sin lecturas sucias).
- **Migración de datos:** test de comparación automática entre totales agregados de la MDB original (`Total_Pagos_Ret`, `Total_ Cancelados`, sumas de `APUESTA`/`HIPODROMO`) y los mismos totales recalculados en PostgreSQL tras la migración.

---

## 15. Roadmap hasta producción

1. Validación de este documento con el/los operador(es) reales del sistema (cerrar los puntos 🟠).
2. Diseño del esquema PostgreSQL definitivo + librería de dominio (`Remates.Core`) con tests unitarios del motor de cálculo usando los fixtures reales de §4.2.
3. Vertical slice: venta de un boleto en 1 terminal → impresión → persistencia, de punta a punta.
4. Reparto configurable a 3 terminales + pozo corriente en el ticket.
5. Cierre de remate como transacción de cambio de estado (reemplazo del Append+Delete).
6. Carga de resultados (`Sport`) + motor de cálculo de pagos + checks de integridad (equivalentes a `Control1_Caballos_Sin_Sport`, `Sport Caballos Repetidos`).
7. App de pagadora: consulta, pago transaccional, cancelación auditada con candados cruzados.
8. Reimpresión + reportes + exportación contable.
9. Resiliencia: cola offline, reintentos, manejo de fallas de impresión, guía de UPS.
10. Batería de tests de concurrencia/caos/reconciliación (§14).
11. Migración de datos históricos + corrida en paralelo + cutover.
12. Hipercare post-lanzamiento.

---

## Anexo A — SQL completo de las 54 consultas (reconstruido con mdbtools)

Ver archivo adjunto `all_queries.sql` para el detalle línea por línea. Resumen de las 6 consultas núcleo del cierre de remate en §2.2; fórmulas de pago en §4.2 y §3.3.

## Anexo B — Esquema completo (DDL reconstruido)

```sql
CREATE TABLE dbo_Caballos (
  Reunion INT DEFAULT 0, Carrera INT DEFAULT 0, Caballo INT DEFAULT 0,
  Estado VARCHAR(50) DEFAULT 'Deshabilitado',
  PRIMARY KEY (Reunion, Carrera, Caballo)
);

CREATE TABLE Dbo_Carrera_Actual (
  REUNION INT DEFAULT 192, CARRERA_ACTUAL INT DEFAULT 0,
  PRIMARY KEY (REUNION)
);

CREATE TABLE dbo_Estado ( Estdado VARCHAR(50), PRIMARY KEY (Estdado) );

CREATE TABLE Dbo_Impresiones (
  CABALLO INT DEFAULT 0, TERMINAL_ID INT DEFAULT 0, "USER" VARCHAR(50),
  PRIMARY KEY (CABALLO)
);

CREATE TABLE dbo_Remates (
  NRO_REUNION FLOAT DEFAULT 192, CABALLO INT DEFAULT 0, IMPORTE FLOAT DEFAULT 0,
  RETENCION FLOAT DEFAULT 0.3, "INDEX" INT AUTO_INCREMENT UNIQUE,
  FECHA DATETIME DEFAULT DateSerial(Year(Now()),Month(Now()),Day(Now())),
  F_CARGA DATETIME DEFAULT Now(), BOLETO_ID VARCHAR(50),
  NRO_CARRERA INT DEFAULT 0, NRO_REMATE INT DEFAULT 0,
  PRIMARY KEY (NRO_REUNION, CABALLO), UNIQUE ("INDEX"), INDEX (BOLETO_ID)
);

CREATE TABLE dbo_Remates_Historico (
  NRO_REUNION INT DEFAULT 192, NRO_CARRERA INT DEFAULT 0, NRO_REMATE INT DEFAULT 0,
  FECHA DATETIME, F_CARGA DATETIME, CABALLO INT DEFAULT 0, IMPORTE FLOAT DEFAULT 0,
  RETENCION FLOAT, BOLETO_ID VARCHAR(50), CANCELADO BOOLEAN NOT NULL DEFAULT FALSE,
  "INDEX" INT DEFAULT 0,
  PRIMARY KEY (NRO_REUNION, NRO_CARRERA, NRO_REMATE, CABALLO, BOLETO_ID)
);

CREATE TABLE dbo_Sport (
  NRO_CARRERA INT DEFAULT 0, PUESTO INT DEFAULT 0, CABALLO INT DEFAULT 0,
  PRIMARY KEY (NRO_CARRERA, PUESTO)
);

CREATE TABLE dbo_Pagos (
  NRO_REUNION INT, NRO_CARRERA INT, NRO_REMATE INT, BOLETO_ID VARCHAR(50),
  CABALLO INT, APUESTA FLOAT, HIPODROMO FLOAT, PAGADO BOOLEAN NOT NULL DEFAULT FALSE,
  ORIGEN VARCHAR(50),
  PRIMARY KEY (NRO_REUNION, NRO_CARRERA, NRO_REMATE, BOLETO_ID)
);

CREATE TABLE dbo_Remate_Actual ( NRO_REUNION INT, Ultimo INT );
```

*(Nota: estas son las restricciones que `mdbtools` logró reconstruir a partir de los índices reales del archivo; ninguna es una foreign key entre tablas — no existen en el original, ver §2.1.)*
