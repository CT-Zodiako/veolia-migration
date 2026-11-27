-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F0-T5-ESQUEMA_VEOLIA_SEG.sql
-- odd/tasks/seguridad.md T7 (S1-S4, L35, L40-L41)
--
-- Mismo efecto que el script principal, solo con sentencias simples
-- (sin bloques anonimos ni comandos de SQL*Plus), para DBeaver.
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X (script completo).
-- Las comprobaciones previas reemplazan a las del bloque del script
-- principal: revisarlas antes de seguir.
-- Reversion: ver el script principal.
-- ============================================================

-- Comprobacion previa 1: debe aparecer TARIFICADOR (si no, detenerse:
-- base equivocada). Si tambien aparece VEOLIA_SEG, la cuenta ya existe.
SELECT USERNAME FROM ALL_USERS WHERE USERNAME IN ('TARIFICADOR', 'VEOLIA_SEG') ORDER BY USERNAME;

-- Comprobacion previa 2 (verificacion 1 del script principal): si
-- VEOLIA_SEG ya existe, AUTHENTICATION_TYPE debe ser NONE y
-- DEFAULT_TABLESPACE USERS; si no, detenerse y enviar el resultado (el
-- script principal falla con ORA-20701 u ORA-20702 sin cambiar nada).
SELECT USERNAME, AUTHENTICATION_TYPE, ACCOUNT_STATUS, DEFAULT_TABLESPACE
FROM DBA_USERS WHERE USERNAME = 'VEOLIA_SEG';

-- Solo si VEOLIA_SEG NO existe:
CREATE USER VEOLIA_SEG NO AUTHENTICATION DEFAULT TABLESPACE USERS QUOTA UNLIMITED ON USERS;

-- Solo si VEOLIA_SEG ya existia y la comprobacion previa 2 dio NONE y
-- USERS. Cambia la cuenta: vuelve a otorgar la cuota ilimitada en
-- USERS (sin efecto si ya la tenia).
ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON USERS;

-- Verificacion 1: una fila; AUTHENTICATION_TYPE = NONE y
-- DEFAULT_TABLESPACE = USERS (ACCOUNT_STATUS = OPEN es normal).
SELECT USERNAME, AUTHENTICATION_TYPE, ACCOUNT_STATUS, DEFAULT_TABLESPACE
FROM DBA_USERS WHERE USERNAME = 'VEOLIA_SEG';

-- Verificacion 2: cuota en USERS (MAX_BYTES = -1 es ilimitada).
SELECT USERNAME, TABLESPACE_NAME, MAX_BYTES
FROM DBA_TS_QUOTAS WHERE USERNAME = 'VEOLIA_SEG';

-- Verificacion 3: privilegios que le faltan al usuario conectado (lee
-- SESSION_PRIVS, que incluye los del rol DBA). Debe devolver 0 filas.
SELECT p.PRIVILEGE AS PRIVILEGIO_FALTANTE
FROM (
    SELECT 'CREATE USER' AS PRIVILEGE FROM DUAL
    UNION ALL SELECT 'ALTER USER' FROM DUAL
    UNION ALL SELECT 'CREATE ANY TABLE' FROM DUAL
    UNION ALL SELECT 'ALTER ANY TABLE' FROM DUAL
    UNION ALL SELECT 'COMMENT ANY TABLE' FROM DUAL
    UNION ALL SELECT 'CREATE ANY INDEX' FROM DUAL
    UNION ALL SELECT 'CREATE ANY SEQUENCE' FROM DUAL
    UNION ALL SELECT 'SELECT ANY SEQUENCE' FROM DUAL
    UNION ALL SELECT 'CREATE ANY TRIGGER' FROM DUAL
    UNION ALL SELECT 'CREATE ANY SYNONYM' FROM DUAL
    UNION ALL SELECT 'GRANT ANY OBJECT PRIVILEGE' FROM DUAL
    UNION ALL SELECT 'SELECT ANY TABLE' FROM DUAL
    UNION ALL SELECT 'INSERT ANY TABLE' FROM DUAL
    UNION ALL SELECT 'UPDATE ANY TABLE' FROM DUAL
    UNION ALL SELECT 'DELETE ANY TABLE' FROM DUAL
    UNION ALL SELECT 'SELECT ANY DICTIONARY' FROM DUAL
) p
WHERE p.PRIVILEGE NOT IN (SELECT PRIVILEGE FROM SESSION_PRIVS);

-- Verificacion 4: objetos de seguridad que ya existan (0 filas en la
-- primera ejecucion; despues es normal ver objetos de VEOLIA_SEG y
-- sinonimos de TARIFICADOR).
SELECT OWNER, OBJECT_NAME, OBJECT_TYPE
FROM ALL_OBJECTS
WHERE OWNER IN ('TARIFICADOR', 'VEOLIA_SEG', SYS_CONTEXT('USERENV', 'SESSION_USER'))
  AND OBJECT_NAME IN ('AUGE_POLITICACLAVE', 'AUGE_LOGACCESO', 'SAUGE_LOGACCESO',
                      'AUGE_AUDITORIA', 'SAUGE_AUDITORIA',
                      'TRG_LOGACCESO_SOLO_INSERCION', 'TRG_AUDITORIA_SOLO_INSERCION')
ORDER BY OWNER, OBJECT_NAME;
