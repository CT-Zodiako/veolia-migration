-- ============================================================
-- DOBLE FACTOR POR USUARIO: INDICADOR EN AUGE_SISUSUARIO
-- odd/tasks/doble-factor-por-usuario.md T1 (S2, S3); reemplaza la
-- regla "obligatorio para todos" de odd/tasks/doble-factor.md S3
--
-- El superadministrador decide por usuario si el login pide el
-- segundo factor TOTP:
--   0 = sin segundo factor (valor por defecto)
--   1 = el login pide el segundo factor (o el enrolamiento si aun no
--       tiene uno activo)
-- S2: la columna es NOT NULL con DEFAULT 0, asi que las filas
-- existentes y los usuarios nuevos quedan en 0.
-- S3: despues de agregar la columna, el UPDATE la pone en 1 solo para
-- los usuarios cuyo segundo factor ya esta ACTIVO
-- (VEOLIA_SEG.AUGE_SEGUNDOFACTOR con SEFA_ESTADO = 1); los pendientes
-- de confirmar (SEFA_ESTADO = 0) y los no enrolados quedan en 0.
-- No cambia ninguna otra columna ni tabla: la reversion es borrar la
-- columna (abajo, ver DESPLIEGUE), sin respaldo nuevo.
--
-- La columna queda en la tabla de la aplicacion
-- TARIFICADOR.AUGE_SISUSUARIO (no en VEOLIA_SEG), como
-- SISU_SUPERADMIN: TARIFICADOR es el dueno de la tabla, no hacen
-- falta permisos ni sinonimos. Requiere F3-T2-SEGUNDO_FACTOR.sql
-- aplicado antes: si no existe VEOLIA_SEG.AUGE_SEGUNDOFACTOR el
-- script falla sin cambiar nada (ORA-20320).
--
-- COMMIT: el UPDATE va seguido de un COMMIT explicito. Si se ejecuta
-- por partes y se detiene antes del COMMIT, el UPDATE no queda
-- guardado (la columna si: un ALTER TABLE no se deshace).
--
-- Idempotente: la columna y la restriccion solo se agregan si no
-- existen; el comentario se puede repetir y el UPDATE solo toca filas
-- que siguen en 0 con un segundo factor ACTIVO. Puede ejecutarse
-- varias veces. Con la API de esta funcionalidad desplegada, apagar
-- el doble factor de un usuario borra su enrolamiento (S4), asi que
-- repetir el script no lo vuelve a encender. Mientras la API anterior
-- siga desplegada (doble factor obligatorio) un usuario puede
-- enrolarse con el indicador en 0: ejecutar el script (o repetirlo)
-- justo antes de desplegar la API nueva (T2/T3).
--
-- DESPLIEGUE (T2-T4): desde T2 cada login lee SISU_DOBLEFACTOR, asi
-- que si la API nueva corre sin la columna todo login falla
-- (ORA-00904). Orden: primero este script, despues la API y el
-- frontend juntos, nunca uno solo: para los usuarios con el indicador
-- en 0 validate-credentials devuelve una respuesta nueva
-- (segundoFactor.requerido: false) que solo entiende el frontend
-- nuevo. La reversion (abajo) no es segura mientras esa API este
-- desplegada: revertir primero la API (y el frontend) y solo despues
-- la columna.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o, en
-- DBeaver, dbeaver/F8-T1-SISU_DOBLEFACTOR.dbeaver.sql, ver
-- README.md). No depende de CURRENT_SCHEMA: todos los nombres van
-- calificados.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
-- DDL_LOCK_TIMEOUT: cada ALTER TABLE sobre AUGE_SISUSUARIO espera hasta
-- 30 s a que terminen las transacciones en curso en vez de fallar de
-- inmediato (ORA-00054). Solo cubre los ALTER TABLE, no el UPDATE (ver
-- la nota antes del UPDATE). Ejecutar fuera del horario laboral.
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_SEGUNDOFACTOR';

    IF v_existe = 0 THEN
        RAISE_APPLICATION_ERROR(-20320,
            'No existe VEOLIA_SEG.AUGE_SEGUNDOFACTOR: ejecute primero F3-T2-SEGUNDO_FACTOR.sql. No se cambio nada.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_DOBLEFACTOR';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_DOBLEFACTOR NUMBER(1,0) DEFAULT 0 NOT NULL)';
        DBMS_OUTPUT.PUT_LINE('Columna TARIFICADOR.AUGE_SISUSUARIO.SISU_DOBLEFACTOR agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Columna SISU_DOBLEFACTOR ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_CONSTRAINTS WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_DOBLEFACTOR';

    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_DOBLEFACTOR CHECK (SISU_DOBLEFACTOR IN (0, 1))';
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_SISU_DOBLEFACTOR agregada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Restriccion CK_SISU_DOBLEFACTOR ya existia; no se modifico.');
    END IF;

    EXECUTE IMMEDIATE q'[COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_DOBLEFACTOR IS
        'Doble factor por usuario: 1 = el login pide el segundo factor TOTP, 0 = no (por defecto). Lo decide el superadministrador.']';
END;
/

-- Comprobacion previa del UPDATE: usuarios que pasaran a 1 (los que
-- tienen el segundo factor ACTIVO y siguen en 0).
SELECT COUNT(*) AS A_ACTIVAR
FROM TARIFICADOR.AUGE_SISUSUARIO u
WHERE u.SISU_DOBLEFACTOR = 0
  AND EXISTS (SELECT 1 FROM VEOLIA_SEG.AUGE_SEGUNDOFACTOR s WHERE s.SISU_ID = u.SISU_ID AND s.SEFA_ESTADO = 1);

-- Bloqueos de fila: el UPDATE es un cambio de datos, no DDL, asi que
-- DDL_LOCK_TIMEOUT no limita la espera del UPDATE: si un login en curso
-- tiene bloqueada la fila de un usuario, el UPDATE espera sin error a
-- que la libere. No interrumpirlo a la mitad: esperar a que termine y
-- ejecutar el COMMIT. Ejecutar fuera del horario laboral.
-- S3: los ya enrolados (segundo factor ACTIVO) siguen con doble factor.
UPDATE TARIFICADOR.AUGE_SISUSUARIO u SET u.SISU_DOBLEFACTOR = 1
WHERE u.SISU_DOBLEFACTOR = 0
  AND EXISTS (SELECT 1 FROM VEOLIA_SEG.AUGE_SEGUNDOFACTOR s WHERE s.SISU_ID = u.SISU_ID AND s.SEFA_ESTADO = 1);

COMMIT;

-- Verificacion 1: la columna existe, NUMBER 1, no nula, por defecto 0.
SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT
FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_DOBLEFACTOR';

-- Verificacion 2: una fila CK_SISU_DOBLEFACTOR ENABLED.
SELECT CONSTRAINT_NAME, STATUS
FROM ALL_CONSTRAINTS
WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_DOBLEFACTOR';

-- Verificacion 3: usuarios por valor del indicador (1 = los que tenian
-- el segundo factor ACTIVO; el resto en 0).
SELECT SISU_DOBLEFACTOR, COUNT(*) AS USUARIOS
FROM TARIFICADOR.AUGE_SISUSUARIO
GROUP BY SISU_DOBLEFACTOR
ORDER BY SISU_DOBLEFACTOR;

-- Verificacion 4: en la primera ejecucion debe devolver 0 filas
-- (indicador en 1 sin segundo factor ACTIVO, o en 0 con segundo factor
-- ACTIVO). Despues es normal ver usuarios en 1 sin segundo factor
-- ACTIVO: el superadministrador lo encendio o un administrador lo
-- restablecio, y se enrolan en su siguiente login.
SELECT u.SISU_ID, u.SISU_DOBLEFACTOR, s.SEFA_ESTADO
FROM TARIFICADOR.AUGE_SISUSUARIO u
LEFT JOIN VEOLIA_SEG.AUGE_SEGUNDOFACTOR s ON s.SISU_ID = u.SISU_ID AND s.SEFA_ESTADO = 1
WHERE (u.SISU_DOBLEFACTOR = 1 AND s.SISU_ID IS NULL)
   OR (u.SISU_DOBLEFACTOR = 0 AND s.SISU_ID IS NOT NULL)
ORDER BY u.SISU_ID;

-- Reversion (solo si se requiere deshacer el despliegue): no es segura
-- mientras la API de esta funcionalidad este desplegada (todo login
-- fallaria con ORA-00904 al leer la columna); revertir primero la API
-- (y el frontend) y solo despues ejecutar:
-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP CONSTRAINT CK_SISU_DOBLEFACTOR;
-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP COLUMN SISU_DOBLEFACTOR;
