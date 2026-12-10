-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F9-T2-SISU_BLOQUEO.sql
-- odd/tasks/politica-clave-parametrizable.md T2 (S4, S5)
--
-- La primera linea es la regla comun de la carpeta dbeaver/. Este
-- script no tiene triggers, asi que ese dialogo no deberia aparecer.
--
-- Mismo efecto que el script principal, solo con sentencias simples
-- (sin bloques anonimos ni comandos de SQL*Plus): agrega a
-- TARIFICADOR.AUGE_SISUSUARIO el contador de contrasenas incorrectas
-- seguidas (SISU_INTENTOS_FALLIDOS), la marca de cuenta bloqueada
-- (SISU_BLOQUEADO) y la fecha del bloqueo (SISU_FECHA_BLOQUEO). Nadie
-- queda bloqueado al aplicarlo (valores por defecto 0): no hay paso de
-- datos ni COMMIT.
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X.
-- Si un ALTER TABLE falla con ORA-01430 (la columna ya existe) u
-- ORA-02264 (la restriccion ya existe), ya estaba: seguir con la
-- siguiente. Fuera del horario laboral: modifica la tabla del login.
-- Despliegue: ejecutarlo ANTES de desplegar la API. Sin estas columnas
-- NO HAY BLOQUEO por intentos fallidos: la API nueva funciona sin
-- bloqueo por intentos (lo avisa una vez, ORA-00904); con ellas lo aplica.
-- El SQL de emergencia para desbloquear una cuenta cuando ningun
-- administrador puede ingresar esta en docs/deployment-iis.md.
-- Reversion: ver el script principal.
-- ============================================================

-- Cada ALTER TABLE espera hasta 30 s a que terminen las transacciones
-- en curso sobre AUGE_SISUSUARIO (si no, ORA-00054 sin cambios).
-- Ejecutar primero, en el mismo editor.
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

-- Comprobacion previa: columnas y restricciones que ya existan (0 filas
-- en la primera ejecucion).
SELECT COLUMN_NAME FROM ALL_TAB_COLUMNS WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO'
  AND COLUMN_NAME IN ('SISU_INTENTOS_FALLIDOS', 'SISU_BLOQUEADO', 'SISU_FECHA_BLOQUEO');
SELECT CONSTRAINT_NAME FROM ALL_CONSTRAINTS
WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME IN ('CK_SISU_INTENTOS_FALLIDOS', 'CK_SISU_BLOQUEADO');

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_INTENTOS_FALLIDOS NUMBER(2,0) DEFAULT 0 NOT NULL);

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_BLOQUEADO NUMBER(1,0) DEFAULT 0 NOT NULL);

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_FECHA_BLOQUEO DATE);

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_INTENTOS_FALLIDOS CHECK (SISU_INTENTOS_FALLIDOS >= 0);

ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD CONSTRAINT CK_SISU_BLOQUEADO CHECK (SISU_BLOQUEADO IN (0, 1));

COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_INTENTOS_FALLIDOS IS 'Contrasenas incorrectas seguidas; vuelve a 0 con una contrasena correcta o al desbloquear.';

COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_BLOQUEADO IS 'Bloqueo por intentos fallidos: 1 = bloqueada, 0 = no (por defecto). Solo se desbloquea a mano.';

COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.SISU_FECHA_BLOQUEO IS 'Fecha del bloqueo por intentos fallidos; vacia si la cuenta no esta bloqueada.';

-- Verificacion 1: tres filas (ver el script principal).
SELECT COLUMN_NAME, DATA_TYPE, DATA_PRECISION, NULLABLE, DATA_DEFAULT
FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO'
  AND COLUMN_NAME IN ('SISU_INTENTOS_FALLIDOS', 'SISU_BLOQUEADO', 'SISU_FECHA_BLOQUEO')
ORDER BY COLUMN_NAME;

-- Verificacion 2: dos filas ENABLED.
SELECT CONSTRAINT_NAME, STATUS
FROM ALL_CONSTRAINTS
WHERE OWNER = 'TARIFICADOR' AND CONSTRAINT_NAME IN ('CK_SISU_INTENTOS_FALLIDOS', 'CK_SISU_BLOQUEADO')
ORDER BY CONSTRAINT_NAME;

-- Verificacion 3: usuarios por valor del bloqueo (en la primera
-- ejecucion, una sola fila con SISU_BLOQUEADO = 0).
SELECT SISU_BLOQUEADO, COUNT(*) AS USUARIOS
FROM TARIFICADOR.AUGE_SISUSUARIO
GROUP BY SISU_BLOQUEADO
ORDER BY SISU_BLOQUEADO;
