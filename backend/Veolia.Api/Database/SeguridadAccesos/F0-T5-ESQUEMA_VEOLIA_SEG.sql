-- ============================================================
-- T5 ESQUEMA DE SEGURIDAD: CUENTA VEOLIA_SEG (SOLO ESQUEMA)
-- odd/tasks/seguridad.md T5 (S1-S4, L20)
--
-- Las tablas nuevas de seguridad (AUGE_POLITICACLAVE, AUGE_LOGACCESO,
-- AUGE_AUDITORIA), sus secuencias, indices y triggers viven en el
-- esquema VEOLIA_SEG, separado del esquema de la aplicacion
-- (TARIFICADOR). TARIFICADOR las usa con los mismos nombres por medio
-- de sinonimos privados y solo con los permisos que necesita (los
-- crean F2-T2-POLITICACLAVE.sql, F4-T3-LOGACCESO.sql y
-- F5-T4-AUDITORIA.sql). Asi la aplicacion, conectada como
-- TARIFICADOR, no puede modificar ni borrar logs ni auditoria.
--
-- VEOLIA_SEG es una cuenta "solo esquema" (NO AUTHENTICATION): no
-- tiene contrasena, nadie puede iniciar sesion con ella y no recibe
-- ningun privilegio. Sus objetos los crea ADMIN. Cuota en el
-- tablespace DATA (el de datos de Autonomous Database) para que las
-- tablas puedan crecer con los INSERT de la aplicacion.
--
-- Este script va PRIMERO: los demas scripts fallan con un mensaje
-- claro si VEOLIA_SEG no existe.
--
-- Idempotente: si la cuenta ya existe solo se reafirma la cuota.
-- Ejecutar como ADMIN (SQL Developer, Run Script F5). No depende de
-- CURRENT_SCHEMA: todos los nombres van calificados.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe FROM ALL_USERS WHERE USERNAME = 'TARIFICADOR';
    IF v_existe = 0 THEN
        RAISE_APPLICATION_ERROR(-20700,
            'No existe el esquema TARIFICADOR de la aplicacion; no se creo VEOLIA_SEG.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE USER VEOLIA_SEG NO AUTHENTICATION DEFAULT TABLESPACE DATA QUOTA UNLIMITED ON DATA';
        DBMS_OUTPUT.PUT_LINE('Cuenta de solo esquema VEOLIA_SEG creada.');
    ELSE
        EXECUTE IMMEDIATE 'ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON DATA';
        DBMS_OUTPUT.PUT_LINE('VEOLIA_SEG ya existia; cuota en DATA confirmada.');
    END IF;
END;
/

-- Verificacion 1: una fila; AUTHENTICATION_TYPE = NONE (sin
-- contrasena) y DEFAULT_TABLESPACE = DATA.
SELECT USERNAME, AUTHENTICATION_TYPE, ACCOUNT_STATUS, DEFAULT_TABLESPACE
FROM DBA_USERS WHERE USERNAME = 'VEOLIA_SEG';

-- Verificacion 2: cuota en DATA (MAX_BYTES = -1 es ilimitada).
SELECT USERNAME, TABLESPACE_NAME, MAX_BYTES
FROM DBA_TS_QUOTAS WHERE USERNAME = 'VEOLIA_SEG';

-- Verificacion 3: privilegios que ADMIN necesita para los scripts
-- siguientes (DELETE ANY TABLE solo para F4-T3-LOGACCESO_PURGA.sql).
-- Debe devolver 0 filas; si lista alguno, enviar el resultado antes de
-- seguir.
SELECT p.PRIVILEGE AS PRIVILEGIO_FALTANTE
FROM (
    SELECT 'CREATE ANY TABLE' AS PRIVILEGE FROM DUAL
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

-- Verificacion 4: objetos de seguridad que ya existan. En la primera
-- ejecucion debe devolver 0 filas. En una ejecucion posterior es
-- normal ver objetos de VEOLIA_SEG y sinonimos (SYNONYM) de
-- TARIFICADOR. Detenerse y enviar el resultado solo si aparece un
-- objeto de ADMIN o un objeto de TARIFICADOR que no sea SYNONYM.
SELECT OWNER, OBJECT_NAME, OBJECT_TYPE
FROM ALL_OBJECTS
WHERE OWNER IN ('ADMIN', 'TARIFICADOR', 'VEOLIA_SEG')
  AND OBJECT_NAME IN ('AUGE_POLITICACLAVE', 'AUGE_LOGACCESO', 'SAUGE_LOGACCESO',
                      'AUGE_AUDITORIA', 'SAUGE_AUDITORIA',
                      'TRG_LOGACCESO_SOLO_INSERCION', 'TRG_AUDITORIA_SOLO_INSERCION')
ORDER BY OWNER, OBJECT_NAME;

-- Reversion (solo si se requiere deshacer el despliegue y despues de
-- ejecutar la reversion de F5-T4-AUDITORIA.sql, F4-T3-LOGACCESO.sql y
-- F2-T2-POLITICACLAVE.sql; borra la cuenta y todo lo que contenga):
-- DROP USER VEOLIA_SEG CASCADE;
