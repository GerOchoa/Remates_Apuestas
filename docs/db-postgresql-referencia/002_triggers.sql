-- =====================================================================
-- Trigger: generación atómica de boletos.numero_visible
--
-- Por qué un trigger y no lógica en C#: numero_secuencial es una
-- IDENTITY de PostgreSQL: su valor definitivo sólo se conoce en el
-- momento del INSERT. Calcular el numero_visible ("REUNION-000123")
-- del lado de la aplicación implicaría leer el próximo valor de la
-- secuencia por separado del INSERT real, lo cual bajo concurrencia
-- (varios vendedores insertando boletos al mismo tiempo) puede hacer
-- que el número mostrado no coincida con el que efectivamente terminó
-- usando la fila. Un trigger BEFORE INSERT ve el valor YA asignado por
-- la IDENTITY (Postgres resuelve los defaults, incluida la identity,
-- antes de ejecutar los triggers BEFORE INSERT) y lo arma ahí mismo,
-- dentro de la misma transacción atómica del INSERT — cero carrera
-- posible.
-- =====================================================================

SET search_path TO remates, public;

-- IMPORTANTE — por qué el SET de arriba NO alcanza (esto ya causó un bug
-- real, "no existe la relación reuniones", al vender desde la app):
-- ese SET sólo cambia el search_path de ESTA sesión de psql mientras
-- corre este script, para que las sentencias DDL de acá abajo (CREATE
-- FUNCTION, DROP TRIGGER, etc.) encuentren `boletos` sin escribir
-- `remates.boletos`. No queda "grabado" dentro de la función: cuando la
-- función se EJECUTA más tarde, corre con el search_path de la sesión
-- que la dispara — en este caso, la conexión de Npgsql desde
-- Remates.Vendedora, que nunca lo fija y por lo tanto usa el default de
-- Postgres ("$user", public). Ahí `FROM reuniones` (sin calificar) no
-- encuentra nada y tira `relation "reuniones" does not exist`. El
-- arreglo real es fijar el search_path DENTRO de la función con la
-- cláusula `SET search_path = ...` de CREATE FUNCTION (inmune a quién
-- la llama), reforzado además a nivel de rol en db/000_roles.sql.
CREATE OR REPLACE FUNCTION boletos_generar_numero_visible() RETURNS trigger
LANGUAGE plpgsql
SET search_path = remates, public
AS $$
DECLARE
  v_codigo_reunion TEXT;
BEGIN
  IF NEW.numero_visible IS NULL THEN
    SELECT codigo INTO v_codigo_reunion FROM reuniones WHERE id = NEW.reunion_id;
    IF v_codigo_reunion IS NULL THEN
      RAISE EXCEPTION 'No existe la reunión % referenciada por el boleto', NEW.reunion_id;
    END IF;

    NEW.numero_visible := v_codigo_reunion || '-' || LPAD(NEW.numero_secuencial::text, 6, '0');
  END IF;

  RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_boletos_numero_visible ON boletos;
CREATE TRIGGER trg_boletos_numero_visible
  BEFORE INSERT ON boletos
  FOR EACH ROW
  EXECUTE FUNCTION boletos_generar_numero_visible();

-- También mantenemos actualizado_en al día en cada UPDATE (útil para
-- detectar ediciones concurrentes desde la UI). No referencia ninguna
-- tabla por nombre, pero se le agrega el mismo SET search_path acá para
-- que quede como norma del proyecto en cualquier función/trigger nueva.
CREATE OR REPLACE FUNCTION boletos_tocar_actualizado_en() RETURNS trigger
LANGUAGE plpgsql
SET search_path = remates, public
AS $$
BEGIN
  NEW.actualizado_en := now();
  RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_boletos_actualizado_en ON boletos;
CREATE TRIGGER trg_boletos_actualizado_en
  BEFORE UPDATE ON boletos
  FOR EACH ROW
  EXECUTE FUNCTION boletos_tocar_actualizado_en();
