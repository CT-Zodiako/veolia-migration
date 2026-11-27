-- ============================================================
-- F6 PERFIL SUPERADMIN: INDICADOR EN AUGE_SISUSUARIO
-- docs/requerimientos-seguridad-accesos.md §8 (RF-F6-1)
-- odd/tasks/seguridad.md T1 (S1, S5); esquema explicito (L20, L35)
--
-- Indicador propio de superadministrador, independiente de los
-- items de menu (AUGE_USUAMENU / AUGE_MENU) y de los roles (F1):
--   0 = no es superadministrador (valor por defecto)
--   1 = superadministrador
-- Las filas existentes quedan en 0: ningun usuario obtiene el
-- perfil por este script. El primero se carga con
-- F6-T1-SEED_SUPERADMIN.sql.
--
-- La columna queda en la tabla de la aplicacion
-- TARIFICADOR.AUGE_SISUSUARIO (no en VEOLIA_SEG).
--
-- Idempotente: la columna y la restriccion solo se agregan si no
-- existen; el comentario se puede repetir. Puede ejecutarse varias
-- veces (por ejemplo despues de un intento anterior incompleto).
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o DBeaver,
-- ver README.md). No depende de CURRENT_SCHEMA: la tabla
-- va calificada con TARIFICADOR.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte. Respaldar AUGE_SISUSUARIO antes (README).
-- ============================================================

SET SERVEROUTPUT ON
-- DDL_LOCK_TIMEOUT: el ALTER TABLE sobre AUGE_SISUSUARIO espera hasta
-- 30 s a que terminen las transacciones en curso en vez de fallar de
-- inmediato (ORA-00054). Ejecutar fuera del horario laboral.
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe
    FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_SUPERADMIN';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_SUPERADMIN NUMBER(1,0) DEFAULT 0 NOT NULL)';
        DBMS_OUTPUT.PUT_LINE('Columna TARIFICADOR.AUGE_SISUSUARIO.SISU_SUPERADMIN agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Columna SISU_SUPERADMIN ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_SUPERADMIN';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_SUPERADMIN CHECK (SISU_SUPERADMIN IN (0, 1))';
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_SISU_SUPERADMIN agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_SISU_SUPERADMIN ya existia; no se modifico.');
    END IF;

    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_SUPERADMIN IS
        'F6 Perfil superadministrador: 1 = superadministrador, 0 = no. Independiente de menus y roles.']';
END;
/

-- Verificacion 1: la columna existe, NUMBER, no nula, por defecto 0.
SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT
FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_SUPERADMIN';

-- Verificacion 2: antes de F6-T1-SEED_SUPERADMIN.sql debe devolver 0
-- superadministradores; despues, 1 o mas.
SELECT COUNT(*) AS SUPERADMINS FROM TARIFICADOR.AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1;

-- Reversion (solo si se requiere deshacer el despliegue):
-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP CONSTRAINT CK_SISU_SUPERADMIN;
-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP COLUMN SISU_SUPERADMIN;
