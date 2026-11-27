-- ============================================================
-- F6 PERFIL SUPERADMIN: CARGA DEL PRIMER SUPERADMINISTRADOR
-- docs/requerimientos-seguridad-accesos.md §8 (RF-F6-2)
-- odd/tasks/seguridad.md T1 (S1); esquema explicito (L20, L35)
--
-- Requiere F6-T1-SISU_SUPERADMIN.sql aplicado antes.
--
-- Uso (SQL Developer Run Script F5, SQL*Plus o SQLcl), sin datos de
-- personas en el script:
--   DEFINE SUPERADMIN_SISU_ID = <SISU_ID del usuario>
--   @F6-T1-SEED_SUPERADMIN.sql
-- Si la variable no esta definida, la herramienta la solicita.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer; ver README.md antes de
-- usarlo en DBeaver). No depende de CURRENT_SCHEMA: la tabla
-- va calificada como TARIFICADOR.AUGE_SISUSUARIO (el indicador queda
-- en el esquema de la aplicacion, no en VEOLIA_SEG). Si falla con
-- ORA-00904 SISU_SUPERADMIN falta aplicar F6-T1-SISU_SUPERADMIN.sql.
--
-- Reglas:
--   * El usuario debe existir y estar activo (SISU_ESTADO = 1).
--   * Solo carga el PRIMER superadministrador: si ya existe alguno,
--     el script falla sin cambiar nada; los siguientes se otorgan
--     desde la pantalla exclusiva del superadministrador (RF-F6-3).
--   * Al terminar existe exactamente un superadministrador.
--
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET VERIFY OFF
SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_sisu_id      NUMBER := &&SUPERADMIN_SISU_ID;
    v_activos      NUMBER;
    v_existentes   NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existentes
    FROM TARIFICADOR.AUGE_SISUSUARIO
    WHERE SISU_SUPERADMIN = 1;

    IF v_existentes > 0 THEN
        RAISE_APPLICATION_ERROR(-20601,
            'Ya existe al menos un superadministrador; los siguientes se otorgan desde la pantalla exclusiva.');
    END IF;

    SELECT COUNT(*) INTO v_activos
    FROM TARIFICADOR.AUGE_SISUSUARIO
    WHERE SISU_ID = v_sisu_id
      AND SISU_ESTADO = 1;

    IF v_activos <> 1 THEN
        RAISE_APPLICATION_ERROR(-20602,
            'El SISU_ID ' || v_sisu_id || ' no existe o no esta activo; no se asigno ningun superadministrador.');
    END IF;

    UPDATE TARIFICADOR.AUGE_SISUSUARIO
    SET SISU_SUPERADMIN = 1
    WHERE SISU_ID = v_sisu_id
      AND SISU_ESTADO = 1;

    COMMIT;
    DBMS_OUTPUT.PUT_LINE('Superadministrador inicial asignado: SISU_ID ' || v_sisu_id);
END;
/

-- Verificacion: debe devolver exactamente una fila, la del usuario definido
SELECT SISU_ID, SISU_CORREO, SISU_ESTADO, SISU_SUPERADMIN
FROM TARIFICADOR.AUGE_SISUSUARIO
WHERE SISU_SUPERADMIN = 1;

UNDEFINE SUPERADMIN_SISU_ID
