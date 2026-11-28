-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F1-T2-ROLES.sql
-- odd/tasks/roles.md T2 (S1, S2, S3)
--
-- La primera linea es la regla comun de la carpeta dbeaver/. Este
-- script no tiene triggers ni :OLD, asi que el dialogo de :OLD no
-- deberia aparecer.
--
-- Mismos objetos que el script principal (secuencia, 3 tablas, 3
-- indices y comentarios, todo en TARIFICADOR), solo con sentencias
-- simples (sin bloques anonimos ni comandos de SQL*Plus). No modifica
-- AUGE_USUAMENU ni ningun dato existente y no crea roles (RT-2).
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X ni enviar varias sentencias juntas.
-- Respetar el orden: AUGE_ROL antes de las tablas que la referencian.
-- Si un CREATE falla con ORA-00955 el objeto ya estaba: seguir con la
-- siguiente (los COMMENT se pueden repetir).
-- Fuera del horario laboral: las claves foraneas bloquean un instante
-- la tabla del login.
-- Reversion: ver el script principal.
-- ============================================================

-- Espera hasta 30 s a que terminen las transacciones en curso sobre
-- AUGE_SISUSUARIO y AUGE_MENU. Si un CREATE TABLE con clave foranea
-- falla con ORA-00054, esa sentencia no crea nada pero las anteriores
-- ya quedaron creadas: repetir desde la que fallo. Ejecutar primero,
-- en el mismo editor.
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

-- Comprobacion previa 1: en la primera ejecucion debe devolver 0
-- filas. Si se repite despues de un intento anterior, solo puede
-- mostrar AUGE_ROL, AUGE_ROLMENU o AUGE_USUAROL como TABLE y SAUGE_ROL
-- como SEQUENCE (ya creadas). Cualquier otro caso: detenerse y enviar
-- el resultado (el script principal falla con ORA-20801 u ORA-20802).
SELECT OBJECT_NAME, OBJECT_TYPE, CREATED FROM ALL_OBJECTS
WHERE OWNER = 'TARIFICADOR' AND OBJECT_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL', 'SAUGE_ROL')
ORDER BY OBJECT_NAME;

-- Comprobacion previa 2: dos filas, AUGE_MENU con MENU_ID y
-- AUGE_SISUSUARIO con SISU_ID como clave (P o U). Si falta alguna,
-- detenerse y enviar el resultado (el script principal falla con
-- ORA-20803).
SELECT k.TABLE_NAME, kc.COLUMN_NAME, k.CONSTRAINT_NAME, k.CONSTRAINT_TYPE
FROM ALL_CONSTRAINTS k
INNER JOIN ALL_CONS_COLUMNS kc ON kc.OWNER = k.OWNER AND kc.CONSTRAINT_NAME = k.CONSTRAINT_NAME
WHERE k.OWNER = 'TARIFICADOR'
  AND k.CONSTRAINT_TYPE IN ('P', 'U')
  AND ((k.TABLE_NAME = 'AUGE_MENU' AND kc.COLUMN_NAME = 'MENU_ID')
    OR (k.TABLE_NAME = 'AUGE_SISUSUARIO' AND kc.COLUMN_NAME = 'SISU_ID'))
  AND (SELECT COUNT(*) FROM ALL_CONS_COLUMNS x WHERE x.OWNER = k.OWNER AND x.CONSTRAINT_NAME = k.CONSTRAINT_NAME) = 1
ORDER BY k.TABLE_NAME;

CREATE SEQUENCE TARIFICADOR.SAUGE_ROL START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE;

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
);

COMMENT ON TABLE TARIFICADOR.AUGE_ROL IS 'F1 Roles: grupos de items de menu. No se borran: se desactivan (ROL_ESTADO = 0).';

COMMENT ON COLUMN TARIFICADOR.AUGE_ROL.ROL_NOMBRE IS 'F1 RF-F1-1: nombre unico sin distinguir mayusculas (indice UX_ROL_NOMBRE).';

COMMENT ON COLUMN TARIFICADOR.AUGE_ROL.ROL_ESTADO IS 'F1 RF-F1-4/6: 1 = activo, 0 = desactivado (no otorga acceso).';

COMMENT ON COLUMN TARIFICADOR.AUGE_ROL.ROL_FECHA_DESACTIVACION IS 'F1: fecha de desactivacion; se limpia al reactivar (historial en la auditoria).';

CREATE UNIQUE INDEX TARIFICADOR.UX_ROL_NOMBRE ON TARIFICADOR.AUGE_ROL (UPPER(ROL_NOMBRE));

CREATE TABLE TARIFICADOR.AUGE_ROLMENU (
    ROL_ID               NUMBER  NOT NULL,
    MENU_ID              NUMBER  NOT NULL,
    ROME_FECHA_CREACION  DATE    DEFAULT SYSDATE NOT NULL,
    ROME_SISU_CREACION   NUMBER,
    CONSTRAINT PK_AUGE_ROLMENU PRIMARY KEY (ROL_ID, MENU_ID),
    CONSTRAINT FK_ROME_ROL FOREIGN KEY (ROL_ID) REFERENCES TARIFICADOR.AUGE_ROL (ROL_ID),
    CONSTRAINT FK_ROME_MENU FOREIGN KEY (MENU_ID) REFERENCES TARIFICADOR.AUGE_MENU (MENU_ID)
);

COMMENT ON TABLE TARIFICADOR.AUGE_ROLMENU IS 'F1 Items de menu de cada rol (RF-F1-3; D2 solo menu).';

CREATE INDEX TARIFICADOR.IX_ROME_MENU ON TARIFICADOR.AUGE_ROLMENU (MENU_ID, ROL_ID);

CREATE TABLE TARIFICADOR.AUGE_USUAROL (
    SISU_ID              NUMBER  NOT NULL,
    ROL_ID               NUMBER  NOT NULL,
    USRO_FECHA_CREACION  DATE    DEFAULT SYSDATE NOT NULL,
    USRO_SISU_CREACION   NUMBER,
    CONSTRAINT PK_AUGE_USUAROL PRIMARY KEY (SISU_ID, ROL_ID),
    CONSTRAINT FK_USRO_SISU FOREIGN KEY (SISU_ID) REFERENCES TARIFICADOR.AUGE_SISUSUARIO (SISU_ID),
    CONSTRAINT FK_USRO_ROL FOREIGN KEY (ROL_ID) REFERENCES TARIFICADOR.AUGE_ROL (ROL_ID)
);

COMMENT ON TABLE TARIFICADOR.AUGE_USUAROL IS 'F1 Roles de cada usuario (D1: varios por usuario). Se suman a sus permisos directos.';

CREATE INDEX TARIFICADOR.IX_USRO_ROL ON TARIFICADOR.AUGE_USUAROL (ROL_ID, SISU_ID);

-- Verificacion 1: las tres tablas y la secuencia, en TARIFICADOR.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL') ORDER BY TABLE_NAME;

SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'TARIFICADOR' AND SEQUENCE_NAME = 'SAUGE_ROL';

-- Verificacion 2: claves primarias, claves foraneas y CK_ROL_ESTADO,
-- todas ENABLED; las 4 foraneas (R) con DELETE_RULE = NO ACTION.
SELECT TABLE_NAME, CONSTRAINT_NAME, CONSTRAINT_TYPE, R_CONSTRAINT_NAME, DELETE_RULE, STATUS
FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL')
  AND (CONSTRAINT_TYPE IN ('P', 'R') OR CONSTRAINT_NAME = 'CK_ROL_ESTADO')
ORDER BY TABLE_NAME, CONSTRAINT_NAME;

-- Verificacion 3: 6 indices (UX_ROL_NOMBRE con UNIQUE) y la expresion
-- de UX_ROL_NOMBRE: UPPER("ROL_NOMBRE").
SELECT TABLE_NAME, INDEX_NAME, UNIQUENESS FROM ALL_INDEXES WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME IN ('AUGE_ROL', 'AUGE_ROLMENU', 'AUGE_USUAROL') ORDER BY TABLE_NAME, INDEX_NAME;

SELECT INDEX_NAME, COLUMN_EXPRESSION FROM ALL_IND_EXPRESSIONS WHERE INDEX_OWNER = 'TARIFICADOR' AND INDEX_NAME = 'UX_ROL_NOMBRE';

-- Verificacion 4 (RT-2): en el despliegue 0, 0, 0 (ningun rol otorga
-- nada todavia; cada usuario ve el mismo menu que antes).
SELECT
    (SELECT COUNT(*) FROM TARIFICADOR.AUGE_ROL) AS ROLES,
    (SELECT COUNT(*) FROM TARIFICADOR.AUGE_ROLMENU) AS ITEMS_DE_ROL,
    (SELECT COUNT(*) FROM TARIFICADOR.AUGE_USUAROL) AS ASIGNACIONES
FROM DUAL;
