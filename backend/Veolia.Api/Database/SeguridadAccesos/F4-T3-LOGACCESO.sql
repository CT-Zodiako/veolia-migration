-- ============================================================
-- F4 LOGS DE ACCESO: TABLA DE SOLO INSERCION
-- docs/requerimientos-seguridad-accesos.md §6 (RF-F4-1..10) y §8
-- (RF-F6-7, RF-F6-8)
-- odd/tasks/seguridad.md T3 (S1, S3); esquema TARIFICADOR en T6 (L24)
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
-- La tabla, la secuencia, los indices y el trigger se crean en el
-- esquema de la aplicacion TARIFICADOR, en su tablespace por defecto
-- (USERS). La API los usa sin esquema (CURRENT_SCHEMA = TARIFICADOR)
-- y no cambia.
--
-- Solo insercion: el trigger TRG_LOGACCESO_SOLO_INSERCION rechaza
-- cualquier UPDATE y cualquier DELETE de registros con menos de 12
-- meses (D9), venga de quien venga; la depuracion de los vencidos se
-- hace a mano con F4-T3-LOGACCESO_PURGA.sql. El propietario
-- TARIFICADOR podria truncar la tabla o deshabilitar el trigger: un
-- usuario de base de datos aparte solo con INSERT y SELECT sigue
-- pendiente como decision del DBA (odd/tasks/seguridad.md L12).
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
-- Idempotente: cada objeto solo se crea si no existe y el trigger se
-- reemplaza con el mismo texto. Puede ejecutarse varias veces.
--
-- Ejecutar conectado como TARIFICADOR (SQL Developer Run Script F5 o
-- DBeaver, ver README.md). No depende de CURRENT_SCHEMA: todos los
-- nombres van calificados con TARIFICADOR.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe
    FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_LOGACCESO';
    IF v_existe = 0 THEN
        -- CACHE 20: un login no espera un acceso al diccionario por cada NEXTVAL. Los huecos que
        -- deja el cache (reinicio de la instancia) no importan: LOAC_ID solo identifica la fila.
        EXECUTE IMMEDIATE 'CREATE SEQUENCE TARIFICADOR.SAUGE_LOGACCESO START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia TARIFICADOR.SAUGE_LOGACCESO creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Secuencia TARIFICADOR.SAUGE_LOGACCESO ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_LOGACCESO';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE TARIFICADOR.AUGE_LOGACCESO (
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

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE TARIFICADOR.AUGE_LOGACCESO IS
            'F4 Logs de acceso: solo insercion, retencion 12 meses (D9). Sin contrasenas ni codigos.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_LOGACCESO.LOAC_EVENTO IS
            'LOGIN | LOGOUT (F3 agrega los eventos de doble factor, RF-F4-4).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_LOGACCESO.LOAC_MOTIVO IS
            'Motivo del fallo: USUARIO_INEXISTENTE, CLAVE_INCORRECTA, USUARIO_INACTIVO, SISTEMA_NO_ASIGNADO, SEGUNDO_FACTOR_INVALIDO (F3).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_LOGACCESO.LOAC_SISU_ID IS
            'Usuario asociado; NULL si el correo digitado no existe.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_LOGACCESO.LOAC_SUPERADMIN IS
            '1 = evento de un superadministrador (RF-F6-7).']';

        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_LOGACCESO creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_LOGACCESO ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_LOAC_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_LOAC_FECHA ON TARIFICADOR.AUGE_LOGACCESO (LOAC_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_LOAC_SISU_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_LOAC_SISU_FECHA ON TARIFICADOR.AUGE_LOGACCESO (LOAC_SISU_ID, LOAC_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_LOAC_CORREO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_LOAC_CORREO_FECHA ON TARIFICADOR.AUGE_LOGACCESO (LOWER(LOAC_CORREO), LOAC_FECHA)';
    END IF;
END;
/

-- Solo insercion (regla de negocio de F4): ningun UPDATE; DELETE solo
-- de registros con 12 meses o mas (D9). Si el cliente cambia D9, este
-- trigger y F4-T3-LOGACCESO_PURGA.sql se actualizan juntos.
CREATE OR REPLACE TRIGGER TARIFICADOR.TRG_LOGACCESO_SOLO_INSERCION
BEFORE UPDATE OR DELETE ON TARIFICADOR.AUGE_LOGACCESO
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

-- Verificacion: la tabla, sus 3 indices (mas el de la clave primaria),
-- la secuencia y el trigger ENABLED, todos en TARIFICADOR.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_LOGACCESO';
SELECT OWNER, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_LOGACCESO' ORDER BY INDEX_NAME;
SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_LOGACCESO';
SELECT OWNER, TRIGGER_NAME, STATUS FROM ALL_TRIGGERS WHERE OWNER = 'TARIFICADOR' AND TRIGGER_NAME = 'TRG_LOGACCESO_SOLO_INSERCION';

-- Reversion (solo si se requiere deshacer el despliegue; respaldar
-- antes la tabla si ya tiene registros, RT-1. La API sigue
-- permitiendo login y logout sin la tabla):
-- DROP TRIGGER TARIFICADOR.TRG_LOGACCESO_SOLO_INSERCION;
-- DROP TABLE TARIFICADOR.AUGE_LOGACCESO PURGE;
-- DROP SEQUENCE TARIFICADOR.SAUGE_LOGACCESO;
