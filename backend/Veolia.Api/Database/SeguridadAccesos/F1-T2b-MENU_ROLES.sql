-- ============================================================
-- F1 ROLES: OPCION DE MENU "ROLES"
-- docs/requerimientos-seguridad-accesos.md §3 (RF-F1-1..10)
-- odd/tasks/roles.md T2b (S1, S5)
--
-- Crea la opcion MENU_ID 206 "Roles", ruta /roles, bajo el mismo
-- padre y en el mismo sistema que la opcion 204 "Usuarios" (el nodo
-- 200 "Configuración" del sistema 1 en el volcado de AUGE_MENU), y la
-- asigna a quienes hoy tienen la 204 activa. El padre y el sistema se
-- leen de la fila 204, no se escriben a mano.
--
-- Eleccion del id: el volcado de AUGE_MENU (doc migracion/modules/
-- auth/AUGE_MENU_202604272009.md) no tiene 205 ni 206; la 205 la creo
-- F2-T2-MENU_MODULO_SEGURIDAD.sql. El frontend debe mapearlo en
-- sidebar-menu.service.ts (menuId 206 -> /roles, odd/tasks/roles.md
-- T4).
--
-- Administrador = usuario con la opcion 204 "Usuarios" activa en
-- AUGE_USUAMENU (Shared/Auth/UserAdminAuthorization.cs). El menu solo
-- muestra la opcion: la API de roles valida en el servidor que quien
-- consulta o guarda es administrador, aunque alguien reciba la 206 sin
-- la 204.
--
-- Idempotente:
--   * Si MENU_ID 206 ya existe con el nombre 'Roles' y el mismo padre
--     y sistema que la 204 no se modifica; si existe con otro
--     contenido el script falla sin cambiar nada con ORA-20811 (id
--     ocupado: elegir otro y ajustar el frontend). Si no existe la
--     opcion 204 falla sin cambiar nada con ORA-20812.
--   * La asignacion usa MERGE solo con WHEN NOT MATCHED: agrega la
--     fila que falta a quienes hoy son administradores y nunca
--     modifica una fila existente. Una asignacion de la 206 que se
--     desactivo a proposito (USME_ESTADO = 0) sigue desactivada al
--     volver a ejecutar el script. Solo asigna la 206 si es la opcion
--     'Roles' del mismo padre y sistema que la 204.
--
-- Requiere la secuencia SAUGE_USUAMENU (la misma que usa la API al
-- asignar menus). No crea ni modifica tablas: el menu 206 y sus
-- asignaciones quedan en el esquema de la aplicacion TARIFICADOR.
-- Ejecutarlo despues de F1-T2-ROLES.sql.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o DBeaver,
-- ver README.md). No depende de CURRENT_SCHEMA: todas las
-- tablas y la secuencia van calificadas con TARIFICADOR.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_usuarios  NUMBER;
    v_padre     NUMBER;
    v_sistema   NUMBER;
    v_total     NUMBER;
    v_propio    NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_usuarios
    FROM TARIFICADOR.AUGE_MENU
    WHERE MENU_ID = 204;

    IF v_usuarios = 0 THEN
        RAISE_APPLICATION_ERROR(-20812,
            'No existe la opcion de menu 204 "Usuarios"; no se creo la opcion Roles.');
    END IF;

    SELECT MENU_PADRE, MENU_SISTEMA INTO v_padre, v_sistema
    FROM TARIFICADOR.AUGE_MENU
    WHERE MENU_ID = 204;

    SELECT COUNT(*) INTO v_total
    FROM TARIFICADOR.AUGE_MENU
    WHERE MENU_ID = 206;

    SELECT COUNT(*) INTO v_propio
    FROM TARIFICADOR.AUGE_MENU
    WHERE MENU_ID = 206
      AND MENU_NOMBRE = 'Roles'
      AND MENU_PADRE = v_padre
      AND MENU_SISTEMA = v_sistema;

    IF v_total = 0 THEN
        INSERT INTO TARIFICADOR.AUGE_MENU (MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA)
        VALUES (206, 'Roles', v_padre, '/roles', 1, v_sistema);
        DBMS_OUTPUT.PUT_LINE('Opcion de menu 206 "Roles" creada.');
    ELSIF v_propio = 1 THEN
        DBMS_OUTPUT.PUT_LINE('Opcion de menu 206 ya existia; no se modifico.');
    ELSE
        RAISE_APPLICATION_ERROR(-20811,
            'MENU_ID 206 ya esta ocupado por otra opcion; no se creo la opcion Roles.');
    END IF;
END;
/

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

-- Verificacion 1: dos filas, 204 "Usuarios" y 206 "Roles" con el mismo
-- MENU_PADRE y MENU_SISTEMA, la 206 activa con ruta /roles. Ninguna
-- otra opcion debe tener la ruta /roles.
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID IN (204, 206) OR MENU_PATH = '/roles'
ORDER BY MENU_ID;

-- Verificacion 2: debe devolver 0 filas (todo administrador activo
-- tiene una fila de la 206; las desactivadas a proposito se respetan)
SELECT um.SISU_ID
FROM TARIFICADOR.AUGE_USUAMENU um
WHERE um.MENU_ID = 204
  AND um.USME_ESTADO = 1
  AND NOT EXISTS (
      SELECT 1 FROM TARIFICADOR.AUGE_USUAMENU s
      WHERE s.SISU_ID = um.SISU_ID
        AND s.MENU_ID = 206
  );

-- Verificacion 3 (informativa): administradores con la 206
-- desactivada; el script no las reactiva.
SELECT s.SISU_ID
FROM TARIFICADOR.AUGE_USUAMENU s
WHERE s.MENU_ID = 206
  AND s.USME_ESTADO = 0;

-- Reversion (solo si se requiere deshacer el despliegue). Primero los
-- items de rol que usen la 206 (FK_ROME_MENU de F1-T2-ROLES.sql impide
-- borrar la opcion mientras un rol la tenga), luego las asignaciones
-- directas y al final la opcion:
-- DELETE FROM TARIFICADOR.AUGE_ROLMENU WHERE MENU_ID = 206;
-- DELETE FROM TARIFICADOR.AUGE_USUAMENU WHERE MENU_ID = 206;
-- DELETE FROM TARIFICADOR.AUGE_MENU WHERE MENU_ID = 206;
-- COMMIT;
