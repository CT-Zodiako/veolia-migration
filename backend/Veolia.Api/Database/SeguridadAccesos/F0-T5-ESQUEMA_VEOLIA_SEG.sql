-- ============================================================
-- T5/T7 ESQUEMA DE SEGURIDAD: CUENTA VEOLIA_SEG (SOLO ESQUEMA)
-- odd/tasks/seguridad.md T5 (S1-S4, L20); vuelve en T7 (L35)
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
-- ningun privilegio. Sus objetos los crea el usuario administrador
-- que ejecuta los scripts. Cuota en el tablespace USERS (el
-- tablespace por defecto de TARIFICADOR) para que las tablas puedan
-- crecer con los INSERT de la aplicacion.
--
-- NO AUTHENTICATION requiere Oracle 18c o posterior. En una version
-- anterior, reemplazar la sentencia CREATE USER del bloque por esta
-- alternativa (cuenta bloqueada; la contrasena es solo un valor
-- aleatorio que nadie usa ni guarda):
--   CREATE USER VEOLIA_SEG IDENTIFIED BY "<valor aleatorio>" ACCOUNT LOCK
--     DEFAULT TABLESPACE USERS QUOTA UNLIMITED ON USERS
-- En ese caso la verificacion 1 muestra AUTHENTICATION_TYPE = PASSWORD
-- y ACCOUNT_STATUS = LOCKED, y al volver a ejecutar F0 la comprobacion
-- de la cuenta existente falla con ORA-20701: cambiar tambien 'NONE'
-- por 'PASSWORD' en ese IF del bloque.
--
-- Este script va PRIMERO: los demas scripts de VEOLIA_SEG fallan con
-- un mensaje claro si la cuenta no existe.
--
-- Idempotente: si la cuenta ya existe no se vuelve a crear. Antes de
-- tocarla se comprueba que sea NO AUTHENTICATION (AUTHENTICATION_TYPE =
-- NONE) y que su DEFAULT_TABLESPACE sea USERS; si no, el script falla
-- con ORA-20701 o ORA-20702 sin cambiar nada (enviar la verificacion 1).
-- Si las dos se cumplen ejecuta ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON
-- USERS: es un cambio en la cuenta (vuelve a otorgar la cuota ilimitada
-- en USERS), sin efecto si ya la tenia; no es una simple lectura.
-- En la base de pruebas VEOLIA_SEG ya existe desde el 2026-11-26
-- (odd/tasks/seguridad.md L36, L37: NONE y USERS).
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador, en SQL Developer (Run Script F5) o en DBeaver (ver
-- README.md). Necesita los privilegios de la verificacion 3; el rol
-- DBA de TARIFICADOR_ADMIN ya los incluye. No depende de
-- CURRENT_SCHEMA: todos los nombres van calificados.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe        NUMBER;
    v_autenticacion VARCHAR2(30);
    v_tablespace    VARCHAR2(30);
BEGIN
    SELECT COUNT(*) INTO v_existe FROM ALL_USERS WHERE USERNAME = 'TARIFICADOR';
    IF v_existe = 0 THEN
        RAISE_APPLICATION_ERROR(-20700,
            'No existe el esquema TARIFICADOR de la aplicacion; no se creo VEOLIA_SEG.');
    END IF;

    SELECT COUNT(*) INTO v_existe FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE USER VEOLIA_SEG NO AUTHENTICATION DEFAULT TABLESPACE USERS QUOTA UNLIMITED ON USERS';
        DBMS_OUTPUT.PUT_LINE('Cuenta de solo esquema VEOLIA_SEG creada.');
    ELSE
        SELECT AUTHENTICATION_TYPE, DEFAULT_TABLESPACE INTO v_autenticacion, v_tablespace
        FROM DBA_USERS WHERE USERNAME = 'VEOLIA_SEG';
        IF v_autenticacion <> 'NONE' THEN
            RAISE_APPLICATION_ERROR(-20701,
                'VEOLIA_SEG ya existe con AUTHENTICATION_TYPE = ' || v_autenticacion
                || ' (se esperaba NONE, cuenta sin contrasena); no se cambio nada. Envie la verificacion 1.');
        END IF;
        IF v_tablespace <> 'USERS' THEN
            RAISE_APPLICATION_ERROR(-20702,
                'VEOLIA_SEG ya existe con DEFAULT_TABLESPACE = ' || v_tablespace
                || ' (se esperaba USERS); no se cambio nada. Envie la verificacion 1.');
        END IF;
        EXECUTE IMMEDIATE 'ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON USERS';
        DBMS_OUTPUT.PUT_LINE('VEOLIA_SEG ya existia (NONE, USERS); no se volvio a crear;'
            || ' ALTER USER volvio a otorgar la cuota ilimitada en USERS.');
    END IF;
END;
/

-- Verificacion 1: una fila; AUTHENTICATION_TYPE = NONE (sin
-- contrasena) y DEFAULT_TABLESPACE = USERS. ACCOUNT_STATUS = OPEN es
-- normal en una cuenta NO AUTHENTICATION: nadie puede iniciar sesion
-- con ella.
SELECT USERNAME, AUTHENTICATION_TYPE, ACCOUNT_STATUS, DEFAULT_TABLESPACE
FROM DBA_USERS WHERE USERNAME = 'VEOLIA_SEG';

-- Verificacion 2: cuota en USERS (MAX_BYTES = -1 es ilimitada).
SELECT USERNAME, TABLESPACE_NAME, MAX_BYTES
FROM DBA_TS_QUOTAS WHERE USERNAME = 'VEOLIA_SEG';

-- Verificacion 3: privilegios que le faltan al usuario conectado
-- (TARIFICADOR_ADMIN) para estos scripts (DELETE ANY TABLE solo para
-- F4-T3-LOGACCESO_PURGA.sql). Compara contra SESSION_PRIVS, los
-- privilegios efectivos de la sesion: incluye los recibidos por roles
-- (por ejemplo el rol DBA de TARIFICADOR_ADMIN), no solo los otorgados
-- directamente al usuario. Por eso no hace falta otorgar privilegios
-- ANY sueltos a quien ya tiene el rol DBA.
-- Debe devolver 0 filas; si lista alguno, enviar el resultado antes de
-- seguir.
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

-- Verificacion 4: objetos de seguridad que ya existan. En la primera
-- ejecucion debe devolver 0 filas. En una ejecucion posterior es
-- normal ver objetos de VEOLIA_SEG y sinonimos (SYNONYM) de
-- TARIFICADOR. Detenerse y enviar el resultado solo si aparece un
-- objeto del usuario conectado (TARIFICADOR_ADMIN) o un objeto de
-- TARIFICADOR que no sea SYNONYM.
SELECT OWNER, OBJECT_NAME, OBJECT_TYPE
FROM ALL_OBJECTS
WHERE OWNER IN ('TARIFICADOR', 'VEOLIA_SEG', SYS_CONTEXT('USERENV', 'SESSION_USER'))
  AND OBJECT_NAME IN ('AUGE_POLITICACLAVE', 'AUGE_LOGACCESO', 'SAUGE_LOGACCESO',
                      'AUGE_AUDITORIA', 'SAUGE_AUDITORIA',
                      'TRG_LOGACCESO_SOLO_INSERCION', 'TRG_AUDITORIA_SOLO_INSERCION')
ORDER BY OWNER, OBJECT_NAME;

-- Reversion (solo si se requiere deshacer el despliegue y despues de
-- ejecutar la reversion de F5-T4-AUDITORIA.sql, F4-T3-LOGACCESO.sql y
-- F2-T2-POLITICACLAVE.sql; borra la cuenta y todo lo que contenga):
-- DROP USER VEOLIA_SEG CASCADE;
