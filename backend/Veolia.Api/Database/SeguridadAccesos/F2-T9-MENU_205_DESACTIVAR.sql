-- ============================================================
-- F2 CONTRASENAS SEGURAS: DESACTIVAR LA OPCION DE MENU 205
-- "MODULO DE SEGURIDAD" (OPCIONAL)
-- odd/tasks/seguridad.md T9 (S2, S6); usuario: "lo de modulo de
-- seguridad paso a lo de superusuarios a ese menu"
--
-- El Módulo de Seguridad (ruta /seguridad) paso a la seccion
-- Superadministrador del menu lateral, que no sale de AUGE_MENU sino
-- del perfil superadministrador de la sesion. La API solo responde a
-- superadministradores activos y el frontend ya no muestra la opcion
-- 205 bajo "Configuración" aunque siga activa: este script es
-- opcional y solo deja la tabla de menus coherente (la opcion 205 no
-- aparece en el arbol de menus ni en la asignacion de menus o roles).
--
-- Solo cambia MENU_ESTADO de 1 a 0 en la fila 205 de
-- TARIFICADOR.AUGE_MENU. No borra la fila ni toca AUGE_USUAMENU: las
-- asignaciones de la 205 se conservan (un menu inactivo no se
-- muestra) y la reversion es volver a poner MENU_ESTADO = 1.
--
-- La fila se identifica por id, ruta, padre y sistema (205,
-- '/seguridad', 200, 1), no por el nombre con tilde (su codificacion
-- en la base de pruebas aun no se confirmo, L44). Si el MENU_ID 205
-- fuera otra opcion, el UPDATE no cambia nada.
--
-- Idempotente: solo actualiza si la fila sigue activa
-- (MENU_ESTADO <> 0); volver a ejecutarlo no cambia nada.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o, en
-- DBeaver, la version dbeaver/F2-T9-MENU_205_DESACTIVAR.dbeaver.sql;
-- ver README.md), despues de F2-T2-MENU_MODULO_SEGURIDAD.sql y
-- despues de desplegar la API y el frontend de T9. No depende de
-- CURRENT_SCHEMA: la tabla va calificada con TARIFICADOR.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

-- Comprobacion previa: una fila 205, ruta /seguridad, padre 200,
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

-- Verificacion 1: la fila 205 con MENU_ESTADO = 0.
SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE, MENU_PATH, MENU_ESTADO, MENU_SISTEMA
FROM TARIFICADOR.AUGE_MENU
WHERE MENU_ID = 205;

-- Verificacion 2 (informativa): asignaciones activas de la 205 que se
-- conservan sin cambios (no se muestran mientras el menu este inactivo).
SELECT COUNT(*) AS ASIGNACIONES_205_ACTIVAS
FROM TARIFICADOR.AUGE_USUAMENU
WHERE MENU_ID = 205
  AND USME_ESTADO = 1;

-- Reversion (solo si se requiere deshacer el cambio):
-- UPDATE TARIFICADOR.AUGE_MENU SET MENU_ESTADO = 1 WHERE MENU_ID = 205 AND MENU_PATH = '/seguridad' AND MENU_PADRE = 200 AND MENU_SISTEMA = 1;
-- COMMIT;
