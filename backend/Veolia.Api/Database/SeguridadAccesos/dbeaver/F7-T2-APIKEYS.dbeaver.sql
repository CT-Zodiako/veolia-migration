-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F7-T2-APIKEYS.sql
-- odd/tasks/apikeys.md T2 (S2, S4, S8, S9)
--
-- Mismos objetos, permisos y sinonimos que el script principal, solo
-- con sentencias simples (sin bloques anonimos ni comandos de SQL*Plus).
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X ni enviar varias sentencias juntas: en
-- la base de pruebas los GRANT juntos dieron ORA-00933.
-- Este script no tiene triggers: no aparece el dialogo de :OLD.
-- Ejecute primero las comprobaciones previas. Si un CREATE falla con
-- ORA-00955 el objeto ya estaba: seguir con la siguiente (COMMENT,
-- GRANT y sinonimos se pueden repetir).
-- Solo se guarda el SHA-256 de cada llave, nunca la llave (ver el
-- encabezado del script principal). Las llaves no se borran: TARIFICADOR
-- no recibe DELETE, y UPDATE solo de las cuatro columnas de la revocacion.
-- Permisos de APItarifasOCI (ver el paso marcado abajo): Si APItarifasOCI
-- usa TARIFICADOR (la instalacion actual), ejecutar solo el GRANT UPDATE
-- (APIK_ULTIMOUSO) a TARIFICADOR. Si usa otro usuario, los dos GRANT con
-- el marcador <USUARIO_APITARIFAS>: REEMPLAZAR en el editor antes de
-- ejecutarlos; si todavia no se conoce el usuario, omitirlos.
-- Reversion: ver el script principal.
-- ============================================================

-- Comprobacion previa 1: debe devolver VEOLIA_SEG (si no, ejecutar
-- primero F0).
SELECT USERNAME FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';

-- Comprobacion previa 2: debe devolver 0 filas (TARIFICADOR no tiene
-- una tabla u otro objeto, que no sea sinonimo, con esos nombres). Si
-- devuelve alguna, detenerse y enviar el resultado.
SELECT OBJECT_NAME, OBJECT_TYPE FROM ALL_OBJECTS
WHERE OWNER = 'TARIFICADOR' AND OBJECT_NAME IN ('AUGE_APIKEY', 'SAUGE_APIKEY') AND OBJECT_TYPE <> 'SYNONYM';

CREATE SEQUENCE VEOLIA_SEG.SAUGE_APIKEY START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE;

CREATE TABLE VEOLIA_SEG.AUGE_APIKEY (
    APIK_ID                  NUMBER          NOT NULL,
    APIK_CLIENTE             VARCHAR2(100)   NOT NULL,
    APIK_DESCRIPCION         VARCHAR2(400),
    APIK_PREFIJO             VARCHAR2(16)    NOT NULL,
    APIK_HASH                CHAR(64)        NOT NULL,
    APIK_FECHACREACION       TIMESTAMP       DEFAULT SYSTIMESTAMP NOT NULL,
    APIK_CREADOPOR           NUMBER,
    APIK_VENCE               TIMESTAMP,
    APIK_REVOCADA            NUMBER(1,0)     DEFAULT 0 NOT NULL,
    APIK_FECHAREVOCACION     TIMESTAMP,
    APIK_REVOCADAPOR         NUMBER,
    APIK_MOTIVOREVOCACION    VARCHAR2(400),
    APIK_ULTIMOUSO           TIMESTAMP,
    CONSTRAINT PK_AUGE_APIKEY PRIMARY KEY (APIK_ID),
    CONSTRAINT UK_APIK_HASH UNIQUE (APIK_HASH),
    CONSTRAINT CK_APIK_REVOCADA CHECK (APIK_REVOCADA IN (0, 1)),
    CONSTRAINT CK_APIK_REVOCACION CHECK (APIK_REVOCADA = 0 OR APIK_FECHAREVOCACION IS NOT NULL)
);

COMMENT ON TABLE VEOLIA_SEG.AUGE_APIKEY IS 'F7 Llaves de API de APItarifasOCI: solo el SHA-256 de cada llave, nunca la llave. Compartida con APItarifasOCI.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_PREFIJO IS 'Primeros 12 caracteres de la llave (ato_ y 8 mas), para reconocerla sin revelarla.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_HASH IS 'SHA-256 de la llave (UTF-8) en hexadecimal mayusculas. La llave nunca se guarda.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_VENCE IS 'Vencimiento opcional (ultimo segundo del dia elegido); NULL = sin vencimiento. Valida si APIK_VENCE > CAST(SYSTIMESTAMP AS TIMESTAMP).';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_REVOCADA IS '0 = vigente, 1 = revocada (no vuelve a dar acceso). Las llaves no se borran.';

COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_ULTIMOUSO IS 'Ultimo uso, escrito por APItarifasOCI como maximo cada pocos minutos por llave; NULL = nunca usada.';

-- Permisos minimos de la API de Veolia y sinonimos (uno por vez).
GRANT SELECT, INSERT ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR;

GRANT UPDATE (APIK_REVOCADA, APIK_FECHAREVOCACION, APIK_REVOCADAPOR, APIK_MOTIVOREVOCACION) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR;

GRANT SELECT ON VEOLIA_SEG.SAUGE_APIKEY TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_APIKEY FOR VEOLIA_SEG.AUGE_APIKEY;

CREATE OR REPLACE SYNONYM TARIFICADOR.SAUGE_APIKEY FOR VEOLIA_SEG.SAUGE_APIKEY;

-- >>> PASO MANUAL, permisos de APItarifasOCI (S4, S8): SELECT de la tabla
-- >>> y UPDATE solo de APIK_ULTIMOUSO. Ejecutar SOLO UNO de los dos casos.
-- >>>
-- >>> Caso A, Si APItarifasOCI usa TARIFICADOR (la instalacion actual, el
-- >>> mismo usuario Oracle que Veolia): ejecutar solo esta sentencia. El
-- >>> SELECT ya se otorgo arriba (GRANT SELECT, INSERT): no repetirlo y
-- >>> omitir los dos GRANT del caso B.
GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR;

-- >>> Caso B, APItarifasOCI usa otro usuario: omitir la sentencia del
-- >>> caso A. REEMPLAZAR <USUARIO_APITARIFAS> por el usuario Oracle de
-- >>> APItarifasOCI (sin los < >) en el editor, sin guardar el archivo, y
-- >>> ejecutar las dos sentencias de a una. Si todavia no se conoce el
-- >>> usuario, omitirlas: sin reemplazar fallan sin cambiar nada.
GRANT SELECT ON VEOLIA_SEG.AUGE_APIKEY TO <USUARIO_APITARIFAS>;

GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO <USUARIO_APITARIFAS>;

-- Verificacion 1: la tabla, sus indices (los de PK_AUGE_APIKEY y
-- UK_APIK_HASH) y la secuencia, todos en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY';

SELECT OWNER, TABLE_NAME, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY' ORDER BY INDEX_NAME;

SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_APIKEY';

-- Verificacion 2: 4 filas, todas ENABLED: CK_APIK_REVOCACION,
-- CK_APIK_REVOCADA, PK_AUGE_APIKEY y UK_APIK_HASH.
SELECT CONSTRAINT_NAME, CONSTRAINT_TYPE, STATUS
FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY' AND GENERATED = 'USER NAME'
ORDER BY CONSTRAINT_NAME;

-- Verificacion 3: permisos de TARIFICADOR; la tabla exactamente INSERT
-- y SELECT, la secuencia exactamente SELECT (el UPDATE es por columna,
-- verificacion 4b).
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_APIKEY', 'SAUGE_APIKEY')
ORDER BY TABLE_NAME, PRIVILEGE;

-- Verificacion 4: debe devolver 0 filas (ningun permiso de mas para
-- TARIFICADOR, por ejemplo UPDATE de toda la tabla, DELETE o ALTER).
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY'
  AND PRIVILEGE NOT IN ('INSERT', 'SELECT')
UNION ALL
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'SAUGE_APIKEY'
  AND PRIVILEGE <> 'SELECT';

-- Verificacion 4b: permisos por columna de TARIFICADOR. La primera
-- consulta devuelve 4 filas, UPDATE de APIK_FECHAREVOCACION,
-- APIK_MOTIVOREVOCACION, APIK_REVOCADA y APIK_REVOCADAPOR; 5 filas si
-- APItarifasOCI usa TARIFICADOR (caso A: ademas UPDATE de APIK_ULTIMOUSO).
-- En el caso B, si aparece APIK_ULTIMOUSO, detenerse y enviar el
-- resultado. La segunda debe devolver 0 filas (ninguna otra columna ni
-- otro permiso; acepta APIK_ULTIMOUSO por el caso A).
SELECT COLUMN_NAME, PRIVILEGE
FROM DBA_COL_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY'
ORDER BY COLUMN_NAME, PRIVILEGE;

SELECT COLUMN_NAME, PRIVILEGE
FROM DBA_COL_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY'
  AND (PRIVILEGE <> 'UPDATE' OR COLUMN_NAME NOT IN ('APIK_REVOCADA', 'APIK_FECHAREVOCACION', 'APIK_REVOCADAPOR', 'APIK_MOTIVOREVOCACION', 'APIK_ULTIMOUSO'));

-- Verificacion 5: dos filas, los sinonimos apuntan a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_APIKEY', 'SAUGE_APIKEY')
ORDER BY SYNONYM_NAME;

-- Verificacion 6 (APItarifasOCI, caso B): con los dos GRANT ejecutados,
-- una fila en cada consulta (el usuario con SELECT; el usuario con UPDATE
-- de APIK_ULTIMOUSO). Si se omitieron, 0 filas. Tambien 0 filas si
-- APItarifasOCI usa TARIFICADOR (caso A): sus permisos se ven en las
-- verificaciones 3 y 4b.
SELECT GRANTEE, TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY' AND GRANTEE <> 'TARIFICADOR'
ORDER BY GRANTEE, PRIVILEGE;

SELECT GRANTEE, TABLE_NAME, COLUMN_NAME, PRIVILEGE
FROM DBA_COL_PRIVS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY' AND GRANTEE <> 'TARIFICADOR'
ORDER BY GRANTEE, COLUMN_NAME, PRIVILEGE;

-- Verificacion 7: tabla vacia (0) en el despliegue.
SELECT COUNT(*) AS LLAVES FROM VEOLIA_SEG.AUGE_APIKEY;
