-- Datos mínimos para arrancar a desarrollar/probar la app localmente.
-- NO usar en producción tal cual (fichas y montos son de ejemplo).
SET search_path TO remates, public;

INSERT INTO fichas (valor, orden) VALUES
  (5000, 1), (10000, 2), (15000, 3), (20000, 4)
ON CONFLICT (valor) DO NOTHING;

INSERT INTO terminales (nombre, tipo, impresora) VALUES
  ('Vendedor1', 'VENTA', NULL),
  ('Vendedor2', 'VENTA', NULL),
  ('Vendedor3', 'VENTA', NULL),
  ('Pagadora',  'PAGO',  NULL)
ON CONFLICT (nombre) DO NOTHING;

-- Reunión + carrera + remate + caballos de ejemplo para poder vender algo ya mismo.
INSERT INTO reuniones (codigo, fecha, hipodromo, activa)
  VALUES ('192', CURRENT_DATE, 'Hipódromo de ejemplo', TRUE)
  ON CONFLICT (codigo) DO NOTHING;

INSERT INTO carreras (reunion_id, numero, estado)
  SELECT id, 1, 'EN_CURSO' FROM reuniones WHERE codigo = '192'
  ON CONFLICT (reunion_id, numero) DO NOTHING;

INSERT INTO caballos (carrera_id, numero, estado)
  SELECT c.id, n, 'HABILITADO'
    FROM carreras c, generate_series(1, 8) n
   WHERE c.numero = 1
  ON CONFLICT (carrera_id, numero) DO NOTHING;

INSERT INTO remates (carrera_id, estado)
  SELECT id, 'ABIERTO' FROM carreras WHERE numero = 1
  ON CONFLICT DO NOTHING;

-- Asignación caballo -> terminal de venta (round-robin de a 3, igual
-- concepto que el sistema legado pero editable desde la app).
INSERT INTO terminal_caballo_asignacion (terminal_id, numero_caballo)
SELECT t.id, n
  FROM generate_series(1, 8) n
  JOIN terminales t ON t.nombre = CASE ((n - 1) % 3)
                          WHEN 0 THEN 'Vendedor1'
                          WHEN 1 THEN 'Vendedor2'
                          ELSE 'Vendedor3'
                       END
ON CONFLICT (numero_caballo) DO NOTHING;
