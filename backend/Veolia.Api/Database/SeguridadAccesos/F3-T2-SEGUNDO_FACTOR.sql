-- ============================================================
-- F3 DOBLE FACTOR (TOTP): SEGUNDO FACTOR Y CODIGOS DE RECUPERACION
-- docs/requerimientos-seguridad-accesos.md §5 (RF-F3-1..11) y §6
-- (RF-F4-2, RF-F4-4, RF-F4-6)
-- odd/tasks/doble-factor.md T2 (S1, S3, S5, S7); esquema VEOLIA_SEG
-- como F2, F4 y F5 (odd/tasks/seguridad.md T5 L20, T7 L35)
--
-- AUGE_SEGUNDOFACTOR, una fila por usuario (S3: obligatorio para
-- todos; la fila se crea al iniciar el enrolamiento):
--   SISU_ID                     usuario (clave primaria).
--   SEFA_SECRETO                secreto TOTP (S1: RFC 6238, SHA-1,
--                               6 digitos, 30 s) cifrado por la API
--                               (AES-GCM / Data Protection) y guardado
--                               en base64. La clave de cifrado se
--                               guarda fuera de la base de datos y del
--                               repositorio (variable de entorno o
--                               almacen de secretos, S7). El secreto
--                               nunca se guarda en claro ni con hash
--                               (hay que poder recuperarlo para
--                               validar el codigo). VARCHAR2(512):
--                               cabe el payload cifrado en base64.
--   SEFA_ESTADO                 0 = pendiente de confirmar, 1 = activo
--                               (RF-F3-2: solo se activa con un primer
--                               codigo valido; CK_SEFA_CONFIRMACION
--                               exige SEFA_FECHA_CONFIRMACION en 1).
--   SEFA_FECHA_ALTA             inicio del enrolamiento.
--   SEFA_FECHA_CONFIRMACION     primer codigo valido.
--   SEFA_ULTIMO_PASO            ultimo paso de tiempo TOTP aceptado
--                               (segundos Unix / 30). La API rechaza
--                               un codigo de un paso menor o igual:
--                               un codigo no se usa dos veces
--                               (RF-F3-11, S7; ventana +-1, D6).
--   SEFA_INTENTOS_FALLIDOS      codigos fallidos consecutivos (S5,
--                               RF-F3-10); vuelve a 0 con un acierto.
--   SEFA_FECHA_ULTIMO_FALLO     fecha-hora del ultimo codigo fallido;
--                               NULL si no hubo. Ventana de RF-F3-10
--                               (5 fallos en 10 minutos, ajustable):
--                               si el fallo anterior es mas viejo que
--                               la ventana, la API reinicia el
--                               contador antes de sumar el nuevo.
--   SEFA_BLOQUEADO_HASTA        el segundo paso queda bloqueado hasta
--                               esta fecha-hora tras N fallos (S5).
-- Sin columna de fecha de restablecimiento: el restablecimiento borra
-- la fila (ver abajo) y su registro queda en AUGE_AUDITORIA (F5).
--
-- AUGE_CODIGORECUPERACION, codigos de un solo uso (RF-F3-3, RF-F3-6,
-- S7: 8 a 10, mostrados una sola vez, regenerables):
--   CORE_ID (secuencia SAUGE_CODIGORECUPERACION), SISU_ID, CORE_HASH
--   (hash bcrypt, 60 caracteres; VARCHAR2(100) con margen), CORE_USADO
--   (0/1), CORE_FECHA_USO y CORE_FECHA_CREACION. El codigo nunca se
--   guarda en claro, solo su hash. Indice IX_CORE_SISU para leer los
--   codigos de un usuario. FK_CORE_SEFA (mismo esquema, sin borrado en
--   cascada): un codigo pertenece a un enrolamiento; la API borra los
--   codigos antes que la fila de AUGE_SEGUNDOFACTOR.
--
-- Sin clave foranea hacia TARIFICADOR.AUGE_SISUSUARIO, igual que
-- LOAC_SISU_ID, AUDI_SISU_ACTOR, AUDI_SISU_OBJETIVO y POCL_SISU_MOD en
-- las demas tablas de VEOLIA_SEG: una clave entre esquemas exigiria
-- GRANT REFERENCES sobre la tabla del login a VEOLIA_SEG y bloquearia
-- esa tabla al crearla (horario laboral, ORA-00054). La API valida el
-- SISU_ID y los usuarios no se borran, solo se desactivan.
--
-- Esquemas y permisos (T5, L20):
--   * Tablas, secuencia e indices en VEOLIA_SEG (requiere
--     F0-T5-ESQUEMA_VEOLIA_SEG.sql aplicado antes), en su tablespace
--     por defecto (USERS): sin clausula de tablespace.
--   * TARIFICADOR recibe SELECT, INSERT, UPDATE y DELETE sobre las dos
--     tablas y SELECT sobre la secuencia, mas sinonimos privados con
--     los mismos nombres: la API los usa sin esquema con
--     CURRENT_SCHEMA = TARIFICADOR.
--   * DELETE: no son tablas de auditoria ni de solo insercion (no
--     tienen trigger). El restablecimiento por un administrador o
--     superadministrador (T5, RF-F3-8) y la desactivacion del doble
--     factor de un usuario por un superadministrador
--     (odd/tasks/doble-factor-por-usuario.md T3) son borrados: el
--     restablecimiento borra primero los codigos del usuario y despues
--     su fila de AUGE_SEGUNDOFACTOR (orden que exige FK_CORE_SEFA), en
--     la misma transaccion, y la desactivacion hace lo mismo; el
--     usuario debe enrolarse de nuevo en su siguiente login (S3). Regenerar los codigos borra los anteriores
--     (RF-F3-7). El historial de esos cambios queda en AUGE_AUDITORIA
--     y AUGE_LOGACCESO, que siguen sin DELETE.
--   * Si TARIFICADOR ya tiene un objeto (no sinonimo) con alguno de
--     esos nombres el script falla sin cambiar nada (ORA-20301).
--
-- Log de acceso (RF-F4-2, RF-F4-4; odd/tasks/doble-factor.md T4):
-- valores que la API escribira en AUGE_LOGACCESO, sin cambiar esa
-- tabla:
--   LOAC_EVENTO (VARCHAR2(30)):
--     SEGUNDO_FACTOR              verificacion del codigo TOTP en el
--                                 login (EXITOSO o FALLIDO).
--     SEGUNDO_FACTOR_ACTIVADO     enrolamiento confirmado.
--     SEGUNDO_FACTOR_DESACTIVADO  desactivacion del doble factor de
--                                 un usuario por un
--                                 superadministrador.
--     SEGUNDO_FACTOR_RESTABLECIDO restablecimiento por un
--                                 administrador o superadministrador.
--     CODIGOS_REGENERADOS         regeneracion de codigos.
--     CODIGO_RECUPERACION         login con un codigo de recuperacion.
--     BLOQUEO_SEGUNDO_FACTOR      limitacion de intentos (S5).
--   LOAC_MOTIVO (VARCHAR2(40)), en los FALLIDO:
--     SEGUNDO_FACTOR_INVALIDO (ya listado en F4),
--     CODIGO_RECUPERACION_INVALIDO y SEGUNDO_FACTOR_BLOQUEADO.
-- F4-T3-LOGACCESO.sql solo tiene CHECK en LOAC_RESULTADO (EXITOSO,
-- FALLIDO) y LOAC_SUPERADMIN: ninguno sobre LOAC_EVENTO ni LOAC_MOTIVO,
-- y todos los valores caben en sus columnas, asi que no hace falta
-- modificar AUGE_LOGACCESO. La verificacion 6 lo comprueba en la base.
-- Nunca se registran secretos ni codigos (RF-F4-6).
--
-- No modifica datos existentes: solo crea objetos nuevos, vacios.
-- Mientras las tablas no existan la API de doble factor no puede
-- funcionar: aplicar este script antes de desplegarla (T3/T4).
--
-- Idempotente: cada objeto solo se crea si no existe; los GRANT y los
-- CREATE OR REPLACE SYNONYM se pueden repetir. Puede ejecutarse varias
-- veces.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o, en
-- DBeaver, dbeaver/F3-T2-SEGUNDO_FACTOR.dbeaver.sql, ver README.md).
-- No depende de CURRENT_SCHEMA: todos los nombres van calificados.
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
        RAISE_APPLICATION_ERROR(-20300,
            'No existe el esquema VEOLIA_SEG: ejecute primero F0-T5-ESQUEMA_VEOLIA_SEG.sql.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'
      AND OBJECT_NAME IN ('AUGE_SEGUNDOFACTOR', 'AUGE_CODIGORECUPERACION', 'SAUGE_CODIGORECUPERACION') AND OBJECT_TYPE <> 'SYNONYM';
    IF v_existe > 0 THEN
        RAISE_APPLICATION_ERROR(-20301,
            'TARIFICADOR.AUGE_SEGUNDOFACTOR, TARIFICADOR.AUGE_CODIGORECUPERACION o TARIFICADOR.SAUGE_CODIGORECUPERACION ya existe como tabla u otro objeto; no se pueden crear los sinonimos. No se cambio nada.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_SEGUNDOFACTOR';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE VEOLIA_SEG.AUGE_SEGUNDOFACTOR (
                SISU_ID                      NUMBER          NOT NULL,
                SEFA_SECRETO                 VARCHAR2(512)   NOT NULL,
                SEFA_ESTADO                  NUMBER(1,0)     DEFAULT 0 NOT NULL,
                SEFA_FECHA_ALTA              TIMESTAMP       DEFAULT SYSTIMESTAMP NOT NULL,
                SEFA_FECHA_CONFIRMACION      TIMESTAMP,
                SEFA_ULTIMO_PASO             NUMBER,
                SEFA_INTENTOS_FALLIDOS       NUMBER(5,0)     DEFAULT 0 NOT NULL,
                SEFA_FECHA_ULTIMO_FALLO      TIMESTAMP,
                SEFA_BLOQUEADO_HASTA         TIMESTAMP,
                CONSTRAINT PK_AUGE_SEGUNDOFACTOR PRIMARY KEY (SISU_ID),
                CONSTRAINT CK_SEFA_ESTADO CHECK (SEFA_ESTADO IN (0, 1)),
                CONSTRAINT CK_SEFA_CONFIRMACION CHECK (SEFA_ESTADO = 0 OR SEFA_FECHA_CONFIRMACION IS NOT NULL),
                CONSTRAINT CK_SEFA_INTENTOS CHECK (SEFA_INTENTOS_FALLIDOS >= 0)
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE VEOLIA_SEG.AUGE_SEGUNDOFACTOR IS
            'F3 Doble factor TOTP: una fila por usuario. Secreto cifrado con una clave fuera de la base de datos.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_SEGUNDOFACTOR.SEFA_SECRETO IS
            'Secreto TOTP cifrado por la API (base64). Nunca en claro ni con hash.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_SEGUNDOFACTOR.SEFA_ESTADO IS
            '0 = pendiente de confirmar, 1 = activo (primer codigo valido, RF-F3-2).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_SEGUNDOFACTOR.SEFA_ULTIMO_PASO IS
            'Ultimo paso de tiempo TOTP aceptado (segundos Unix / 30): un codigo no se reutiliza (RF-F3-11).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_SEGUNDOFACTOR.SEFA_INTENTOS_FALLIDOS IS
            'Codigos fallidos consecutivos (RF-F3-10); vuelve a 0 con un acierto.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_SEGUNDOFACTOR.SEFA_FECHA_ULTIMO_FALLO IS
            'Ultimo codigo fallido; si es anterior a la ventana de RF-F3-10 el contador se reinicia.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_SEGUNDOFACTOR.SEFA_BLOQUEADO_HASTA IS
            'Segundo paso bloqueado hasta esta fecha-hora por intentos fallidos.']';

        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_SEGUNDOFACTOR creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_SEGUNDOFACTOR ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_CODIGORECUPERACION';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE SEQUENCE VEOLIA_SEG.SAUGE_CODIGORECUPERACION START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia VEOLIA_SEG.SAUGE_CODIGORECUPERACION creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Secuencia VEOLIA_SEG.SAUGE_CODIGORECUPERACION ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_CODIGORECUPERACION';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE VEOLIA_SEG.AUGE_CODIGORECUPERACION (
                CORE_ID              NUMBER          NOT NULL,
                SISU_ID              NUMBER          NOT NULL,
                CORE_HASH            VARCHAR2(100)   NOT NULL,
                CORE_USADO           NUMBER(1,0)     DEFAULT 0 NOT NULL,
                CORE_FECHA_USO       TIMESTAMP,
                CORE_FECHA_CREACION  TIMESTAMP       DEFAULT SYSTIMESTAMP NOT NULL,
                CONSTRAINT PK_AUGE_CODIGORECUPERACION PRIMARY KEY (CORE_ID),
                CONSTRAINT CK_CORE_USADO CHECK (CORE_USADO IN (0, 1)),
                CONSTRAINT CK_CORE_FECHA_USO CHECK (CORE_USADO = 0 OR CORE_FECHA_USO IS NOT NULL),
                CONSTRAINT FK_CORE_SEFA FOREIGN KEY (SISU_ID) REFERENCES VEOLIA_SEG.AUGE_SEGUNDOFACTOR (SISU_ID)
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE VEOLIA_SEG.AUGE_CODIGORECUPERACION IS
            'F3 Codigos de recuperacion de un solo uso: solo el hash bcrypt, nunca el codigo.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_CODIGORECUPERACION.CORE_HASH IS
            'Hash bcrypt del codigo de recuperacion.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_CODIGORECUPERACION.CORE_USADO IS
            '1 = ya usado (RF-F3-6): no vuelve a dar acceso.']';

        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_CODIGORECUPERACION creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_CODIGORECUPERACION ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_CORE_SISU';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX VEOLIA_SEG.IX_CORE_SISU ON VEOLIA_SEG.AUGE_CODIGORECUPERACION (SISU_ID)';
    END IF;
END;
/

-- Permisos minimos de la aplicacion (DELETE justificado en el
-- encabezado) y SELECT de la secuencia para NEXTVAL; sinonimos
-- privados con los mismos nombres en TARIFICADOR.
GRANT SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.AUGE_SEGUNDOFACTOR TO TARIFICADOR;
GRANT SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.AUGE_CODIGORECUPERACION TO TARIFICADOR;
GRANT SELECT ON VEOLIA_SEG.SAUGE_CODIGORECUPERACION TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_SEGUNDOFACTOR FOR VEOLIA_SEG.AUGE_SEGUNDOFACTOR;
CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_CODIGORECUPERACION FOR VEOLIA_SEG.AUGE_CODIGORECUPERACION;
CREATE OR REPLACE SYNONYM TARIFICADOR.SAUGE_CODIGORECUPERACION FOR VEOLIA_SEG.SAUGE_CODIGORECUPERACION;

-- Verificacion 1: las 2 tablas, sus indices (IX_CORE_SISU mas los de
-- las 2 claves primarias) y la secuencia, todos en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_SEGUNDOFACTOR', 'AUGE_CODIGORECUPERACION') ORDER BY TABLE_NAME;
SELECT OWNER, TABLE_NAME, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_SEGUNDOFACTOR', 'AUGE_CODIGORECUPERACION') ORDER BY TABLE_NAME, INDEX_NAME;
SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_CODIGORECUPERACION';

-- Verificacion 2: 8 filas, todas ENABLED: CK_CORE_FECHA_USO,
-- CK_CORE_USADO, CK_SEFA_CONFIRMACION, CK_SEFA_ESTADO, CK_SEFA_INTENTOS,
-- FK_CORE_SEFA (DELETE_RULE = NO ACTION), PK_AUGE_CODIGORECUPERACION
-- y PK_AUGE_SEGUNDOFACTOR.
SELECT TABLE_NAME, CONSTRAINT_NAME, CONSTRAINT_TYPE, STATUS, DELETE_RULE
FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_SEGUNDOFACTOR', 'AUGE_CODIGORECUPERACION') AND GENERATED = 'USER NAME'
ORDER BY CONSTRAINT_NAME;

-- Verificacion 3: permisos de TARIFICADOR; cada tabla exactamente
-- DELETE, INSERT, SELECT y UPDATE, la secuencia exactamente SELECT.
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_SEGUNDOFACTOR', 'AUGE_CODIGORECUPERACION', 'SAUGE_CODIGORECUPERACION')
ORDER BY TABLE_NAME, PRIVILEGE;

-- Verificacion 4: debe devolver 0 filas (ningun permiso de mas, por
-- ejemplo ALTER, INDEX o REFERENCES).
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_SEGUNDOFACTOR'
  AND PRIVILEGE NOT IN ('DELETE', 'INSERT', 'SELECT', 'UPDATE')
UNION ALL
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_CODIGORECUPERACION'
  AND PRIVILEGE NOT IN ('DELETE', 'INSERT', 'SELECT', 'UPDATE')
UNION ALL
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'SAUGE_CODIGORECUPERACION'
  AND PRIVILEGE <> 'SELECT';

-- Verificacion 5: tres filas, los sinonimos apuntan a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_SEGUNDOFACTOR', 'AUGE_CODIGORECUPERACION', 'SAUGE_CODIGORECUPERACION')
ORDER BY SYNONYM_NAME;

-- Verificacion 6 (log de acceso, sin cambios): las restricciones CHECK
-- con nombre de AUGE_LOGACCESO deben ser solo CK_LOAC_RESULTADO y
-- CK_LOAC_SUPERADMIN (ninguna sobre LOAC_EVENTO ni LOAC_MOTIVO), y las
-- columnas LOAC_EVENTO de 30 y LOAC_MOTIVO de 40. Si aparece otra
-- restriccion o un largo menor, detenerse y enviar el resultado.
SELECT CONSTRAINT_NAME, STATUS
FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO' AND CONSTRAINT_TYPE = 'C' AND GENERATED = 'USER NAME'
ORDER BY CONSTRAINT_NAME;
SELECT COLUMN_NAME, DATA_TYPE, DATA_LENGTH
FROM ALL_TAB_COLUMNS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO' AND COLUMN_NAME IN ('LOAC_EVENTO', 'LOAC_MOTIVO')
ORDER BY COLUMN_NAME;

-- Verificacion 7: ambas tablas vacias (0, 0) en el despliegue; el
-- script no carga ni cambia datos.
SELECT (SELECT COUNT(*) FROM VEOLIA_SEG.AUGE_SEGUNDOFACTOR) AS SEGUNDOFACTOR, (SELECT COUNT(*) FROM VEOLIA_SEG.AUGE_CODIGORECUPERACION) AS CODIGOS FROM DUAL;

-- Reversion (solo si se requiere deshacer el despliegue; borra los
-- enrolamientos y codigos: todos los usuarios tendrian que enrolarse
-- de nuevo. Respaldar antes las tablas si tienen filas, RT-1. Quitar
-- primero los sinonimos: si quedaran apuntando a objetos borrados la
-- API recibiria ORA-00980 en vez de ORA-00942. La tabla de codigos se
-- borra antes que la de segundo factor por FK_CORE_SEFA):
-- DROP SYNONYM TARIFICADOR.AUGE_SEGUNDOFACTOR;
-- DROP SYNONYM TARIFICADOR.AUGE_CODIGORECUPERACION;
-- DROP SYNONYM TARIFICADOR.SAUGE_CODIGORECUPERACION;
-- REVOKE SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.AUGE_SEGUNDOFACTOR FROM TARIFICADOR;
-- REVOKE SELECT, INSERT, UPDATE, DELETE ON VEOLIA_SEG.AUGE_CODIGORECUPERACION FROM TARIFICADOR;
-- REVOKE SELECT ON VEOLIA_SEG.SAUGE_CODIGORECUPERACION FROM TARIFICADOR;
-- DROP TABLE VEOLIA_SEG.AUGE_CODIGORECUPERACION PURGE;
-- DROP TABLE VEOLIA_SEG.AUGE_SEGUNDOFACTOR PURGE;
-- DROP SEQUENCE VEOLIA_SEG.SAUGE_CODIGORECUPERACION;
