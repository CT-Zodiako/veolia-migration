-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F4-T3-LOGACCESO.sql
-- odd/tasks/seguridad.md T7 (S3, L45-L46)
--
-- Mismos objetos, permisos y sinonimos que el script principal, solo
-- con sentencias simples (sin bloques anonimos ni comandos de SQL*Plus).
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X ni enviar varias sentencias juntas: en
-- la base de pruebas los GRANT juntos dieron ORA-00933 (L46).
-- El trigger se selecciona completo, desde CREATE OR REPLACE TRIGGER
-- hasta el END; final, y se ejecuta con Cmd/Ctrl+Enter; en el dialogo
-- de parametros por :OLD elegir Ignore.
-- Si un CREATE falla con ORA-00955 el objeto ya estaba: seguir con la
-- siguiente (COMMENT, trigger, GRANT y sinonimos se pueden repetir).
-- En la base de pruebas faltan solo los 4 COMMENT ON COLUMN: ver
-- F4-T3-LOGACCESO_COMENTARIOS_PENDIENTES.dbeaver.sql.
-- Reversion: ver el script principal.
-- ============================================================

-- Comprobacion previa 1: debe devolver VEOLIA_SEG (si no, ejecutar
-- primero F0).
SELECT USERNAME FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';

-- Comprobacion previa 2: debe devolver 0 filas (TARIFICADOR no tiene
-- una tabla u otro objeto, que no sea sinonimo, con esos nombres). Si
-- devuelve alguna, detenerse y enviar el resultado.
SELECT OBJECT_NAME, OBJECT_TYPE FROM ALL_OBJECTS
WHERE OWNER = 'TARIFICADOR' AND OBJECT_NAME IN ('AUGE_LOGACCESO', 'SAUGE_LOGACCESO') AND OBJECT_TYPE <> 'SYNONYM';

-- CACHE 20: un login no espera un acceso al diccionario por cada NEXTVAL.
CREATE SEQUENCE VEOLIA_SEG.SAUGE_LOGACCESO START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE;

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
    CONSTRAINT CK_LOAC_RESULTADO  CHECK (LOAC_RESULTADO IN ('EXITOSO', 'FALLIDO')),
    CONSTRAINT CK_LOAC_SUPERADMIN CHECK (LOAC_SUPERADMIN IN (0, 1))
);

COMMENT ON TABLE VEOLIA_SEG.AUGE_LOGACCESO IS 'F4 Logs de acceso: solo insercion, retencion 12 meses (D9). Sin contrasenas ni codigos.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_EVENTO IS 'LOGIN | LOGOUT (F3 agrega los eventos de doble factor, RF-F4-4).';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_MOTIVO IS 'Motivo del fallo: USUARIO_INEXISTENTE, CLAVE_INCORRECTA, USUARIO_INACTIVO, SISTEMA_NO_ASIGNADO, SEGUNDO_FACTOR_INVALIDO (F3).';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_SISU_ID IS 'Usuario asociado; NULL si el correo digitado no existe.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_LOGACCESO.LOAC_SUPERADMIN IS '1 = evento de un superadministrador (RF-F6-7).';

CREATE INDEX VEOLIA_SEG.IX_LOAC_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOAC_FECHA);

CREATE INDEX VEOLIA_SEG.IX_LOAC_SISU_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOAC_SISU_ID, LOAC_FECHA);

CREATE INDEX VEOLIA_SEG.IX_LOAC_CORREO_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOWER(LOAC_CORREO), LOAC_FECHA);

-- Solo insercion: ningun UPDATE; DELETE solo de registros con 12 meses
-- o mas (D9). Seleccionar desde CREATE hasta el END; final.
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

-- Permisos minimos de la aplicacion y sinonimos (uno por vez).
GRANT SELECT, INSERT ON VEOLIA_SEG.AUGE_LOGACCESO TO TARIFICADOR;

GRANT SELECT ON VEOLIA_SEG.SAUGE_LOGACCESO TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_LOGACCESO FOR VEOLIA_SEG.AUGE_LOGACCESO;

CREATE OR REPLACE SYNONYM TARIFICADOR.SAUGE_LOGACCESO FOR VEOLIA_SEG.SAUGE_LOGACCESO;

-- Verificacion 1: tabla, indices (3 mas el de la clave primaria),
-- secuencia y trigger ENABLED, todos en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO';

SELECT OWNER, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO' ORDER BY INDEX_NAME;

SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_LOGACCESO';

SELECT OWNER, TRIGGER_NAME, STATUS FROM ALL_TRIGGERS WHERE OWNER = 'VEOLIA_SEG' AND TRIGGER_NAME = 'TRG_LOGACCESO_SOLO_INSERCION';

-- Verificacion 2: permisos de TARIFICADOR; tabla exactamente INSERT y
-- SELECT, secuencia exactamente SELECT.
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_LOGACCESO', 'SAUGE_LOGACCESO')
ORDER BY TABLE_NAME, PRIVILEGE;

-- Verificacion 3: dos filas, ambos sinonimos apuntan a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_LOGACCESO', 'SAUGE_LOGACCESO')
ORDER BY SYNONYM_NAME;

-- Verificacion 4: comentarios de la tabla y de las 4 columnas.
SELECT COLUMN_NAME, COMMENTS FROM ALL_COL_COMMENTS
WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_LOGACCESO' AND COMMENTS IS NOT NULL
ORDER BY COLUMN_NAME;
