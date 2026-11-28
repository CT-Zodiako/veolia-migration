-- ============================================================
-- F1 ROLES: ROLES, ITEMS DE MENU POR ROL Y ROLES POR USUARIO
-- docs/requerimientos-seguridad-accesos.md §3 (RF-F1-1..10, reglas de
-- negocio, RNF) y §9 (RT-1, RT-2)
-- odd/tasks/roles.md T2 (S1, S2, S3)
--
-- Tres tablas nuevas en el esquema de la aplicacion TARIFICADOR, junto
-- a AUGE_MENU y AUGE_USUAMENU (decision S3), con su secuencia:
--   AUGE_ROL      un rol: ROL_ID (de SAUGE_ROL), ROL_NOMBRE obligatorio
--                 y unico sin distinguir mayusculas (RF-F1-1: indice
--                 unico UX_ROL_NOMBRE sobre UPPER(ROL_NOMBRE)),
--                 ROL_DESCRIPCION opcional, ROL_ESTADO 1 = activo,
--                 0 = desactivado (RF-F1-4), fechas de creacion,
--                 modificacion y desactivacion como las SISU_FECHA_*
--                 de F5, y usuario de creacion y de modificacion
--                 (no hay columna de usuario de desactivacion: quien
--                 desactiva queda en AUGE_AUDITORIA, tipo
--                 ROL_DESACTIVADO; el historial completo va a
--                 AUGE_AUDITORIA, tipos ROL_*).
--   AUGE_ROLMENU  items del arbol AUGE_MENU (MENU_ID) de cada rol
--                 (RF-F1-3; D2: solo menu). Clave (ROL_ID, MENU_ID).
--   AUGE_USUAROL  roles de cada usuario de AUGE_SISUSUARIO (SISU_ID);
--                 un usuario puede tener varios roles (D1). Clave
--                 (SISU_ID, ROL_ID).
--
-- Menu efectivo (RF-F1-8, lo calcula la API de T3): permisos directos
-- de AUGE_USUAMENU UNION items de los roles activos del usuario; un
-- item otorgado por dos vias cuenta una vez. La busqueda usa la clave
-- de AUGE_USUAROL (por SISU_ID) y la de AUGE_ROLMENU (por ROL_ID), sin
-- indices extra (RNF rendimiento). IX_USRO_ROL sirve para contar los
-- usuarios de cada rol (RF-F1-9) y para la clave foranea hacia
-- AUGE_ROL; IX_ROME_MENU, para la clave foranea hacia AUGE_MENU.
--
-- Retencion (RNF) y RF-F1-5: ninguna clave foranea borra en cascada.
-- Un rol asignado a un usuario no se puede borrar (ORA-02292): se
-- desactiva con ROL_ESTADO = 0 y se conserva.
--
-- Compatibilidad (RT-2, regla de negocio): no modifica AUGE_USUAMENU,
-- AUGE_MENU, AUGE_SISUSUARIO ni ningun dato existente, y no crea
-- ningun rol: las tablas nuevas quedan vacias y todo usuario conserva
-- exactamente el mismo acceso.
--
-- Las tablas son de TARIFICADOR (la API las usa sin esquema con
-- CURRENT_SCHEMA = TARIFICADOR): no hacen falta GRANT ni sinonimos. Se
-- crean en el tablespace por defecto de TARIFICADOR (USERS).
--
-- Idempotente: cada objeto solo se crea si no existe. Antes de crear
-- nada el script falla sin cambiar nada si un nombre ya lo usa otro
-- tipo de objeto (ORA-20801), si ya hay una tabla con ese nombre pero
-- sin las columnas de este script (ORA-20802) o si AUGE_MENU.MENU_ID o
-- AUGE_SISUSUARIO.SISU_ID no son clave (ORA-20803).
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o DBeaver,
-- ver README.md). No depende de CURRENT_SCHEMA: todos los nombres van
-- calificados con TARIFICADOR.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
-- DDL_LOCK_TIMEOUT: las claves foraneas bloquean un instante
-- AUGE_SISUSUARIO (la tabla del login) y AUGE_MENU; se espera hasta
-- 30 s a que terminen las transacciones en curso en vez de fallar de
-- inmediato (ORA-00054). Si aun asi falla con ORA-00054 en el paso de
-- una clave foranea, los objetos creados antes (la secuencia, AUGE_ROL,
-- UX_ROL_NOMBRE y, segun el paso, AUGE_ROLMENU e IX_ROME_MENU) pueden
-- quedar creados: volver a ejecutar el script completa el resto (cada
-- objeto solo se crea si falta). Ejecutar fuera del horario laboral.
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

DECLARE
    v_existe NUMBER;
BEGIN
    -- Nombres ocupados por otro tipo de objeto (vista, sinonimo, ...).
    SELECT COUNT(*) INTO v_existe
    FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'
      AND ((OBJECT_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL') AND OBJECT_TYPE <> 'TABLE')
        OR (OBJECT_NAME = 'SAUGE_ROL' AND OBJECT_TYPE <> 'SEQUENCE'));
    IF v_existe > 0 THEN
        RAISE_APPLICATION_ERROR(-20801,
            'TARIFICADOR.AUGE_ROL, TARIFICADOR.AUGE_ROLMENU, TARIFICADOR.AUGE_USUAROL o TARIFICADOR.SAUGE_ROL ya existe como otro tipo de objeto. No se cambio nada.');
    END IF;

    -- Una tabla con el mismo nombre que no es la de este script.
    SELECT COUNT(*) INTO v_existe
    FROM (
        SELECT 'AUGE_ROL' AS TABLA, 'ROL_ID' AS COLUMNA FROM DUAL UNION ALL
        SELECT 'AUGE_ROL', 'ROL_NOMBRE' FROM DUAL UNION ALL
        SELECT 'AUGE_ROL', 'ROL_ESTADO' FROM DUAL UNION ALL
        SELECT 'AUGE_ROLMENU', 'ROL_ID' FROM DUAL UNION ALL
        SELECT 'AUGE_ROLMENU', 'MENU_ID' FROM DUAL UNION ALL
        SELECT 'AUGE_USUAROL', 'SISU_ID' FROM DUAL UNION ALL
        SELECT 'AUGE_USUAROL', 'ROL_ID' FROM DUAL
    ) e
    WHERE EXISTS (SELECT 1 FROM ALL_TABLES t WHERE t.OWNER = 'TARIFICADOR' AND t.TABLE_NAME = e.TABLA)
      AND NOT EXISTS (SELECT 1 FROM ALL_TAB_COLUMNS c WHERE c.OWNER = 'TARIFICADOR' AND c.TABLE_NAME = e.TABLA AND c.COLUMN_NAME = e.COLUMNA);
    IF v_existe > 0 THEN
        RAISE_APPLICATION_ERROR(-20802,
            'Ya existe una tabla TARIFICADOR.AUGE_ROL, TARIFICADOR.AUGE_ROLMENU o TARIFICADOR.AUGE_USUAROL sin las columnas de roles. No se cambio nada.');
    END IF;

    -- Las claves foraneas necesitan clave primaria o unica de una sola
    -- columna en AUGE_MENU.MENU_ID y en AUGE_SISUSUARIO.SISU_ID.
    SELECT COUNT(DISTINCT k.TABLE_NAME) INTO v_existe
    FROM ALL_CONSTRAINTS k
    INNER JOIN ALL_CONS_COLUMNS kc ON kc.OWNER = k.OWNER AND kc.CONSTRAINT_NAME = k.CONSTRAINT_NAME
    WHERE k.OWNER = 'TARIFICADOR'
      AND k.CONSTRAINT_TYPE IN ('P', 'U')
      AND ((k.TABLE_NAME = 'AUGE_MENU' AND kc.COLUMN_NAME = 'MENU_ID')
        OR (k.TABLE_NAME = 'AUGE_SISUSUARIO' AND kc.COLUMN_NAME = 'SISU_ID'))
      AND (SELECT COUNT(*) FROM ALL_CONS_COLUMNS x WHERE x.OWNER = k.OWNER AND x.CONSTRAINT_NAME = k.CONSTRAINT_NAME) = 1;
    IF v_existe < 2 THEN
        RAISE_APPLICATION_ERROR(-20803,
            'TARIFICADOR.AUGE_MENU.MENU_ID o TARIFICADOR.AUGE_SISUSUARIO.SISU_ID no tiene clave primaria o unica. No se cambio nada.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_ROL';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE SEQUENCE TARIFICADOR.SAUGE_ROL START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia TARIFICADOR.SAUGE_ROL creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Secuencia TARIFICADOR.SAUGE_ROL ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_ROL';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE TARIFICADOR.AUGE_ROL (
                ROL_ID                   NUMBER          NOT NULL,
                ROL_NOMBRE               VARCHAR2(100)   NOT NULL,
                ROL_DESCRIPCION          VARCHAR2(250),
                ROL_ESTADO               NUMBER(1,0)     DEFAULT 1 NOT NULL,
                ROL_FECHA_CREACION       DATE            DEFAULT SYSDATE NOT NULL,
                ROL_FECHA_MODIFICACION   DATE,
                ROL_FECHA_DESACTIVACION  DATE,
                ROL_SISU_CREACION        NUMBER,
                ROL_SISU_MODIFICACION    NUMBER,
                CONSTRAINT PK_AUGE_ROL PRIMARY KEY (ROL_ID),
                CONSTRAINT CK_ROL_ESTADO CHECK (ROL_ESTADO IN (0, 1))
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE TARIFICADOR.AUGE_ROL IS
            'F1 Roles: grupos de items de menu. No se borran: se desactivan (ROL_ESTADO = 0).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_ROL.ROL_NOMBRE IS
            'F1 RF-F1-1: nombre unico sin distinguir mayusculas (indice UX_ROL_NOMBRE).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_ROL.ROL_ESTADO IS
            'F1 RF-F1-4/6: 1 = activo, 0 = desactivado (no otorga acceso).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_ROL.ROL_FECHA_DESACTIVACION IS
            'F1: fecha de desactivacion; se limpia al reactivar (historial en la auditoria).']';

        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_ROL creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_ROL ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'UX_ROL_NOMBRE';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE UNIQUE INDEX TARIFICADOR.UX_ROL_NOMBRE ON TARIFICADOR.AUGE_ROL (UPPER(ROL_NOMBRE))';
        DBMS_OUTPUT.PUT_LINE('Indice TARIFICADOR.UX_ROL_NOMBRE creado.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Indice TARIFICADOR.UX_ROL_NOMBRE ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_ROLMENU';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE TARIFICADOR.AUGE_ROLMENU (
                ROL_ID               NUMBER  NOT NULL,
                MENU_ID              NUMBER  NOT NULL,
                ROME_FECHA_CREACION  DATE    DEFAULT SYSDATE NOT NULL,
                ROME_SISU_CREACION   NUMBER,
                CONSTRAINT PK_AUGE_ROLMENU PRIMARY KEY (ROL_ID, MENU_ID),
                CONSTRAINT FK_ROME_ROL FOREIGN KEY (ROL_ID) REFERENCES TARIFICADOR.AUGE_ROL (ROL_ID),
                CONSTRAINT FK_ROME_MENU FOREIGN KEY (MENU_ID) REFERENCES TARIFICADOR.AUGE_MENU (MENU_ID)
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE TARIFICADOR.AUGE_ROLMENU IS
            'F1 Items de menu de cada rol (RF-F1-3; D2 solo menu).']';

        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_ROLMENU creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_ROLMENU ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_ROME_MENU';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_ROME_MENU ON TARIFICADOR.AUGE_ROLMENU (MENU_ID, ROL_ID)';
        DBMS_OUTPUT.PUT_LINE('Indice TARIFICADOR.IX_ROME_MENU creado.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Indice TARIFICADOR.IX_ROME_MENU ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_USUAROL';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE TARIFICADOR.AUGE_USUAROL (
                SISU_ID              NUMBER  NOT NULL,
                ROL_ID               NUMBER  NOT NULL,
                USRO_FECHA_CREACION  DATE    DEFAULT SYSDATE NOT NULL,
                USRO_SISU_CREACION   NUMBER,
                CONSTRAINT PK_AUGE_USUAROL PRIMARY KEY (SISU_ID, ROL_ID),
                CONSTRAINT FK_USRO_SISU FOREIGN KEY (SISU_ID) REFERENCES TARIFICADOR.AUGE_SISUSUARIO (SISU_ID),
                CONSTRAINT FK_USRO_ROL FOREIGN KEY (ROL_ID) REFERENCES TARIFICADOR.AUGE_ROL (ROL_ID)
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE TARIFICADOR.AUGE_USUAROL IS
            'F1 Roles de cada usuario (D1: varios por usuario). Se suman a sus permisos directos.']';

        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_USUAROL creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla TARIFICADOR.AUGE_USUAROL ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND INDEX_NAME = 'IX_USRO_ROL';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE INDEX TARIFICADOR.IX_USRO_ROL ON TARIFICADOR.AUGE_USUAROL (ROL_ID, SISU_ID)';
        DBMS_OUTPUT.PUT_LINE('Indice TARIFICADOR.IX_USRO_ROL creado.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Indice TARIFICADOR.IX_USRO_ROL ya existia; no se modifico.');
    END IF;
END;
/

-- Verificacion 1: las tres tablas y la secuencia, en TARIFICADOR.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL') ORDER BY TABLE_NAME;
SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_ROL';

-- Verificacion 2: claves primarias, claves foraneas y CK_ROL_ESTADO,
-- todas ENABLED; las 4 foraneas (R) con DELETE_RULE = NO ACTION (nada
-- se borra en cascada).
SELECT TABLE_NAME, CONSTRAINT_NAME, CONSTRAINT_TYPE, R_CONSTRAINT_NAME, DELETE_RULE, STATUS
FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL')
  AND (CONSTRAINT_TYPE IN ('P', 'R') OR CONSTRAINT_NAME = 'CK_ROL_ESTADO')
ORDER BY TABLE_NAME, CONSTRAINT_NAME;

-- Verificacion 3: 6 indices (IX_ROME_MENU, IX_USRO_ROL, PK_AUGE_ROL,
-- PK_AUGE_ROLMENU, PK_AUGE_USUAROL y UX_ROL_NOMBRE con UNIQUE) y la
-- expresion de UX_ROL_NOMBRE: UPPER("ROL_NOMBRE").
SELECT TABLE_NAME, INDEX_NAME, UNIQUENESS FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL') ORDER BY TABLE_NAME, INDEX_NAME;
SELECT INDEX_NAME, COLUMN_EXPRESSION FROM ALL_IND_EXPRESSIONS WHERE INDEX_OWNER = 'TARIFICADOR' AND INDEX_NAME = 'UX_ROL_NOMBRE';

-- Verificacion 4 (RT-2): en el despliegue las tres tablas estan vacias
-- (0, 0, 0): ningun rol otorga nada todavia y cada usuario ve
-- exactamente el mismo menu que antes.
SELECT
    (SELECT COUNT(*) FROM TARIFICADOR.AUGE_ROL) AS ROLES,
    (SELECT COUNT(*) FROM TARIFICADOR.AUGE_ROLMENU) AS ITEMS_DE_ROL,
    (SELECT COUNT(*) FROM TARIFICADOR.AUGE_USUAROL) AS ASIGNACIONES
FROM DUAL;

-- Reversion (solo si se requiere deshacer el despliegue; respaldar
-- antes las tablas si ya tienen filas, RT-1. Sin las tablas la API de
-- roles falla. No toca los permisos directos de AUGE_USUAMENU. Borrar
-- primero las tablas que referencian a AUGE_ROL):
-- DROP TABLE TARIFICADOR.AUGE_USUAROL PURGE;
-- DROP TABLE TARIFICADOR.AUGE_ROLMENU PURGE;
-- DROP TABLE TARIFICADOR.AUGE_ROL PURGE;
-- DROP SEQUENCE TARIFICADOR.SAUGE_ROL;
