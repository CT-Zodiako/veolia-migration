-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F9-T1-POLITICACLAVE_CANTIDADES.sql
-- odd/tasks/politica-clave-parametrizable.md T1 (S1, S2, S3, S4, S7)
--
-- La primera linea es la regla comun de la carpeta dbeaver/. Este
-- script no tiene triggers, asi que ese dialogo no deberia aparecer.
--
-- Mismo efecto que el script principal, solo con sentencias simples
-- (sin bloques anonimos ni comandos de SQL*Plus): agrega a
-- VEOLIA_SEG.AUGE_POLITICACLAVE el minimo de numeros, el minimo de
-- caracteres especiales y los intentos antes del bloqueo (3 por
-- defecto), cambia el valor por defecto de la longitud minima a 15 y
-- migra la fila existente a 15 / 3 / 3 / 3 (si la longitud ya era
-- mayor, la conserva). POCL_NUMEROS y POCL_ESPECIAL se conservan para
-- la API anterior; la API nueva los mantiene sincronizados al guardar
-- (1 si el minimo es mayor que 0), asi que despues de un rollback la
-- API anterior exige lo que configuro el superadministrador.
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X.
-- Si un ALTER TABLE falla con ORA-01430 (la columna ya existe) u
-- ORA-02264 (la restriccion ya existe), ya estaba: seguir con la
-- siguiente.
-- Migracion (UPDATE y COMMIT): el UPDATE se protege solo, solo cambia
-- la fila mientras POCL_INTENTOS no existe (se agrega despues). Si se
-- repite con POCL_INTENTOS ya agregada, actualiza 0 filas y no pisa la
-- politica que un superadministrador haya cambiado despues.
-- Despliegue: ejecutar antes de desplegar la API de esta
-- funcionalidad (sin las columnas la API nueva aplica la politica por
-- defecto y no puede guardar cambios, ORA-00904).
-- Reversion: ver el script principal; revertir primero la API (y el
-- frontend).
-- ============================================================

-- Cada ALTER TABLE espera hasta 30 s a que termine un guardado de la
-- politica en curso (si no, ORA-00054 sin cambios). Ejecutar primero,
-- en el mismo editor.
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

-- Comprobacion previa 1: debe devolver 1 fila. Si devuelve 0 filas,
-- detenerse: falta F2-T2-POLITICACLAVE.sql.
SELECT TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE';

-- Comprobacion previa 2: columnas nuevas que ya existan (0 filas en la
-- primera ejecucion).
SELECT COLUMN_NAME FROM ALL_TAB_COLUMNS
WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME IN ('POCL_MINNUMEROS', 'POCL_MINESPECIALES', 'POCL_INTENTOS');

ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_MINNUMEROS NUMBER(2,0) DEFAULT 3 NOT NULL);

ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_MINESPECIALES NUMBER(2,0) DEFAULT 3 NOT NULL);

-- Migracion de la fila existente: solo cambia la fila mientras
-- POCL_INTENTOS no existe (1 fila la primera vez, 0 al repetir). La
-- longitud queda en 15 o en la mayor que ya tenia. Despues, el COMMIT.
UPDATE VEOLIA_SEG.AUGE_POLITICACLAVE SET POCL_LONGMIN = GREATEST(POCL_LONGMIN, 15), POCL_MINNUMEROS = 3, POCL_MINESPECIALES = 3, POCL_NUMEROS = 1, POCL_ESPECIAL = 1 WHERE POCL_ID = 1
AND NOT EXISTS (SELECT 1 FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME = 'POCL_INTENTOS');

COMMIT;

ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_INTENTOS NUMBER(2,0) DEFAULT 3 NOT NULL);

ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE MODIFY (POCL_LONGMIN DEFAULT 15);

ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_MINNUMEROS CHECK (POCL_MINNUMEROS >= 0);

ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_MINESPECIALES CHECK (POCL_MINESPECIALES >= 0);

ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_INTENTOS CHECK (POCL_INTENTOS BETWEEN 1 AND 10);

ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_CANTIDADES CHECK (POCL_MINNUMEROS + POCL_MINESPECIALES <= POCL_LONGMIN);

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_LONGMIN IS 'Longitud minima de contrasena nueva: 10 a 72, por defecto 15.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_MINNUMEROS IS 'Minimo de numeros de una contrasena nueva; por defecto 3, 0 = no exige.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_MINESPECIALES IS 'Minimo de caracteres que no son letra ni numero (D3); por defecto 3, 0 = no exige.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_INTENTOS IS 'Intentos fallidos de contrasena antes de bloquear la cuenta: 1 a 10, por defecto 3.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_NUMEROS IS 'F2: lo lee la API anterior; la API nueva lo mantiene sincronizado al guardar (1 si POCL_MINNUMEROS > 0).';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_ESPECIAL IS 'F2: lo lee la API anterior; la API nueva lo mantiene sincronizado al guardar (1 si POCL_MINESPECIALES > 0).';

-- Verificacion 1: columnas de la tabla. POCL_MINNUMEROS,
-- POCL_MINESPECIALES y POCL_INTENTOS: NUMBER 2, N, 3; POCL_LONGMIN con
-- DATA_DEFAULT 15.
SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT
FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE'
ORDER BY COLUMN_ID;

-- Verificacion 2: 8 restricciones ENABLED (CK_POCL_CANTIDADES,
-- CK_POCL_ESPECIAL, CK_POCL_ID, CK_POCL_INTENTOS, CK_POCL_LONGMIN,
-- CK_POCL_MINESPECIALES, CK_POCL_MINNUMEROS y CK_POCL_NUMEROS).
SELECT CONSTRAINT_NAME, STATUS, SEARCH_CONDITION
FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND CONSTRAINT_NAME LIKE 'CK_POCL%'
ORDER BY CONSTRAINT_NAME;

-- Verificacion 3: una fila; despues de la primera ejecucion
-- 1 | 15 | 3 | 3 | 3 | 1 | 1 (la longitud queda mayor si ya lo era).
SELECT POCL_ID, POCL_LONGMIN, POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD
FROM VEOLIA_SEG.AUGE_POLITICACLAVE;
