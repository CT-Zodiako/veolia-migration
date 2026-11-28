-- ============================================================
-- F2 CONTRASENAS SEGURAS: TABLA DE POLITICA DE CONTRASENAS
-- docs/requerimientos-seguridad-accesos.md §4 (RF-F2-2, RF-F2-3,
-- RF-F2-4, RF-F2-5) y §11 (D3, D4)
-- odd/tasks/seguridad.md T2 (S2); esquema VEOLIA_SEG en T5 (L20) y T7 (L35)
--
-- Una sola fila (POCL_ID = 1) con la politica que el administrador
-- edita desde la pantalla "Modulo de Seguridad":
--   POCL_LONGMIN   longitud minima; por defecto 10, piso del sistema
--                  10 y techo 72 (bcrypt solo usa los primeros 72
--                  bytes de la contrasena).
--   POCL_NUMEROS   1 = exige al menos un numero (por defecto 1).
--   POCL_ESPECIAL  1 = exige al menos un caracter especial: cualquier
--                  caracter que no sea letra ni numero (D3, por
--                  defecto 1).
--   POCL_SISU_MOD / POCL_FECHA_MOD  ultimo usuario y fecha de cambio.
-- La auditoria con valor anterior y nuevo (RF-F2-9) la escribe F5
-- (odd/tasks/seguridad.md T4). Sin extras D4 (expiracion, historial,
-- bloqueo).
--
-- Esquemas (T5):
--   * La tabla se crea en VEOLIA_SEG (requiere
--     F0-T5-ESQUEMA_VEOLIA_SEG.sql aplicado antes).
--   * TARIFICADOR recibe SELECT, INSERT y UPDATE (la pantalla lee,
--     guarda la primera vez y actualiza la fila) y un sinonimo privado
--     TARIFICADOR.AUGE_POLITICACLAVE: la API sigue usando el nombre
--     sin esquema con CURRENT_SCHEMA = TARIFICADOR y no cambia.
--   * Si TARIFICADOR ya tiene un objeto (no sinonimo) con ese nombre
--     el script falla sin cambiar nada.
--
-- No toca AUGE_SISUSUARIO: los hashes existentes no cambian y nadie
-- es obligado a cambiar su contrasena. Mientras la tabla no exista la
-- API aplica la politica por defecto (10, numero y especial).
--
-- Idempotente: la tabla solo se crea si no existe, la fila por
-- defecto solo se inserta si no existe (nunca pisa una politica ya
-- configurada), el GRANT y el CREATE OR REPLACE SYNONYM se pueden
-- repetir. Puede ejecutarse varias veces.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o DBeaver,
-- ver README.md). No depende de CURRENT_SCHEMA: todos los nombres van
-- calificados.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';
    IF v_existe = 0 THEN
        RAISE_APPLICATION_ERROR(-20620,
            'No existe el esquema VEOLIA_SEG: ejecute primero F0-T5-ESQUEMA_VEOLIA_SEG.sql.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'
      AND OBJECT_NAME = 'AUGE_POLITICACLAVE'
      AND OBJECT_TYPE <> 'SYNONYM';
    IF v_existe > 0 THEN
        RAISE_APPLICATION_ERROR(-20622,
            'TARIFICADOR.AUGE_POLITICACLAVE ya existe como tabla u otro objeto; no se puede crear el sinonimo. No se cambio nada.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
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
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE VEOLIA_SEG.AUGE_POLITICACLAVE IS
            'F2 Politica de contrasenas (Modulo de Seguridad). Una sola fila, POCL_ID = 1.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_LONGMIN IS
            'Longitud minima de contrasena nueva: 10 a 72, por defecto 10.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_NUMEROS IS
            '1 = exige al menos un numero.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_ESPECIAL IS
            '1 = exige al menos un caracter que no sea letra ni numero (D3).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_SISU_MOD IS
            'SISU_ID del administrador que hizo el ultimo cambio.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_POLITICACLAVE.POCL_FECHA_MOD IS
            'Fecha-hora del ultimo cambio.']';

        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_POLITICACLAVE creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_POLITICACLAVE ya existia; no se modifico.');
    END IF;
END;
/

MERGE INTO VEOLIA_SEG.AUGE_POLITICACLAVE t
USING (SELECT 1 AS POCL_ID FROM DUAL) src
ON (t.POCL_ID = src.POCL_ID)
WHEN NOT MATCHED THEN
    INSERT (POCL_ID, POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL)
    VALUES (1, 10, 1, 1);

COMMIT;

-- Permisos minimos de la aplicacion y sinonimo con el mismo nombre.
GRANT SELECT, INSERT, UPDATE ON VEOLIA_SEG.AUGE_POLITICACLAVE TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_POLITICACLAVE FOR VEOLIA_SEG.AUGE_POLITICACLAVE;

-- Verificacion 1: la tabla existe en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE';

-- Verificacion 2: debe devolver exactamente una fila (POCL_ID = 1);
-- en una instalacion nueva 10, 1, 1.
SELECT POCL_ID, POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD
FROM VEOLIA_SEG.AUGE_POLITICACLAVE;

-- Verificacion 3: permisos de TARIFICADOR; deben ser exactamente
-- INSERT, SELECT y UPDATE.
SELECT PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE'
ORDER BY PRIVILEGE;

-- Verificacion 4: debe devolver 0 filas (ningun permiso de mas, por
-- ejemplo DELETE).
SELECT PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_POLITICACLAVE'
  AND PRIVILEGE NOT IN ('INSERT', 'SELECT', 'UPDATE');

-- Verificacion 5: una fila, el sinonimo apunta a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_POLITICACLAVE');

-- Reversion (solo si se requiere deshacer el despliegue; la API
-- vuelve a la politica por defecto mientras la tabla no exista. Quitar
-- primero el sinonimo: si quedara apuntando a una tabla borrada la API
-- recibiria ORA-00980 en vez de ORA-00942):
-- DROP SYNONYM TARIFICADOR.AUGE_POLITICACLAVE;
-- REVOKE SELECT, INSERT, UPDATE ON VEOLIA_SEG.AUGE_POLITICACLAVE FROM TARIFICADOR;
-- DROP TABLE VEOLIA_SEG.AUGE_POLITICACLAVE PURGE;
