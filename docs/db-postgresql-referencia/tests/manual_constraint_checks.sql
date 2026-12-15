-- Chequeos manuales de las restricciones críticas del esquema.
-- No es un test runner automatizado — son sentencias que deben fallar
-- (marcadas "DEBE FALLAR") o tener éxito (marcadas "DEBE OK"), para
-- correr a mano con psql y verificar a ojo durante el diseño.
SET search_path TO remates, public;

-- Datos base mínimos
INSERT INTO reuniones (codigo, fecha, hipodromo, activa) VALUES ('192', CURRENT_DATE, 'Test', TRUE);
INSERT INTO carreras (reunion_id, numero, estado) SELECT id, 1, 'EN_CURSO' FROM reuniones WHERE codigo='192';
INSERT INTO caballos (carrera_id, numero, estado)
  SELECT c.id, n, 'HABILITADO' FROM carreras c, generate_series(1,4) n WHERE c.numero=1;
INSERT INTO remates (carrera_id, estado) SELECT id, 'ABIERTO' FROM carreras WHERE numero=1;
INSERT INTO fichas (valor, orden) VALUES (5000,1),(10000,2),(15000,3),(20000,4);
INSERT INTO terminales (nombre, tipo) VALUES ('Vendedor1','VENTA'),('Vendedor2','VENTA'),('Vendedor3','VENTA'),('Pagadora','PAGO');

-- DEBE OK: un boleto por caballo 1
INSERT INTO boletos (numero_visible, reunion_id, carrera_id, remate_id, caballo_id, importe, fichas_detalle, retencion)
SELECT 'TEST-000001', r.id, c.id, rm.id, ca.id, 500, '[{"valor":500,"cantidad":1}]', 0.25
FROM reuniones r, carreras c, remates rm, caballos ca
WHERE r.codigo='192' AND c.numero=1 AND rm.carrera_id=c.id AND ca.carrera_id=c.id AND ca.numero=1;

-- DEBE FALLAR (viola ux_boletos_un_caballo_por_remate_abierto): segundo boleto
-- VENDIDO sobre el mismo caballo en el mismo remate todavía abierto.
INSERT INTO boletos (numero_visible, reunion_id, carrera_id, remate_id, caballo_id, importe, fichas_detalle, retencion)
SELECT 'TEST-000002', r.id, c.id, rm.id, ca.id, 700, '[{"valor":700,"cantidad":1}]', 0.25
FROM reuniones r, carreras c, remates rm, caballos ca
WHERE r.codigo='192' AND c.numero=1 AND rm.carrera_id=c.id AND ca.carrera_id=c.id AND ca.numero=1;

-- DEBE FALLAR (viola ck_boletos_no_pagado_y_cancelado): marcar pagado y
-- cancelado a la vez sobre el boleto TEST-000001.
UPDATE boletos
   SET pagado_en = now(), pagado_por='Cajero1', estado='PAGADO',
       cancelado_en = now(), cancelado_por='Cajero1', cancelado_motivo='x', importe_pagado=500
 WHERE numero_visible = 'TEST-000001';

-- DEBE OK: pagar normalmente (sin cancelar)
UPDATE boletos
   SET pagado_en = now(), pagado_por='Cajero1', estado='PAGADO',
       importe_pagado=375, comision_pagada=125, pago_origen='NORMAL'
 WHERE numero_visible = 'TEST-000001';

-- DEBE FALLAR (viola ck_boletos_no_pagado_y_cancelado): cancelar algo ya pagado.
UPDATE boletos
   SET cancelado_en = now(), cancelado_por='Cajero1', cancelado_motivo='arrepentido', estado='CANCELADO'
 WHERE numero_visible = 'TEST-000001';

-- DEBE OK: sólo una reunión activa a la vez -> esta debe fallar
-- (ux_reuniones_una_activa)
INSERT INTO reuniones (codigo, fecha, hipodromo, activa) VALUES ('999', CURRENT_DATE, 'Otra', TRUE);
