-- ============================================================
-- F4 LOGS DE ACCESO: TABLA DE SOLO INSERCION
-- docs/requerimientos-seguridad-accesos.md §6 (RF-F4-1..10) y §8
-- (RF-F6-7, RF-F6-8)
-- odd/tasks/seguridad.md T3 (S1, S3); esquema VEOLIA_SEG en T5 (L20) y T7 (L35)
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
-- Solo insercion, en dos capas:
--   * Permisos (T5, L20): la tabla, la secuencia, los indices y el
--     trigger viven en VEOLIA_SEG (requiere F0-T5-ESQUEMA_VEOLIA_SEG.sql
--     aplicado antes). TARIFICADOR solo recibe INSERT y SELECT sobre la
--     tabla y SELECT sobre la secuencia, mas sinonimos privados con los
--     mismos nombres: la API sigue usando AUGE_LOGACCESO y
--     SAUGE_LOGACCESO sin esquema (CURRENT_SCHEMA = TARIFICADOR) y no
--     cambia. Conectada como TARIFICADOR no puede modificar, borrar,
--     truncar ni deshabilitar el trigger. Si la API se conecta como
--     TARIFICADOR_ADMIN esta capa no aplica (su rol DBA tiene
--     privilegios ANY).
--   * Trigger: TRG_LOGACCESO_SOLO_INSERCION rechaza cualquier UPDATE y
--     cualquier DELETE de registros con menos de 12 meses (D9), venga
--     de quien venga; la depuracion de los vencidos se hace conectado
--     como TARIFICADOR_ADMIN con F4-T3-LOGACCESO_PURGA.sql.
-- Si TARIFICADOR ya tiene un objeto (no sinonimo) con el nombre de la
-- tabla o de la secuencia el script falla sin cambiar nada.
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
-- Idempotente: cada objeto solo se crea si no existe; el GRANT y el
-- CREATE OR REPLACE SYNONYM se pueden repetir. Puede ejecutarse varias
-- veces.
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
        RAISE_APPLICATION_ERROR(-20400,
            'No existe el esquema VEOLIA_SEG: ejecute primero F0-T5-ESQUEMA_VEOLIA_SEG.sql.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'
      AND OBJECT_NAME IN ('AUGE_LOGACCESO', 'SAUGE_LOGACCESO')
      AND OBJECT_TYPE <> 'SYNONYM';
    IF v_existe > 0 THEN
        RAISE_APPLICATION_ERROR(-20403,
            'TARIFICADOR.AUGE_LOGACCESO o TARIFICADOR.SAUGE_LOGACCESO ya existe como tabla u otro objeto; no se pueden crear los sinonimos. No se cambio nada.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_LOGACCESO';
    IF v_existe = 0 THEN
        -- CACHE 20: un login no espera un acceso al diccionario por cada NEXTVAL. Los huecos que
        -- deja el cache (reinicio de la instancia) no importan: LOAC_ID solo identifica la fila.
        EXECUTE IMMEDIATE 'CREATE SEQUENCE VEOLIA_SEG.SAUGE_LOGACCESO START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia VEOLIA_SEG.SAUGE_LOGACCESO creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Secuencia VEOLIA_SEG.SAUGE_LOGACCESO ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE VEOLIA_SEG.AUGE_LOGACCESO (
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

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE VEOLIA_SEG.AUGE_LOGACCESO IS
            'F4 Logs de acceso: solo insercion, retencion 12 meses (D9). Sin contrasenas ni codigos.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_EVENTO IS
            'LOGIN | LOGOUT (F3 agrega los eventos de doble factor, RF-F4-4).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_MOTIVO IS
            'Motivo del fallo: USUARIO_INEXISTENTE, CLAVE_INCORRECTA, USUARIO_INACTIVO, SISTEMA_NO_ASIGNADO, SEGUNDO_FACTOR_INVALIDO (F3).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_SISU_ID IS
            'Usuario asociado; NULL si el correo digitado no existe.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_SUPERADMIN IS
            '1 = evento de un superadministrador (RF-F6-7).']';

        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_LOGACCESO creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_LOGACCESO ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_LOAC_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX VEOLIA_SEG.IX_LOAC_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOAC_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_LOAC_SISU_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX VEOLIA_SEG.IX_LOAC_SISU_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOAC_SISU_ID, LOAC_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_LOAC_CORREO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX VEOLIA_SEG.IX_LOAC_CORREO_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOWER(LOAC_CORREO), LOAC_FECHA)';
    END IF;
END;
/

-- Solo insercion (regla de negocio de F4): ningun UPDATE; DELETE solo
-- de registros con 12 meses o mas (D9). Si el cliente cambia D9, este
-- trigger y F4-T3-LOGACCESO_PURGA.sql se actualizan juntos.
CREATE OR REPLACE TRIGGER VEOLIA_SEG.TRG_LOGACCESO_SOLO_INSERCION
BEFORE UPDATE OR DELETE ON VEOLIA_SEG.AUGE_LOGACCESO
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

-- Permisos minimos de la aplicacion: solo INSERT y SELECT (nunca
-- UPDATE ni DELETE) y SELECT de la secuencia para NEXTVAL; sinonimos
-- privados con los mismos nombres en TARIFICADOR.
GRANT SELECT, INSERT ON VEOLIA_SEG.AUGE_LOGACCESO TO TARIFICADOR;
GRANT SELECT ON VEOLIA_SEG.SAUGE_LOGACCESO TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_LOGACCESO FOR VEOLIA_SEG.AUGE_LOGACCESO;
CREATE OR REPLACE SYNONYM TARIFICADOR.SAUGE_LOGACCESO FOR VEOLIA_SEG.SAUGE_LOGACCESO;

-- Verificacion 1: la tabla, sus 3 indices (mas el de la clave
-- primaria), la secuencia y el trigger ENABLED, todos en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO';
SELECT OWNER, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO' ORDER BY INDEX_NAME;
SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_LOGACCESO';
SELECT OWNER, TRIGGER_NAME, STATUS FROM ALL_TRIGGERS WHERE OWNER = 'VEOLIA_SEG' AND TRIGGER_NAME = 'TRG_LOGACCESO_SOLO_INSERCION';

-- Verificacion 2: permisos de TARIFICADOR; tabla exactamente INSERT y
-- SELECT, secuencia exactamente SELECT.
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_LOGACCESO', 'SAUGE_LOGACCESO')
ORDER BY TABLE_NAME, PRIVILEGE;

-- Verificacion 3: debe devolver 0 filas (TARIFICADOR sin UPDATE,
-- DELETE ni ningun otro permiso sobre el log o la secuencia).
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO'
  AND PRIVILEGE NOT IN ('INSERT', 'SELECT')
UNION ALL
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'SAUGE_LOGACCESO'
  AND PRIVILEGE <> 'SELECT';

-- Verificacion 4: dos filas, ambos sinonimos apuntan a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_LOGACCESO', 'SAUGE_LOGACCESO')
ORDER BY SYNONYM_NAME;

-- Verificacion 5 (informativa): privilegios de sistema de TARIFICADOR,
-- directos o por roles, que saltarian los permisos de objeto (UPDATE,
-- DELETE o TRUNCATE de cualquier tabla, deshabilitar triggers). Debe
-- devolver 0 filas; si devuelve alguna, la proteccion depende solo del
-- trigger: enviar el resultado (decision del DBA).
SELECT GRANTEE, PRIVILEGE
FROM DBA_SYS_PRIVS
WHERE PRIVILEGE IN ('UPDATE ANY TABLE', 'DELETE ANY TABLE', 'DROP ANY TABLE', 'ALTER ANY TABLE', 'ALTER ANY TRIGGER', 'DROP ANY TRIGGER')
  AND (GRANTEE = 'TARIFICADOR'
       OR GRANTEE IN (SELECT GRANTED_ROLE FROM DBA_ROLE_PRIVS
                      START WITH GRANTEE = 'TARIFICADOR'
                      CONNECT BY PRIOR GRANTED_ROLE = GRANTEE))
ORDER BY GRANTEE, PRIVILEGE;

-- Reversion (solo si se requiere deshacer el despliegue; respaldar
-- antes la tabla si ya tiene registros, RT-1. La API sigue
-- permitiendo login y logout sin la tabla. Quitar primero los
-- sinonimos: si quedaran apuntando a objetos borrados la API recibiria
-- ORA-00980 en vez de ORA-00942):
-- DROP SYNONYM TARIFICADOR.AUGE_LOGACCESO;
-- DROP SYNONYM TARIFICADOR.SAUGE_LOGACCESO;
-- REVOKE SELECT, INSERT ON VEOLIA_SEG.AUGE_LOGACCESO FROM TARIFICADOR;
-- REVOKE SELECT ON VEOLIA_SEG.SAUGE_LOGACCESO FROM TARIFICADOR;
-- DROP TRIGGER VEOLIA_SEG.TRG_LOGACCESO_SOLO_INSERCION;
-- DROP TABLE VEOLIA_SEG.AUGE_LOGACCESO PURGE;
-- DROP SEQUENCE VEOLIA_SEG.SAUGE_LOGACCESO;
