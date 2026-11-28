-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F2-T2-MENU_MODULO_SEGURIDAD.sql
-- odd/tasks/seguridad.md T7 (S2, L44)
--
-- Mismo efecto que el script principal, solo con sentencias simples
-- (sin bloques anonimos ni comandos de SQL*Plus). El archivo debe
-- abrirse como UTF-8 (nombre 'Módulo de Seguridad').
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia: cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X (script completo).
-- Los dos MERGE solo insertan lo que falta: se pueden repetir.
-- Reversion: ver el script principal.
-- ============================================================

-- Comprobacion previa: 0 filas, o una fila 205 'Módulo de Seguridad',
-- padre 200, sistema 1 (ya creada). Si devuelve otra opcion de menu, el
-- id 205 esta ocupado: detenerse y enviar el resultado (el script
-- principal falla con ORA-20621).
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID = 205;

MERGE INTO TARIFICADOR.AUGE_MENU t
USING (SELECT 205 AS MENU_ID FROM DUAL) src
ON (t.MENU_ID = src.MENU_ID)
WHEN NOT MATCHED THEN
    INSERT (MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA)
    VALUES (205, 'Módulo de Seguridad', 200, '/seguridad', 1, 1);

MERGE INTO TARIFICADOR.AUGE_USUAMENU t
USING (
    SELECT DISTINCT um.SISU_ID, 205 AS MENU_ID
    FROM TARIFICADOR.AUGE_USUAMENU um
    INNER JOIN TARIFICADOR.AUGE_MENU m ON m.MENU_ID = um.MENU_ID
    WHERE um.MENU_ID = 204
      AND um.USME_ESTADO = 1
      AND m.MENU_ESTADO = 1
      AND m.MENU_SISTEMA = 1
) src
ON (t.SISU_ID = src.SISU_ID AND t.MENU_ID = src.MENU_ID)
WHEN NOT MATCHED THEN
    INSERT (USME_ID, SISU_ID, MENU_ID, USME_ESTADO)
    VALUES (TARIFICADOR.SAUGE_USUAMENU.NEXTVAL, src.SISU_ID, src.MENU_ID, 1);

COMMIT;

-- Verificacion 1: la opcion existe una sola vez, activa, bajo 200 del
-- sistema 1.
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID = 205;

-- Verificacion 2: administradores con la 204 activa y con la 205 (los
-- dos numeros deben ser iguales).
SELECT
    (SELECT COUNT(DISTINCT SISU_ID) FROM TARIFICADOR.AUGE_USUAMENU WHERE MENU_ID = 204 AND USME_ESTADO = 1) AS ADMINS_CON_204,
    (SELECT COUNT(DISTINCT um.SISU_ID) FROM TARIFICADOR.AUGE_USUAMENU um
      WHERE um.MENU_ID = 204 AND um.USME_ESTADO = 1
        AND EXISTS (SELECT 1 FROM TARIFICADOR.AUGE_USUAMENU s WHERE s.SISU_ID = um.SISU_ID AND s.MENU_ID = 205)) AS CON_205
FROM DUAL;
