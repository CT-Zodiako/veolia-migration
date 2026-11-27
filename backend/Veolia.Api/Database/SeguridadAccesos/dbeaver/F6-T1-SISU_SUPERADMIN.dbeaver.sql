-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F6-T1-SISU_SUPERADMIN.sql
-- odd/tasks/seguridad.md T7 (S1, L42)
--
-- Mismo efecto que el script principal, solo con sentencias simples
-- (sin bloques anonimos ni comandos de SQL*Plus), para DBeaver.
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X (script completo): en la base de
-- pruebas dio ORA-00922 (L42).
-- Si un ALTER TABLE falla con ORA-01430 (la columna ya existe) u
-- ORA-02264 (la restriccion ya existe), ya estaba: seguir con la
-- siguiente. Fuera del horario laboral: modifica la tabla del login.
-- Reversion: ver el script principal.
-- ============================================================

-- Espera hasta 30 s a que terminen las transacciones en curso sobre
-- AUGE_SISUSUARIO (si no, ORA-00054 sin cambios). Ejecutar primero, en
-- el mismo editor.
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

-- Comprobacion previa: columna y restriccion que ya existan (0 filas en
-- la primera ejecucion).
SELECT COLUMN_NAME FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_SUPERADMIN';
SELECT CONSTRAINT_NAME FROM ALL_CONSTRAINTS
WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_SUPERADMIN';

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_SUPERADMIN NUMBER(1,0) DEFAULT 0 NOT NULL);

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_SUPERADMIN CHECK (SISU_SUPERADMIN IN (0, 1));

COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_SUPERADMIN IS 'F6 Perfil superadministrador: 1 = superadministrador, 0 = no. Independiente de menus y roles.';

-- Verificacion 1: la columna existe, NUMBER, no nula, por defecto 0.
SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT
FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_SUPERADMIN';

-- Verificacion 2: superadministradores (0 hasta que se cargue el primero).
SELECT COUNT(*) AS SUPERADMINS FROM TARIFICADOR.AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1;
