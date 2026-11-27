-- ============================================================
-- F5 AUDITORIA DE CAMBIOS: TABLA DE SOLO INSERCION
-- docs/requerimientos-seguridad-accesos.md §7 (RF-F5-7..11), §4
-- (RF-F2-9) y §8 (RF-F6-6, RF-F6-8)
-- odd/tasks/seguridad.md T4 (S1, S4); esquema TARIFICADOR en T6 (L24)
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
-- La tabla, la secuencia, los indices y el trigger se crean en el
-- esquema de la aplicacion TARIFICADOR, en su tablespace por defecto
-- (USERS). La API los usa sin esquema (CURRENT_SCHEMA = TARIFICADOR)
-- y no cambia.
--
-- Solo insercion: el trigger TRG_AUDITORIA_SOLO_INSERCION rechaza todo
-- UPDATE y DELETE, venga de quien venga (retencion indefinida mientras
-- el cliente no defina otro plazo, D9 como referencia). El propietario
-- TARIFICADOR podria truncar la tabla o deshabilitar el trigger: un
-- usuario de base de datos aparte solo con INSERT y SELECT sigue
-- pendiente como decision del DBA (odd/tasks/seguridad.md L12).
--
-- Indices de los filtros (RF-F5-10): fecha, correo de quien hizo el
-- cambio en minusculas (exacto o prefijo; el "contiene" de la pantalla
-- lo acota el rango de fechas), tipo y usuario afectado. Columnas
-- VARCHAR2 en BYTE: la API corta los valores a 4000 bytes UTF-8.
--
-- Idempotente: cada objeto solo se crea si no existe y el trigger se
-- reemplaza con el mismo texto. Puede ejecutarse varias veces.
-- Ejecutar conectado como TARIFICADOR (SQL Developer Run Script F5 o
-- DBeaver, ver README.md). No depende de CURRENT_SCHEMA: todos los
-- nombres van calificados con TARIFICADOR. Script versionado: su
-- aplicacion en cada base es una decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe
    FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_AUDITORIA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE SEQUENCE TARIFICADOR.SAUGE_AUDITORIA START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia TARIFICADOR.SAUGE_AUDITORIA creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Secuencia TARIFICADOR.SAUGE_AUDITORIA ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_AUDITORIA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE TARIFICADOR.AUGE_AUDITORIA (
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

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE TARIFICADOR.AUGE_AUDITORIA IS
            'F5 Auditoria de cambios: solo insercion, sin contrasenas ni secretos.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_AUDITORIA.AUDI_TIPO IS
            'Tipo de cambio (USUARIO_*, CLAVE_*, ASIGNACION_*, POLITICA_CLAVE, SUPERADMIN_*; F1 agrega ROL_*).']';

        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_AUDITORIA creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_AUDITORIA ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_AUDI_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_AUDI_FECHA ON TARIFICADOR.AUGE_AUDITORIA (AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_AUDI_ACTOR_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_AUDI_ACTOR_FECHA ON TARIFICADOR.AUGE_AUDITORIA (LOWER(AUDI_ACTOR_CORREO), AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_AUDI_TIPO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_AUDI_TIPO_FECHA ON TARIFICADOR.AUGE_AUDITORIA (AUDI_TIPO, AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_AUDI_OBJETIVO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_AUDI_OBJETIVO_FECHA ON TARIFICADOR.AUGE_AUDITORIA (AUDI_SISU_OBJETIVO, AUDI_FECHA)';
    END IF;
END;
/

-- Solo insercion (regla de negocio de F5): ningun UPDATE ni DELETE.
CREATE OR REPLACE TRIGGER TARIFICADOR.TRG_AUDITORIA_SOLO_INSERCION
BEFORE UPDATE OR DELETE ON TARIFICADOR.AUGE_AUDITORIA
FOR EACH ROW
BEGIN
    RAISE_APPLICATION_ERROR(-20501, 'AUGE_AUDITORIA es de solo insercion: no se permite modificar ni eliminar registros.');
END;
/

-- Verificacion: la tabla, sus 4 indices (mas el de la clave primaria),
-- la secuencia y el trigger ENABLED, todos en TARIFICADOR.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_AUDITORIA';
SELECT OWNER, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_AUDITORIA' ORDER BY INDEX_NAME;
SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_AUDITORIA';
SELECT OWNER, TRIGGER_NAME, STATUS FROM ALL_TRIGGERS WHERE OWNER = 'TARIFICADOR' AND TRIGGER_NAME = 'TRG_AUDITORIA_SOLO_INSERCION';

-- Reversion (solo si se requiere deshacer el despliegue; respaldar
-- antes la tabla si ya tiene registros, RT-1. Sin la tabla los cambios
-- auditados de la API fallan sin aplicarse):
-- DROP TRIGGER TARIFICADOR.TRG_AUDITORIA_SOLO_INSERCION;
-- DROP TABLE TARIFICADOR.AUGE_AUDITORIA PURGE;
-- DROP SEQUENCE TARIFICADOR.SAUGE_AUDITORIA;
