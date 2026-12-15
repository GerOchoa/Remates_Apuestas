-- =====================================================================
-- Permisos del rol de aplicación sobre el esquema `remates`.
--
-- Correr DESPUÉS de 001_schema.sql y 002_triggers.sql (necesita que las
-- tablas ya existan). Deliberadamente sin DELETE: el diseño es
-- append-only por default (ver docs/reverse-engineering-mdb.md §8) —
-- si en el futuro hace falta un borrado real desde la app, agregarlo acá
-- a propósito, no por default.
-- =====================================================================

SET search_path TO remates, public;

GRANT USAGE ON SCHEMA remates TO remates_app;

GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA remates TO remates_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA remates TO remates_app;

-- Para que las tablas/secuencias que se creen más adelante (nuevas
-- migraciones) ya vengan con estos permisos sin tener que acordarse de
-- correr este script de nuevo cada vez.
ALTER DEFAULT PRIVILEGES IN SCHEMA remates
  GRANT SELECT, INSERT, UPDATE ON TABLES TO remates_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA remates
  GRANT USAGE, SELECT ON SEQUENCES TO remates_app;
