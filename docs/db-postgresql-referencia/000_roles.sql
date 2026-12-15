-- =====================================================================
-- Rol de aplicación para PostgreSQL.
--
-- Correr ESTO PRIMERO, como superusuario (postgres), antes de
-- 001_schema.sql. La contraseña de acá abajo tiene que coincidir con
-- la que pongas en appsettings.json de Remates.Vendedora/Pagadora
-- ("ConnectionString") — si cambiás una, cambiá la otra.
--
-- CAMBIAR_EN_PRODUCCION: dejalo así sólo para desarrollo en tu máquina.
-- Para cualquier PC que no sea tu entorno de desarrollo personal, elegí
-- una contraseña real acá Y en el appsettings.json correspondiente.
-- =====================================================================

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'remates_app') THEN
    CREATE ROLE remates_app LOGIN PASSWORD 'CAMBIAR_EN_PRODUCCION';
  END IF;
END
$$;

-- Defensa en profundidad: fija el search_path por defecto de CUALQUIER
-- conexión de este rol (no sólo de la que corre este script). La app
-- (Npgsql) nunca lo especifica en la cadena de conexión, así que sin
-- esto cada sesión nueva arranca con el search_path por defecto de
-- Postgres ("$user", public) — que fue la causa real de
-- 'no existe la relación "reuniones"' al confirmar una venta (el
-- trigger boletos_generar_numero_visible() referencia `reuniones` sin
-- calificar). El arreglo principal ya quedó en la propia función
-- (db/002_triggers.sql, cláusula SET search_path de CREATE FUNCTION);
-- esto es un segundo resguardo por si en el futuro se agrega SQL nuevo
-- que tampoco lo califique. Idempotente: se puede volver a correr sin
-- problema sobre un rol que ya existía.
ALTER ROLE remates_app SET search_path = remates, public;
