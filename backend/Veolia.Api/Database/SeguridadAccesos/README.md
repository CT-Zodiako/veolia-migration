# Scripts de seguridad y accesos (rama `seguridad`)

Scripts versionados de F2 (contraseñas seguras), F4 (logs de acceso), F5 (auditoría y fechas de usuario) y F6 (superadministrador). Ver `odd/tasks/seguridad.md` (T5, L20).

- Se ejecutan con un **usuario administrador con los privilegios ANY** de la verificación 3 de F0 (por ejemplo **TARIFICADOR_ADMIN**), uno por uno y en el orden de abajo. Donde los scripts y este documento dicen "ADMIN" se refieren a ese usuario administrador.
- En SQL Developer: abrir cada archivo y usar **Run Script (F5)**. En DBeaver Community: ver la sección [DBeaver Community](#dbeaver-community).
- SQL Developer debe abrir los archivos como **UTF-8** (Tools > Preferences > Environment > Encoding = UTF-8, antes de abrirlos): el menú se crea con el nombre 'Módulo de Seguridad' y con otra codificación la tilde se guardaría mal.
- Se recomienda ejecutarlos fuera del horario laboral: `F6-T1-SISU_SUPERADMIN.sql` y `F5-T4-SISU_FECHAS.sql` modifican `TARIFICADOR.AUGE_SISUSUARIO`, la tabla del login. Fijan `DDL_LOCK_TIMEOUT = 30`, así que esperan hasta 30 segundos a que terminen las transacciones en curso; si no lo logran fallan con ORA-00054 sin cambiar nada y se pueden volver a ejecutar.
- Ningún script depende de `CURRENT_SCHEMA`: todos los nombres van calificados con su esquema.
- Las tablas nuevas `AUGE_POLITICACLAVE`, `AUGE_LOGACCESO` y `AUGE_AUDITORIA` (con sus secuencias `SAUGE_LOGACCESO` y `SAUGE_AUDITORIA`, índices y triggers de solo inserción) se crean en el esquema **VEOLIA_SEG**, una cuenta sin contraseña en la que nadie puede iniciar sesión, con cuota en el tablespace **USERS** (el tablespace por defecto de TARIFICADOR).
- TARIFICADOR las ve con los mismos nombres mediante sinónimos privados y solo recibe los permisos que necesita: `AUGE_POLITICACLAVE` SELECT, INSERT y UPDATE; `AUGE_LOGACCESO` y `AUGE_AUDITORIA` solo INSERT y SELECT (nunca UPDATE ni DELETE); secuencias SELECT. La aplicación no cambia.
- Las columnas nuevas de `TARIFICADOR.AUGE_SISUSUARIO` (`SISU_SUPERADMIN` y las fechas) y el menú 205 quedan en TARIFICADOR.
- Todos los scripts se pueden volver a ejecutar sin efectos duplicados. Cada uno termina con consultas de verificación y con su reversión **comentada** (no se ejecuta).

## Antes de empezar: respaldo

Ejecutar una vez, con el usuario administrador (por ejemplo TARIFICADOR_ADMIN), antes del primer script:

```sql
CREATE TABLE TARIFICADOR.BK_AUGE_SISUSUARIO_20261126 AS SELECT * FROM TARIFICADOR.AUGE_SISUSUARIO;
CREATE TABLE TARIFICADOR.BK_AUGE_MENU_20261126 AS SELECT * FROM TARIFICADOR.AUGE_MENU;
CREATE TABLE TARIFICADOR.BK_AUGE_USUAMENU_20261126 AS SELECT * FROM TARIFICADOR.AUGE_USUAMENU;
```

## Orden de ejecución

1. `F0-T5-ESQUEMA_VEOLIA_SEG.sql`: crea la cuenta VEOLIA_SEG. Revise sus verificaciones:
   - 1: una fila con `AUTHENTICATION_TYPE = NONE` (cuenta sin contraseña) y `DEFAULT_TABLESPACE = USERS`. Si `AUTHENTICATION_TYPE` es otro valor, deténgase y envíe el resultado.
   - 2: cuota en el tablespace `USERS` (`MAX_BYTES = -1`, ilimitada).
   - 3 (privilegios que le faltan al usuario administrador conectado): debe devolver 0 filas.
   - 4 (objetos de seguridad que ya existan): devuelve 0 filas solo en la primera ejecución. Si vuelve a ejecutar F0 después de otros scripts, es normal ver objetos de VEOLIA_SEG y sinónimos (`SYNONYM`) de TARIFICADOR. Deténgase solo si aparece un objeto del usuario conectado (por ejemplo TARIFICADOR_ADMIN) o un objeto de TARIFICADOR que no sea `SYNONYM`.

   Si la verificación 3 o la 4 muestran un problema, deténgase y envíe el resultado.
2. `F6-T1-SISU_SUPERADMIN.sql`: columna `SISU_SUPERADMIN` en `TARIFICADOR.AUGE_SISUSUARIO`.
3. `F2-T2-POLITICACLAVE.sql`: política de contraseñas en VEOLIA_SEG, permisos y sinónimo.
4. `F2-T2-MENU_MODULO_SEGURIDAD.sql`: menú 205 "Módulo de Seguridad" en TARIFICADOR.
5. `F4-T3-LOGACCESO.sql`: log de acceso en VEOLIA_SEG, permisos y sinónimos.
6. `F5-T4-SISU_FECHAS.sql`: fechas de usuario en `TARIFICADOR.AUGE_SISUSUARIO`.
7. `F5-T4-AUDITORIA.sql`: auditoría en VEOLIA_SEG, permisos y sinónimos.

Aplique los siete antes de desplegar la API de esta rama: sin los scripts de F5 los cambios de usuarios, asignaciones y política fallan sin aplicarse.

**Más adelante**, cuando se decida quién será el primer superadministrador: `F6-T1-SEED_SUPERADMIN.sql`. Pide el `SISU_ID` (variable `SUPERADMIN_SISU_ID`; SQL Developer la solicita si no se definió antes con `DEFINE SUPERADMIN_SISU_ID = <número>`). Solo funciona si todavía no hay ningún superadministrador.

**No ejecutar ahora**: `F4-T3-LOGACCESO_PURGA.sql`. Es la depuración manual de logs con 12 meses o más; no corresponde hasta que existan registros vencidos y el cliente lo apruebe.

## DBeaver Community

1. Abra el script con **File > Open File** y asócielo a la conexión del usuario administrador (por ejemplo **TARIFICADOR_ADMIN**), con el selector de conexión activa del editor SQL.
2. Antes de ejecutar, borre del editor las líneas `SET SERVEROUTPUT ON` y `WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK` (son comandos de SQL*Plus/SQL Developer que DBeaver no reconoce), **y no guarde** el archivo: el cambio es solo para esa ejecución y el archivo versionado no cambia.
3. Para ver los mensajes de `DBMS_OUTPUT` (por ejemplo "Cuenta de solo esquema VEOLIA_SEG creada."), active la salida del servidor en el editor (**Show server output console**, Ctrl+Shift+O) antes de ejecutar.
4. Ejecute el script completo con **Alt+X** (**Execute SQL Script**), no con Ctrl+Enter (que ejecuta una sola sentencia).
5. Si aparece un error, elija **Stop** en el diálogo: no use Retry, Skip/Ignore ni Skip All/Ignore All (el nombre depende de la versión de DBeaver). Luego siga la sección "Si aparece un error ORA-".
6. Los bloques PL/SQL (`DECLARE`/`BEGIN ... END;`) terminan con `/` en una línea sola; no borre esas líneas ni junte el `/` con otra línea, porque DBeaver las usa para separar los bloques.
7. Las consultas de verificación del final se muestran en pestañas de resultados separadas; revíselas como se indica en "Orden de ejecución".

`F6-T1-SEED_SUPERADMIN.sql` usa variables de sustitución de SQL*Plus (`DEFINE`, `&&SUPERADMIN_SISU_ID`, `UNDEFINE`); ejecútelo en SQL Developer o pida instrucciones antes de usarlo en DBeaver.

## Después de verificar el despliegue: borrar los respaldos

Las tablas `BK_` copian los hashes de las contraseñas de los usuarios. Cuando la aplicación funcione con los scripts aplicados (login, usuarios, menú y pantallas de seguridad), bórrelas con el usuario administrador (por ejemplo TARIFICADOR_ADMIN):

```sql
DROP TABLE TARIFICADOR.BK_AUGE_SISUSUARIO_20261126 PURGE;
DROP TABLE TARIFICADOR.BK_AUGE_MENU_20261126 PURGE;
DROP TABLE TARIFICADOR.BK_AUGE_USUAMENU_20261126 PURGE;
```

## Si la aplicación se conecta como ADMIN

La protección de mínimo privilegio solo aplica cuando la API se conecta como **TARIFICADOR**: en ese caso no puede modificar, borrar ni truncar los logs ni la auditoría, ni deshabilitar sus triggers. Si la aplicación se conecta como ADMIN u otro usuario administrador con privilegios ANY (por ejemplo TARIFICADOR_ADMIN), la protección de mínimo privilegio no aplica: ese usuario tiene privilegios sobre cualquier tabla y solo quedan los triggers, que impiden UPDATE y DELETE pero no TRUNCATE ni deshabilitarlos. En ambos casos la aplicación funciona igual: con `CURRENT_SCHEMA = TARIFICADOR` los nombres sin esquema se resuelven por los sinónimos de TARIFICADOR.

Si la API se conecta como TARIFICADOR y aparece `ORA-01031: privilegios insuficientes` en logs, auditoría o política, faltan los permisos: revise la verificación 2 del script correspondiente.

## Si aparece un error ORA-

1. No siga con el script siguiente. Si SQL Developer cerró la conexión al detenerse el script, vuelva a conectarse antes de reintentar. En DBeaver, elija **Stop** y no ejecute el resto del script.
2. Envíe:
   - el nombre del script;
   - el texto completo del error tal como sale en "Script Output" (SQL Developer) o en el diálogo de error / pestaña de salida (DBeaver): la línea `ORA-xxxxx` y las siguientes (por ejemplo `ORA-06512` con el número de línea);
   - el último mensaje que apareció antes del error (por ejemplo "Tabla ... creada" o "ya existia");
   - el resultado de las verificaciones de `F0-T5-ESQUEMA_VEOLIA_SEG.sql` (3 y 4).
3. No envíe contraseñas, cadenas de conexión ni archivos del wallet.

Errores esperables:

| Error | Causa |
|---|---|
| ORA-20700 | No existe el esquema TARIFICADOR de la aplicación (F0 no creó nada): revise que está conectado a la base correcta. |
| ORA-20400, ORA-20500, ORA-20620 | Falta VEOLIA_SEG: ejecutar primero `F0-T5-ESQUEMA_VEOLIA_SEG.sql`. |
| ORA-20403, ORA-20502, ORA-20622 | TARIFICADOR ya tiene una tabla o secuencia con ese nombre (de un intento anterior); no se cambió nada. Envíe el resultado de la verificación 4 de F0. |
| ORA-00904 `SISU_SUPERADMIN` | Falta `F6-T1-SISU_SUPERADMIN.sql` (por ejemplo, al cargar el superadministrador). |
| ORA-01031 | Al usuario administrador conectado (por ejemplo TARIFICADOR_ADMIN) le falta un privilegio: envíe la verificación 3 de F0 (incluye DELETE ANY TABLE, que solo necesita la depuración `F4-T3-LOGACCESO_PURGA.sql`). |
| ORA-00959 | No existe el tablespace indicado: F0 usa `USERS`, el tablespace por defecto de TARIFICADOR. Envíe el resultado de `SELECT TABLESPACE_NAME FROM DBA_TABLESPACES;`. |
| ORA-00054 | `TARIFICADOR.AUGE_SISUSUARIO` siguió ocupada más de 30 segundos: reintente fuera del horario laboral. |
| ORA-20601, ORA-20602 | Carga del superadministrador: ya existe uno, o el `SISU_ID` no existe o está inactivo. |
| ORA-20621 | El `MENU_ID` 205 ya lo usa otra opción de menú. |
