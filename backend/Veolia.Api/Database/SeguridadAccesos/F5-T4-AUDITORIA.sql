-- ============================================================
-- F5 AUDITORIA DE CAMBIOS: TABLA DE SOLO INSERCION
-- docs/requerimientos-seguridad-accesos.md §7 (RF-F5-7..11), §4
-- (RF-F2-9) y §8 (RF-F6-6, RF-F6-8)
-- odd/tasks/seguridad.md T4 (S1, S4); esquema VEOLIA_SEG en T5 (L20) y T7 (L35)
--
-- Un registro por cambio (RF-F5-8): AUDI_FECHA (SYSTIMESTAMP),
-- AUDI_TIPO (USUARIO_CREADO, USUARIO_MODIFICADO, USUARIO_ACTIVADO,
-- USUARIO_DESACTIVADO, CLAVE_RESTABLECIDA, CLAVE_CAMBIADA,
-- ASIGNACION_SISTEMAS, ASIGNACION_MENUS, ASIGNACION_APS,
-- POLITICA_CLAVE, SUPERADMIN_OTORGADO, SUPERADMIN_RETIRADO; F1 agrega
-- los de roles sin cambiar la tabla; sin CHECK para no exigir un ALTER
-- por tipo nuevo), quien (AUDI_SISU_ACTOR y su correo), usuario
-- afectado (AUDI_SISU_OBJETIVO y su correo; NULL en la politica de
-- contrasenas), que cambio (AUDI_CAMPO) y valores anterior/nuevo
-- legibles. Nunca contrasenas, hashes ni secretos: un cambio de
-- contrasena se registra sin valores.
--
-- La API escribe en la misma transaccion que el cambio: un cambio
-- fallido no deja registro y un registro que no se puede escribir
-- deshace el cambio. Por eso este script y F5-T4-SISU_FECHAS.sql se
-- aplican antes de desplegar la API de T4 (sin la tabla la consulta
-- devuelve una lista vacia con un aviso y los cambios auditados fallan
-- sin aplicarse).
--
-- Solo insercion, en dos capas:
--   * Permisos (T5, L20): la tabla, la secuencia, los indices y el
--     trigger viven en VEOLIA_SEG (requiere F0-T5-ESQUEMA_VEOLIA_SEG.sql
--     aplicado antes). TARIFICADOR solo recibe INSERT y SELECT sobre la
--     tabla y SELECT sobre la secuencia, mas sinonimos privados con los
--     mismos nombres: la API sigue usando AUGE_AUDITORIA y
--     SAUGE_AUDITORIA sin esquema (CURRENT_SCHEMA = TARIFICADOR) y no
--     cambia. Conectada como TARIFICADOR no puede modificar, borrar,
--     truncar ni deshabilitar el trigger. Si la API se conecta como
--     TARIFICADOR_ADMIN esta capa no aplica (su rol DBA tiene
--     privilegios ANY).
--   * Trigger: TRG_AUDITORIA_SOLO_INSERCION rechaza todo UPDATE y
--     DELETE, venga de quien venga (retencion indefinida mientras el
--     cliente no defina otro plazo, D9 como referencia).
-- Si TARIFICADOR ya tiene un objeto (no sinonimo) con el nombre de la
-- tabla o de la secuencia el script falla sin cambiar nada.
--
-- Indices de los filtros (RF-F5-10): fecha, correo de quien hizo el
-- cambio en minusculas (exacto o prefijo; el "contiene" de la pantalla
-- lo acota el rango de fechas), tipo y usuario afectado. Columnas
-- VARCHAR2 en BYTE: la API corta los valores a 4000 bytes UTF-8.
--
-- Idempotente: cada objeto solo se crea si no existe; el GRANT y el
-- CREATE OR REPLACE SYNONYM se pueden repetir.
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o DBeaver,
-- ver README.md). No depende de CURRENT_SCHEMA: todos los nombres van
-- calificados. Script versionado: su aplicacion en cada base es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';
    IF v_existe = 0 THEN
        RAISE_APPLICATION_ERROR(-20500,
            'No existe el esquema VEOLIA_SEG: ejecute primero F0-T5-ESQUEMA_VEOLIA_SEG.sql.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'
      AND OBJECT_NAME IN ('AUGE_AUDITORIA', 'SAUGE_AUDITORIA')
      AND OBJECT_TYPE <> 'SYNONYM';
    IF v_existe > 0 THEN
        RAISE_APPLICATION_ERROR(-20502,
            'TARIFICADOR.AUGE_AUDITORIA o TARIFICADOR.SAUGE_AUDITORIA ya existe como tabla u otro objeto; no se pueden crear los sinonimos. No se cambio nada.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_AUDITORIA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE SEQUENCE VEOLIA_SEG.SAUGE_AUDITORIA START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia VEOLIA_SEG.SAUGE_AUDITORIA creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Secuencia VEOLIA_SEG.SAUGE_AUDITORIA ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_AUDITORIA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE VEOLIA_SEG.AUGE_AUDITORIA (
                AUDI_ID               NUMBER          NOT NULL,
                AUDI_FECHA            TIMESTAMP       DEFAULT SYSTIMESTAMP NOT NULL,
                AUDI_TIPO             VARCHAR2(40)    NOT NULL,
                AUDI_SISU_ACTOR       NUMBER          NOT NULL,
                AUDI_ACTOR_CORREO     VARCHAR2(254),
                AUDI_SISU_OBJETIVO    NUMBER,
                AUDI_OBJETIVO_CORREO  VARCHAR2(254),
                AUDI_CAMPO            VARCHAR2(100)   NOT NULL,
                AUDI_VALOR_ANTERIOR   VARCHAR2(4000),
                AUDI_VALOR_NUEVO      VARCHAR2(4000),
                CONSTRAINT PK_AUGE_AUDITORIA PRIMARY KEY (AUDI_ID)
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE VEOLIA_SEG.AUGE_AUDITORIA IS
            'F5 Auditoria de cambios: solo insercion, sin contrasenas ni secretos.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_AUDITORIA.AUDI_TIPO IS
            'Tipo de cambio (USUARIO_*, CLAVE_*, ASIGNACION_*, POLITICA_CLAVE, SUPERADMIN_*; F1 agrega ROL_*).']';

        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_AUDITORIA creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_AUDITORIA ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_AUDI_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX VEOLIA_SEG.IX_AUDI_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_AUDI_ACTOR_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX VEOLIA_SEG.IX_AUDI_ACTOR_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (LOWER(AUDI_ACTOR_CORREO), AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_AUDI_TIPO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX VEOLIA_SEG.IX_AUDI_TIPO_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_TIPO, AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND INDEX_NAME = 'IX_AUDI_OBJETIVO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX VEOLIA_SEG.IX_AUDI_OBJETIVO_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_SISU_OBJETIVO, AUDI_FECHA)';
    END IF;
END;
/

-- Solo insercion (regla de negocio de F5): ningun UPDATE ni DELETE.
CREATE OR REPLACE TRIGGER VEOLIA_SEG.TRG_AUDITORIA_SOLO_INSERCION
BEFORE UPDATE OR DELETE ON VEOLIA_SEG.AUGE_AUDITORIA
FOR EACH ROW
BEGIN
    RAISE_APPLICATION_ERROR(-20501, 'AUGE_AUDITORIA es de solo insercion: no se permite modificar ni eliminar registros.');
END;
/

-- Permisos minimos de la aplicacion: solo INSERT y SELECT (nunca
-- UPDATE ni DELETE) y SELECT de la secuencia para NEXTVAL; sinonimos
-- privados con los mismos nombres en TARIFICADOR.
GRANT SELECT, INSERT ON VEOLIA_SEG.AUGE_AUDITORIA TO TARIFICADOR;
GRANT SELECT ON VEOLIA_SEG.SAUGE_AUDITORIA TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_AUDITORIA FOR VEOLIA_SEG.AUGE_AUDITORIA;
CREATE OR REPLACE SYNONYM TARIFICADOR.SAUGE_AUDITORIA FOR VEOLIA_SEG.SAUGE_AUDITORIA;

-- Verificacion 1: la tabla, sus 4 indices (mas el de la clave
-- primaria), la secuencia y el trigger ENABLED, todos en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_AUDITORIA';
SELECT OWNER, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_AUDITORIA' ORDER BY INDEX_NAME;
SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_AUDITORIA';
SELECT OWNER, TRIGGER_NAME, STATUS FROM ALL_TRIGGERS WHERE OWNER = 'VEOLIA_SEG' AND TRIGGER_NAME = 'TRG_AUDITORIA_SOLO_INSERCION';

-- Verificacion 2: permisos de TARIFICADOR; tabla exactamente INSERT y
-- SELECT, secuencia exactamente SELECT.
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_AUDITORIA', 'SAUGE_AUDITORIA')
ORDER BY TABLE_NAME, PRIVILEGE;

-- Verificacion 3: debe devolver 0 filas (TARIFICADOR sin UPDATE,
-- DELETE ni ningun otro permiso sobre la auditoria o la secuencia).
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_AUDITORIA'
  AND PRIVILEGE NOT IN ('INSERT', 'SELECT')
UNION ALL
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'SAUGE_AUDITORIA'
  AND PRIVILEGE <> 'SELECT';

-- Verificacion 4: dos filas, ambos sinonimos apuntan a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_AUDITORIA', 'SAUGE_AUDITORIA')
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
-- antes la tabla si ya tiene registros, RT-1. Sin la tabla los cambios
-- auditados de la API fallan sin aplicarse. Quitar primero los
-- sinonimos: si quedaran apuntando a objetos borrados la API recibiria
-- ORA-00980 en vez de ORA-00942):
-- DROP SYNONYM TARIFICADOR.AUGE_AUDITORIA;
-- DROP SYNONYM TARIFICADOR.SAUGE_AUDITORIA;
-- REVOKE SELECT, INSERT ON VEOLIA_SEG.AUGE_AUDITORIA FROM TARIFICADOR;
-- REVOKE SELECT ON VEOLIA_SEG.SAUGE_AUDITORIA FROM TARIFICADOR;
-- DROP TRIGGER VEOLIA_SEG.TRG_AUDITORIA_SOLO_INSERCION;
-- DROP TABLE VEOLIA_SEG.AUGE_AUDITORIA PURGE;
-- DROP SEQUENCE VEOLIA_SEG.SAUGE_AUDITORIA;
