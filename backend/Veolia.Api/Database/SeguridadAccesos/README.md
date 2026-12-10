# Scripts de seguridad y accesos (rama `seguridad`)

Scripts versionados de F2 (contraseñas seguras), F4 (logs de acceso), F5 (auditoría y fechas de usuario) y F6 (superadministrador). Ver `odd/tasks/seguridad.md` (T7, L35; esquema aparte de T5, L20). F1 (roles): `F1-T2-ROLES.sql` y `F1-T2b-MENU_ROLES.sql`, ver `odd/tasks/roles.md` (T2, T2b). F3 (doble factor): `F3-T2-SEGUNDO_FACTOR.sql`, ver `odd/tasks/doble-factor.md` (T2). F7 (llaves de API de APItarifasOCI): `F7-T2-APIKEYS.sql`, ver `odd/tasks/apikeys.md` (T2). F8 (doble factor por usuario): `F8-T1-SISU_DOBLEFACTOR.sql`, ver `odd/tasks/doble-factor-por-usuario.md` (T1). F9 (política de contraseñas parametrizable): `F9-T1-POLITICACLAVE_CANTIDADES.sql` y `F9-T2-SISU_BLOQUEO.sql`, ver `odd/tasks/politica-clave-parametrizable.md` (T1, T2).

- Se ejecutan conectado como **TARIFICADOR_ADMIN**, el usuario administrador, uno por uno y en el orden de abajo. TARIFICADOR_ADMIN tiene el **rol DBA** (`USER_ROLE_PRIVS`, ver [BITACORA-BD.md](BITACORA-BD.md)), que ya incluye todos los privilegios que piden los scripts (verificación 3 de F0). Debe conservar ese rol (o esos privilegios) para ejecutarlos.
- En SQL Developer: abrir cada archivo y usar **Run Script (F5)**. En DBeaver Community: use las versiones de la carpeta [dbeaver/](dbeaver/), una sentencia por vez (sección "DBeaver: una sentencia por vez").
- SQL Developer debe abrir los archivos como **UTF-8** (Tools > Preferences > Environment > Encoding = UTF-8, antes de abrirlos): el menú se crea con el nombre 'Módulo de Seguridad' y con otra codificación la tilde se guardaría mal.
- Se recomienda ejecutarlos fuera del horario laboral: `F6-T1-SISU_SUPERADMIN.sql`, `F5-T4-SISU_FECHAS.sql`, `F8-T1-SISU_DOBLEFACTOR.sql` y `F9-T2-SISU_BLOQUEO.sql` modifican `TARIFICADOR.AUGE_SISUSUARIO`, la tabla del login. Fijan `DDL_LOCK_TIMEOUT = 30`, así que sus `ALTER TABLE` esperan hasta 30 segundos a que terminen las transacciones en curso; si no lo logran fallan con ORA-00054 sin cambiar nada y se pueden volver a ejecutar. `DDL_LOCK_TIMEOUT` no limita la espera del `UPDATE` de `F8-T1-SISU_DOBLEFACTOR.sql` (un cambio de datos, no DDL): si un login en curso tiene bloqueada la fila de un usuario, espera sin error a que la libere; no lo interrumpa a la mitad, espere a que termine y ejecute el `COMMIT`. `F1-T2-ROLES.sql` no modifica esa tabla, pero sus claves foráneas la bloquean un instante: también fija `DDL_LOCK_TIMEOUT = 30`. Si aun así falla con ORA-00054 en el paso de una clave foránea, los objetos creados antes (la secuencia `SAUGE_ROL`, `AUGE_ROL`, `UX_ROL_NOMBRE` y, según el paso, `AUGE_ROLMENU` e `IX_ROME_MENU`) pueden quedar creados: volver a ejecutarlo completa el resto (cada objeto solo se crea si falta).
- Ningún script depende de `CURRENT_SCHEMA`: todos los nombres van calificados con su esquema.
- Las tablas nuevas `AUGE_POLITICACLAVE`, `AUGE_LOGACCESO` y `AUGE_AUDITORIA` (con sus secuencias `SAUGE_LOGACCESO` y `SAUGE_AUDITORIA`, índices y triggers de solo inserción) se crean en el esquema **VEOLIA_SEG**, una cuenta sin contraseña en la que nadie puede iniciar sesión, con cuota en el tablespace **USERS** (el tablespace por defecto de TARIFICADOR).
- TARIFICADOR las ve con los mismos nombres mediante sinónimos privados y solo recibe los permisos que necesita: `AUGE_POLITICACLAVE` SELECT, INSERT y UPDATE; `AUGE_LOGACCESO` y `AUGE_AUDITORIA` solo INSERT y SELECT (nunca UPDATE ni DELETE); secuencias SELECT. La aplicación no cambia: con `CURRENT_SCHEMA = TARIFICADOR` usa los mismos nombres sin esquema.
- F3 (doble factor) agrega en VEOLIA_SEG `AUGE_SEGUNDOFACTOR` y `AUGE_CODIGORECUPERACION` (con la secuencia `SAUGE_CODIGORECUPERACION`), también con sinónimos privados en TARIFICADOR. No son tablas de auditoría: TARIFICADOR recibe SELECT, INSERT, UPDATE y DELETE sobre ellas (el restablecimiento, la desactivación y la regeneración de códigos borran filas) y SELECT sobre la secuencia.
- Las columnas nuevas de `TARIFICADOR.AUGE_SISUSUARIO` (`SISU_SUPERADMIN`, las fechas, `SISU_DOBLEFACTOR` y las de bloqueo por intentos de F9-T2) y el menú 205 quedan en TARIFICADOR.
- Las tablas de roles de F1 (`AUGE_ROL`, `AUGE_ROLMENU`, `AUGE_USUAROL` y la secuencia `SAUGE_ROL`) quedan en TARIFICADOR, junto a `AUGE_MENU` y `AUGE_USUAMENU` (`odd/tasks/roles.md` S3). Son de TARIFICADOR: no llevan permisos ni sinónimos, y se crean en su tablespace por defecto (USERS).
- Todo lo que se ejecute en la base para esta funcionalidad (scripts y sentencias sueltas) se anota en [BITACORA-BD.md](BITACORA-BD.md).
- Todos los scripts se pueden volver a ejecutar sin efectos duplicados. Cada uno termina con consultas de verificación y con su reversión **comentada** (no se ejecuta).

## Antes de empezar: respaldo

Ejecutar una vez, conectado como TARIFICADOR_ADMIN, antes del primer script:

```sql
CREATE TABLE TARIFICADOR.BK_AUGE_SISUSUARIO_20261126 AS SELECT * FROM TARIFICADOR.AUGE_SISUSUARIO;
CREATE TABLE TARIFICADOR.BK_AUGE_MENU_20261126 AS SELECT * FROM TARIFICADOR.AUGE_MENU;
CREATE TABLE TARIFICADOR.BK_AUGE_USUAMENU_20261126 AS SELECT * FROM TARIFICADOR.AUGE_USUAMENU;
```

En la base de pruebas ya se hizo el 2026-11-26 (ver [BITACORA-BD.md](BITACORA-BD.md)): no las vuelva a crear (fallaría con ORA-00955); las copias existentes sirven.

## Orden de ejecución

1. `F0-T5-ESQUEMA_VEOLIA_SEG.sql`: crea la cuenta VEOLIA_SEG. En la base de pruebas ya existe (creada el 2026-11-26, ver [BITACORA-BD.md](BITACORA-BD.md)): F0 no la vuelve a crear. Comprueba que sea `AUTHENTICATION_TYPE = NONE` y `DEFAULT_TABLESPACE = USERS` (si no, falla con ORA-20701 u ORA-20702 sin cambiar nada) y luego ejecuta `ALTER USER VEOLIA_SEG QUOTA UNLIMITED ON USERS`, que vuelve a otorgar la cuota ilimitada en USERS: es un cambio en la cuenta, sin efecto si ya la tenía. Revise sus verificaciones:
   - 1: una fila con `AUTHENTICATION_TYPE = NONE` (cuenta sin contraseña) y `DEFAULT_TABLESPACE = USERS`; `ACCOUNT_STATUS = OPEN` es normal en esta cuenta. Si `AUTHENTICATION_TYPE` es otro valor, deténgase y envíe el resultado.
   - 2: cuota en el tablespace `USERS` (`MAX_BYTES = -1`, ilimitada).
   - 3 (privilegios que le faltan al usuario conectado): debe devolver 0 filas. Compara contra `SESSION_PRIVS`, los privilegios efectivos de la sesión, que incluyen los del rol DBA; no hace falta otorgar privilegios ANY sueltos.
   - 4 (objetos de seguridad que ya existan): devuelve 0 filas solo en la primera ejecución. Si vuelve a ejecutar F0 después de otros scripts, es normal ver objetos de VEOLIA_SEG y sinónimos (`SYNONYM`) de TARIFICADOR. Deténgase solo si aparece un objeto de TARIFICADOR_ADMIN o un objeto de TARIFICADOR que no sea `SYNONYM`.

   Si la verificación 3 o la 4 muestran un problema, deténgase y envíe el resultado.
2. `F6-T1-SISU_SUPERADMIN.sql`: columna `SISU_SUPERADMIN` en `TARIFICADOR.AUGE_SISUSUARIO`.
3. `F2-T2-POLITICACLAVE.sql`: política de contraseñas en VEOLIA_SEG, permisos y sinónimo.
4. `F2-T2-MENU_MODULO_SEGURIDAD.sql`: menú 205 "Módulo de Seguridad" en TARIFICADOR.
5. `F4-T3-LOGACCESO.sql`: log de acceso en VEOLIA_SEG, permisos y sinónimos.
6. `F5-T4-SISU_FECHAS.sql`: fechas de usuario en `TARIFICADOR.AUGE_SISUSUARIO`.
7. `F5-T4-AUDITORIA.sql`: auditoría en VEOLIA_SEG, permisos y sinónimos.
8. `F1-T2-ROLES.sql`: roles de F1 en TARIFICADOR: tabla `AUGE_ROL` (nombre único sin distinguir mayúsculas con el índice `UX_ROL_NOMBRE`, descripción opcional, estado 1 activo / 0 desactivado, fechas y usuario de creación y modificación), `AUGE_ROLMENU` (ítems de `AUGE_MENU` de cada rol) y `AUGE_USUAROL` (varios roles por usuario), secuencia `SAUGE_ROL` e índices `IX_ROME_MENU` e `IX_USRO_ROL`.
   - No modifica `AUGE_USUAMENU` (permisos directos), `AUGE_MENU`, `AUGE_SISUSUARIO` ni ningún dato existente y no crea roles: todo usuario conserva exactamente el mismo acceso. No necesita respaldo nuevo.
   - Ninguna clave foránea borra en cascada: un rol asignado a un usuario no se puede borrar, solo desactivar.
   - Antes de crear nada falla sin cambiar nada con ORA-20801, ORA-20802 u ORA-20803 (ver "Si aparece un error ORA-").
   - Verificaciones: 1, las tres tablas y la secuencia en TARIFICADOR; 2, claves primarias, foráneas y `CK_ROL_ESTADO` ENABLED, las foráneas con `DELETE_RULE = NO ACTION`; 3, seis índices, `UX_ROL_NOMBRE` UNIQUE con la expresión `UPPER("ROL_NOMBRE")`; 4, las tres tablas vacías (0, 0, 0) en el despliegue.
   - Aplíquelo antes de desplegar la API de roles (`odd/tasks/roles.md` T3).
9. `F1-T2b-MENU_ROLES.sql`: opción de menú 206 "Roles" (ruta `/roles`) en `TARIFICADOR.AUGE_MENU`, bajo el mismo padre y sistema que la 204 "Usuarios" (Configuración; los lee de la fila 204), asignada a quienes hoy tienen la 204 activa (`odd/tasks/roles.md` T2b).
   - Solo agrega filas: la opción 206 si el id está libre y las asignaciones que faltan en `AUGE_USUAMENU` (una asignación de la 206 desactivada a propósito sigue desactivada). No modifica ninguna fila existente.
   - Falla sin cambiar nada con ORA-20811 si el `MENU_ID` 206 ya es otra opción, o con ORA-20812 si no existe la 204.
   - Verificaciones: 1, las filas 204 y 206 con el mismo `MENU_PADRE` y `MENU_SISTEMA` (ninguna otra con ruta `/roles`); 2, 0 filas (todo administrador activo tiene la 206); 3, informativa, asignaciones de la 206 desactivadas.
   - Aplíquelo después de `F1-T2-ROLES.sql` y antes de desplegar la pantalla de roles (`odd/tasks/roles.md` T4).
10. Opcional: `F2-T9-MENU_205_DESACTIVAR.sql` (o `dbeaver/F2-T9-MENU_205_DESACTIVAR.dbeaver.sql`): pone `MENU_ESTADO = 0` en la opción 205 "Módulo de Seguridad" de `TARIFICADOR.AUGE_MENU` (`odd/tasks/seguridad.md` T9).
   - La pantalla pasó a la sección Superadministrador (no sale de `AUGE_MENU`): la API solo responde a superadministradores y el frontend ya no muestra la 205 bajo Configuración aunque siga activa. El script solo deja la tabla de menús coherente.
   - Solo cambia la fila 205 con ruta `/seguridad`, padre 200 y sistema 1 si sigue activa; no la borra ni toca `AUGE_USUAMENU`. Se puede repetir. Reversión comentada al final (`MENU_ESTADO = 1`).
   - Aplíquelo después de `F2-T2-MENU_MODULO_SEGURIDAD.sql` y de desplegar la API y el frontend de T9.
11. `F3-T2-SEGUNDO_FACTOR.sql`: doble factor TOTP en VEOLIA_SEG (`odd/tasks/doble-factor.md` T2; en DBeaver, `dbeaver/F3-T2-SEGUNDO_FACTOR.dbeaver.sql`, una sentencia por vez): `AUGE_SEGUNDOFACTOR` (una fila por usuario: secreto cifrado por la API con una clave fuera de la base, estado 0 pendiente / 1 activo, último paso TOTP aceptado, intentos fallidos, fecha del último fallo y bloqueo; el restablecimiento borra los códigos y luego esta fila) y `AUGE_CODIGORECUPERACION` (hash bcrypt de cada código de recuperación, usado 0/1), secuencia `SAUGE_CODIGORECUPERACION`, índice `IX_CORE_SISU`, sinónimos en TARIFICADOR y permisos SELECT, INSERT, UPDATE y DELETE sobre las dos tablas (SELECT sobre la secuencia).
   - Solo crea objetos nuevos y vacíos: no modifica datos existentes, `TARIFICADOR.AUGE_SISUSUARIO` ni `AUGE_LOGACCESO` (los eventos de doble factor caben en `LOAC_EVENTO` y `LOAC_MOTIVO`, que no tienen restricción CHECK). No necesita respaldo nuevo ni horario especial.
   - Antes de crear nada falla sin cambiar nada con ORA-20300 u ORA-20301 (ver "Si aparece un error ORA-").
   - Verificaciones: 1, las dos tablas, sus índices y la secuencia en VEOLIA_SEG; 2, 8 restricciones ENABLED (`FK_CORE_SEFA` con `DELETE_RULE = NO ACTION`); 3 y 4, permisos exactos de TARIFICADOR (la 4 debe devolver 0 filas); 5, tres sinónimos; 6, en `AUGE_LOGACCESO` solo `CK_LOAC_RESULTADO` y `CK_LOAC_SUPERADMIN`, `LOAC_EVENTO` de 30 y `LOAC_MOTIVO` de 40; 7, tablas vacías (0, 0) en el despliegue.
   - Aplíquelo antes de desplegar la API de doble factor (`odd/tasks/doble-factor.md` T3 y T4).
12. `F7-T2-APIKEYS.sql`: llaves de API en VEOLIA_SEG compartidas con APItarifasOCI (`odd/tasks/apikeys.md` T2; en DBeaver, `dbeaver/F7-T2-APIKEYS.dbeaver.sql`, una sentencia por vez): tabla `AUGE_APIKEY` (solo el SHA-256 de cada llave, nunca la llave; prefijo visible de 12 caracteres, cliente, descripción, vencimiento opcional, revocación con fecha, superadministrador y motivo, y último uso `APIK_ULTIMOUSO`), secuencia `SAUGE_APIKEY` y sinónimos en TARIFICADOR. TARIFICADOR recibe SELECT e INSERT sobre la tabla y UPDATE solo de las columnas de revocación (APIK_REVOCADA, APIK_FECHAREVOCACION, APIK_REVOCADAPOR, APIK_MOTIVOREVOCACION) (sin DELETE: las llaves se revocan, no se borran; no puede cambiar hash, prefijo, cliente ni vencimiento) y SELECT sobre la secuencia; el usuario Oracle de APItarifasOCI recibe solo SELECT sobre la tabla y UPDATE de la columna `APIK_ULTIMOUSO`.
   - Permisos de APItarifasOCI, según el usuario Oracle con el que se conecta:
     - Si APItarifasOCI usa TARIFICADOR, el mismo usuario que Veolia (la instalación actual, `odd/tasks/apikeys.md` L16): solo hace falta `GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR`; el SELECT ya lo recibió TARIFICADOR en este mismo paso y no se repite. En el script principal reemplace el marcador `<USUARIO_APITARIFAS>` de la constante `c_usuario_apitarifas` (último bloque) por `TARIFICADOR`: el bloque otorga solo ese UPDATE. En DBeaver ejecute solo esa sentencia (caso A del paso marcado) y omita los dos `GRANT` con el marcador (caso B).
     - Si usa otro usuario: reemplace el marcador `<USUARIO_APITARIFAS>` (sin los `< >`) por ese usuario; el script principal le otorga SELECT y UPDATE (`APIK_ULTIMOUSO`). En DBeaver son los dos `GRANT` del caso B; si aún no conoce el usuario, omítalos.
     - Con el marcador sin reemplazar, el script principal no otorga nada y muestra `PENDIENTE` (vuelva a ejecutarlo cuando tenga el nombre).
   - Solo crea objetos nuevos y vacíos: no modifica datos existentes ni `AUGE_AUDITORIA` (los tipos `APIKEY_EMITIR` y `APIKEY_REVOCAR` caben en `AUDI_TIPO`, que no tiene CHECK). No necesita respaldo nuevo ni horario especial.
   - Antes de crear nada falla sin cambiar nada con ORA-20900 u ORA-20901; con un usuario de APItarifasOCI que no existe falla con ORA-20902 al final, sin otorgarle nada (ver "Si aparece un error ORA-").
   - Verificaciones: 1, la tabla, sus índices y la secuencia en VEOLIA_SEG; 2, 4 restricciones ENABLED; 3 y 4, permisos exactos de TARIFICADOR en `DBA_TAB_PRIVS` (la 3, INSERT y SELECT de la tabla y SELECT de la secuencia; la 4 debe devolver 0 filas); 4b, permisos por columna de TARIFICADOR en `DBA_COL_PRIVS` (la primera consulta, 4 filas UPDATE de las columnas de revocación, o 5 filas si APItarifasOCI usa TARIFICADOR, con `APIK_ULTIMOUSO`; la segunda debe devolver 0 filas y acepta `APIK_ULTIMOUSO`); 5, dos sinónimos; 6, permisos de APItarifasOCI con otro usuario (una fila SELECT y una fila UPDATE de `APIK_ULTIMOUSO`, o 0 filas si aún no se otorgaron; 0 filas si APItarifasOCI usa TARIFICADOR, porque sus permisos se ven en la 3 y la 4b); 7, tabla vacía (0) en el despliegue.
   - Reversión: si APItarifasOCI usa TARIFICADOR, el `REVOKE UPDATE ... FROM TARIFICADOR` de la reversión completa ya retira también `APIK_ULTIMOUSO`. Para retirar solo ese permiso, Oracle no acepta REVOKE por columna (ORA-01750): `REVOKE UPDATE` retira el UPDATE de todas las columnas, así que a continuación se vuelven a otorgar las 4 de revocación (ver la reversión comentada del script).
   - Aplíquelo antes de desplegar la API de llaves de Veolia (`odd/tasks/apikeys.md` T3) y la lectura de llaves de APItarifasOCI (T5).
13. `F8-T1-SISU_DOBLEFACTOR.sql`: doble factor por usuario (`odd/tasks/doble-factor-por-usuario.md` T1; en DBeaver, `dbeaver/F8-T1-SISU_DOBLEFACTOR.dbeaver.sql`, una sentencia por vez): columna `SISU_DOBLEFACTOR` en `TARIFICADOR.AUGE_SISUSUARIO` (`NUMBER(1)`, 0 por defecto, no nula, restricción `CK_SISU_DOBLEFACTOR` 0/1). El superadministrador decide por usuario si el login pide el segundo factor; todos los usuarios existentes y los nuevos quedan en 0.
   - Luego un `UPDATE` la pone en 1 solo para los usuarios con el segundo factor ACTIVO (`VEOLIA_SEG.AUGE_SEGUNDOFACTOR`, `SEFA_ESTADO = 1`), seguido de un `COMMIT` explícito: sin ese `COMMIT` el cambio de datos no queda guardado (en DBeaver, necesario en Manual Commit). No cambia ninguna otra columna; sin permisos ni sinónimos (la tabla es de TARIFICADOR) y sin respaldo nuevo (reversión: ver la última viñeta).
   - Fuera del horario laboral: los `ALTER TABLE` esperan hasta 30 s (`DDL_LOCK_TIMEOUT = 30`; si no, ORA-00054); el `UPDATE` no tiene ese límite y puede esperar a que un login en curso libere la fila de un usuario: no lo interrumpa a la mitad. Falla sin cambiar nada con ORA-20320 si falta `F3-T2-SEGUNDO_FACTOR.sql`. Se puede repetir: el `UPDATE` solo cambia filas en 0 con segundo factor ACTIVO.
   - Verificaciones: 1, `SISU_DOBLEFACTOR NUMBER 1 N 0`; 2, `CK_SISU_DOBLEFACTOR` ENABLED; 3, usuarios por valor (en 1, los que tenían el segundo factor ACTIVO); 4, 0 filas en la primera ejecución.
   - Despliegue (`odd/tasks/doble-factor-por-usuario.md` T2–T4): desde T2 cada login lee `SISU_DOBLEFACTOR`, así que si la API nueva corre sin la columna todo login falla (ORA-00904). Orden: primero este script, después la API y el frontend juntos, nunca uno solo: para los usuarios con el indicador en 0, validate-credentials devuelve una respuesta nueva (`segundoFactor.requerido: false`) que solo entiende el frontend nuevo.
   - Aplíquelo justo antes de ese despliegue: mientras siga la API anterior (doble factor obligatorio) un usuario puede enrolarse con el indicador en 0; si pasó tiempo, repítalo antes del despliegue.
   - La reversión comentada al final del script (borrar la restricción y la columna) no es segura mientras esa API esté desplegada: revierta primero la API (y el frontend) y solo después, si se decide, la columna.
14. `F9-T1-POLITICACLAVE_CANTIDADES.sql`: política de contraseñas parametrizable (`odd/tasks/politica-clave-parametrizable.md` T1; en DBeaver, `dbeaver/F9-T1-POLITICACLAVE_CANTIDADES.dbeaver.sql`, una sentencia por vez): agrega a `VEOLIA_SEG.AUGE_POLITICACLAVE` el mínimo de números (`POCL_MINNUMEROS`), el mínimo de caracteres especiales (`POCL_MINESPECIALES`) y los intentos fallidos antes del bloqueo (`POCL_INTENTOS`), todos `NUMBER(2)`, no nulos, 3 por defecto, y cambia el valor por defecto de la longitud mínima (`POCL_LONGMIN`) a 15. Restricciones `CK_POCL_MINNUMEROS` y `CK_POCL_MINESPECIALES` (0 o más), `CK_POCL_INTENTOS` (1 a 10) y `CK_POCL_CANTIDADES` (números + especiales no superan la longitud mínima).
   - Migra la fila existente a longitud 15 (si ya era mayor, la conserva), 3 números, 3 especiales y 3 intentos, **una sola vez**: `POCL_INTENTOS` se agrega al final y marca la migración; si ya existe, el script no vuelve a tocar la fila (en DBeaver el `UPDATE` se protege solo: con `POCL_INTENTOS` ya agregada actualiza 0 filas). Se puede repetir.
   - `POCL_NUMEROS` y `POCL_ESPECIAL` (los interruptores sí/no de F2) se conservan y quedan en 1: la API nueva no los lee, pero la API anterior sí, así que sigue funcionando durante el despliegue y después de un rollback de la API. La API nueva los mantiene sincronizados al guardar la política (1 si el mínimo de números o de especiales es mayor que 0, 0 si es 0): después de un rollback, la API anterior exige un número y un especial según lo que configuró el superadministrador.
   - Sin permisos ni sinónimos nuevos (los de F2 cubren las columnas nuevas). Falla sin cambiar nada con ORA-20950 si falta `F2-T2-POLITICACLAVE.sql`.
   - Verificaciones: 1, columnas (las tres nuevas `NUMBER 2 N 3`, `POCL_LONGMIN` con valor por defecto 15); 2, 8 restricciones `CK_POCL_*` ENABLED; 3, la fila `1 | 15 | 3 | 3 | 3 | 1 | 1` después de la primera ejecución (la longitud queda mayor si ya lo era).
   - Aplíquelo antes de desplegar la API de esta funcionalidad: sin las columnas la API nueva aplica la política por defecto (15 caracteres, 3 números, 3 especiales, 3 intentos; con la longitud mínima guardada si es mayor) y no puede guardar cambios de la política (ORA-00904). La API anterior funciona igual con o sin el script.
   - Con la API de esta funcionalidad (`odd/tasks/politica-clave-parametrizable.md` T3, S6), quien ingresa con una contraseña correcta que no cumple la política vigente debe cambiarla en ese ingreso, antes de obtener sesión. Con los valores por defecto de este script, la mayoría de los usuarios existentes deberá cambiarla una vez. No agrega objetos a la base: el cambio usa `SISU_PASS` y `SISU_FECHA_MODIFICACION` de `AUGE_SISUSUARIO`, la auditoría (`CLAVE_CAMBIADA`) y el log de acceso (evento `CAMBIO_CLAVE_OBLIGATORIO`, que cabe en `LOAC_EVENTO` sin restricción CHECK).
15. `F9-T2-SISU_BLOQUEO.sql`: bloqueo de cuentas por intentos fallidos de contraseña (`odd/tasks/politica-clave-parametrizable.md` T2; en DBeaver, `dbeaver/F9-T2-SISU_BLOQUEO.dbeaver.sql`, una sentencia por vez): agrega a `TARIFICADOR.AUGE_SISUSUARIO` el contador de contraseñas incorrectas seguidas (`SISU_INTENTOS_FALLIDOS`, `NUMBER(2)`), la marca de cuenta bloqueada (`SISU_BLOQUEADO`, `NUMBER(1)`, 0/1) y la fecha del bloqueo (`SISU_FECHA_BLOQUEO`, `DATE`), con las restricciones `CK_SISU_INTENTOS_FALLIDOS` (0 o más) y `CK_SISU_BLOQUEADO` (0 o 1).
   - Las dos primeras son no nulas con 0 por defecto: nadie queda bloqueado al aplicarlo. No tiene paso de datos ni `COMMIT`, ni permisos ni sinónimos (la tabla es de TARIFICADOR). Se puede repetir. Fuera del horario laboral (`DDL_LOCK_TIMEOUT = 30`; si no, ORA-00054 sin cambios).
   - La API bloquea la cuenta cuando las contraseñas incorrectas seguidas llegan a los intentos de la política (`POCL_INTENTOS` de `F9-T1-POLITICACLAVE_CANTIDADES.sql`, 3 por defecto); una contraseña correcta vuelve el contador a 0. Solo se desbloquea a mano: un administrador desde Usuarios, u otro superadministrador desde Superadministradores si es una cuenta de superadministrador (queda en la auditoría).
   - Despliegue: aplíquelo **antes** de desplegar la API de esta funcionalidad. Sin estas columnas **no hay bloqueo** por intentos fallidos: la API nueva funciona sin bloqueo por intentos (se pueden probar contraseñas sin límite; lo avisa una vez en el log técnico, ORA-00904) y no puede desbloquear cuentas. Con ellas aplica el bloqueo. La API anterior no las lee.
   - Verificaciones: 1, las tres columnas (`SISU_BLOQUEADO NUMBER 1 N 0`, `SISU_FECHA_BLOQUEO DATE Y`, `SISU_INTENTOS_FALLIDOS NUMBER 2 N 0`); 2, las dos restricciones ENABLED; 3, usuarios por valor del bloqueo (en la primera ejecución, solo `0`).
   - Si ningún administrador puede ingresar para desbloquear una cuenta, el SQL de emergencia está en `docs/deployment-iis.md` (sección 7); anote su ejecución en [BITACORA-BD.md](BITACORA-BD.md).

Después de cada script revise sus consultas de verificación del final: tablas, índices, secuencias y triggers con `OWNER = VEOLIA_SEG` y triggers con `STATUS = ENABLED`; permisos de TARIFICADOR exactamente los indicados arriba; sinónimos de TARIFICADOR apuntando a VEOLIA_SEG.

Aplique los siete antes de desplegar la API de esta rama: sin los scripts de F5 los cambios de usuarios, asignaciones y política fallan sin aplicarse.

**Más adelante**, cuando se decida quién será el primer superadministrador: `F6-T1-SEED_SUPERADMIN.sql`. Pide el `SISU_ID` (variable `SUPERADMIN_SISU_ID`; SQL Developer la solicita si no se definió antes con `DEFINE SUPERADMIN_SISU_ID = <número>`). Solo funciona si todavía no hay ningún superadministrador.

**No ejecutar ahora**: `F4-T3-LOGACCESO_PURGA.sql`. Es la depuración manual de logs con 12 meses o más, conectado como TARIFICADOR_ADMIN sobre `VEOLIA_SEG.AUGE_LOGACCESO`; no corresponde hasta que existan registros vencidos y el cliente lo apruebe.

## DBeaver: una sentencia por vez (carpeta dbeaver/)

En la base de pruebas, ejecutar los scripts completos en DBeaver falló: ORA-00922 (el `ALTER SESSION` quedó unido al bloque PL/SQL), ORA-00933 (varios GRANT enviados juntos) y PLS-00103 (el bloque no compiló). Por eso la carpeta [dbeaver/](dbeaver/) tiene una versión de cada script de despliegue (`<script>.dbeaver.sql`) solo con sentencias simples, sin bloques anónimos ni comandos de SQL*Plus, con los mismos objetos, permisos y sinónimos que el script principal.

- Regla: **una sentencia a la vez**. Ubique el cursor en la sentencia (o selecciónela completa) y pulse **Cmd/Ctrl+Enter**; no use Alt+X.
- Los triggers (`CREATE OR REPLACE TRIGGER`) se seleccionan completos, hasta el `END;` final, y se ejecutan con Cmd/Ctrl+Enter. Si DBeaver muestra el diálogo de parámetros por `:OLD`, elija **Ignore**.
- Estas versiones no comprueban nada por sí solas: ejecute primero sus consultas de comprobación previa. Si una sentencia de creación falla porque el objeto ya existe (ORA-00955, ORA-01430, ORA-02264), ese objeto ya estaba: siga con la siguiente.
- `F4-T3-LOGACCESO_COMENTARIOS_PENDIENTES.dbeaver.sql`: los 4 `COMMENT ON COLUMN` de `VEOLIA_SEG.AUGE_LOGACCESO` que faltan en la base de pruebas (ver [BITACORA-BD.md](BITACORA-BD.md)).
- `F6-T1-SEED_SUPERADMIN.sql` y `F4-T3-LOGACCESO_PURGA.sql` no tienen versión DBeaver.

## DBeaver Community

Script completo con Alt+X (en la base de pruebas falló; prefiera la sección anterior):

1. Abra el script con **File > Open File** y asócielo a la conexión del usuario **TARIFICADOR_ADMIN**, con el selector de conexión activa del editor SQL.
2. Antes de ejecutar, borre del editor las líneas `SET SERVEROUTPUT ON` y `WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK` (son comandos de SQL*Plus/SQL Developer que DBeaver no reconoce), **y no guarde** el archivo: el cambio es solo para esa ejecución y el archivo versionado no cambia. No borre `ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;`: es SQL normal y DBeaver la ejecuta.
3. Para ver los mensajes de `DBMS_OUTPUT` (por ejemplo "Cuenta de solo esquema VEOLIA_SEG creada."), active la salida del servidor en el editor (**Show server output console**, Ctrl+Shift+O) antes de ejecutar.
4. Ejecute el script completo con **Alt+X** (**Execute SQL Script**), no con Ctrl+Enter (que ejecuta una sola sentencia).
5. Si aparece un error, elija **Stop** en el diálogo: no use Retry, Skip/Ignore ni Skip All/Ignore All (el nombre depende de la versión de DBeaver). Luego siga la sección "Si aparece un error ORA-".
6. Los bloques PL/SQL (`DECLARE`/`BEGIN ... END;`) terminan con `/` en una línea sola; no borre esas líneas ni junte el `/` con otra línea, porque DBeaver las usa para separar los bloques.
7. Las consultas de verificación del final se muestran en pestañas de resultados separadas; revíselas como se indica en "Orden de ejecución".

`F6-T1-SEED_SUPERADMIN.sql` usa variables de sustitución de SQL*Plus (`DEFINE`, `&&SUPERADMIN_SISU_ID`, `UNDEFINE`); ejecútelo en SQL Developer o pida instrucciones antes de usarlo en DBeaver.

## Después de verificar el despliegue: borrar los respaldos

Las tablas `BK_` copian los hashes de las contraseñas de los usuarios. Cuando la aplicación funcione con los scripts aplicados (login, usuarios, menú y pantallas de seguridad), bórrelas conectado como TARIFICADOR_ADMIN:

```sql
DROP TABLE TARIFICADOR.BK_AUGE_SISUSUARIO_20261126 PURGE;
DROP TABLE TARIFICADOR.BK_AUGE_MENU_20261126 PURGE;
DROP TABLE TARIFICADOR.BK_AUGE_USUAMENU_20261126 PURGE;
```

## Si la aplicación se conecta como TARIFICADOR_ADMIN

La protección de mínimo privilegio solo aplica cuando la API se conecta como **TARIFICADOR**: en ese caso no puede modificar, borrar ni truncar los logs ni la auditoría, ni deshabilitar sus triggers. Si la API se conecta como TARIFICADOR_ADMIN (como en el entorno local de pruebas del 2026-11-26) u otro usuario con el rol DBA o privilegios ANY, esa protección no aplica: solo quedan los triggers `TRG_LOGACCESO_SOLO_INSERCION` y `TRG_AUDITORIA_SOLO_INSERCION`, que impiden UPDATE y DELETE pero no TRUNCATE ni deshabilitarlos. En ambos casos la aplicación funciona igual: con `CURRENT_SCHEMA = TARIFICADOR` (`backend/Veolia.Api/Shared/Data/OracleConnectionFactory.cs`) los nombres sin esquema se resuelven por los sinónimos de TARIFICADOR.

Si la API se conecta como TARIFICADOR y aparece `ORA-01031: privilegios insuficientes` o `ORA-00942: la tabla o vista no existe` en logs, auditoría o política, faltan los permisos o el sinónimo (sin el permiso SELECT sobre la tabla Oracle responde ORA-00942, no ORA-01031): revise las verificaciones de permisos y sinónimos del script correspondiente.

## Si aparece un error ORA-

1. No siga con el script siguiente. Si SQL Developer cerró la conexión al detenerse el script, vuelva a conectarse antes de reintentar. En DBeaver, elija **Stop** y no ejecute el resto del script.
2. Envíe:
   - el nombre del script;
   - el texto completo del error tal como sale en "Script Output" (SQL Developer) o en el diálogo de error / pestaña de salida (DBeaver): la línea `ORA-xxxxx` y las siguientes (por ejemplo `ORA-06512` con el número de línea);
   - el último mensaje que apareció antes del error (por ejemplo "Tabla ... creada" o "ya existia");
   - el usuario con el que estaba conectado (debe ser TARIFICADOR_ADMIN) y el resultado de las verificaciones 3 y 4 de `F0-T5-ESQUEMA_VEOLIA_SEG.sql`.
3. No envíe contraseñas, cadenas de conexión ni archivos del wallet.

Errores esperables:

| Error | Causa |
|---|---|
| ORA-20700 | No existe el esquema TARIFICADOR de la aplicación (F0 no creó nada): revise que está conectado a la base correcta. |
| ORA-20701, ORA-20702 | VEOLIA_SEG ya existe pero no es una cuenta sin contraseña (`AUTHENTICATION_TYPE` distinto de `NONE`) o su `DEFAULT_TABLESPACE` no es `USERS`: F0 no cambió nada. Envíe la verificación 1 de F0. |
| ORA-20400, ORA-20500, ORA-20620 | Falta VEOLIA_SEG: ejecutar primero `F0-T5-ESQUEMA_VEOLIA_SEG.sql`. |
| ORA-20403, ORA-20502, ORA-20622 | TARIFICADOR ya tiene una tabla o secuencia con ese nombre (de un intento anterior); no se cambió nada. Envíe el resultado de la verificación 4 de F0. |
| ORA-00904 `SISU_SUPERADMIN` | Falta `F6-T1-SISU_SUPERADMIN.sql` (por ejemplo, al cargar el superadministrador). |
| ORA-00955 | Ya existe otro objeto con ese nombre (por ejemplo una tabla `BK_` creada antes o un objeto de un intento anterior): envíe la verificación 4 de F0 y el resultado de `SELECT OWNER, OBJECT_NAME, OBJECT_TYPE FROM ALL_OBJECTS WHERE OWNER IN ('TARIFICADOR', 'VEOLIA_SEG') AND OBJECT_NAME LIKE '%AUGE%' ORDER BY OWNER, OBJECT_NAME;`. En las versiones de `dbeaver/` puede indicar solo que el objeto ya estaba creado. |
| ORA-01031 | Al usuario conectado le falta un privilegio (¿está conectado como TARIFICADOR_ADMIN y conserva el rol DBA?): envíe la verificación 3 de F0 (incluye DELETE ANY TABLE, que solo necesita la depuración `F4-T3-LOGACCESO_PURGA.sql`). |
| ORA-00959 | No existe el tablespace indicado: F0 usa `USERS`, el tablespace por defecto de TARIFICADOR. Envíe el resultado de `SELECT TABLESPACE_NAME FROM DBA_TABLESPACES;`. |
| ORA-01950 | VEOLIA_SEG no tiene cuota en `USERS`: vuelva a ejecutar `F0-T5-ESQUEMA_VEOLIA_SEG.sql` (su `ALTER USER` vuelve a otorgar la cuota) y envíe su verificación 2. |
| ORA-00054 | `TARIFICADOR.AUGE_SISUSUARIO` siguió ocupada más de 30 segundos: reintente fuera del horario laboral. En `F1-T2-ROLES.sql` los objetos creados antes de la clave foránea que falló pueden quedar creados: vuelva a ejecutar el script (o, en DBeaver, repita desde la sentencia que falló) y complete el resto. |
| ORA-20601, ORA-20602 | Carga del superadministrador: ya existe uno, o el `SISU_ID` no existe o está inactivo. |
| ORA-20621 | El `MENU_ID` 205 ya lo usa otra opción de menú. |
| ORA-20300, ORA-20301 | Doble factor (`F3-T2-SEGUNDO_FACTOR.sql`), no se cambió nada: 20300, falta VEOLIA_SEG (ejecutar primero `F0-T5-ESQUEMA_VEOLIA_SEG.sql`); 20301, TARIFICADOR ya tiene `AUGE_SEGUNDOFACTOR`, `AUGE_CODIGORECUPERACION` o `SAUGE_CODIGORECUPERACION` como tabla u otro objeto. Envíe la comprobación previa 2 de `dbeaver/F3-T2-SEGUNDO_FACTOR.dbeaver.sql`. |
| ORA-20950 | Política de contraseñas parametrizable (`F9-T1-POLITICACLAVE_CANTIDADES.sql`): no existe `VEOLIA_SEG.AUGE_POLITICACLAVE`; ejecute primero `F2-T2-POLITICACLAVE.sql`. No se cambió nada. |
| ORA-20320 | Doble factor por usuario (`F8-T1-SISU_DOBLEFACTOR.sql`): no existe `VEOLIA_SEG.AUGE_SEGUNDOFACTOR`; ejecute primero `F3-T2-SEGUNDO_FACTOR.sql`. No se cambió nada. |
| ORA-20900, ORA-20901, ORA-20902 | Llaves de API (`F7-T2-APIKEYS.sql`): 20900, falta VEOLIA_SEG (ejecutar primero `F0-T5-ESQUEMA_VEOLIA_SEG.sql`), no se cambió nada; 20901, TARIFICADOR ya tiene `AUGE_APIKEY` o `SAUGE_APIKEY` como tabla u otro objeto, no se cambió nada (envíe la comprobación previa 2 de `dbeaver/F7-T2-APIKEYS.dbeaver.sql`); 20902, no existe el usuario de APItarifasOCI escrito en `c_usuario_apitarifas`: la tabla, la secuencia, los permisos de TARIFICADOR y los sinónimos ya quedaron creados y a ese usuario no se le otorgó nada; corrija el nombre y vuelva a ejecutar el script. |
| ORA-20811, ORA-20812 | Menú Roles (`F1-T2b-MENU_ROLES.sql`), no se cambió nada: 20811, el `MENU_ID` 206 ya lo usa otra opción de menú; 20812, no existe la opción 204 "Usuarios". Envíe el resultado de la comprobación previa de `dbeaver/F1-T2b-MENU_ROLES.dbeaver.sql`. |
| ORA-20801, ORA-20802, ORA-20803 | Roles (`F1-T2-ROLES.sql`), no se cambió nada: 20801, `AUGE_ROL`, `AUGE_ROLMENU`, `AUGE_USUAROL` o `SAUGE_ROL` ya existe en TARIFICADOR como otro tipo de objeto; 20802, ya hay una tabla con ese nombre sin las columnas de roles; 20803, `AUGE_MENU.MENU_ID` o `AUGE_SISUSUARIO.SISU_ID` no es clave. Envíe la comprobación previa 1 o 2 de `dbeaver/F1-T2-ROLES.dbeaver.sql`. |

## Opcional: retirar privilegios del usuario administrador

`DBA_SYS_PRIVS` (consultado el 2026-11-26, ver [BITACORA-BD.md](BITACORA-BD.md)) muestra que `TARIFICADOR_ADMIN` tiene SELECT ANY TABLE otorgado directamente. Su rol DBA ya incluye SELECT ANY TABLE y todo lo que piden estos scripts (la verificación 3 de F0 lee `SESSION_PRIVS`, que cuenta los privilegios de los roles), así que el privilegio directo es redundante: retirarlo es solo limpieza y es opcional.

**No retire el rol DBA** de TARIFICADOR_ADMIN: estos scripts y la API, si se conecta con ese usuario, lo necesitan (o los privilegios equivalentes).

Si decide retirar el privilegio directo, ejecute con un usuario administrador:

```sql
REVOKE SELECT ANY TABLE FROM TARIFICADOR_ADMIN;
```
