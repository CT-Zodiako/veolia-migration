-- ============================================================
-- POLITICA DE CONTRASENAS PARAMETRIZABLE: CANTIDADES E INTENTOS
-- odd/tasks/politica-clave-parametrizable.md T1 (S1, S2, S3, S4
-- solo almacenamiento, S7); amplia F2-T2-POLITICACLAVE.sql
--
-- Agrega a VEOLIA_SEG.AUGE_POLITICACLAVE (fila unica POCL_ID = 1):
--   POCL_MINNUMEROS     minimo de numeros de una contrasena nueva;
--                       por defecto 3, 0 = no exige (S3).
--   POCL_MINESPECIALES  minimo de caracteres especiales (cualquier
--                       caracter que no sea letra ni numero, D3);
--                       por defecto 3, 0 = no exige (S2).
--   POCL_INTENTOS       intentos fallidos de contrasena antes de
--                       bloquear la cuenta: 1 a 10, por defecto 3 (S4).
--                       Este script solo lo guarda; el bloqueo en el
--                       login es la tarea T2.
-- y cambia el valor por defecto de POCL_LONGMIN de 10 a 15 (S1).
-- Restricciones (S7): CK_POCL_MINNUMEROS y CK_POCL_MINESPECIALES
-- (>= 0), CK_POCL_INTENTOS (1 a 10) y CK_POCL_CANTIDADES (numeros +
-- especiales <= longitud minima). CK_POCL_LONGMIN (10 a 72) ya existe
-- desde F2.
--
-- Migracion de la fila existente, una sola vez: longitud 15 (si ya era
-- mayor, la conserva: GREATEST), 3 numeros, 3 especiales y 3 intentos.
-- Las columnas nuevas son NOT NULL con DEFAULT 3, asi que Oracle
-- completa la fila existente con 3; el UPDATE pone POCL_LONGMIN =
-- GREATEST(POCL_LONGMIN, 15). POCL_INTENTOS se agrega al final y
-- marca que la migracion ya se hizo: el UPDATE solo corre si
-- POCL_INTENTOS no existia al empezar, asi que repetir el script nunca
-- pisa una politica que un superadministrador cambio despues. Si el
-- script se detiene antes de agregar POCL_INTENTOS, la siguiente
-- ejecucion vuelve a migrar la fila.
--
-- POCL_NUMEROS y POCL_ESPECIAL (interruptores si/no de F2) se
-- conservan, no se borran: la API nueva no los lee, pero la API
-- anterior si. Asi la API anterior sigue funcionando mientras se
-- despliega la nueva y despues de un rollback de la API. La migracion
-- los pone en 1, coherentes con 3 numeros y 3 especiales, y la API
-- nueva los mantiene sincronizados al guardar la politica (1 si el
-- minimo de numeros o de especiales es mayor que 0, 0 si es 0), asi
-- que despues de un rollback la API anterior exige lo que configuro
-- el superadministrador. Solo se pueden borrar junto con un cambio de
-- la API que deje de escribirlos: la API de esta funcionalidad los
-- escribe en cada guardado, asi que sin ellos guardar la politica
-- fallaria (ORA-00904).
--
-- No cambia permisos ni sinonimos: los permisos SELECT, INSERT y
-- UPDATE de TARIFICADOR sobre la tabla (F2) cubren las columnas
-- nuevas. Requiere F2-T2-POLITICACLAVE.sql aplicado antes: si no
-- existe VEOLIA_SEG.AUGE_POLITICACLAVE el script falla sin cambiar
-- nada (ORA-20950).
--
-- DESPLIEGUE: ejecutar este script antes de desplegar la API de esta
-- funcionalidad. Sin las columnas la API nueva aplica la politica por
-- defecto (15, 3, 3, 3) y no puede guardar cambios de la politica
-- (ORA-00904). La API anterior funciona igual con o sin este script.
--
-- Idempotente: cada columna y restriccion solo se agrega si falta, el
-- valor por defecto y los comentarios se pueden repetir y la
-- migracion de la fila corre una sola vez. Puede ejecutarse varias
-- veces.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o, en
-- DBeaver, dbeaver/F9-T1-POLITICACLAVE_CANTIDADES.dbeaver.sql, ver
-- README.md). No depende de CURRENT_SCHEMA: todos los nombres van
-- calificados.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
-- DDL_LOCK_TIMEOUT: cada ALTER TABLE espera hasta 30 s a que termine un
-- guardado de la politica en curso en vez de fallar de inmediato
-- (ORA-00054).
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

DECLARE
    v_existe  NUMBER;
    v_migrado NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE';

    IF v_existe = 0 THEN
        RAISE_APPLICATION_ERROR(-20950,
            'No existe VEOLIA_SEG.AUGE_POLITICACLAVE: ejecute primero F2-T2-POLITICACLAVE.sql. No se cambio nada.');
    END IF;

    -- POCL_INTENTOS se agrega al final: si ya existe, la fila ya se migro.
    SELECT COUNT(*) INTO v_migrado
    FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME = 'POCL_INTENTOS';

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME = 'POCL_MINNUMEROS';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_MINNUMEROS NUMBER(2,0) DEFAULT 3 NOT NULL)';
        DBMS_OUTPUT.PUT_LINE('Columna VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_MINNUMEROS agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Columna POCL_MINNUMEROS ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME = 'POCL_MINESPECIALES';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_MINESPECIALES NUMBER(2,0) DEFAULT 3 NOT NULL)';
        DBMS_OUTPUT.PUT_LINE('Columna VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_MINESPECIALES agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Columna POCL_MINESPECIALES ya existia; no se modifico.');
    END IF;

    -- Migracion de la fila existente (una sola vez, ver encabezado).
    IF v_migrado = 0 THEN
        -- Mismo UPDATE protegido que la version DBeaver (NOT EXISTS sobre POCL_INTENTOS).
        EXECUTE IMMEDIATE q'[UPDATE VEOLIA_SEG.AUGE_POLITICACLAVE SET POCL_LONGMIN = GREATEST(POCL_LONGMIN, 15), POCL_MINNUMEROS = 3, POCL_MINESPECIALES = 3, POCL_NUMEROS = 1, POCL_ESPECIAL = 1 WHERE POCL_ID = 1 AND NOT EXISTS (SELECT 1 FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND COLUMN_NAME = 'POCL_INTENTOS')]';
        DBMS_OUTPUT.PUT_LINE('Fila de la politica migrada a 15 (o la longitud mayor que ya tenia) / 3 / 3: ' || SQL%ROWCOUNT || ' fila(s).');
        COMMIT;
    ELSE
        DBMS_OUTPUT.PUT_LINE('La fila ya estaba migrada (POCL_INTENTOS existia); no se modifico.');
    END IF;

    IF v_migrado = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD (POCL_INTENTOS NUMBER(2,0) DEFAULT 3 NOT NULL)';
        DBMS_OUTPUT.PUT_LINE('Columna VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_INTENTOS agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Columna POCL_INTENTOS ya existia; no se modifico.');
    END IF;

    EXECUTE IMMEDIATE 'ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE MODIFY (POCL_LONGMIN DEFAULT 15)';

    SELECT COUNT(*) INTO v_existe
    FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND CONSTRAINT_NAME = 'CK_POCL_MINNUMEROS';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_MINNUMEROS CHECK (POCL_MINNUMEROS >= 0)';
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_POCL_MINNUMEROS agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_POCL_MINNUMEROS ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND CONSTRAINT_NAME = 'CK_POCL_MINESPECIALES';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_MINESPECIALES CHECK (POCL_MINESPECIALES >= 0)';
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_POCL_MINESPECIALES agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_POCL_MINESPECIALES ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND CONSTRAINT_NAME = 'CK_POCL_INTENTOS';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_INTENTOS CHECK (POCL_INTENTOS BETWEEN 1 AND 10)';
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_POCL_INTENTOS agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_POCL_INTENTOS ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND CONSTRAINT_NAME = 'CK_POCL_CANTIDADES';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE ADD CONSTRAINT CK_POCL_CANTIDADES CHECK (POCL_MINNUMEROS + POCL_MINESPECIALES <= POCL_LONGMIN)';
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_POCL_CANTIDADES agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_POCL_CANTIDADES ya existia; no se modifico.');
    END IF;

    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_LONGMIN IS 'Longitud minima de contrasena nueva: 10 a 72, por defecto 15.']';
    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_MINNUMEROS IS 'Minimo de numeros de una contrasena nueva; por defecto 3, 0 = no exige.']';
    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_MINESPECIALES IS 'Minimo de caracteres que no son letra ni numero (D3); por defecto 3, 0 = no exige.']';
    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_INTENTOS IS 'Intentos fallidos de contrasena antes de bloquear la cuenta: 1 a 10, por defecto 3.']';
    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_NUMEROS IS 'F2: lo lee la API anterior; la API nueva lo mantiene sincronizado al guardar (1 si POCL_MINNUMEROS > 0).']';
    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_ESPECIAL IS 'F2: lo lee la API anterior; la API nueva lo mantiene sincronizado al guardar (1 si POCL_MINESPECIALES > 0).']';
END;
/

-- Verificacion 1: columnas de la tabla. POCL_MINNUMEROS,
-- POCL_MINESPECIALES y POCL_INTENTOS: NUMBER 2, N, 3; POCL_LONGMIN con
-- DATA_DEFAULT 15.
SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT
FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE'
ORDER BY COLUMN_ID;

-- Verificacion 2: 8 restricciones ENABLED: CK_POCL_CANTIDADES,
-- CK_POCL_ESPECIAL, CK_POCL_ID, CK_POCL_INTENTOS, CK_POCL_LONGMIN,
-- CK_POCL_MINESPECIALES, CK_POCL_MINNUMEROS y CK_POCL_NUMEROS.
SELECT CONSTRAINT_NAME, STATUS, SEARCH_CONDITION
FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE' AND CONSTRAINT_NAME LIKE 'CK_POCL%'
ORDER BY CONSTRAINT_NAME;

-- Verificacion 3: una fila; despues de la primera ejecucion
-- 1 | 15 | 3 | 3 | 3 | 1 | 1 (longitud, numeros, especiales, intentos y
-- los interruptores de F2; la longitud queda mayor si ya lo era).
SELECT POCL_ID, POCL_LONGMIN, POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD
FROM VEOLIA_SEG.AUGE_POLITICACLAVE;

-- Reversion (solo si se requiere deshacer el despliegue): revertir
-- primero la API (y el frontend) de esta funcionalidad; sin las
-- columnas, la API nueva aplica la politica por defecto y no puede
-- guardar cambios (ORA-00904). La fila conserva la longitud y los
-- interruptores POCL_NUMEROS y POCL_ESPECIAL; como la API nueva los
-- mantiene sincronizados al guardar (1 si el minimo es mayor que 0),
-- la API anterior exige un numero y un especial segun lo que
-- configuro el superadministrador.
-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE DROP CONSTRAINT CK_POCL_CANTIDADES;
-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE DROP CONSTRAINT CK_POCL_INTENTOS;
-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE DROP CONSTRAINT CK_POCL_MINESPECIALES;
-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE DROP CONSTRAINT CK_POCL_MINNUMEROS;
-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE DROP (POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS);
-- ALTER TABLE VEOLIA_SEG.AUGE_POLITICACLAVE MODIFY (POCL_LONGMIN DEFAULT 10);
