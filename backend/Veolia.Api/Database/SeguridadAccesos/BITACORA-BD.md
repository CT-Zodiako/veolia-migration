# Bitácora de ejecuciones en la base de datos (rama `seguridad`)

Registro versionado de todo lo que se ejecutó de verdad en la base de datos para esta funcionalidad: scripts de esta carpeta y sentencias sueltas. Sirve para saber después qué se hizo, cuándo, con qué usuario y con qué resultado (`odd/tasks/seguridad.md` L27).

- Una fila por ejecución. Las filas solo se agregan, nunca se editan ni se borran; si algo se corrige, se agrega una fila nueva que lo explique.
- Orden cronológico: la más reciente al final.
- No anotar contraseñas, cadenas de conexión ni datos de personas.
- Columnas: **Fecha** (AAAA-MM-DD), **Base (host)** (host y puerto), **Usuario conectado**, **Qué se ejecutó** (nombre del script o la sentencia exacta) y **Resultado / verificación** (mensajes, errores ORA- y resultado de las consultas de verificación).

## Ejecuciones

| Fecha | Base (host) | Usuario conectado | Qué se ejecutó | Resultado / verificación |
|---|---|---|---|---|
| 2026-11-26 | `192.168.13.35:1521` | No registrado | Observado en DBA_SYS_PRIVS (2026-11-26): TARIFICADOR_ADMIN tiene SELECT ANY TABLE (sin ADMIN OPTION); reportado por el usuario como otorgado ese día. Texto exacto de la sentencia y usuario que lo otorgó no registrados. Lo pedía el plan anterior de esquema aparte; los scripts actuales no lo necesitan (ver README, "Opcional: retirar privilegios del usuario administrador"). | confirmado con DBA_SYS_PRIVS 2026-11-26; SELECT ANY SEQUENCE, CREATE ANY SYNONYM y SELECT ANY DICTIONARY no figuran para TARIFICADOR ni TARIFICADOR_ADMIN. |
| 2026-11-26 | `192.168.13.35:1521` | No registrado | Respaldo antes del primer script:<br>`CREATE TABLE TARIFICADOR.BK_AUGE_SISUSUARIO_20261126 AS SELECT * FROM TARIFICADOR.AUGE_SISUSUARIO;`<br>`CREATE TABLE TARIFICADOR.BK_AUGE_MENU_20261126 AS SELECT * FROM TARIFICADOR.AUGE_MENU;`<br>`CREATE TABLE TARIFICADOR.BK_AUGE_USUAMENU_20261126 AS SELECT * FROM TARIFICADOR.AUGE_USUAMENU;` | Verificado con COUNT(*) original = copia en las 3 tablas (reportado por el usuario). |
| 2026-11-26 | `192.168.13.35:1521` | — | Nota: No se creó ningún esquema separado. El esquema aparte del plan anterior se descartó (`odd/tasks/seguridad.md` L24, L26); todos los objetos nuevos irán en TARIFICADOR. | Sin ejecución. |
| 2026-11-26 | `192.168.13.35:1521` | TARIFICADOR_ADMIN | Consulta de los roles del usuario conectado en USER_ROLE_PRIVS (texto exacto de la consulta no registrado). | `DBA NO YES`: rol DBA, sin ADMIN OPTION, rol por defecto. Con ese rol la API conectada como `tarificador_admin` puede leer y escribir las tablas y secuencias nuevas de TARIFICADOR sin permisos adicionales. Consulta, sin cambios. |
| 2026-11-26 | `192.168.13.35:1521` | — | Nota: se vuelve al esquema aparte VEOLIA_SEG (`odd/tasks/seguridad.md` L35; reemplaza la nota anterior de "todo en TARIFICADOR"). VEOLIA_SEG ya existe en la base (L36, fila siguiente): `F0-T5-ESQUEMA_VEOLIA_SEG.sql` no la vuelve a crear, solo confirma la cuota y muestra su AUTHENTICATION_TYPE. Los scripts se ejecutan conectado como TARIFICADOR_ADMIN (rol DBA); su verificación de privilegios lee `SESSION_PRIVS`, que incluye los del rol, así que no hace falta otorgar privilegios ANY sueltos. | Sin ejecución. |
| 2026-11-26 19:33:55 | `192.168.13.35:1521` | No registrado | `CREATE USER VEOLIA_SEG NO AUTHENTICATION DEFAULT TABLESPACE USERS QUOTA UNLIMITED ON USERS` (`odd/tasks/seguridad.md` L23; anotada después, L36: corrige la nota de L26 de que no se había creado). Hora tomada de CREATED en DBA_USERS. | Confirmado en DBA_USERS 2026-11-26 (L36, L37): AUTHENTICATION_TYPE NONE, OPEN, USERS (creada 2026-11-26 19:33:55); sin objetos propios. |

## Pendiente

Por ejecutar, conectado como TARIFICADOR_ADMIN y en este orden (ver README, "Orden de ejecución"; actualizado el 2026-11-26 por L35). Anote cada uno en la tabla de arriba al ejecutarlo, con el resultado de sus consultas de verificación:

1. `F0-T5-ESQUEMA_VEOLIA_SEG.sql`
2. `F6-T1-SISU_SUPERADMIN.sql`
3. `F2-T2-POLITICACLAVE.sql`
4. `F2-T2-MENU_MODULO_SEGURIDAD.sql`
5. `F4-T3-LOGACCESO.sql`
6. `F5-T4-SISU_FECHAS.sql`
7. `F5-T4-AUDITORIA.sql`
8. Más adelante, cuando se decida el primer superadministrador: `F6-T1-SEED_SUPERADMIN.sql`

Cuando la aplicación funcione con los scripts aplicados, anote también el borrado de las tablas `BK_` (README, "Después de verificar el despliegue: borrar los respaldos"). La depuración de logs no se ejecuta ahora (ver README).
