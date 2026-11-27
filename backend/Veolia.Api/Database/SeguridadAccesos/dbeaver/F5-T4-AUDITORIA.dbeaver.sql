-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F5-T4-AUDITORIA.sql
-- odd/tasks/seguridad.md T7 (S4, L48)
--
-- Mismos objetos, permisos y sinonimos que el script principal, solo
-- con sentencias simples (sin bloques anonimos ni comandos de SQL*Plus).
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X ni enviar varias sentencias juntas.
-- El trigger se selecciona completo, desde CREATE OR REPLACE TRIGGER
-- hasta el END; final, y se ejecuta con Cmd/Ctrl+Enter; si DBeaver
-- muestra el dialogo de parametros, elegir Ignore.
-- Si un CREATE falla con ORA-00955 el objeto ya estaba: seguir con la
-- siguiente (COMMENT, trigger, GRANT y sinonimos se pueden repetir).
-- Reversion: ver el script principal.
-- ============================================================

-- Comprobacion previa 1: debe devolver VEOLIA_SEG (si no, ejecutar
-- primero F0).
SELECT USERNAME FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';

-- Comprobacion previa 2: debe devolver 0 filas (TARIFICADOR no tiene
-- una tabla u otro objeto, que no sea sinonimo, con esos nombres). Si
-- devuelve alguna, detenerse y enviar el resultado.
SELECT OBJECT_NAME, OBJECT_TYPE FROM ALL_OBJECTS
WHERE OWNER = 'TARIFICADOR' AND OBJECT_NAME IN ('AUGE_AUDITORIA', 'SAUGE_AUDITORIA') AND OBJECT_TYPE <> 'SYNONYM';

CREATE SEQUENCE VEOLIA_SEG.SAUGE_AUDITORIA START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE;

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
);

COMMENT ON TABLE VEOLIA_SEG.AUGE_AUDITORIA IS 'F5 Auditoria de cambios: solo insercion, sin contrasenas ni secretos.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_AUDITORIA.AUDI_TIPO IS 'Tipo de cambio (USUARIO_*, CLAVE_*, ASIGNACION_*, POLITICA_CLAVE, SUPERADMIN_*; F1 agrega ROL_*).';

CREATE INDEX VEOLIA_SEG.IX_AUDI_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_FECHA);

CREATE INDEX VEOLIA_SEG.IX_AUDI_ACTOR_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (LOWER(AUDI_ACTOR_CORREO), AUDI_FECHA);

CREATE INDEX VEOLIA_SEG.IX_AUDI_TIPO_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_TIPO, AUDI_FECHA);

CREATE INDEX VEOLIA_SEG.IX_AUDI_OBJETIVO_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_SISU_OBJETIVO, AUDI_FECHA);

-- Solo insercion: ningun UPDATE ni DELETE. Seleccionar desde CREATE
-- hasta el END; final.
CREATE OR REPLACE TRIGGER VEOLIA_SEG.TRG_AUDITORIA_SOLO_INSERCION
BEFORE UPDATE OR DELETE ON VEOLIA_SEG.AUGE_AUDITORIA
FOR EACH ROW
BEGIN
    RAISE_APPLICATION_ERROR(-20501, 'AUGE_AUDITORIA es de solo insercion: no se permite modificar ni eliminar registros.');
END;

-- Permisos minimos de la aplicacion y sinonimos (uno por vez).
GRANT SELECT, INSERT ON VEOLIA_SEG.AUGE_AUDITORIA TO TARIFICADOR;

GRANT SELECT ON VEOLIA_SEG.SAUGE_AUDITORIA TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_AUDITORIA FOR VEOLIA_SEG.AUGE_AUDITORIA;

CREATE OR REPLACE SYNONYM TARIFICADOR.SAUGE_AUDITORIA FOR VEOLIA_SEG.SAUGE_AUDITORIA;

-- Verificacion 1: tabla, indices (4 mas el de la clave primaria),
-- secuencia y trigger ENABLED, todos en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_AUDITORIA';

SELECT OWNER, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_AUDITORIA' ORDER BY INDEX_NAME;

SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_AUDITORIA';

SELECT OWNER, TRIGGER_NAME, STATUS FROM ALL_TRIGGERS WHERE OWNER = 'VEOLIA_SEG' AND TRIGGER_NAME = 'TRG_AUDITORIA_SOLO_INSERCION';

-- Verificacion 2: permisos de TARIFICADOR; tabla exactamente INSERT y
-- SELECT, secuencia exactamente SELECT.
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_AUDITORIA', 'SAUGE_AUDITORIA')
ORDER BY TABLE_NAME, PRIVILEGE;

-- Verificacion 3: dos filas, ambos sinonimos apuntan a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_AUDITORIA', 'SAUGE_AUDITORIA')
ORDER BY SYNONYM_NAME;
