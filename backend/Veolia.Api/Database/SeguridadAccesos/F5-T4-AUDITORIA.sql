-- ============================================================
-- F5 AUDITORIA DE CAMBIOS: TABLA DE SOLO INSERCION
-- docs/requerimientos-seguridad-accesos.md §7 (RF-F5-7..11), §4
-- (RF-F2-9) y §8 (RF-F6-6, RF-F6-8)
-- odd/tasks/seguridad.md T4 (S1, S4)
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
-- Solo insercion: el trigger TRG_AUDITORIA_SOLO_INSERCION rechaza todo
-- UPDATE y DELETE (retencion indefinida mientras el cliente no defina
-- otro plazo, D9 como referencia). El propietario del esquema podria
-- deshabilitarlo o truncar; impedirlo requiere que la API use un
-- usuario con solo INSERT/SELECT (decision del cliente/DBA).
--
-- Indices de los filtros (RF-F5-10): fecha, correo de quien hizo el
-- cambio en minusculas (exacto o prefijo; el "contiene" de la pantalla
-- lo acota el rango de fechas), tipo y usuario afectado. Columnas
-- VARCHAR2 en BYTE: la API corta los valores a 4000 bytes UTF-8.
--
-- Idempotente. Ejecutar con el propietario de AUGE_SISUSUARIO. Script
-- versionado: su aplicacion en cada base es una decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe FROM USER_SEQUENCES WHERE SEQUENCE_NAME = 'SAUGE_AUDITORIA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE SEQUENCE SAUGE_AUDITORIA START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia SAUGE_AUDITORIA creada.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_TABLES WHERE TABLE_NAME = 'AUGE_AUDITORIA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE AUGE_AUDITORIA (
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

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE AUGE_AUDITORIA IS
            'F5 Auditoria de cambios: solo insercion, sin contrasenas ni secretos.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN AUGE_AUDITORIA.AUDI_TIPO IS
            'Tipo de cambio (USUARIO_*, CLAVE_*, ASIGNACION_*, POLITICA_CLAVE, SUPERADMIN_*; F1 agrega ROL_*).']';

        DBMS_OUTPUT.PUT_LINE('Tabla AUGE_AUDITORIA creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla AUGE_AUDITORIA ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_INDEXES WHERE INDEX_NAME = 'IX_AUDI_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX IX_AUDI_FECHA ON AUGE_AUDITORIA (AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_INDEXES WHERE INDEX_NAME = 'IX_AUDI_ACTOR_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX IX_AUDI_ACTOR_FECHA ON AUGE_AUDITORIA (LOWER(AUDI_ACTOR_CORREO), AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_INDEXES WHERE INDEX_NAME = 'IX_AUDI_TIPO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX IX_AUDI_TIPO_FECHA ON AUGE_AUDITORIA (AUDI_TIPO, AUDI_FECHA)';
    END IF;

    SELECT COUNT(*) INTO v_existe FROM USER_INDEXES WHERE INDEX_NAME = 'IX_AUDI_OBJETIVO_FECHA';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX IX_AUDI_OBJETIVO_FECHA ON AUGE_AUDITORIA (AUDI_SISU_OBJETIVO, AUDI_FECHA)';
    END IF;
END;
/

-- Solo insercion (regla de negocio de F5): ningun UPDATE ni DELETE.
CREATE OR REPLACE TRIGGER TRG_AUDITORIA_SOLO_INSERCION
BEFORE UPDATE OR DELETE ON AUGE_AUDITORIA
FOR EACH ROW
BEGIN
    RAISE_APPLICATION_ERROR(-20501, 'AUGE_AUDITORIA es de solo insercion: no se permite modificar ni eliminar registros.');
END;
/

-- Verificacion: la tabla, sus 4 indices y el trigger habilitado.
SELECT TABLE_NAME FROM USER_TABLES WHERE TABLE_NAME = 'AUGE_AUDITORIA';
SELECT INDEX_NAME FROM USER_INDEXES WHERE TABLE_NAME = 'AUGE_AUDITORIA' ORDER BY INDEX_NAME;
SELECT TRIGGER_NAME, STATUS FROM USER_TRIGGERS WHERE TRIGGER_NAME = 'TRG_AUDITORIA_SOLO_INSERCION';

-- Reversion (solo si se requiere deshacer el despliegue; respaldar
-- antes la tabla si ya tiene registros, RT-1. Sin la tabla los cambios
-- auditados de la API fallan sin aplicarse):
-- DROP TRIGGER TRG_AUDITORIA_SOLO_INSERCION;
-- DROP TABLE AUGE_AUDITORIA PURGE;
-- DROP SEQUENCE SAUGE_AUDITORIA;
