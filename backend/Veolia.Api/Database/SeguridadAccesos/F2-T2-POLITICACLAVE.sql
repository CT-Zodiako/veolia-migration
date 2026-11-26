-- ============================================================
-- F2 CONTRASENAS SEGURAS: TABLA DE POLITICA DE CONTRASENAS
-- docs/requerimientos-seguridad-accesos.md §4 (RF-F2-2, RF-F2-3,
-- RF-F2-4, RF-F2-5) y §11 (D3, D4)
-- odd/tasks/seguridad.md T2 (S2)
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
-- No toca AUGE_SISUSUARIO: los hashes existentes no cambian y nadie
-- es obligado a cambiar su contrasena. Mientras la tabla no exista la
-- API aplica la politica por defecto (10, numero y especial).
--
-- Idempotente: si la tabla ya existe no se vuelve a crear, y la fila
-- por defecto solo se inserta si no existe (nunca pisa una politica
-- ya configurada). Puede ejecutarse varias veces.
--
-- Ejecutar con el usuario propietario de AUGE_SISUSUARIO.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe
    FROM USER_TABLES
    WHERE TABLE_NAME = 'AUGE_POLITICACLAVE';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE AUGE_POLITICACLAVE (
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

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE AUGE_POLITICACLAVE IS
            'F2 Politica de contrasenas (Modulo de Seguridad). Una sola fila, POCL_ID = 1.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_POLITICACLAVE.POCL_LONGMIN IS
            'Longitud minima de contrasena nueva: 10 a 72, por defecto 10.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_POLITICACLAVE.POCL_NUMEROS IS
            '1 = exige al menos un numero.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_POLITICACLAVE.POCL_ESPECIAL IS
            '1 = exige al menos un caracter que no sea letra ni numero (D3).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_POLITICACLAVE.POCL_SISU_MOD IS
            'SISU_ID del administrador que hizo el ultimo cambio.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_POLITICACLAVE.POCL_FECHA_MOD IS
            'Fecha-hora del ultimo cambio.']';

        DBMS_OUTPUT.PUT_LINE('Tabla AUGE_POLITICACLAVE creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla AUGE_POLITICACLAVE ya existia; no se modifico.');
    END IF;
END;
/

MERGE INTO AUGE_POLITICACLAVE t
USING (SELECT 1 AS POCL_ID FROM DUAL) src
ON (t.POCL_ID = src.POCL_ID)
WHEN NOT MATCHED THEN
    INSERT (POCL_ID, POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL)
    VALUES (1, 10, 1, 1);

COMMIT;

-- Verificacion: debe devolver exactamente una fila (POCL_ID = 1);
-- en una instalacion nueva 10, 1, 1.
SELECT POCL_ID, POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD
FROM AUGE_POLITICACLAVE;

-- Reversion (solo si se requiere deshacer el despliegue; la API
-- vuelve a la politica por defecto mientras la tabla no exista):
-- DROP TABLE AUGE_POLITICACLAVE PURGE;
