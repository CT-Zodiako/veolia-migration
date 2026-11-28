-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F1-T2b-MENU_ROLES.sql
-- odd/tasks/roles.md T2b (S1, S5)
--
-- La primera linea es la regla comun de la carpeta dbeaver/. Este
-- script no tiene triggers, asi que ese dialogo no deberia aparecer.
--
-- Mismo efecto que el script principal, solo con sentencias simples
-- (sin bloques anonimos ni comandos de SQL*Plus). Crea la opcion 206
-- "Roles" (ruta /roles) bajo el mismo padre y sistema que la 204
-- "Usuarios" (los lee de la fila 204) y la asigna a quienes hoy tienen
-- la 204 activa.
-- Ejecutar conectado como TARIFICADOR_ADMIN, despues de
-- F1-T2-ROLES, en este orden y de a una sentencia. Cursor en la
-- sentencia (o seleccionarla completa) y Cmd/Ctrl+Enter. No usar
-- Alt+X.
-- Los dos MERGE solo insertan lo que falta, se pueden repetir.
-- Reversion, ver el script principal.
-- ============================================================

-- Comprobacion previa. Debe mostrar la fila 204 "Usuarios" y, si ya
-- se creo, la 206 "Roles" con el mismo MENU_PADRE y MENU_SISTEMA que la
-- 204 y ruta /roles. Detenerse y enviar el resultado si falta la 204
-- (el script principal falla con ORA-20812), si la 206 es otra opcion
-- de menu (id ocupado, el script principal falla con ORA-20811) o si
-- otra opcion ya usa la ruta /roles.
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID IN (204, 206) OR MENU_PATH = '/roles'
ORDER BY MENU_ID;

-- Crea la 206 solo si el id esta libre, con el padre y el sistema de
-- la 204.
MERGE INTO TARIFICADOR.AUGE_MENU t
USING (
    SELECT 206 AS MENU_ID, u.MENU_PADRE, u.MENU_SISTEMA
    FROM TARIFICADOR.AUGE_MENU u
    WHERE u.MENU_ID = 204
) src
ON (t.MENU_ID = src.MENU_ID)
WHEN NOT MATCHED THEN
    INSERT (MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA)
    VALUES (206, 'Roles', src.MENU_PADRE, '/roles', 1, src.MENU_SISTEMA);

-- Asigna la 206 a quienes tienen la 204 activa, solo si la 206 es la
-- opcion 'Roles' del mismo padre y sistema que la 204.
MERGE INTO TARIFICADOR.AUGE_USUAMENU t
USING (
    SELECT DISTINCT um.SISU_ID, r.MENU_ID
    FROM TARIFICADOR.AUGE_USUAMENU um
    INNER JOIN TARIFICADOR.AUGE_MENU m ON m.MENU_ID = um.MENU_ID
    INNER JOIN TARIFICADOR.AUGE_MENU r ON r.MENU_ID = 206 AND r.MENU_NOMBRE = 'Roles' AND r.MENU_PADRE = m.MENU_PADRE AND r.MENU_SISTEMA = m.MENU_SISTEMA
    WHERE um.MENU_ID = 204
      AND um.USME_ESTADO = 1
      AND m.MENU_ESTADO = 1
) src
ON (t.SISU_ID = src.SISU_ID AND t.MENU_ID = src.MENU_ID)
WHEN NOT MATCHED THEN
    INSERT (USME_ID, SISU_ID, MENU_ID, USME_ESTADO)
    VALUES (TARIFICADOR.SAUGE_USUAMENU.NEXTVAL, src.SISU_ID, src.MENU_ID, 1);

COMMIT;

-- Verificacion 1. Dos filas, 204 "Usuarios" y 206 "Roles" con el mismo
-- MENU_PADRE y MENU_SISTEMA, la 206 activa con ruta /roles.
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID IN (204, 206) OR MENU_PATH = '/roles'
ORDER BY MENU_ID;

-- Verificacion 2. Administradores con la 204 activa y con la 206 (los
-- dos numeros deben ser iguales).
SELECT
    (SELECT COUNT(DISTINCT SISU_ID) FROM TARIFICADOR.AUGE_USUAMENU WHERE MENU_ID = 204 AND USME_ESTADO = 1) AS ADMINS_CON_204,
    (SELECT COUNT(DISTINCT um.SISU_ID) FROM TARIFICADOR.AUGE_USUAMENU um
      WHERE um.MENU_ID = 204 AND um.USME_ESTADO = 1
        AND EXISTS (SELECT 1 FROM TARIFICADOR.AUGE_USUAMENU s WHERE s.SISU_ID = um.SISU_ID AND s.MENU_ID = 206)) AS CON_206
FROM DUAL;
