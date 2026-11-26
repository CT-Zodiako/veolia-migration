-- ============================================================
-- F4 LOGS DE ACCESO: TABLA DE SOLO INSERCION
-- docs/requerimientos-seguridad-accesos.md §6 (RF-F4-1..10) y §8
-- (RF-F6-7, RF-F6-8)
-- odd/tasks/seguridad.md T3 (S1, S3)
--
-- Un registro por evento de acceso:
--   LOAC_FECHA      fecha-hora del evento (SYSTIMESTAMP).
--   LOAC_EVENTO     LOGIN | LOGOUT. Extension F3 (RF-F4-4, pendiente
--                   de D5/D7/D8): los eventos de doble factor se
--                   agregan como nuevos valores de este campo, sin
--                   cambiar la tabla.
--   LOAC_RESULTADO  EXITOSO | FALLIDO.
--   LOAC_MOTIVO     motivo de un intento fallido (RF-F4-2):
--                   USUARIO_INEXISTENTE, CLAVE_INCORRECTA,
--                   USUARIO_INACTIVO, SISTEMA_NO_ASIGNADO y, con F3,
--                   SEGUNDO_FACTOR_INVALIDO. NULL en los exitosos.
--   LOAC_SISU_ID    usuario asociado; NULL cuando el correo digitado
--                   no existe (regla: no se asocia a ningun usuario).
--   LOAC_CORREO     correo digitado (o el del usuario en el logout).
--   LOAC_SUPERADMIN 1 = inicio de sesion de un superadministrador
--                   (RF-F6-7).
--   LOAC_SIST_ID    sistema solicitado en el login.
--   LOAC_IP / LOAC_USERAGENT  origen de la peticion (RF-F4-5).
-- Nunca se guardan contrasenas ni codigos de verificacion (RF-F4-6):
-- la tabla no tiene columnas para ellos.
--
-- Solo insercion: la aplicacion solo hace INSERT y SELECT. El trigger
-- TRG_LOGACCESO_SOLO_INSERCION rechaza cualquier UPDATE y cualquier
-- DELETE de registros con menos de 12 meses (D9); la depuracion de
-- los vencidos se hace con F4-T3-LOGACCESO_PURGA.sql.
--
-- Indices por fecha y por usuario (RNF de rendimiento): IX_LOAC_FECHA
-- (rango de fechas de la consulta), IX_LOAC_SISU_FECHA (eventos de un
-- usuario) e IX_LOAC_CORREO_FECHA (correo en minusculas: busquedas por
-- correo exacto o por prefijo). La pantalla filtra el usuario con
-- "contiene" (LIKE '%texto%'), que no puede recorrer ese indice por
-- rango: en tablas grandes lo que acota la consulta es el rango de
-- fechas.
--
-- Columnas VARCHAR2 con semantica BYTE: la API corta correo, IP y
-- user-agent por bytes UTF-8 (254, 45 y 512).
--
-- Mientras la tabla no exista la API sigue permitiendo login y logout
-- (RF-F4-10): la escritura fallida queda como aviso en el log tecnico
-- y la consulta devuelve una lista vacia.
--
-- Idempotente: cada objeto solo se crea si no existe. Puede
-- ejecutarse varias veces.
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
    SELECT COUNT(*) INTO v_existe FROM USER_SEQUENCES WHERE SEQUENCE_NAME = 'SAUGE_LOGACCESO';
    IF v_existe = 0 THEN
        -- CACHE 20: un login no espera un acceso al diccionario por cada NEXTVAL. Los huecos que
        -- deja el cache (reinicio de la instancia) no importan: LOAC_ID solo identifica la fila.
        EXECUTE IMMEDIATE 'CREATE SEQUENCE SAUGE_LOGACCESO START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia SAUGE_LOGACCESO creada.');
    ELSE
        -- Instalaciones creadas con una version anterior de este script (sin cache).
        EXECUTE IMMEDIATE 'ALTER SEQUENCE SAUGE_LOGACCESO CACHE 20';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_TABLES WHERE TABLE_NAME = 'AUGE_LOGACCESO';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE AUGE_LOGACCESO (
                LOAC_ID          NUMBER         NOT NULL,
                LOAC_FECHA       TIMESTAMP      DEFAULT SYSTIMESTAMP NOT NULL,
                LOAC_EVENTO      VARCHAR2(30)   NOT NULL,
                LOAC_RESULTADO   VARCHAR2(10)   NOT NULL,
                LOAC_MOTIVO      VARCHAR2(40),
                LOAC_SISU_ID     NUMBER,
                LOAC_CORREO      VARCHAR2(254),
                LOAC_SUPERADMIN  NUMBER(1,0)    DEFAULT 0 NOT NULL,
                LOAC_SIST_ID     NUMBER,
                LOAC_IP          VARCHAR2(45),
                LOAC_USERAGENT   VARCHAR2(512),
                CONSTRAINT PK_AUGE_LOGACCESO PRIMARY KEY (LOAC_ID),
                CONSTRAINT CK_LOAC_RESULTADO  CHECK (LOAC_RESULTADO IN (''EXITOSO'', ''FALLIDO'')),
                CONSTRAINT CK_LOAC_SUPERADMIN CHECK (LOAC_SUPERADMIN IN (0, 1))
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE AUGE_LOGACCESO IS
            'F4 Logs de acceso: solo insercion, retencion 12 meses (D9). Sin contrasenas ni codigos.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_LOGACCESO.LOAC_EVENTO IS
            'LOGIN | LOGOUT (F3 agrega los eventos de doble factor, RF-F4-4).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_LOGACCESO.LOAC_MOTIVO IS
            'Motivo del fallo: USUARIO_INEXISTENTE, CLAVE_INCORRECTA, USUARIO_INACTIVO, SISTEMA_NO_ASIGNADO, SEGUNDO_FACTOR_INVALIDO (F3).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_LOGACCESO.LOAC_SISU_ID IS
            'Usuario asociado; NULL si el correo digitado no existe.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_LOGACCESO.LOAC_SUPERADMIN IS
            '1 = evento de un superadministrador (RF-F6-7).']';

        DBMS_OUTPUT.PUT_LINE('Tabla AUGE_LOGACCESO creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla AUGE_LOGACCESO ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_INDEXES WHERE INDEX_NAME = 'IX_LOAC_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX IX_LOAC_FECHA ON AUGE_LOGACCESO (LOAC_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_INDEXES WHERE INDEX_NAME = 'IX_LOAC_SISU_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX IX_LOAC_SISU_FECHA ON AUGE_LOGACCESO (LOAC_SISU_ID, LOAC_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_INDEXES WHERE INDEX_NAME = 'IX_LOAC_CORREO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX IX_LOAC_CORREO_FECHA ON AUGE_LOGACCESO (LOWER(LOAC_CORREO), LOAC_FECHA)';
    END IF;
END;
/

-- Solo insercion (regla de negocio de F4): ningun UPDATE; DELETE solo
-- de registros con 12 meses o mas (D9). Si el cliente cambia D9, este
-- trigger y F4-T3-LOGACCESO_PURGA.sql se actualizan juntos.
CREATE OR REPLACE TRIGGER TRG_LOGACCESO_SOLO_INSERCION
BEFORE UPDATE OR DELETE ON AUGE_LOGACCESO
FOR EACH ROW
BEGIN
    IF UPDATING THEN
        RAISE_APPLICATION_ERROR(-20401, 'AUGE_LOGACCESO es de solo insercion: no se permite modificar registros.');
    END IF;

    IF DELETING AND :OLD.LOAC_FECHA >= ADD_MONTHS(SYSTIMESTAMP, -12) THEN
        RAISE_APPLICATION_ERROR(-20402, 'AUGE_LOGACCESO: solo se depuran registros con 12 meses o mas (D9).');
    END IF;
END;
/

-- Verificacion: la tabla, sus 3 indices y el trigger habilitado.
SELECT TABLE_NAME FROM USER_TABLES WHERE TABLE_NAME = 'AUGE_LOGACCESO';
SELECT INDEX_NAME FROM USER_INDEXES WHERE TABLE_NAME = 'AUGE_LOGACCESO' ORDER BY INDEX_NAME;
SELECT TRIGGER_NAME, STATUS FROM USER_TRIGGERS WHERE TRIGGER_NAME = 'TRG_LOGACCESO_SOLO_INSERCION';

-- Reversion (solo si se requiere deshacer el despliegue; respaldar
-- antes la tabla si ya tiene registros, RT-1. La API sigue
-- permitiendo login y logout sin la tabla):
-- DROP TRIGGER TRG_LOGACCESO_SOLO_INSERCION;
-- DROP TABLE AUGE_LOGACCESO PURGE;
-- DROP SEQUENCE SAUGE_LOGACCESO;
