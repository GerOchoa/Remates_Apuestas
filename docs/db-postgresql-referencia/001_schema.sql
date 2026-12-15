-- =====================================================================
-- Remates Hípicos — esquema PostgreSQL
--
-- Diseñado a partir del reverse engineering de Base_Apuestas_P2.mdb
-- (ver docs/reverse-engineering-mdb.md). Diferencias deliberadas contra
-- el sistema legado, todas justificadas en ese informe §10-11:
--
--  * Una sola tabla de boletos con "estado" explícito, en vez de dos
--    tablas físicas (dbo_Remates + dbo_Remates_Historico) que se movían
--    filas entre sí con Append+Delete.
--  * Numeración de boleto por IDENTITY de Postgres (nunca resetea, a
--    diferencia del AutoNumber de Jet4 que sí podía reiniciarse).
--  * Claves foráneas reales entre todas las tablas de negocio (el
--    original no tenía ninguna).
--  * CHECK que impide que un boleto quede pagado Y cancelado a la vez
--    (el original no tenía ningún candado cruzado entre esos dos flags).
--  * Fichas de apuesta como catálogo configurable (Fase actual del
--    proyecto: "fichas de valor fijo, combinables").
-- =====================================================================

BEGIN;

CREATE SCHEMA IF NOT EXISTS remates;
SET search_path TO remates, public;

-- ---------------------------------------------------------------------
-- Enums
-- ---------------------------------------------------------------------

CREATE TYPE estado_caballo AS ENUM ('HABILITADO', 'DESHABILITADO');

CREATE TYPE estado_carrera AS ENUM ('PENDIENTE', 'EN_CURSO', 'CERRADA', 'CON_RESULTADO');

CREATE TYPE estado_remate AS ENUM ('ABIERTO', 'CERRADO');

-- Máquina de estados del boleto. Transiciones válidas documentadas en
-- Remates.Core (BoletoEstadoMachine), no sólo acá.
CREATE TYPE estado_boleto AS ENUM (
  'VENDIDO',              -- cargado, remate todavía abierto
  'CERRADO',              -- el remate al que pertenece ya cerró, esperando resultado
  'GANADOR',              -- el caballo salió 1° — pendiente de pago
  'PERDEDOR',             -- el caballo no salió 1° — no cobra
  'REINTEGRO_RETIRADO',   -- caballo deshabilitado tras la venta — reintegro 100%, sin comisión
  'REINTEGRO_UNICO',      -- quedó como único caballo habilitado del remate — reintegro 100%, sin comisión
  'PAGADO',               -- cobrado en la pagadora
  'CANCELADO'             -- anulado antes de pagar (nunca puede coexistir con PAGADO)
);

CREATE TYPE terminal_tipo AS ENUM ('VENTA', 'PAGO');

-- ---------------------------------------------------------------------
-- Configuración / catálogos
-- ---------------------------------------------------------------------

CREATE TABLE reuniones (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  codigo        TEXT NOT NULL UNIQUE,      -- p.ej. "192" — el código de reunión legado
  fecha         DATE NOT NULL,
  hipodromo     TEXT,
  retencion_default NUMERIC(5,4) NOT NULL DEFAULT 0.30
                    CHECK (retencion_default >= 0 AND retencion_default <= 1),
  activa        BOOLEAN NOT NULL DEFAULT FALSE,
  creado_en     TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- Sólo puede haber una reunión activa a la vez (reemplaza el
-- NRO_REUNION=192 hardcodeado en varios DEFAULT de la MDB original).
CREATE UNIQUE INDEX ux_reuniones_una_activa ON reuniones ((TRUE)) WHERE activa;

CREATE TABLE carreras (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  reunion_id    BIGINT NOT NULL REFERENCES reuniones(id),
  numero        INT NOT NULL CHECK (numero > 0),
  estado        estado_carrera NOT NULL DEFAULT 'PENDIENTE',
  creado_en     TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (reunion_id, numero)
);

-- Sólo puede haber una carrera "activa" (EN_CURSO) por reunión — reemplaza
-- el singleton Dbo_Carrera_Actual.
CREATE UNIQUE INDEX ux_carreras_una_en_curso ON carreras (reunion_id) WHERE estado = 'EN_CURSO';

CREATE TABLE caballos (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  carrera_id    BIGINT NOT NULL REFERENCES carreras(id),
  numero        INT NOT NULL CHECK (numero > 0),
  nombre        TEXT,
  estado        estado_caballo NOT NULL DEFAULT 'HABILITADO',
  actualizado_en TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (carrera_id, numero)
);

-- Resultados oficiales ("Sport"). PUESTO=1 short de ganador.
CREATE TABLE resultados (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  carrera_id    BIGINT NOT NULL REFERENCES carreras(id),
  puesto        INT NOT NULL CHECK (puesto > 0),
  caballo_id    BIGINT NOT NULL REFERENCES caballos(id),
  cargado_en    TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (carrera_id, puesto),
  UNIQUE (carrera_id, caballo_id)   -- un caballo no puede tener dos puestos en la misma carrera
);

-- Fichas de apuesta: catálogo configurable de denominaciones fijas
-- combinables (decisión de producto de esta etapa — reemplaza el
-- monto libre del sistema legado).
CREATE TABLE fichas (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  valor         NUMERIC(12,2) NOT NULL CHECK (valor > 0) UNIQUE,
  activa        BOOLEAN NOT NULL DEFAULT TRUE,
  orden         INT NOT NULL DEFAULT 0,
  creado_en     TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- Terminales físicas (3 de venta + 1 de pago en la arquitectura objetivo).
CREATE TABLE terminales (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  nombre        TEXT NOT NULL UNIQUE,     -- p.ej. "Vendedor1", "Pagadora"
  tipo          terminal_tipo NOT NULL,
  impresora     TEXT,                     -- nombre de cola de impresión de Windows
  activa        BOOLEAN NOT NULL DEFAULT TRUE
);

-- Reemplaza Dbo_Impresiones: a qué terminal de VENTA le corresponde
-- imprimir cada número de caballo. Configurable desde la app, sin
-- límite duro de 20 caballos como el original.
CREATE TABLE terminal_caballo_asignacion (
  id                BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  terminal_id       BIGINT NOT NULL REFERENCES terminales(id),
  numero_caballo    INT NOT NULL CHECK (numero_caballo > 0),
  UNIQUE (numero_caballo)
);

-- ---------------------------------------------------------------------
-- Remates (rondas de apuesta) — contador global, nunca por carrera,
-- confirmado empíricamente contra los datos reales de la MDB.
-- ---------------------------------------------------------------------

CREATE TABLE remates (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  carrera_id    BIGINT NOT NULL REFERENCES carreras(id),
  numero_global BIGINT GENERATED ALWAYS AS IDENTITY,  -- equivalente a dbo_Remate_Actual.Ultimo, pero sin manejo manual
  estado        estado_remate NOT NULL DEFAULT 'ABIERTO',
  abierto_en    TIMESTAMPTZ NOT NULL DEFAULT now(),
  cerrado_en    TIMESTAMPTZ
);

CREATE UNIQUE INDEX ux_remates_uno_abierto_por_carrera ON remates (carrera_id) WHERE estado = 'ABIERTO';

-- ---------------------------------------------------------------------
-- Boletos — tabla única (reemplaza dbo_Remates + dbo_Remates_Historico)
-- ---------------------------------------------------------------------

CREATE TABLE boletos (
  id                 UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  numero_secuencial  BIGINT GENERATED ALWAYS AS IDENTITY,  -- nunca resetea (a diferencia del AutoNumber de Jet4)
  numero_visible     TEXT NOT NULL UNIQUE,                 -- formato: "{reunion.codigo}-{numero_secuencial:000000}"

  reunion_id         BIGINT NOT NULL REFERENCES reuniones(id),
  carrera_id         BIGINT NOT NULL REFERENCES carreras(id),
  remate_id          BIGINT NOT NULL REFERENCES remates(id),
  caballo_id         BIGINT NOT NULL REFERENCES caballos(id),

  importe            NUMERIC(14,2) NOT NULL CHECK (importe > 0),
  fichas_detalle     JSONB NOT NULL,        -- [{"valor": 5000, "cantidad": 2}, ...] — auditoría de qué fichas se combinaron
  retencion          NUMERIC(5,4) NOT NULL CHECK (retencion >= 0 AND retencion <= 1),

  estado             estado_boleto NOT NULL DEFAULT 'VENDIDO',

  terminal_venta_id  BIGINT REFERENCES terminales(id),
  vendedor           TEXT,

  importe_pagado     NUMERIC(14,2),
  comision_pagada    NUMERIC(14,2),
  pago_origen        TEXT,                  -- 'NORMAL' | 'RETIRADO' | 'UNICO'
  pagado_en          TIMESTAMPTZ,
  pagado_por         TEXT,

  cancelado_en       TIMESTAMPTZ,
  cancelado_por      TEXT,
  cancelado_motivo   TEXT,

  creado_en          TIMESTAMPTZ NOT NULL DEFAULT now(),
  actualizado_en     TIMESTAMPTZ NOT NULL DEFAULT now(),

  -- Defensa en profundidad: aunque la capa de aplicación tenga un bug,
  -- la base de datos nunca permite que un boleto quede pagado Y
  -- cancelado al mismo tiempo (el riesgo #1 detectado en el sistema
  -- legado — ver docs/reverse-engineering-mdb.md §4.5, §9.3).
  CONSTRAINT ck_boletos_no_pagado_y_cancelado
    CHECK (pagado_en IS NULL OR cancelado_en IS NULL),

  CONSTRAINT ck_boletos_estado_pagado_consistente
    CHECK ( (estado = 'PAGADO') = (pagado_en IS NOT NULL) ),

  CONSTRAINT ck_boletos_estado_cancelado_consistente
    CHECK ( (estado = 'CANCELADO') = (cancelado_en IS NOT NULL) )
);

CREATE INDEX ix_boletos_remate ON boletos (remate_id);
CREATE INDEX ix_boletos_carrera ON boletos (carrera_id);
CREATE INDEX ix_boletos_estado ON boletos (estado);
CREATE INDEX ix_boletos_caballo ON boletos (caballo_id);

-- Un boleto por caballo dentro de un mismo remate ABIERTO (equivalente
-- a la PK (NRO_REUNION,CABALLO) que tenía dbo_Remates en el original,
-- pero acotado sólo a boletos todavía no cerrados).
CREATE UNIQUE INDEX ux_boletos_un_caballo_por_remate_abierto
  ON boletos (remate_id, caballo_id)
  WHERE estado = 'VENDIDO';

-- ---------------------------------------------------------------------
-- Auditoría — reemplaza la ausencia total de trazabilidad del sistema
-- legado (sin login de operador, sin historial de cambios de estado).
-- ---------------------------------------------------------------------

CREATE TABLE boletos_auditoria (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  boleto_id     UUID NOT NULL REFERENCES boletos(id),
  evento        TEXT NOT NULL,             -- 'VENTA', 'CIERRE_REMATE', 'CALCULO_PAGO', 'PAGO', 'CANCELACION', 'REIMPRESION'
  detalle       JSONB,
  usuario       TEXT,
  terminal_id   BIGINT REFERENCES terminales(id),
  creado_en     TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX ix_boletos_auditoria_boleto ON boletos_auditoria (boleto_id);

-- Intentos de impresión — permite reimprimir con confianza sin
-- re-cobrar y detectar impresoras caídas (el sistema legado no
-- registraba esto en ningún lado, ver informe §9.12).
CREATE TABLE impresiones_intentos (
  id            BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  boleto_id     UUID NOT NULL REFERENCES boletos(id),
  terminal_id   BIGINT REFERENCES terminales(id),
  resultado     TEXT NOT NULL,             -- 'OK' | 'ERROR'
  mensaje_error TEXT,
  creado_en     TIMESTAMPTZ NOT NULL DEFAULT now()
);

COMMIT;
