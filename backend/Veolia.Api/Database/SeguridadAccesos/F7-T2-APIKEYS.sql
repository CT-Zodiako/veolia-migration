-- ============================================================
-- F7 LLAVES DE API DE APItarifasOCI (tabla compartida)
-- odd/tasks/apikeys.md T2 (S2, S4, S8, S9); esquema VEOLIA_SEG como
-- F2, F3, F4 y F5 (odd/tasks/seguridad.md T5 L20, T7 L35)
--
-- El superadministrador de Veolia emite, lista y revoca las llaves que
-- los clientes envian a APItarifasOCI en el encabezado X-Api-Key.
-- Formato de la llave (sin cambios respecto de APItarifasOCI): 'ato_'
-- seguido del base64url sin relleno de 32 bytes aleatorios. Veolia
-- muestra la llave una sola vez al emitirla: la llave nunca se guarda,
-- solo su hash SHA-256. APItarifasOCI lee esta tabla (con cache de
-- ~1 minuto) ademas de sus llaves configuradas en ApiKeys:Clientes, asi
-- que emitir o revocar no exige reiniciar ni editar archivos (S2).
--
-- AUGE_APIKEY, una fila por llave emitida:
--   APIK_ID                 clave primaria (secuencia SAUGE_APIKEY).
--   APIK_CLIENTE            a quien se entrego la llave (obligatorio).
--   APIK_DESCRIPCION        uso o nota opcional.
--   APIK_PREFIJO            primeros 12 caracteres de la llave (por
--                           ejemplo ato_AbC1d2E3): permite reconocerla
--                           en pantalla sin revelarla.
--   APIK_HASH               SHA-256 de la llave (bytes UTF-8) en
--                           hexadecimal MAYUSCULAS, 64 caracteres, unico
--                           (UK_APIK_HASH). APItarifasOCI calcula el
--                           SHA-256 de la llave recibida y lo compara en
--                           tiempo constante.
--   APIK_FECHACREACION      fecha-hora de emision (SYSTIMESTAMP).
--   APIK_CREADOPOR          SISU_ID del superadministrador que la emitio.
--   APIK_VENCE              vencimiento opcional (S3): NULL = sin
--                           vencimiento. Veolia guarda el ultimo segundo
--                           del dia elegido, calculado por la base:
--                           TRUNC(:venceDia) + 1 - 1/86400, y solo si es
--                           posterior a CAST(SYSTIMESTAMP AS TIMESTAMP)
--                           (reloj de la base, nunca el de la API ni el
--                           del navegador).
--   APIK_REVOCADA           0 = vigente, 1 = revocada. Una llave siempre
--                           se puede revocar; CK_APIK_REVOCACION exige
--                           APIK_FECHAREVOCACION cuando vale 1.
--   APIK_FECHAREVOCACION    fecha-hora de la revocacion.
--   APIK_REVOCADAPOR        SISU_ID del superadministrador que la revoco.
--   APIK_MOTIVOREVOCACION   motivo opcional de la revocacion.
--   APIK_ULTIMOUSO          ultimo uso (S8): lo actualiza APItarifasOCI,
--                           como maximo una vez cada pocos minutos por
--                           llave; NULL = nunca usada.
--
-- Una llave es valida cuando
--   APIK_REVOCADA = 0 AND (APIK_VENCE IS NULL OR APIK_VENCE > CAST(SYSTIMESTAMP AS TIMESTAMP))
-- (regla de APItarifasOCI). Se compara con el reloj del servidor de la
-- base sin conversion de zona horaria de la sesion: APIK_VENCE es
-- TIMESTAMP sin zona y SYSTIMESTAMP la tiene, por eso el CAST. La
-- pantalla de Veolia muestra el mismo estado, calculado en SQL con la
-- misma expresion: REVOCADA, VENCIDA o ACTIVA, en ese orden de prioridad.
--
-- Las llaves no se borran: se revocan y la fila queda como historial.
-- La emision y la revocacion quedan ademas en AUGE_AUDITORIA (F5) con los
-- tipos APIKEY_EMITIR y APIKEY_REVOCAR, sin la llave ni su hash; AUDI_TIPO
-- no tiene CHECK, asi que no hace falta modificar esa tabla.
--
-- Sin clave foranea hacia TARIFICADOR.AUGE_SISUSUARIO (APIK_CREADOPOR,
-- APIK_REVOCADAPOR), igual que AUDI_SISU_ACTOR, LOAC_SISU_ID y
-- POCL_SISU_MOD en las demas tablas de VEOLIA_SEG: una clave entre
-- esquemas exigiria GRANT REFERENCES sobre la tabla del login a
-- VEOLIA_SEG y bloquearia esa tabla al crearla. La API toma el SISU_ID del
-- token del superadministrador y los usuarios no se borran.
--
-- Esquemas y permisos:
--   * Tabla y secuencia en VEOLIA_SEG (requiere F0-T5-ESQUEMA_VEOLIA_SEG.sql
--     aplicado antes), en su tablespace por defecto (USERS): sin clausula
--     de tablespace.
--   * TARIFICADOR (la API de Veolia) recibe SELECT e INSERT sobre la tabla,
--     UPDATE solo de las cuatro columnas de la revocacion (APIK_REVOCADA,
--     APIK_FECHAREVOCACION, APIK_REVOCADAPOR, APIK_MOTIVOREVOCACION; no
--     puede cambiar hash, prefijo, cliente ni vencimiento; tampoco el
--     ultimo uso, salvo que APItarifasOCI se conecte como TARIFICADOR, ver
--     abajo) y SELECT sobre la secuencia, mas sinonimos privados con los mismos
--     nombres: la API los usa sin esquema con CURRENT_SCHEMA = TARIFICADOR.
--     Sin DELETE: las llaves nunca se borran, se revocan con UPDATE.
--   * El usuario Oracle de APItarifasOCI (S4, misma base) recibe SELECT
--     sobre la tabla y UPDATE solo de la columna APIK_ULTIMOUSO (S8); nada
--     mas (ni INSERT, ni DELETE, ni la secuencia). Usa el nombre calificado
--     VEOLIA_SEG.AUGE_APIKEY (este script no le crea sinonimo).
--     El bloque final tiene la constante c_usuario_apitarifas con el
--     marcador <USUARIO_APITARIFAS>. REEMPLAZAR el marcador por el nombre
--     del usuario (sin los < >) antes de ejecutar; si se deja el marcador
--     el script no otorga esos permisos y lo avisa con DBMS_OUTPUT
--     ("PENDIENTE"), y se puede volver a ejecutar despues con el nombre.
--     Si el usuario no existe falla con ORA-20902 despues de crear lo
--     demas, sin otorgarle nada.
--   * Si APItarifasOCI usa TARIFICADOR, el mismo usuario Oracle que Veolia
--     (la instalacion actual, odd/tasks/apikeys.md L16): reemplazar el
--     marcador por TARIFICADOR. El bloque solo otorga
--     GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR
--     porque el SELECT ya se le otorgo arriba (no se repite). TARIFICADOR
--     queda entonces con UPDATE de 5 columnas (las 4 de la revocacion y
--     APIK_ULTIMOUSO): ver las verificaciones 4b y 6.
--     Si usa otro usuario: SELECT y UPDATE (APIK_ULTIMOUSO) a ese usuario.
--   * Si TARIFICADOR ya tiene un objeto (no sinonimo) llamado AUGE_APIKEY o
--     SAUGE_APIKEY el script falla sin cambiar nada (ORA-20901).
--
-- No modifica datos existentes: solo crea objetos nuevos, vacios.
-- Mientras la tabla no exista la API de Veolia responde 503 en la
-- pantalla de llaves y APItarifasOCI sigue solo con sus llaves
-- configuradas: aplicar este script antes de desplegar T3 y T5.
--
-- Idempotente: cada objeto solo se crea si no existe; los GRANT y los
-- CREATE OR REPLACE SYNONYM se pueden repetir. Puede ejecutarse varias
-- veces.
--
-- Ejecutar conectado como TARIFICADOR_ADMIN, el usuario
-- administrador con rol DBA (SQL Developer Run Script F5 o, en
-- DBeaver, dbeaver/F7-T2-APIKEYS.dbeaver.sql, ver README.md).
-- No depende de CURRENT_SCHEMA: todos los nombres van calificados.
-- Script versionado: su aplicacion en cada base de datos es una
-- decision humana aparte.
-- ============================================================

SET SERVEROUTPUT ON
WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK

DECLARE
    v_existe NUMBER;
BEGIN
    SELECT COUNT(*) INTO v_existe FROM ALL_USERS WHERE USERNAME = 'VEOLIA_SEG';
    IF v_existe = 0 THEN
        RAISE_APPLICATION_ERROR(-20900,
            'No existe el esquema VEOLIA_SEG: ejecute primero F0-T5-ESQUEMA_VEOLIA_SEG.sql.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR'
      AND OBJECT_NAME IN ('AUGE_APIKEY', 'SAUGE_APIKEY') AND OBJECT_TYPE <> 'SYNONYM';
    IF v_existe > 0 THEN
        RAISE_APPLICATION_ERROR(-20901,
            'TARIFICADOR.AUGE_APIKEY o TARIFICADOR.SAUGE_APIKEY ya existe como tabla u otro objeto; no se pueden crear los sinonimos. No se cambio nada.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_APIKEY';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE 'CREATE SEQUENCE VEOLIA_SEG.SAUGE_APIKEY START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE';
        DBMS_OUTPUT.PUT_LINE('Secuencia VEOLIA_SEG.SAUGE_APIKEY creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Secuencia VEOLIA_SEG.SAUGE_APIKEY ya existia; no se modifico.');
    END IF;

    SELECT COUNT(*) INTO v_existe
    FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY';
    IF v_existe = 0 THEN
        EXECUTE IMMEDIATE '
            CREATE TABLE VEOLIA_SEG.AUGE_APIKEY (
                APIK_ID                  NUMBER          NOT NULL,
                APIK_CLIENTE             VARCHAR2(100)   NOT NULL,
                APIK_DESCRIPCION         VARCHAR2(400),
                APIK_PREFIJO             VARCHAR2(16)    NOT NULL,
                APIK_HASH                CHAR(64)        NOT NULL,
                APIK_FECHACREACION       TIMESTAMP       DEFAULT SYSTIMESTAMP NOT NULL,
                APIK_CREADOPOR           NUMBER,
                APIK_VENCE               TIMESTAMP,
                APIK_REVOCADA            NUMBER(1,0)     DEFAULT 0 NOT NULL,
                APIK_FECHAREVOCACION     TIMESTAMP,
                APIK_REVOCADAPOR         NUMBER,
                APIK_MOTIVOREVOCACION    VARCHAR2(400),
                APIK_ULTIMOUSO           TIMESTAMP,
                CONSTRAINT PK_AUGE_APIKEY PRIMARY KEY (APIK_ID),
                CONSTRAINT UK_APIK_HASH UNIQUE (APIK_HASH),
                CONSTRAINT CK_APIK_REVOCADA CHECK (APIK_REVOCADA IN (0, 1)),
                CONSTRAINT CK_APIK_REVOCACION CHECK (APIK_REVOCADA = 0 OR APIK_FECHAREVOCACION IS NOT NULL)
            )';

        EXECUTE IMMEDIATE q'[COMMENT ON TABLE VEOLIA_SEG.AUGE_APIKEY IS
            'F7 Llaves de API de APItarifasOCI: solo el SHA-256 de cada llave, nunca la llave. Compartida con APItarifasOCI.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_PREFIJO IS
            'Primeros 12 caracteres de la llave (ato_ y 8 mas), para reconocerla sin revelarla.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_HASH IS
            'SHA-256 de la llave (UTF-8) en hexadecimal mayusculas. La llave nunca se guarda.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_VENCE IS
            'Vencimiento opcional (ultimo segundo del dia elegido); NULL = sin vencimiento. Valida si APIK_VENCE > CAST(SYSTIMESTAMP AS TIMESTAMP).']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_REVOCADA IS
            '0 = vigente, 1 = revocada (no vuelve a dar acceso). Las llaves no se borran.']';
        EXECUTE IMMEDIATE q'[COMMENT ON COLUMN VEOLIA_SEG.AUGE_APIKEY.APIK_ULTIMOUSO IS
            'Ultimo uso, escrito por APItarifasOCI como maximo cada pocos minutos por llave; NULL = nunca usada.']';

        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_APIKEY creada.');
    ELSE
        DBMS_OUTPUT.PUT_LINE('Tabla VEOLIA_SEG.AUGE_APIKEY ya existia; no se modifico.');
    END IF;
END;
/

-- Permisos minimos de la API de Veolia (UPDATE solo de las columnas de
-- la revocacion, sin DELETE, ver encabezado) y
-- SELECT de la secuencia para NEXTVAL; sinonimos privados con los
-- mismos nombres en TARIFICADOR.
GRANT SELECT, INSERT ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR;
GRANT UPDATE (APIK_REVOCADA, APIK_FECHAREVOCACION, APIK_REVOCADAPOR, APIK_MOTIVOREVOCACION) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR;
GRANT SELECT ON VEOLIA_SEG.SAUGE_APIKEY TO TARIFICADOR;

CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_APIKEY FOR VEOLIA_SEG.AUGE_APIKEY;
CREATE OR REPLACE SYNONYM TARIFICADOR.SAUGE_APIKEY FOR VEOLIA_SEG.SAUGE_APIKEY;

-- Permisos de APItarifasOCI (S4, S8): SELECT de la tabla y UPDATE solo de
-- APIK_ULTIMOUSO.
-- >>> REEMPLAZAR <USUARIO_APITARIFAS> en la constante de abajo por el
-- >>> usuario Oracle de APItarifasOCI (sin los < >). Con el marcador el
-- >>> bloque no otorga nada y muestra "PENDIENTE".
-- >>> Si APItarifasOCI usa TARIFICADOR (instalacion actual): poner
-- >>> TARIFICADOR; el bloque solo otorga UPDATE (APIK_ULTIMOUSO), el
-- >>> SELECT ya lo tiene. Con otro usuario: SELECT y UPDATE (APIK_ULTIMOUSO).
DECLARE
    c_usuario_apitarifas CONSTANT VARCHAR2(128) := '<USUARIO_APITARIFAS>';
    v_usuario VARCHAR2(130);
    v_existe NUMBER;
BEGIN
    IF c_usuario_apitarifas LIKE '<%' THEN
        DBMS_OUTPUT.PUT_LINE('PENDIENTE: permisos de APItarifasOCI no otorgados. Reemplace <USUARIO_APITARIFAS> y vuelva a ejecutar el script.');
    ELSE
        SELECT COUNT(*) INTO v_existe FROM ALL_USERS WHERE USERNAME = UPPER(c_usuario_apitarifas);
        IF v_existe = 0 THEN
            RAISE_APPLICATION_ERROR(-20902,
                'No existe el usuario de APItarifasOCI indicado en c_usuario_apitarifas; no se le otorgo nada. La tabla, la secuencia, los permisos de TARIFICADOR y los sinonimos ya quedaron creados.');
        END IF;

        v_usuario := DBMS_ASSERT.ENQUOTE_NAME(UPPER(c_usuario_apitarifas), FALSE);
        -- TARIFICADOR ya tiene SELECT (GRANT SELECT, INSERT de arriba): no se repite.
        IF UPPER(c_usuario_apitarifas) <> 'TARIFICADOR' THEN
            EXECUTE IMMEDIATE 'GRANT SELECT ON VEOLIA_SEG.AUGE_APIKEY TO ' || v_usuario;
        END IF;
        EXECUTE IMMEDIATE 'GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO ' || v_usuario;
        IF UPPER(c_usuario_apitarifas) = 'TARIFICADOR' THEN
            DBMS_OUTPUT.PUT_LINE('APItarifasOCI usa TARIFICADOR: SELECT ya otorgado; otorgado UPDATE (APIK_ULTIMOUSO).');
        ELSE
            DBMS_OUTPUT.PUT_LINE('Permisos de APItarifasOCI otorgados a ' || v_usuario || ': SELECT y UPDATE (APIK_ULTIMOUSO).');
        END IF;
    END IF;
END;
/

-- Verificacion 1: la tabla, sus indices (los de PK_AUGE_APIKEY y
-- UK_APIK_HASH) y la secuencia, todos en VEOLIA_SEG.
SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY';
SELECT OWNER, TABLE_NAME, INDEX_NAME FROM ALL_INDEXES WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY' ORDER BY INDEX_NAME;
SELECT SEQUENCE_OWNER, SEQUENCE_NAME, CACHE_SIZE FROM ALL_SEQUENCES WHERE SEQUENCE_OWNER = 'VEOLIA_SEG' AND SEQUENCE_NAME = 'SAUGE_APIKEY';

-- Verificacion 2: 4 filas, todas ENABLED: CK_APIK_REVOCACION,
-- CK_APIK_REVOCADA, PK_AUGE_APIKEY y UK_APIK_HASH.
SELECT CONSTRAINT_NAME, CONSTRAINT_TYPE, STATUS
FROM ALL_CONSTRAINTS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY' AND GENERATED = 'USER NAME'
ORDER BY CONSTRAINT_NAME;

-- Verificacion 3: permisos de TARIFICADOR; la tabla exactamente INSERT
-- y SELECT, la secuencia exactamente SELECT (el UPDATE es por columna,
-- verificacion 4b).
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME IN ('AUGE_APIKEY', 'SAUGE_APIKEY')
ORDER BY TABLE_NAME, PRIVILEGE;

-- Verificacion 4: debe devolver 0 filas (ningun permiso de mas para
-- TARIFICADOR, por ejemplo UPDATE de toda la tabla, DELETE o ALTER).
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY'
  AND PRIVILEGE NOT IN ('INSERT', 'SELECT')
UNION ALL
SELECT TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'SAUGE_APIKEY'
  AND PRIVILEGE <> 'SELECT';

-- Verificacion 4b: permisos por columna de TARIFICADOR. La primera
-- consulta devuelve 4 filas, UPDATE de APIK_FECHAREVOCACION,
-- APIK_MOTIVOREVOCACION, APIK_REVOCADA y APIK_REVOCADAPOR; 5 filas si
-- APItarifasOCI usa TARIFICADOR (ademas UPDATE de APIK_ULTIMOUSO, la
-- instalacion actual). Si APItarifasOCI usa otro usuario y aparece
-- APIK_ULTIMOUSO, detenerse y enviar el resultado. La segunda debe
-- devolver 0 filas (ninguna otra columna ni otro permiso; acepta
-- APIK_ULTIMOUSO por el caso de TARIFICADOR).
SELECT COLUMN_NAME, PRIVILEGE
FROM DBA_COL_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY'
ORDER BY COLUMN_NAME, PRIVILEGE;
SELECT COLUMN_NAME, PRIVILEGE
FROM DBA_COL_PRIVS WHERE GRANTEE = 'TARIFICADOR' AND OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY'
  AND (PRIVILEGE <> 'UPDATE' OR COLUMN_NAME NOT IN ('APIK_REVOCADA', 'APIK_FECHAREVOCACION', 'APIK_REVOCADAPOR', 'APIK_MOTIVOREVOCACION', 'APIK_ULTIMOUSO'));

-- Verificacion 5: dos filas, los sinonimos apuntan a VEOLIA_SEG.
SELECT OWNER, SYNONYM_NAME, TABLE_OWNER, TABLE_NAME
FROM ALL_SYNONYMS WHERE OWNER = 'TARIFICADOR' AND SYNONYM_NAME IN ('AUGE_APIKEY', 'SAUGE_APIKEY')
ORDER BY SYNONYM_NAME;

-- Verificacion 6 (APItarifasOCI con un usuario distinto de TARIFICADOR):
-- con el usuario ya reemplazado, la primera consulta devuelve una fila
-- (ese usuario, SELECT) y la segunda una fila (ese usuario,
-- APIK_ULTIMOUSO, UPDATE). Con el marcador ambas devuelven 0 filas.
-- Ambas devuelven 0 filas si APItarifasOCI usa TARIFICADOR (instalacion
-- actual): sus permisos se ven en las verificaciones 3 y 4b. Cualquier
-- otro permiso: detenerse y enviar el resultado.
SELECT GRANTEE, TABLE_NAME, PRIVILEGE
FROM DBA_TAB_PRIVS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY' AND GRANTEE <> 'TARIFICADOR'
ORDER BY GRANTEE, PRIVILEGE;
SELECT GRANTEE, TABLE_NAME, COLUMN_NAME, PRIVILEGE
FROM DBA_COL_PRIVS WHERE OWNER = 'VEOLIA_SEG' AND TABLE_NAME = 'AUGE_APIKEY' AND GRANTEE <> 'TARIFICADOR'
ORDER BY GRANTEE, COLUMN_NAME, PRIVILEGE;

-- Verificacion 7: tabla vacia (0) en el despliegue; el script no carga
-- ni cambia datos.
SELECT COUNT(*) AS LLAVES FROM VEOLIA_SEG.AUGE_APIKEY;

-- Reversion (solo si se requiere deshacer el despliegue; borra las
-- llaves emitidas: APItarifasOCI vuelve a aceptar solo sus llaves
-- configuradas. Respaldar antes la tabla si tiene filas, RT-1. Quitar
-- primero los sinonimos: si quedaran apuntando a objetos borrados la
-- API recibiria ORA-00980 en vez de ORA-00942. Las dos REVOKE de
-- APItarifasOCI solo si se otorgaron a otro usuario; reemplazar el
-- marcador. Si APItarifasOCI usa TARIFICADOR, omitir las dos REVOKE de
-- <USUARIO_APITARIFAS>: REVOKE UPDATE ... FROM TARIFICADOR ya retira
-- tambien el UPDATE (APIK_ULTIMOUSO), y repetirla daria ORA-01927):
-- DROP SYNONYM TARIFICADOR.AUGE_APIKEY;
-- DROP SYNONYM TARIFICADOR.SAUGE_APIKEY;
-- REVOKE SELECT ON VEOLIA_SEG.AUGE_APIKEY FROM <USUARIO_APITARIFAS>;
-- REVOKE UPDATE ON VEOLIA_SEG.AUGE_APIKEY FROM <USUARIO_APITARIFAS>;
-- REVOKE SELECT, INSERT ON VEOLIA_SEG.AUGE_APIKEY FROM TARIFICADOR;
-- REVOKE UPDATE ON VEOLIA_SEG.AUGE_APIKEY FROM TARIFICADOR;
-- REVOKE SELECT ON VEOLIA_SEG.SAUGE_APIKEY FROM TARIFICADOR;
-- DROP TABLE VEOLIA_SEG.AUGE_APIKEY PURGE;
-- DROP SEQUENCE VEOLIA_SEG.SAUGE_APIKEY;
--
-- Retirar solo el UPDATE (APIK_ULTIMOUSO) de TARIFICADOR, sin deshacer el
-- despliegue (por ejemplo si APItarifasOCI pasa a otro usuario). Oracle
-- no revoca UPDATE por columna (con lista de columnas da ORA-01750):
-- REVOKE UPDATE ON la tabla retira el UPDATE de todas las columnas,
-- tambien las 4 de la revocacion, asi que se vuelven a otorgar enseguida.
-- Ejecutar las dos seguidas: entre una y otra Veolia no puede revocar
-- llaves (ORA-01031). Despues, la verificacion 4b debe mostrar 4 filas.
-- REVOKE UPDATE ON VEOLIA_SEG.AUGE_APIKEY FROM TARIFICADOR;
-- GRANT UPDATE (APIK_REVOCADA, APIK_FECHAREVOCACION, APIK_REVOCADAPOR, APIK_MOTIVOREVOCACION) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR;
