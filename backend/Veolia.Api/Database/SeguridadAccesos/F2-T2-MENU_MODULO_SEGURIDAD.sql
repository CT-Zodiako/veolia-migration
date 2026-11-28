-- ============================================================
-- F2 CONTRASENAS SEGURAS: OPCION DE MENU "MODULO DE SEGURIDAD"
-- docs/requerimientos-seguridad-accesos.md §4 (RF-F2-1)
-- odd/tasks/seguridad.md T2 (S2); esquema explicito (L20, L35)
--
-- Crea la opcion MENU_ID 205 "Módulo de Seguridad" bajo el nodo
-- 200 "Configuración" del sistema 1 (VEO-Regulator), ruta
-- /seguridad, y la asigna a los administradores actuales.
--
-- Eleccion del id: el volcado de AUGE_MENU (doc migracion/modules/
-- auth/AUGE_MENU_202604272009.md) muestra que el nodo 200 solo tiene
-- los hijos 201, 202, 203 y 204 y que 205 no existe en ningun
-- sistema. El frontend lo mapea en sidebar-menu.service.ts
-- (menuId 205 -> /seguridad).
--
-- Administrador = usuario con la opcion 204 "Usuarios" del sistema 1
-- activa en AUGE_USUAMENU (Shared/Auth/UserAdminAuthorization.cs).
-- El menu solo muestra la opcion: la API valida en el servidor que
-- quien consulta o guarda la politica es administrador, aunque
-- alguien reciba la opcion 205 sin la 204.
--
-- Idempotente:
--   * Si MENU_ID 205 ya existe con este nombre, sistema y padre no
--     se modifica; si existe con otro contenido el script falla sin
--     cambiar nada (id ocupado: elegir otro y ajustar el frontend).
--   * La asignacion usa MERGE solo con WHEN NOT MATCHED: agrega la
--     fila que falta a quienes hoy son administradores y nunca
--     modifica una fila existente. Una asignacion de la 205 que se
--     desactivo a proposito (USME_ESTADO = 0) sigue desactivada al
--     volver a ejecutar el script.
--
-- Requiere la secuencia SAUGE_USUAMENU (la misma que usa la API al
-- asignar menus). El menu 205 y sus asignaciones quedan en el esquema
-- de la aplicacion TARIFICADOR (no en VEOLIA_SEG).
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
    v_total   NUMBER;
    v_propio  NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_total
    FROM TARIFICADOR.AUGE_MENU
    WHERE MENU_ID = 205;

    SELECT COUNT(*) INTO v_propio
    FROM TARIFICADOR.AUGE_MENU
    WHERE MENU_ID = 205
      AND MENU_NOMBRE = 'Módulo de Seguridad'
      AND MENU_PADRE = 200
      AND MENU_SISTEMA = 1;

    IF v_total = 0 THEN
        INSERT INTO TARIFICADOR.AUGE_MENU (MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA)
        VALUES (205, 'Módulo de Seguridad', 200, '/seguridad', 1, 1);
        DBMS_OUTPUT.PUT_LINE('Opcion de menu 205 "Módulo de Seguridad" creada.');
    ELSIF v_propio = 1 THEN
        DBMS_OUTPUT.PUT_LINE('Opcion de menu 205 ya existia; no se modifico.');
    ELSE
        RAISE_APPLICATION_ERROR(-20621,
            'MENU_ID 205 ya esta ocupado por otra opcion; no se creo el Módulo de Seguridad.');
    END IF;
END;
/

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

-- Verificacion 1: la opcion existe una sola vez, activa, bajo 200 del sistema 1
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID = 205;

-- Verificacion 2: debe devolver 0 filas (todo administrador activo
-- tiene una fila de la 205; las desactivadas a proposito se respetan)
SELECT um.SISU_ID
FROM TARIFICADOR.AUGE_USUAMENU um
WHERE um.MENU_ID = 204
  AND um.USME_ESTADO = 1
  AND NOT EXISTS (
      SELECT 1 FROM TARIFICADOR.AUGE_USUAMENU s
      WHERE s.SISU_ID = um.SISU_ID
        AND s.MENU_ID = 205
  );

-- Verificacion 3 (informativa): administradores con la 205
-- desactivada; el script no las reactiva.
SELECT s.SISU_ID
FROM TARIFICADOR.AUGE_USUAMENU s
WHERE s.MENU_ID = 205
  AND s.USME_ESTADO = 0;

-- Reversion (solo si se requiere deshacer el despliegue):
-- DELETE FROM TARIFICADOR.AUGE_USUAMENU WHERE MENU_ID = 205;
-- DELETE FROM TARIFICADOR.AUGE_MENU WHERE MENU_ID = 205;
-- COMMIT;
