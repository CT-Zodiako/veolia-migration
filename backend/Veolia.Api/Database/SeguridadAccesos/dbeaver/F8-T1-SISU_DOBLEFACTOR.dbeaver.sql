-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F8-T1-SISU_DOBLEFACTOR.sql
-- odd/tasks/doble-factor-por-usuario.md T1 (S2, S3)
--
-- La primera linea es la regla comun de la carpeta dbeaver/. Este
-- script no tiene triggers, asi que ese dialogo no deberia aparecer.
--
-- Mismo efecto que el script principal, solo con sentencias simples
-- (sin bloques anonimos ni comandos de SQL*Plus): agrega
-- SISU_DOBLEFACTOR (0 por defecto) a TARIFICADOR.AUGE_SISUSUARIO y la
-- pone en 1 solo para los usuarios con el segundo factor ACTIVO.
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X.
-- Si un ALTER TABLE falla con ORA-01430 (la columna ya existe) u
-- ORA-02264 (la restriccion ya existe), ya estaba: seguir con la
-- siguiente. Fuera del horario laboral: modifica la tabla del login.
-- El UPDATE solo cambia filas en 0 con segundo factor ACTIVO: se puede
-- repetir. No olvidar el COMMIT despues del UPDATE.
-- Despliegue: desde T2 cada login lee SISU_DOBLEFACTOR, asi que si la
-- API nueva corre sin la columna todo login falla (ORA-00904). Orden:
-- primero este script, despues la API y el frontend juntos, nunca uno
-- solo (la API nueva devuelve a los usuarios en 0 una respuesta que
-- solo entiende el frontend nuevo).
-- Reversion: ver el script principal; no es segura mientras esa API
-- este desplegada: revertir primero la API (y el frontend).
-- ============================================================

-- Cada ALTER TABLE espera hasta 30 s a que terminen las transacciones
-- en curso sobre AUGE_SISUSUARIO (si no, ORA-00054 sin cambios). No
-- cubre el UPDATE (ver la nota antes del UPDATE). Ejecutar primero, en
-- el mismo editor.
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

-- Comprobacion previa 1: debe devolver 1 fila. Si devuelve 0 filas,
-- detenerse: falta F3-T2-SEGUNDO_FACTOR.sql.
SELECT TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_SEGUNDOFACTOR';

-- Comprobacion previa 2: columna y restriccion que ya existan (0 filas
-- en la primera ejecucion).
SELECT COLUMN_NAME FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_DOBLEFACTOR';
SELECT CONSTRAINT_NAME FROM ALL_CONSTRAINTS
WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_DOBLEFACTOR';

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_DOBLEFACTOR NUMBER(1,0) DEFAULT 0 NOT NULL);

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_DOBLEFACTOR CHECK (SISU_DOBLEFACTOR IN (0, 1));

COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_DOBLEFACTOR IS 'Doble factor por usuario: 1 = el login pide el segundo factor TOTP, 0 = no (por defecto). Lo decide el superadministrador.';

-- Comprobacion previa del UPDATE: usuarios que pasaran a 1.
SELECT COUNT(*) AS A_ACTIVAR
FROM TARIFICADOR.AUGE_SISUSUARIO u
WHERE u.SISU_DOBLEFACTOR = 0
  AND EXISTS (SELECT 1 FROM VEOLIA_SEG.AUGE_SEGUNDOFACTOR s WHERE s.SISU_ID = u.SISU_ID AND s.SEFA_ESTADO = 1);

-- Bloqueos de fila: el UPDATE es un cambio de datos, no DDL, asi que
-- DDL_LOCK_TIMEOUT no limita la espera del UPDATE: si un login en curso
-- tiene bloqueada la fila de un usuario, el UPDATE espera sin error a
-- que la libere. No interrumpirlo a la mitad: esperar a que termine y
-- ejecutar el COMMIT. Ejecutar fuera del horario laboral.
-- Los ya enrolados (segundo factor ACTIVO) siguen con doble factor.
-- Debe actualizar tantas filas como A_ACTIVAR.
UPDATE TARIFICADOR.AUGE_SISUSUARIO u SET u.SISU_DOBLEFACTOR = 1
WHERE u.SISU_DOBLEFACTOR = 0
  AND EXISTS (SELECT 1 FROM VEOLIA_SEG.AUGE_SEGUNDOFACTOR s WHERE s.SISU_ID = u.SISU_ID AND s.SEFA_ESTADO = 1);

-- Guarda el UPDATE. Necesario si DBeaver esta en Manual Commit; en
-- Auto-Commit no cambia nada.
COMMIT;

-- Verificacion 1: la columna existe, NUMBER 1, no nula, por defecto 0.
SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT
FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = 'SISU_DOBLEFACTOR';

-- Verificacion 2: una fila CK_SISU_DOBLEFACTOR ENABLED.
SELECT CONSTRAINT_NAME, STATUS
FROM ALL_CONSTRAINTS
WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME = 'CK_SISU_DOBLEFACTOR';

-- Verificacion 3: usuarios por valor del indicador.
SELECT SISU_DOBLEFACTOR, COUNT(*) AS USUARIOS
FROM TARIFICADOR.AUGE_SISUSUARIO
GROUP BY SISU_DOBLEFACTOR
ORDER BY SISU_DOBLEFACTOR;

-- Verificacion 4: 0 filas en la primera ejecucion (ver el script
-- principal).
SELECT u.SISU_ID, u.SISU_DOBLEFACTOR, s.SEFA_ESTADO
FROM TARIFICADOR.AUGE_SISUSUARIO u
LEFT JOIN VEOLIA_SEG.AUGE_SEGUNDOFACTOR s ON s.SISU_ID = u.SISU_ID AND s.SEFA_ESTADO = 1
WHERE (u.SISU_DOBLEFACTOR = 1 AND s.SISU_ID IS NULL)
   OR (u.SISU_DOBLEFACTOR = 0 AND s.SISU_ID IS NOT NULL)
ORDER BY u.SISU_ID;
