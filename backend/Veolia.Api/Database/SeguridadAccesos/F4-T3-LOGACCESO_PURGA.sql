-- ============================================================
-- F4 LOGS DE ACCESO: DEPURACION POR RETENCION (12 MESES, D9)
-- docs/requerimientos-seguridad-accesos.md §6 RNF "Retencion"
-- odd/tasks/seguridad.md T3 (S3); esquema TARIFICADOR en T6 (L24)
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
-- La tabla vive en el esquema de la aplicacion TARIFICADOR; su
-- propietario puede borrar los registros vencidos (el trigger solo
-- deja pasar los de 12 meses o mas).
--
-- Ejecutar conectado como TARIFICADOR (SQL Developer Run Script F5 o
-- DBeaver, ver README.md). No depende de CURRENT_SCHEMA: la tabla
-- va calificada con TARIFICADOR.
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
        DELETE FROM TARIFICADOR.AUGE_LOGACCESO
        WHERE LOAC_FECHA < v_corte
          AND ROWNUM <= c_lote;

        EXIT WHEN SQL%ROWCOUNT = 0;
        v_total := v_total + SQL%ROWCOUNT;
        COMMIT;
    END LOOP;

    COMMIT;
    DBMS_OUTPUT.PUT_LINE('Registros depurados de TARIFICADOR.AUGE_LOGACCESO (anteriores a '
        || TO_CHAR(v_corte, 'YYYY-MM-DD HH24:MI:SS') || '): ' || v_total);
END;
/

-- Verificacion: no deben quedar registros con 12 meses o mas.
SELECT COUNT(*) AS VENCIDOS
FROM TARIFICADOR.AUGE_LOGACCESO
WHERE LOAC_FECHA < ADD_MONTHS(SYSTIMESTAMP, -12);

-- Job opcional (NO se crea con este script): depuracion mensual, el
-- dia 1 a las 02:00. Crearlo solo con aprobacion del DBA/cliente,
-- conectado como TARIFICADOR (el job queda en el esquema TARIFICADOR
-- y requiere el privilegio CREATE JOB).
-- BEGIN
--     DBMS_SCHEDULER.CREATE_JOB(
--         job_name        => 'JOB_PURGA_LOGACCESO',
--         job_type        => 'PLSQL_BLOCK',
--         job_action      => q'[BEGIN
--                                 LOOP
--                                     DELETE FROM TARIFICADOR.AUGE_LOGACCESO
--                                     WHERE LOAC_FECHA < ADD_MONTHS(SYSTIMESTAMP, -12)
--                                       AND ROWNUM <= 10000;
--                                     EXIT WHEN SQL%ROWCOUNT = 0;
--                                     COMMIT;
--                                 END LOOP;
--                                 COMMIT;
--                             END;]',
--         repeat_interval => 'FREQ=MONTHLY;BYMONTHDAY=1;BYHOUR=2;BYMINUTE=0',
--         enabled         => TRUE,
--         comments        => 'F4: depura TARIFICADOR.AUGE_LOGACCESO con 12 meses o mas (D9).');
-- END;
-- /
-- Para retirarlo: BEGIN DBMS_SCHEDULER.DROP_JOB('JOB_PURGA_LOGACCESO'); END;
