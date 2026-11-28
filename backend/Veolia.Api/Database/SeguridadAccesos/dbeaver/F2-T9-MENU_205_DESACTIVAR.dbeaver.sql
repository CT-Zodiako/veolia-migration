-- ejecutar cada sentencia por separado con Cmd/Ctrl+Enter; en el diálogo de :OLD elegir Ignore
-- ============================================================
-- Version DBeaver de ../F2-T9-MENU_205_DESACTIVAR.sql
-- odd/tasks/seguridad.md T9 (S2, S6), opcional
--
-- La primera linea es la regla comun de la carpeta dbeaver/. Este
-- script no tiene triggers, asi que ese dialogo no deberia aparecer.
--
-- Mismo efecto que el script principal, solo con sentencias simples
-- (sin comandos de SQL*Plus): pone MENU_ESTADO = 0 en la opcion 205
-- "Módulo de Seguridad" de TARIFICADOR.AUGE_MENU, que ya no se usa
-- (la pantalla paso a la seccion Superadministrador). No borra la
-- fila ni toca AUGE_USUAMENU.
-- Ejecutar conectado como TARIFICADOR_ADMIN, en este orden y de a una
-- sentencia. Cursor en la sentencia (o seleccionarla completa) y
-- Cmd/Ctrl+Enter. No usar Alt+X.
-- El UPDATE solo cambia una fila activa: se puede repetir.
-- Reversion, ver el script principal.
-- ============================================================

-- Comprobacion previa. Una fila 205, ruta /seguridad, padre 200,
-- sistema 1. Si devuelve otra opcion de menu, detenerse y enviar el
-- resultado (el UPDATE no la cambiaria).
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID = 205;

UPDATE TARIFICADOR.AUGE_MENU SET MENU_ESTADO = 0
WHERE MENU_ID = 205
  AND MENU_PATH = '/seguridad'
  AND MENU_PADRE = 200
  AND MENU_SISTEMA = 1
  AND MENU_ESTADO <> 0;

COMMIT;

-- Verificacion 1. La fila 205 con MENU_ESTADO = 0.
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID = 205;

-- Verificacion 2 (informativa). Asignaciones activas de la 205 que se
-- conservan sin cambios.
SELECT COUNT(*) AS ASIGNACIONES_205_ACTIVAS
FROM TARIFICADOR.AUGE_USUAMENU
WHERE MENU_ID = 205
  AND USME_ESTADO = 1;
