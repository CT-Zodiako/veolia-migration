-- ============================================================
-- F4 LOGS DE ACCESO: DEPURACION POR RETENCION (12 MESES, D9)
-- docs/requerimientos-seguridad-accesos.md §6 RNF "Retencion"
-- odd/tasks/seguridad.md T3 (S3); esquema VEOLIA_SEG en T5 (L20) y T7 (L35)
--
-- Proceso definido para depurar los registros de AUGE_LOGACCESO con
-- 12 meses o mas (D9, propuesta por defecto). NO se ejecuta solo: ni
-- la API ni el despliegue lo corren. Lo ejecuta un DBA, a mano o con
-- el job programado del final (que tambien hay que crear a mano).
--
-- Antes de depurar, si el cliente pide archivar en vez de borrar,
-- exportar los registros vencidos (por ejemplo con Data Pump o un
-- CREATE TABLE ... AS SELECT con el mismo filtro de fecha).
--
-- El trigger TRG_LOGACCESO_SOLO_INSERCION rechaza borrar registros de
-- menos de 12 meses: si D9 cambia, actualizar el trigger y el plazo
-- de este script juntos.
--
-- Borra por lotes de 10 000 filas con COMMIT por lote para no generar
-- un undo enorme ni bloquear los INSERT del login.
--
-- Esquemas (T5, T7): la tabla vive en VEOLIA_SEG.
-- TARIFICADOR no puede borrar registros (solo tiene INSERT y SELECT),
-- asi que la depuracion la hace el usuario administrador directamente
-- sobre VEOLIA_SEG.AUGE_LOGACCESO (requiere DELETE ANY TABLE en la
-- sesion; el rol DBA de TARIFICADOR_ADMIN lo incluye).
--
-- Ejecutar conectado como TARIFICADOR_ADMIN (SQL Developer Run Script
-- F5 o DBeaver, ver README.md). No depende de CURRENT_SCHEMA: la
-- tabla va calificada con VEOLIA_SEG.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    c_meses_retencion CONSTANT PLS_INTEGER := 12;
    c_lote            CONSTANT PLS_INTEGER := 10000;
    v_corte           TIMESTAMP := ADD_MONTHS(SYSTIMESTAMP, -c_meses_retencion);
    v_total           NUMBER := 0;
BEGIN
    LOOP
        DELETE FROM VEOLIA_SEG.AUGE_LOGACCESO
        WHERE LOAC_FECHA < v_corte
          AND ROWNUM <= c_lote;

        EXIT WHEN SQL%ROWCOUNT = 0;
        v_total := v_total + SQL%ROWCOUNT;
        COMMIT;
    END LOOP;

    COMMIT;
    DBMS_OUTPUT.PUT_LINE('Registros depurados de VEOLIA_SEG.AUGE_LOGACCESO (anteriores a '
        || TO_CHAR(v_corte, 'YYYY-MM-DD HH24:MI:SS') || '): ' || v_total);
END;
/

-- Verificacion: no deben quedar registros con 12 meses o mas.
SELECT COUNT(*) AS VENCIDOS
FROM VEOLIA_SEG.AUGE_LOGACCESO
WHERE LOAC_FECHA < ADD_MONTHS(SYSTIMESTAMP, -12);

-- Job opcional (NO se crea con este script): depuracion mensual, el
-- dia 1 a las 02:00. Crearlo solo con aprobacion del DBA/cliente,
-- conectado como TARIFICADOR_ADMIN (el job queda en el esquema
-- TARIFICADOR_ADMIN, requiere CREATE JOB y borra en VEOLIA_SEG; nunca
-- en TARIFICADOR, que no tiene DELETE).
-- BEGIN
--     DBMS_SCHEDULER.CREATE_JOB(
--         job_name        => 'JOB_PURGA_LOGACCESO',
--         job_type        => 'PLSQL_BLOCK',
--         job_action      => q'[BEGIN
--                                 LOOP
--                                     DELETE FROM VEOLIA_SEG.AUGE_LOGACCESO
--                                     WHERE LOAC_FECHA < ADD_MONTHS(SYSTIMESTAMP, -12)
--                                       AND ROWNUM <= 10000;
--                                     EXIT WHEN SQL%ROWCOUNT = 0;
--                                     COMMIT;
--                                 END LOOP;
--                                 COMMIT;
--                             END;]',
--         repeat_interval => 'FREQ=MONTHLY;BYMONTHDAY=1;BYHOUR=2;BYMINUTE=0',
--         enabled         => TRUE,
--         comments        => 'F4: depura VEOLIA_SEG.AUGE_LOGACCESO con 12 meses o mas (D9).');
-- END;
-- /
-- Para retirarlo: BEGIN DBMS_SCHEDULER.DROP_JOB('JOB_PURGA_LOGACCESO'); END;
