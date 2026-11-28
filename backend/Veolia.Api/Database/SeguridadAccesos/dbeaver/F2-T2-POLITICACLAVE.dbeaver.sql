-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F2-T2-POLITICACLAVE.sql
-- odd/tasks/seguridad.md T7 (S2, L43)
--
-- Mismos objetos, permisos y sinonimo que el script principal, solo con
-- sentencias simples (sin bloques anonimos ni comandos de SQL*Plus).
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X (script completo).
-- Si CREATE TABLE falla con ORA-00955 la tabla ya estaba: seguir con la
-- siguiente (los COMMENT, el MERGE, el GRANT y el sinonimo se pueden
-- repetir).
-- Reversion: ver el script principal.
-- ============================================================

-- Comprobacion previa 1: debe devolver VEOLIA_SEG (si no, ejecutar
-- primero F0).
SELECT USERNAME FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';

-- Comprobacion previa 2: debe devolver 0 filas (TARIFICADOR no tiene
-- una tabla u otro objeto, que no sea sinonimo, con ese nombre). Si
-- devuelve alguna, detenerse y enviar el resultado.
SELECT OBJECT_NAME, OBJECT_TYPE FROM ALL_OBJECTS
WHERE OWNER = 'TARIFICADOR' AND OBJECT_NAME = 'AUGE_POLITICACLAVE' AND OBJECT_TYPE <> 'SYNONYM';

CREATE TABLE VEOLIA_SEG.AUGE_POLITICACLAVE (
    POCL_ID         NUMBER(1,0) DEFAULT 1  NOT NULL,
    POCL_LONGMIN    NUMBER(3,0) DEFAULT 10 NOT NULL,
    POCL_NUMEROS    NUMBER(1,0) DEFAULT 1  NOT NULL,
    POCL_ESPECIAL   NUMBER(1,0) DEFAULT 1  NOT NULL,
    POCL_SISU_MOD   NUMBER,
    POCL_FECHA_MOD  DATE,
    CONSTRAINT PK_AUGE_POLITICACLAVE PRIMARY KEY (POCL_ID),
    CONSTRAINT CK_POCL_ID       CHECK (POCL_ID = 1),
    CONSTRAINT CK_POCL_LONGMIN  CHECK (POCL_LONGMIN BETWEEN 10 AND 72),
    CONSTRAINT CK_POCL_NUMEROS  CHECK (POCL_NUMEROS IN (0, 1)),
    CONSTRAINT CK_POCL_ESPECIAL CHECK (POCL_ESPECIAL IN (0, 1))
);

COMMENT ON TABLE VEOLIA_SEG.AUGE_POLITICACLAVE IS 'F2 Politica de contrasenas (Modulo de Seguridad). Una sola fila, POCL_ID = 1.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_LONGMIN IS 'Longitud minima de contrasena nueva: 10 a 72, por defecto 10.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_NUMEROS IS '1 = exige al menos un numero.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_ESPECIAL IS '1 = exige al menos un caracter que no sea letra ni numero (D3).';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_SISU_MOD IS 'SISU_ID del administrador que hizo el ultimo cambio.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_FECHA_MOD IS 'Fecha-hora del ultimo cambio.';

-- Fila por defecto solo si no existe (nunca pisa una politica ya
-- configurada).
MERGE INTO VEOLIA_SEG.AUGE_POLITICACLAVE t
USING (SELECT 1 AS POCL_ID FROM DUAL) src
ON (t.POCL_ID = src.POCL_ID)
WHEN NOT MATCHED THEN
    INSERT (POCL_ID, POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL)
    VALUES (1, 10, 1, 1);

COMMIT;

GRANT SELECT, INSERT, UPDATE ON VEOLIA_SEG.AUGE_POLITICACLAVE TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_POLITICACLAVE FOR VEOLIA_SEG.AUGE_POLITICACLAVE;

-- Verificacion 1: la tabla existe en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE';

-- Verificacion 2: exactamente una fila (POCL_ID = 1); nueva: 10, 1, 1.
SELECT POCL_ID, POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD
FROM VEOLIA_SEG.AUGE_POLITICACLAVE;

-- Verificacion 3: permisos de TARIFICADOR, exactamente INSERT, SELECT y
-- UPDATE.
SELECT PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE'
ORDER BY PRIVILEGE;

-- Verificacion 4: una fila, el sinonimo apunta a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_POLITICACLAVE');
