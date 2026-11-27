# Scripts de seguridad y accesos (rama `seguridad`)

Scripts versionados de F2 (contraseñas seguras), F4 (logs de acceso), F5 (auditoría y fechas de usuario) y F6 (superadministrador). Ver `odd/tasks/seguridad.md` (T6, L24).

- Se ejecutan conectado como **TARIFICADOR**, el propietario del esquema de la aplicación, uno por uno y en el orden de abajo. No se necesita ningún otro usuario ni privilegios especiales: TARIFICADOR crea los objetos en su propio esquema.
- En SQL Developer: abrir cada archivo y usar **Run Script (F5)**. En DBeaver Community: ver la sección [DBeaver Community](#dbeaver-community).
- SQL Developer debe abrir los archivos como **UTF-8** (Tools > Preferences > Environment > Encoding = UTF-8, antes de abrirlos): el menú se crea con el nombre 'Módulo de Seguridad' y con otra codificación la tilde se guardaría mal.
- Se recomienda ejecutarlos fuera del horario laboral: `F6-T1-SISU_SUPERADMIN.sql` y `F5-T4-SISU_FECHAS.sql` modifican `TARIFICADOR.AUGE_SISUSUARIO`, la tabla del login. Fijan `DDL_LOCK_TIMEOUT = 30`, así que esperan hasta 30 segundos a que terminen las transacciones en curso; si no lo logran fallan con ORA-00054 sin cambiar nada y se pueden volver a ejecutar.
- Ningún script depende de `CURRENT_SCHEMA`: todos los nombres van calificados con `TARIFICADOR.`.
- Las tablas nuevas `AUGE_POLITICACLAVE`, `AUGE_LOGACCESO` y `AUGE_AUDITORIA` (con sus secuencias `SAUGE_LOGACCESO` y `SAUGE_AUDITORIA`, índices y triggers de solo inserción) se crean en el esquema **TARIFICADOR**, en su tablespace por defecto **USERS**. Las columnas nuevas de `TARIFICADOR.AUGE_SISUSUARIO` (`SISU_SUPERADMIN` y las fechas) y el menú 205 también quedan en TARIFICADOR. La aplicación no cambia: con `CURRENT_SCHEMA = TARIFICADOR` usa los mismos nombres sin esquema.
- Todo lo que se ejecute en la base para esta funcionalidad (scripts y sentencias sueltas) se anota en [BITACORA-BD.md](BITACORA-BD.md).
- Todos los scripts se pueden volver a ejecutar sin efectos duplicados. Cada uno termina con consultas de verificación y con su reversión **comentada** (no se ejecuta).

## Antes de empezar: respaldo

Ejecutar una vez, conectado como TARIFICADOR, antes del primer script:

```sql
CREATE TABLE TARIFICADOR.BK_AUGE_SISUSUARIO_20261126 AS SELECT * FROM TARIFICADOR.AUGE_SISUSUARIO;
CREATE TABLE TARIFICADOR.BK_AUGE_MENU_20261126 AS SELECT * FROM TARIFICADOR.AUGE_MENU;
CREATE TABLE TARIFICADOR.BK_AUGE_USUAMENU_20261126 AS SELECT * FROM TARIFICADOR.AUGE_USUAMENU;
```

Si ya las creó en un intento anterior, no las vuelva a crear (fallaría con ORA-00955): las copias existentes sirven.

## Orden de ejecución

1. `F6-T1-SISU_SUPERADMIN.sql`: columna `SISU_SUPERADMIN` en `TARIFICADOR.AUGE_SISUSUARIO`.
2. `F2-T2-POLITICACLAVE.sql`: tabla de política de contraseñas `TARIFICADOR.AUGE_POLITICACLAVE` con su fila por defecto.
3. `F2-T2-MENU_MODULO_SEGURIDAD.sql`: menú 205 "Módulo de Seguridad" en TARIFICADOR.
4. `F4-T3-LOGACCESO.sql`: log de acceso `TARIFICADOR.AUGE_LOGACCESO` (secuencia, índices y trigger de solo inserción).
5. `F5-T4-SISU_FECHAS.sql`: fechas de usuario en `TARIFICADOR.AUGE_SISUSUARIO`.
6. `F5-T4-AUDITORIA.sql`: auditoría `TARIFICADOR.AUGE_AUDITORIA` (secuencia, índices y trigger de solo inserción).

Después de cada script revise sus consultas de verificación del final: las tablas, índices, secuencias y triggers deben aparecer con `OWNER = TARIFICADOR` y los triggers con `STATUS = ENABLED`.

Aplique los seis antes de desplegar la API de esta rama: sin los scripts de F5 los cambios de usuarios, asignaciones y política fallan sin aplicarse.

**Más adelante**, cuando se decida quién será el primer superadministrador: `F6-T1-SEED_SUPERADMIN.sql`. Pide el `SISU_ID` (variable `SUPERADMIN_SISU_ID`; SQL Developer la solicita si no se definió antes con `DEFINE SUPERADMIN_SISU_ID = <número>`). Solo funciona si todavía no hay ningún superadministrador.

**No ejecutar ahora**: `F4-T3-LOGACCESO_PURGA.sql`. Es la depuración manual de logs con 12 meses o más; no corresponde hasta que existan registros vencidos y el cliente lo apruebe.

## DBeaver Community

1. Abra el script con **File > Open File** y asócielo a la conexión del usuario **TARIFICADOR**, con el selector de conexión activa del editor SQL.
2. Antes de ejecutar, borre del editor las líneas `SET SERVEROUTPUT ON` y `WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK` (son comandos de SQL*Plus/SQL Developer que DBeaver no reconoce), **y no guarde** el archivo: el cambio es solo para esa ejecución y el archivo versionado no cambia. No borre `ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;`: es SQL normal y DBeaver la ejecuta.
3. Para ver los mensajes de `DBMS_OUTPUT` (por ejemplo "Tabla TARIFICADOR.AUGE_LOGACCESO creada."), active la salida del servidor en el editor (**Show server output console**, Ctrl+Shift+O) antes de ejecutar.
4. Ejecute el script completo con **Alt+X** (**Execute SQL Script**), no con Ctrl+Enter (que ejecuta una sola sentencia).
5. Si aparece un error, elija **Stop** en el diálogo: no use Retry, Skip/Ignore ni Skip All/Ignore All (el nombre depende de la versión de DBeaver). Luego siga la sección "Si aparece un error ORA-".
6. Los bloques PL/SQL (`DECLARE`/`BEGIN ... END;`) terminan con `/` en una línea sola; no borre esas líneas ni junte el `/` con otra línea, porque DBeaver las usa para separar los bloques.
7. Las consultas de verificación del final se muestran en pestañas de resultados separadas; revíselas como se indica en "Orden de ejecución".

`F6-T1-SEED_SUPERADMIN.sql` usa variables de sustitución de SQL*Plus (`DEFINE`, `&&SUPERADMIN_SISU_ID`, `UNDEFINE`); ejecútelo en SQL Developer o pida instrucciones antes de usarlo en DBeaver.

## Después de verificar el despliegue: borrar los respaldos

Las tablas `BK_` copian los hashes de las contraseñas de los usuarios. Cuando la aplicación funcione con los scripts aplicados (login, usuarios, menú y pantallas de seguridad), bórrelas conectado como TARIFICADOR:

```sql
DROP TABLE TARIFICADOR.BK_AUGE_SISUSUARIO_20261126 PURGE;
DROP TABLE TARIFICADOR.BK_AUGE_MENU_20261126 PURGE;
DROP TABLE TARIFICADOR.BK_AUGE_USUAMENU_20261126 PURGE;
```

## Protección de solo inserción

Los triggers `TRG_LOGACCESO_SOLO_INSERCION` y `TRG_AUDITORIA_SOLO_INSERCION` rechazan cualquier UPDATE de los logs y de la auditoría y cualquier DELETE (en los logs, salvo registros con 12 meses o más), venga de quien venga, incluida la aplicación. Como las tablas son de TARIFICADOR, su propietario podría truncarlas o deshabilitar los triggers; separar un usuario de base de datos solo con INSERT y SELECT sigue pendiente como decisión del DBA (`odd/tasks/seguridad.md` L12).

## Si aparece un error ORA-

1. No siga con el script siguiente. Si SQL Developer cerró la conexión al detenerse el script, vuelva a conectarse antes de reintentar. En DBeaver, elija **Stop** y no ejecute el resto del script.
2. Envíe:
   - el nombre del script;
   - el texto completo del error tal como sale en "Script Output" (SQL Developer) o en el diálogo de error / pestaña de salida (DBeaver): la línea `ORA-xxxxx` y las siguientes (por ejemplo `ORA-06512` con el número de línea);
   - el último mensaje que apareció antes del error (por ejemplo "Tabla ... creada" o "ya existia");
   - el usuario con el que estaba conectado (debe ser TARIFICADOR).
3. No envíe contraseñas, cadenas de conexión ni archivos del wallet.

Errores esperables:

| Error | Causa |
|---|---|
| ORA-00904 `SISU_SUPERADMIN` | Falta `F6-T1-SISU_SUPERADMIN.sql` (por ejemplo, al cargar el superadministrador). |
| ORA-00955 | Ya existe en TARIFICADOR otro objeto con ese nombre (por ejemplo una tabla `BK_` creada antes o un objeto de un intento anterior): envíe el resultado de `SELECT OBJECT_NAME, OBJECT_TYPE FROM ALL_OBJECTS WHERE OWNER = 'TARIFICADOR' AND OBJECT_NAME LIKE '%AUGE%' ORDER BY OBJECT_NAME;`. |
| ORA-01031 | El usuario conectado no puede crear tablas, secuencias o triggers en TARIFICADOR: revise que está conectado como TARIFICADOR y envíe el resultado de `SELECT PRIVILEGE FROM SESSION_PRIVS ORDER BY PRIVILEGE;`. |
| ORA-01950 | TARIFICADOR no tiene cuota en su tablespace `USERS`: envíe el error; lo resuelve el DBA. |
| ORA-00054 | `TARIFICADOR.AUGE_SISUSUARIO` siguió ocupada más de 30 segundos: reintente fuera del horario laboral. |
| ORA-20601, ORA-20602 | Carga del superadministrador: ya existe uno, o el `SISU_ID` no existe o está inactivo. |
| ORA-20621 | El `MENU_ID` 205 ya lo usa otra opción de menú. |

## Opcional: retirar privilegios del usuario administrador

`DBA_SYS_PRIVS` (consultado el 2026-11-26, ver [BITACORA-BD.md](BITACORA-BD.md)) muestra que `TARIFICADOR_ADMIN` tiene el privilegio SELECT ANY TABLE (sin ADMIN OPTION). Estos scripts no lo necesitan (se ejecutan conectado como TARIFICADOR). Retirarlo es opcional. SELECT ANY SEQUENCE, CREATE ANY SYNONYM y SELECT ANY DICTIONARY no se otorgaron a TARIFICADOR ni a TARIFICADOR_ADMIN: no hay nada que retirar para ellos.

**No lo retire mientras la API se conecte con ese usuario**. La API se conecta con el usuario configurado en `ConnectionStrings:Oracle` (en el entorno local de pruebas del 2026-11-26, `tarificador_admin`, que tiene el rol DBA; ver [BITACORA-BD.md](BITACORA-BD.md)) y luego ejecuta `ALTER SESSION SET CURRENT_SCHEMA = TARIFICADOR` (`backend/Veolia.Api/Shared/Data/OracleConnectionFactory.cs`): usa las tablas de TARIFICADOR con los privilegios de ese usuario, y para leerlas puede depender de SELECT ANY TABLE, así que retirarlo podría romper la aplicación. Retírelo solo cuando la API se conecte como TARIFICADOR, o cuando el usuario con el que se conecta tenga permisos explícitos sobre cada objeto de TARIFICADOR que usa la aplicación.

Sea cual sea el usuario con el que se conecta la API, necesita SELECT, INSERT y UPDATE sobre las tablas nuevas de TARIFICADOR y SELECT sobre `SAUGE_LOGACCESO` y `SAUGE_AUDITORIA` (por el rol DBA, por ser el propietario o por permisos explícitos). Los scripts no otorgan ningún permiso.

Si `TARIFICADOR_ADMIN` no lo tenía antes por otro motivo, ejecute lo siguiente con un usuario administrador (el que lo otorgó):

```sql
REVOKE SELECT ANY TABLE FROM TARIFICADOR_ADMIN;
```
