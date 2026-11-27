-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F5-T4-SISU_FECHAS.sql
-- odd/tasks/seguridad.md T7 (S4, L47)
--
-- Mismas columnas y comentarios que el script principal, solo con
-- sentencias simples (sin bloques anonimos ni comandos de SQL*Plus): en
-- la base de pruebas el bloque del script principal no compilo en
-- DBeaver (PLS-00103, L47).
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X (script completo).
-- Si el ALTER TABLE falla con ORA-01430 alguna columna ya existe: no se
-- agrego ninguna; enviar la comprobacion previa antes de seguir.
-- Fuera del horario laboral: modifica la tabla del login.
-- Reversion: ver el script principal.
-- ============================================================

-- Espera hasta 30 s a que terminen las transacciones en curso sobre
-- AUGE_SISUSUARIO (si no, ORA-00054 sin cambios). Ejecutar primero, en
-- el mismo editor.
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

-- Comprobacion previa: debe devolver 0 filas (ninguna de las tres
-- columnas existe todavia).
SELECT COLUMN_NAME FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO'
  AND COLUMN_NAME IN ('SISU_FECHA_CREACION', 'SISU_FECHA_MODIFICACION', 'SISU_FECHA_DESACTIVACION');

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_FECHA_CREACION DATE, SISU_FECHA_MODIFICACION DATE, SISU_FECHA_DESACTIVACION DATE);

COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_FECHA_CREACION IS 'F5 RF-F5-2: fecha de creacion. NULL en usuarios anteriores a F5 (D10: No disponible).';

COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_FECHA_MODIFICACION IS 'F5 RF-F5-3: fecha del ultimo cambio de datos, estado, contrasena, asignaciones o perfil.';

COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_FECHA_DESACTIVACION IS 'F5 RF-F5-4/5: fecha de desactivacion; se limpia al reactivar (D11).';

-- Verificacion: las tres columnas, de tipo DATE y opcionales.
SELECT COLUMN_NAME, DATA_TYPE, NULLABLE
FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO'
  AND COLUMN_NAME IN ('SISU_FECHA_CREACION', 'SISU_FECHA_MODIFICACION', 'SISU_FECHA_DESACTIVACION')
ORDER BY COLUMN_NAME;
