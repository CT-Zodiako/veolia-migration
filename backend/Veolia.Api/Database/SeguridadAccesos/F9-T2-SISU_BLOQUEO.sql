-- ============================================================
-- BLOQUEO DE CUENTAS POR INTENTOS FALLIDOS DE CONTRASENA
-- odd/tasks/politica-clave-parametrizable.md T2 (S4, S5)
--
-- Agrega a TARIFICADOR.AUGE_SISUSUARIO el estado de bloqueo de cada
-- usuario:
--   SISU_INTENTOS_FALLIDOS  contrasenas incorrectas seguidas; vuelve a
--                           0 con una contrasena correcta.
--   SISU_BLOQUEADO          1 = cuenta bloqueada, 0 = no (por defecto).
--                           La API la bloquea cuando los intentos
--                           seguidos llegan al limite de la politica
--                           (POCL_INTENTOS, F9-T1, 3 por defecto).
--   SISU_FECHA_BLOQUEO      fecha del bloqueo (vacia si no esta
--                           bloqueada).
-- Restricciones: CK_SISU_INTENTOS_FALLIDOS (>= 0) y CK_SISU_BLOQUEADO
-- (0 o 1). Las columnas nuevas son NOT NULL con DEFAULT 0 (la fecha
-- admite nulos): nadie queda bloqueado al aplicar el script y no hay
-- paso de datos.
--
-- S5: Solo manual. Una cuenta bloqueada sigue bloqueada hasta que un
-- administrador la desbloquea en Usuarios (o otro superadministrador,
-- si es una cuenta de superadministrador, en Superadministradores);
-- queda en la auditoria. No hay desbloqueo automatico por tiempo. El
-- SQL de emergencia para desbloquear una cuenta cuando ningun
-- administrador puede ingresar esta en docs/deployment-iis.md.
--
-- Las columnas quedan en la tabla de la aplicacion
-- TARIFICADOR.AUGE_SISUSUARIO (no en VEOLIA_SEG), como SISU_SUPERADMIN
-- y SISU_DOBLEFACTOR: TARIFICADOR es el dueno de la tabla, no hacen
-- falta permisos ni sinonimos.
--
-- DESPLIEGUE: ejecutar este script ANTES de desplegar la API de esta
-- funcionalidad. Sin estas columnas NO HAY BLOQUEO por intentos
-- fallidos: la API nueva funciona sin bloqueo por intentos (se pueden
-- probar contrasenas sin limite; lo avisa una vez en el log tecnico,
-- ORA-00904) y no puede desbloquear cuentas. Con ellas aplica el
-- bloqueo. La API anterior no las lee.
--
-- Idempotente: cada columna y restriccion solo se agrega si no existe;
-- los comentarios se pueden repetir. Puede ejecutarse varias veces.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o, en
-- DBeaver, dbeaver/F9-T2-SISU_BLOQUEO.dbeaver.sql, ver README.md).
-- No depende de CURRENT_SCHEMA: todos los nombres van calificados.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
-- DDL_LOCK_TIMEOUT: cada ALTER TABLE sobre AUGE_SISUSUARIO espera hasta
-- 30 s a que terminen las transacciones en curso (por ejemplo un login)
-- en vez de fallar de inmediato (ORA-00054). Ejecutar fuera del horario
-- laboral.
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe
    FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_INTENTOS_FALLIDOS';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_INTENTOS_FALLIDOS NUMBER(2,0) DEFAULT 0 NOT NULL)';
        DBMS_OUTPUT.PUT_LINE('Columna TARIFICADOR.AUGE_SISUSUARIO.SISU_INTENTOS_FALLIDOS agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Columna SISU_INTENTOS_FALLIDOS ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_BLOQUEADO';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_BLOQUEADO NUMBER(1,0) DEFAULT 0 NOT NULL)';
        DBMS_OUTPUT.PUT_LINE('Columna TARIFICADOR.AUGE_SISUSUARIO.SISU_BLOQUEADO agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Columna SISU_BLOQUEADO ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_FECHA_BLOQUEO';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_FECHA_BLOQUEO DATE)';
        DBMS_OUTPUT.PUT_LINE('Columna TARIFICADOR.AUGE_SISUSUARIO.SISU_FECHA_BLOQUEO agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Columna SISU_FECHA_BLOQUEO ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_INTENTOS_FALLIDOS';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_INTENTOS_FALLIDOS CHECK (SISU_INTENTOS_FALLIDOS >= 0)';
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_SISU_INTENTOS_FALLIDOS agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_SISU_INTENTOS_FALLIDOS ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_BLOQUEADO';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_BLOQUEADO CHECK (SISU_BLOQUEADO IN (0, 1))';
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_SISU_BLOQUEADO agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_SISU_BLOQUEADO ya existia; no se modifico.');
    END IF;

    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_INTENTOS_FALLIDOS IS 'Contrasenas incorrectas seguidas; vuelve a 0 con una contrasena correcta o al desbloquear.']';
    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_BLOQUEADO IS 'Bloqueo por intentos fallidos: 1 = bloqueada, 0 = no (por defecto). Solo se desbloquea a mano.']';
    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_FECHA_BLOQUEO IS 'Fecha del bloqueo por intentos fallidos; vacia si la cuenta no esta bloqueada.']';
END;
/

-- Verificacion 1: tres filas: SISU_BLOQUEADO NUMBER 1 N 0,
-- SISU_FECHA_BLOQUEO DATE Y (sin valor por defecto) y
-- SISU_INTENTOS_FALLIDOS NUMBER 2 N 0.
SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT
FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO'
  AND COLUMN_NAME IN ('SISU_INTENTOS_FALLIDOS', 'SISU_BLOQUEADO', 'SISU_FECHA_BLOQUEO')
ORDER BY COLUMN_NAME;

-- Verificacion 2: dos filas ENABLED: CK_SISU_BLOQUEADO y
-- CK_SISU_INTENTOS_FALLIDOS.
SELECT CONSTRAINT_NAME, STATUS
FROM ALL_CONSTRAINTS
WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME IN ('CK_SISU_INTENTOS_FALLIDOS', 'CK_SISU_BLOQUEADO')
ORDER BY CONSTRAINT_NAME;

-- Verificacion 3: usuarios por valor del bloqueo. En la primera
-- ejecucion, una sola fila con SISU_BLOQUEADO = 0 (nadie bloqueado).
SELECT SISU_BLOQUEADO, COUNT(*) AS USUARIOS
FROM TARIFICADOR.AUGE_SISUSUARIO
GROUP BY SISU_BLOQUEADO
ORDER BY SISU_BLOQUEADO;

-- Reversion (solo si se requiere deshacer el despliegue): revertir
-- primero la API (y el frontend) de esta funcionalidad; sin las
-- columnas la API nueva ingresa sin bloqueo por intentos, pero no puede
-- desbloquear cuentas. Las cuentas que esten bloqueadas dejan de
-- estarlo al borrar las columnas.
-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP CONSTRAINT CK_SISU_INTENTOS_FALLIDOS;
-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP CONSTRAINT CK_SISU_BLOQUEADO;
-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP (SISU_INTENTOS_FALLIDOS, SISU_BLOQUEADO, SISU_FECHA_BLOQUEO);
