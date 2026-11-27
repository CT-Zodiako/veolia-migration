-- ============================================================
-- F5 AUDITORIA Y FECHAS DE USUARIO: FECHAS EN AUGE_SISUSUARIO
-- docs/requerimientos-seguridad-accesos.md §7 (RF-F5-1..6, D10, D11)
-- odd/tasks/seguridad.md T4 (S4); esquema explicito (L20, L35)
--
-- Tres fechas opcionales en el usuario:
--   SISU_FECHA_CREACION      se registra al crear el usuario (RF-F5-2).
--   SISU_FECHA_MODIFICACION  ultimo cambio de datos, estado, contrasena,
--                            asignaciones o perfil (RF-F5-3).
--   SISU_FECHA_DESACTIVACION se registra al desactivar (RF-F5-4) o al
--                            crear un usuario inactivo, y se
--                            limpia al reactivar (RF-F5-5, D11: el
--                            historial queda en AUGE_AUDITORIA).
--
-- Las filas existentes quedan con las tres fechas en NULL: el sistema
-- actual nunca las registro y no se inventan (D10, regla de negocio).
-- La pantalla de usuarios muestra "No disponible" para un NULL. Son
-- opcionales y sin valor por omision: las consultas e inserciones
-- actuales sobre AUGE_SISUSUARIO siguen funcionando (RNF
-- compatibilidad).
--
-- Aplicar junto con F5-T4-AUDITORIA.sql y antes de desplegar la API de
-- T4: el alta y la edicion de usuarios escriben estas columnas y la
-- auditoria en la misma transaccion; sin ellas fallan sin cambiar nada.
--
-- Las columnas quedan en la tabla de la aplicacion
-- TARIFICADOR.AUGE_SISUSUARIO (no en VEOLIA_SEG).
--
-- Idempotente: cada columna solo se agrega si no existe.
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o DBeaver,
-- ver README.md). No depende de CURRENT_SCHEMA: la tabla
-- va calificada con TARIFICADOR.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte. Respaldar AUGE_SISUSUARIO antes (RT-1).
-- ============================================================

SET SERVEROUTPUT ON
-- DDL_LOCK_TIMEOUT: el ALTER TABLE sobre AUGE_SISUSUARIO espera hasta
-- 30 s a que terminen las transacciones en curso en vez de fallar de
-- inmediato (ORA-00054). Ejecutar fuera del horario laboral.
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK
ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;

DECLARE
    PROCEDURE agregar(p_columna VARCHAR2, p_comentario VARCHAR2) IS
        v_existe NUMBER;
    BEGIN
        SELECT COUNT(*) INTO v_existe
        FROM ALL_TAB_COLUMNS
        WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO' AND COLUMN_NAME = p_columna;

        IF v_existe = 0 THEN
            EXECUTE IMMEDIATE 'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (' || p_columna || ' DATE)';
            EXECUTE IMMEDIATE 'COMMENT ON COLUMN TARIFICADOR.AUGE_SISUSUARIO.' || p_columna || ' IS ''' || p_comentario || '''';
            DBMS_OUTPUT.PUT_LINE('Columna ' || p_columna || ' agregada.');
        ELSE
            DBMS_OUTPUT.PUT_LINE('Columna ' || p_columna || ' ya existia; no se modifico.');
        END IF;
    END;
BEGIN
    agregar('SISU_FECHA_CREACION', 'F5 RF-F5-2: fecha de creacion. NULL en usuarios anteriores a F5 (D10: No disponible).');
    agregar('SISU_FECHA_MODIFICACION', 'F5 RF-F5-3: fecha del ultimo cambio de datos, estado, contrasena, asignaciones o perfil.');
    agregar('SISU_FECHA_DESACTIVACION', 'F5 RF-F5-4/5: fecha de desactivacion; se limpia al reactivar (D11).');
END;
/

-- Verificacion: las tres columnas, de tipo DATE y opcionales.
SELECT COLUMN_NAME, DATA_TYPE, NULLABLE
FROM ALL_TAB_COLUMNS
WHERE OWNER = 'TARIFICADOR' AND TABLE_NAME = 'AUGE_SISUSUARIO'
  AND COLUMN_NAME IN ('SISU_FECHA_CREACION', 'SISU_FECHA_MODIFICACION', 'SISU_FECHA_DESACTIVACION')
ORDER BY COLUMN_NAME;

-- Reversion (solo si se requiere deshacer el despliegue; se pierden las
-- fechas registradas desde F5):
-- ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO DROP (SISU_FECHA_CREACION, SISU_FECHA_MODIFICACION, SISU_FECHA_DESACTIVACION);
