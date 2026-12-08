# Requerimientos: Seguridad y control de accesos

| Campo | Valor |
|---|---|
| Versión | 1.0 |
| Fecha | 2026-11-20 |
| Estado | Pendiente de aprobación |

**Propósito.** Este documento describe los requerimientos de seis funcionalidades nuevas de seguridad y control de accesos solicitadas por el cliente: roles, contraseñas seguras, doble factor de autenticación, registro de accesos, auditoría de cambios y perfil superadmin. Se entrega para su revisión y aprobación; ninguna funcionalidad se desarrollará sin la aprobación expresa de la sección 12.

## 1. Resumen ejecutivo

Se proponen seis funcionalidades, más un bloque transversal de pruebas, regresión y despliegue. El doble factor (F3) fue solicitado "de ser posible"; se propone el método TOTP, que no requiere servicios externos ni costos recurrentes. Si el cliente decide aplazarlo, el resto de funcionalidades se entrega en 17–24 días.

| ID | Funcionalidad | Descripción corta | Esfuerzo estimado |
|---|---|---|---|
| F1 | Roles | Crear roles que agrupan funcionalidades (menús) y asignarlos a usuarios. | 5–7 días (40–56 h) |
| F2 | Contraseñas seguras (Módulo de Seguridad) | Política de contraseña configurable: longitud mínima 10, números y carácter especial. | 2–3 días (16–24 h) |
| F3 | Doble factor de autenticación (TOTP) | Segundo código generado desde una app autenticadora, con códigos de recuperación. | 5–7 días (40–56 h) |
| F4 | Logs de acceso | Registro y consulta de inicios de sesión, fallos, cierres de sesión y eventos de doble factor. | 3–4 días (24–32 h) |
| F5 | Auditoría de cambios y fechas de usuario | Fechas de creación, último cambio y desactivación del usuario; historial de cambios de roles. | 3–4 días (24–32 h) |
| F6 | Perfil Superadmin | Perfil exclusivo, independiente de menús y roles, único con acceso a los logs de acceso (F4) y a la auditoría (F5). | 1–2 días (8–16 h) |
| T | Transversal | Pruebas, regresión del login y despliegue. | 3–4 días (24–32 h) |
| | **Total con F3 (2FA)** | | **22–31 días (176–248 h)** |
| | **Total sin F3 (2FA)** | | **17–24 días (136–192 h)** |

> **Nota sobre la estimación.** Es una estimación manual para **un desarrollador**, con jornada de 8 horas por día, y asume los supuestos listados en la sección 10. Cambios en el alcance o en las decisiones pendientes (sección 11) modifican el esfuerzo.

## 2. Situación actual

Stack: frontend Angular, API .NET (Dapper) y base de datos Oracle.

- **Autenticación:** el inicio de sesión usa JWT. Las contraseñas se almacenan con hash bcrypt (factor de trabajo 10). La tabla `AUGE_DEADTOKEN` guarda los tokens invalidados al cerrar sesión.
- **Usuarios:** la tabla `AUGE_SISUSUARIO` solo contiene `SISU_ID`, `SISU_NOMBRES`, `SISU_APELLIDOS`, `SISU_CORREO`, `SISU_PASS` y `SISU_ESTADO`. **No existe** fecha de creación, de último cambio ni de desactivación.
- **Permisos:** se asignan directamente a cada usuario: ítems de menú mediante `AUGE_USUAMENU` (`AUGE_MENU` es un árbol), sistemas mediante `AUGE_USUASISTEMA` y asignaciones de APS. **No existen roles.**
- **Contraseñas:** existen una pantalla de cambio de contraseña y un restablecimiento por parte del administrador. No hay una política de contraseña definida más allá de lo existente.
- **Trazabilidad:** **no existe** registro de accesos (inicios de sesión) ni auditoría de cambios de permisos.

## 3. F1 — Roles

### Objetivo
Permitir agrupar funcionalidades (ítems de menú) en roles y asignarlos a los usuarios, en lugar de asignar permisos uno por uno.

### Alcance (incluye)
- Crear, editar y desactivar roles.
- Asociar a cada rol un conjunto de ítems del árbol `AUGE_MENU`.
- Asignar uno o varios roles a un usuario (según decisión D1).
- Pantalla de administración de roles y asignación de roles en la pantalla de usuarios.
- Compatibilidad con los permisos directos existentes.

### Fuera de alcance
- Control de acciones por endpoint (crear/editar/borrar); el control es a nivel de menú (ver D2).
- Cambios en la asignación de sistemas (`AUGE_USUASISTEMA`) y de APS, que se mantienen como están.

### Requerimientos funcionales

| ID | Requerimiento |
|---|---|
| RF-F1-1 | El administrador puede crear un rol con nombre único (sin distinguir mayúsculas) y descripción opcional. Un nombre duplicado se rechaza con un mensaje claro. |
| RF-F1-2 | El administrador puede editar el nombre, la descripción y los ítems de menú de un rol. |
| RF-F1-3 | El administrador puede seleccionar los ítems de menú de un rol mediante el árbol `AUGE_MENU`. |
| RF-F1-4 | El administrador puede desactivar y reactivar un rol. |
| RF-F1-5 | Un rol asignado a al menos un usuario no puede eliminarse; solo puede desactivarse. |
| RF-F1-6 | Un rol desactivado deja de otorgar acceso a todos los usuarios que lo tienen, de forma inmediata en el siguiente inicio de sesión o consulta de menú. |
| RF-F1-7 | El administrador puede asignar y retirar roles a un usuario desde la pantalla de usuarios. |
| RF-F1-8 | Los permisos efectivos de un usuario son la unión de los permisos de sus roles activos y de sus permisos directos existentes. |
| RF-F1-9 | La pantalla de roles lista los roles con su estado y el número de usuarios asignados. |
| RF-F1-10 | Solo los administradores pueden acceder a la gestión de roles. |

### Reglas de negocio
- La migración no modifica los permisos directos: todo usuario existente conserva exactamente el mismo acceso tras el despliegue.
- Retirar un rol a un usuario no elimina sus permisos directos.
- Un permiso otorgado por dos vías (rol y directo, o dos roles) se cuenta una sola vez.

### Requerimientos no funcionales
- **Seguridad:** los endpoints de gestión de roles validan en el servidor que el solicitante es administrador.
- **Rendimiento:** el cálculo de permisos efectivos no incrementa de forma perceptible el tiempo de inicio de sesión ni de carga del menú.
- **Retención:** los roles desactivados se conservan; no se eliminan físicamente.
- **Compatibilidad:** los usuarios y permisos existentes siguen funcionando sin cambios.

### Criterios de aceptación
- **Dado** un usuario con permisos directos existentes, **cuando** se despliega F1, **entonces** ve exactamente el mismo menú que antes.
- **Dado** un rol con los ítems A y B asignado a un usuario sin permisos directos, **cuando** inicia sesión, **entonces** ve A y B.
- **Dado** un usuario con permiso directo C y un rol con A, **cuando** inicia sesión, **entonces** ve A y C.
- **Dado** un rol asignado a usuarios, **cuando** se intenta eliminar, **entonces** el sistema lo impide y ofrece desactivarlo.
- **Dado** un rol desactivado, **cuando** el usuario vuelve a iniciar sesión, **entonces** ya no ve los ítems que solo ese rol le otorgaba.
- **Dado** un usuario no administrador, **cuando** intenta acceder a la gestión de roles, **entonces** recibe acceso denegado.

### Decisiones que requiere el cliente
- **D1.** ¿Un usuario tiene un solo rol o varios? *Propuesta: varios roles por usuario.*
- **D2.** ¿Los roles también controlan acciones (crear/editar/borrar) en los endpoints? *Propuesta: no; solo a nivel de menú. Extenderlo suma aproximadamente 1–2 semanas.*

## 4. F2 — Contraseñas seguras (Módulo de Seguridad)

### Objetivo
Garantizar contraseñas robustas mediante una política configurable por el administrador desde un "Módulo de Seguridad".

> **Actualización (2026-12-07, `odd/tasks/politica-clave-parametrizable.md`):** la política pasa a cantidades configurables por el superadministrador desde el Módulo de Seguridad: longitud mínima (por defecto 15, entre 10 y 72), mínimo de números y mínimo de caracteres especiales (por defecto 3 cada uno; 0 = no se exige; su suma no puede superar la longitud mínima) e intentos fallidos antes del bloqueo de la cuenta (por defecto 3, entre 1 y 10). Reemplaza los interruptores de RF-F2-3 y RF-F2-4 y el valor por defecto 10 de RF-F2-2 (el piso de 10 se mantiene). Los mensajes de error indican las cantidades (por ejemplo, "debe incluir al menos 3 números"). El bloqueo por intentos fallidos, fuera de alcance en D4, se incorpora en esa funcionalidad.

### Alcance (incluye)
- Pantalla de administración "Módulo de Seguridad".
- Parámetro de longitud mínima (por defecto y mínimo del sistema: 10 caracteres).
- Interruptores para exigir números y exigir carácter especial ("activación de incluir números y caractere especial").
- Aplicación de la política en registro de usuario, cambio de contraseña y restablecimiento por el administrador, en backend y frontend.
- Indicador de fortaleza y mensajes de error claros.
- Auditoría de los cambios de parámetros (ver F5).

### Fuera de alcance (por defecto)
- Expiración de contraseña, historial de contraseñas y bloqueo por intentos fallidos (ver D4).
- Modificación de los hashes de contraseñas existentes.

### Requerimientos funcionales

| ID | Requerimiento |
|---|---|
| RF-F2-1 | Existe una pantalla "Módulo de Seguridad" accesible solo para administradores. |
| RF-F2-2 | La pantalla permite definir la longitud mínima de contraseña; el valor por defecto es 10 y no se acepta un valor menor a 10. |
| RF-F2-3 | La pantalla permite activar o desactivar la exigencia de al menos un número. |
| RF-F2-4 | La pantalla permite activar o desactivar la exigencia de al menos un carácter especial. |
| RF-F2-5 | La política se valida en el servidor al registrar un usuario, al cambiar la contraseña y al restablecerla por el administrador; una contraseña que no cumple se rechaza sin modificar la contraseña almacenada. |
| RF-F2-6 | El frontend valida la misma política antes de enviar y muestra qué requisitos faltan. |
| RF-F2-7 | Las pantallas de registro, cambio y restablecimiento muestran un indicador de fortaleza de la contraseña. |
| RF-F2-8 | Los mensajes de error indican con precisión qué regla no se cumple (longitud, número, carácter especial). |
| RF-F2-9 | Cada cambio de un parámetro de la política queda registrado en la auditoría (F5) con valor anterior y nuevo, usuario y fecha-hora. |

### Reglas de negocio
- Un cambio de política aplica solo a contraseñas nuevas; los hashes existentes no se tocan. **Actualizado (odd/tasks/politica-clave-parametrizable.md S6, decisión "Forzar cambio en el próximo login"):** quien ingresa con una contraseña correcta que no cumple la política vigente debe cambiarla en ese ingreso, antes de obtener sesión; la nueva debe cumplir la política vigente y ser distinta de la actual. Si la cuenta tiene doble factor, el cambio se pide recién después de un código válido (T3b).
- El servidor es la autoridad: la validación del frontend es una ayuda, no una garantía.
- El mínimo de 10 caracteres es un piso del sistema y no puede reducirse desde la pantalla.

### Requerimientos no funcionales
- **Seguridad:** la contraseña nunca se registra en logs ni en auditoría; se sigue usando bcrypt para el almacenamiento.
- **Rendimiento:** la lectura de la política no agrega una latencia perceptible al cambio de contraseña.
- **Retención:** el historial de cambios de parámetros se conserva según F5.
- **Compatibilidad:** los usuarios existentes conservan su contraseña actual; si no cumple la política vigente, el ingreso les pide cambiarla antes de entrar (S6 de odd/tasks/politica-clave-parametrizable.md).

### Criterios de aceptación
- **Dado** longitud mínima 10, **cuando** un usuario cambia su contraseña a una de 9 caracteres, **entonces** se rechaza con un mensaje que indica la longitud mínima.
- **Dado** "exigir números" activo, **cuando** la contraseña no contiene números, **entonces** se rechaza indicando el motivo.
- **Dado** "exigir carácter especial" activo, **cuando** la contraseña no contiene uno, **entonces** se rechaza indicando el motivo.
- **Dado** un administrador, **cuando** intenta fijar la longitud mínima en 8, **entonces** el sistema lo impide.
- **Dado** una solicitud directa al API con una contraseña que incumple la política, **cuando** se envía, **entonces** el servidor la rechaza.
- **Dado** un usuario existente con una contraseña anterior que no cumple la política, **cuando** inicia sesión, **entonces** accede normalmente.
- **Dado** un cambio de parámetro, **cuando** se guarda, **entonces** aparece un registro en la auditoría con valor anterior y nuevo.

### Decisiones que requiere el cliente
- **D3.** ¿Qué caracteres se consideran "especiales"? *Propuesta: cualquier carácter que no sea letra ni número.*
- **D4.** ¿Se desean extras opcionales: expiración, historial de contraseñas o bloqueo tras intentos fallidos? *Propuesta: no incluidos. El bloqueo por intentos fallidos suma aproximadamente 3–5 días.*

## 5. F3 — Doble factor de autenticación

> **Solicitado "de ser posible".** Se recomienda el método TOTP descrito a continuación. Si el cliente decide aplazar esta funcionalidad, el resto se entrega en 17–24 días.

### Objetivo
Exigir un segundo factor además de la contraseña para reducir el riesgo de acceso no autorizado.

### Método propuesto: TOTP
TOTP (RFC 6238) es un código de 6 dígitos que cambia cada 30 segundos. Es compatible con Google Authenticator, Microsoft Authenticator, Authy y 1Password.

- **No requiere** ningún servicio, cuenta ni clave de API de Google, ni genera costo recurrente.
- Funciona sin conexión en el teléfono del usuario.
- Se implementa con librerías de código abierto (por ejemplo Otp.NET y QRCoder).
- El reloj del servidor debe estar sincronizado por NTP.
- El secreto de cada usuario se almacena cifrado.

### Alcance (incluye)
- Enrolamiento mediante código QR y confirmación con un primer código.
- Solicitud del segundo código en el inicio de sesión.
- Códigos de recuperación de un solo uso.
- Desactivación y regeneración por el usuario; restablecimiento por el administrador.
- Limitación de intentos y registro de eventos (F4).

### Fuera de alcance
- Inicio de sesión con Google (SSO): es un tema distinto.
- Correo electrónico o SMS como segundo factor, salvo que el cliente lo elija (ver D5).
- Llaves físicas y biometría.

### Requerimientos funcionales

| ID | Requerimiento |
|---|---|
| RF-F3-1 | El usuario puede iniciar el enrolamiento desde su perfil: el sistema muestra un código QR (y la clave en texto) para su app autenticadora. |
| RF-F3-2 | El doble factor solo se activa cuando el usuario ingresa un primer código válido; un enrolamiento sin confirmar no exige código en el login. |
| RF-F3-3 | Al activar el doble factor se generan 10 códigos de recuperación de un solo uso, mostrados una única vez. |
| RF-F3-4 | En el login, tras validar usuario y contraseña, un usuario con 2FA activo debe ingresar el código de su app antes de iniciar sesión. |
| RF-F3-5 | El JWT solo se emite cuando ambos factores son válidos; tras la contraseña correcta y antes del segundo factor no se emite ningún token de acceso. |
| RF-F3-6 | Un código de recuperación válido permite el acceso una sola vez y queda invalidado. |
| RF-F3-7 | El usuario puede desactivar el doble factor o regenerar sus códigos de recuperación confirmando con su contraseña y un código válido; al regenerar, los códigos anteriores quedan invalidados. |
| RF-F3-8 | El administrador puede restablecer el doble factor de un usuario (por pérdida del dispositivo); el usuario deberá enrolarse de nuevo. |
| RF-F3-9 | Los intentos fallidos del segundo factor se registran en los logs de acceso (F4) con motivo "segundo factor inválido". |
| RF-F3-10 | Tras 5 intentos fallidos consecutivos de código en 10 minutos, el sistema rechaza nuevos intentos de ese usuario durante 5 minutos (valores ajustables). |
| RF-F3-11 | Un mismo código TOTP no puede utilizarse dos veces. |

### Reglas de negocio
- El código se valida con una ventana de tolerancia (ver D6).
- Los reinicios de 2FA por el administrador quedan registrados (F4/F5).
- Los usuarios sin 2FA activo continúan con el flujo actual salvo que se defina obligatoriedad (D5).

### Requerimientos no funcionales
- **Seguridad:** el secreto TOTP se almacena cifrado; los códigos de recuperación se almacenan con hash; ni secretos ni códigos se escriben en logs.
- **Rendimiento:** la verificación del segundo factor no agrega una latencia perceptible al inicio de sesión.
- **Retención:** los eventos de 2FA siguen la retención de los logs de acceso (F4).
- **Compatibilidad:** funciona con las apps autenticadoras listadas y no depende de servicios externos. Requiere reloj del servidor sincronizado por NTP.

### Criterios de aceptación
- **Dado** un usuario con 2FA activo, **cuando** ingresa usuario y contraseña correctos, **entonces** el sistema pide el código y no entrega token hasta validarlo.
- **Dado** un código TOTP vigente, **cuando** se ingresa, **entonces** el acceso se concede.
- **Dado** un código incorrecto, **cuando** se ingresa, **entonces** se rechaza y se registra el evento en F4.
- **Dado** un código de recuperación, **cuando** se usa dos veces, **entonces** la segunda vez se rechaza.
- **Dado** 5 intentos fallidos consecutivos, **cuando** se hace un sexto intento, **entonces** se rechaza por limitación de intentos.
- **Dado** un usuario cuyo 2FA fue restablecido por el administrador, **cuando** inicia sesión, **entonces** entra solo con contraseña y se le invita a enrolarse de nuevo (o se le exige, según D5).
- **Dado** el enrolamiento iniciado sin confirmar el primer código, **cuando** el usuario inicia sesión, **entonces** no se le pide código.

### Decisiones que requiere el cliente
- **D5.** ¿El doble factor es obligatorio para todos, obligatorio por rol u opcional? *Propuesta: opcional, con posibilidad de hacerlo obligatorio por rol en una fase posterior.*
- **D6.** Ventana de tolerancia del código (desfase de reloj). *Propuesta: ±1 intervalo de 30 segundos.*
- **D7.** ¿Se acepta TOTP como método? Alternativas y dependencias externas:

| Alternativa | Dependencia externa | Observación |
|---|---|---|
| **TOTP (propuesto)** | Ninguna | Sin costo recurrente; funciona sin conexión. |
| Código por correo electrónico | Servicio SMTP/correo | Depende de la disponibilidad del correo. |
| SMS | Proveedor (por ejemplo Twilio), costo por mensaje | No recomendado. |

- **D8.** ¿Se incluye F3 en esta fase o se aplaza a una fase 2? *Propuesta: incluirlo. Si se aplaza, el resto se entrega en 17–24 días.*

## 6. F4 — Logs de acceso

### Objetivo
Registrar y permitir consultar los eventos de acceso a la aplicación.

### Alcance (incluye)
- Registro de inicios de sesión exitosos, fallidos, cierres de sesión y eventos de doble factor.
- Pantalla de consulta con filtros, paginación y exportación.

### Fuera de alcance
- Registro de acciones de negocio dentro de los módulos (solo accesos).
- Alertas o notificaciones automáticas ante intentos sospechosos.

### Requerimientos funcionales

| ID | Requerimiento |
|---|---|
| RF-F4-1 | Se registra cada inicio de sesión exitoso. |
| RF-F4-2 | Se registra cada inicio de sesión fallido con uno de estos motivos: usuario inexistente, contraseña incorrecta, usuario inactivo, segundo factor inválido. |
| RF-F4-3 | Se registra cada cierre de sesión. |
| RF-F4-4 | Si F3 está incluido, se registran los eventos de 2FA: activación, desactivación, regeneración de códigos, uso de código de recuperación, restablecimiento por el administrador y limitación de intentos. |
| RF-F4-5 | Cada registro contiene: fecha-hora, usuario o correo intentado, resultado, motivo, dirección IP y user-agent. |
| RF-F4-6 | Nunca se almacenan contraseñas ni códigos de verificación, ni correctos ni incorrectos. |
| RF-F4-7 | La pantalla de consulta permite filtrar por rango de fechas, usuario y resultado, con paginación. |
| RF-F4-8 | Los resultados filtrados pueden exportarse a Excel o CSV. |
| RF-F4-9 | Solo los superadministradores (F6) pueden ver y exportar los logs; un administrador que no es superadministrador recibe acceso denegado. |
| RF-F4-10 | Si el registro de un evento falla, el login o logout continúa sin bloqueo y el error se registra en el log técnico del servidor. |

### Reglas de negocio
- Los registros son de solo inserción: la aplicación no permite editarlos ni eliminarlos.
- Un intento con usuario inexistente se registra con el correo digitado, sin asociarlo a ningún usuario.

### Requerimientos no funcionales
- **Seguridad:** acceso restringido a superadministradores (F6), validado en el servidor.
- **Rendimiento:** el registro no agrega una latencia perceptible al login; las consultas filtradas por fecha responden con paginación sobre volúmenes de uso normal (la tabla se indexa por fecha y usuario).
- **Retención:** conservar 12 meses (ver D9); pasado el plazo, los registros se archivan o depuran con un proceso definido.
- **Compatibilidad:** el flujo actual de login y logout (JWT, `AUGE_DEADTOKEN`) se mantiene.

### Criterios de aceptación
- **Dado** un login correcto, **cuando** se completa, **entonces** existe un registro "exitoso" con fecha-hora, usuario, IP y user-agent.
- **Dado** un correo inexistente, **cuando** se intenta ingresar, **entonces** existe un registro "fallido" con motivo "usuario inexistente".
- **Dado** una contraseña incorrecta, un usuario inactivo o un segundo factor inválido, **cuando** se intenta ingresar, **entonces** el registro refleja el motivo correspondiente.
- **Dado** un cierre de sesión, **cuando** se ejecuta, **entonces** queda registrado.
- **Dado** cualquier evento, **cuando** se revisa el registro, **entonces** no contiene contraseña ni código.
- **Dado** un superadministrador, **cuando** filtra por fecha, usuario y resultado, **entonces** ve solo los registros coincidentes, paginados, y puede exportarlos.
- **Dado** un usuario que no es superadministrador (incluido un administrador), **cuando** intenta consultar o exportar los logs, **entonces** recibe acceso denegado.
- **Dado** una falla simulada al escribir el log, **cuando** un usuario inicia sesión, **entonces** el acceso se concede.

### Decisiones que requiere el cliente
- **D9.** Período de retención de los logs. *Propuesta: 12 meses.*

## 7. F5 — Auditoría de cambios y fechas de usuario

### Objetivo
Dar trazabilidad al ciclo de vida de los usuarios y a los cambios en la configuración de roles.

### Alcance (incluye)
- Nuevas fechas en el usuario: creación, último cambio y desactivación.
- Visualización de estas fechas en la pantalla de usuarios.
- Tabla de auditoría para cambios en roles y en asignaciones de roles a usuarios, y en parámetros del Módulo de Seguridad (F2).
- Pantalla de consulta de auditoría con filtros.

### Fuera de alcance
- Auditoría de datos de negocio de otros módulos.
- Reconstrucción de fechas históricas que el sistema nunca registró.

### Requerimientos funcionales

| ID | Requerimiento |
|---|---|
| RF-F5-1 | La tabla de usuarios incorpora fecha de creación, fecha de último cambio y fecha de desactivación. |
| RF-F5-2 | Al crear un usuario se registra la fecha de creación. |
| RF-F5-3 | Al modificar datos del usuario, su estado, su contraseña o sus roles, se actualiza la fecha de último cambio. |
| RF-F5-4 | Al desactivar un usuario se registra la fecha de desactivación. |
| RF-F5-5 | Al reactivar un usuario, la fecha de desactivación se limpia y el evento de reactivación queda en la auditoría (ver D11). |
| RF-F5-6 | La pantalla de usuarios muestra fecha de creación, último cambio y desactivación. Para usuarios existentes sin fecha de creación se muestra "No disponible" (ver D10). |
| RF-F5-7 | Se registra en una tabla de auditoría cada creación, edición, activación y desactivación de roles, y cada asignación o retiro de roles a un usuario. |
| RF-F5-8 | Cada registro de auditoría contiene: quién realizó el cambio, qué cambió, valor anterior, valor nuevo y fecha-hora. |
| RF-F5-9 | Los cambios en parámetros del Módulo de Seguridad (F2) se registran con el mismo formato. |
| RF-F5-10 | La pantalla de consulta de auditoría permite filtrar por fecha, usuario que realizó el cambio y tipo de cambio, con paginación. |
| RF-F5-11 | Solo los superadministradores (F6) pueden consultar y exportar la auditoría; un administrador que no es superadministrador recibe acceso denegado. |

### Reglas de negocio
- Los registros de auditoría son de solo inserción: la aplicación no ofrece edición ni eliminación.
- Los usuarios existentes no tienen fecha de creación en el sistema actual; esta no se inventa (ver D10).
- Desactivar un usuario no elimina su historial.

### Requerimientos no funcionales
- **Seguridad:** acceso restringido a superadministradores (F6), validado en el servidor; los valores auditados nunca incluyen contraseñas ni secretos.
- **Rendimiento:** la auditoría se escribe en la misma operación que el cambio, sin demora perceptible; las consultas usan filtros indexados y paginación.
- **Retención:** la auditoría se conserva mientras el cliente no defina otro plazo (ver D9 como referencia).
- **Compatibilidad:** las nuevas columnas son opcionales para los registros existentes y no alteran las consultas actuales sobre `AUGE_SISUSUARIO`.

### Criterios de aceptación
- **Dado** un usuario nuevo, **cuando** se crea, **entonces** su fecha de creación y de último cambio quedan registradas.
- **Dado** un usuario existente anterior a la migración, **cuando** se consulta, **entonces** la fecha de creación aparece como "No disponible" (o el valor por defecto elegido en D10).
- **Dado** un usuario desactivado, **cuando** se consulta, **entonces** se muestra su fecha de desactivación.
- **Dado** un usuario reactivado, **cuando** se consulta, **entonces** la fecha de desactivación sigue la regla definida en D11.
- **Dado** un cambio en los ítems de un rol, **cuando** se guarda, **entonces** hay un registro con autor, valor anterior, valor nuevo y fecha-hora.
- **Dado** la asignación de un rol a un usuario, **cuando** se guarda, **entonces** queda un registro de auditoría.
- **Dado** la aplicación, **cuando** se revisan sus pantallas y endpoints, **entonces** no existe forma de editar o eliminar registros de auditoría.
- **Dado** un superadministrador, **cuando** consulta la auditoría con filtros, **entonces** ve los registros coincidentes, paginados.
- **Dado** un usuario que no es superadministrador (incluido un administrador), **cuando** intenta consultar la auditoría, **entonces** recibe acceso denegado.

### Decisiones que requiere el cliente
- **D10.** Valor de la fecha de creación para usuarios existentes. *Propuesta: "No disponible".* Alternativa: usar la fecha de la migración como valor por defecto, indicándolo.
- **D11.** Regla al reactivar un usuario. *Propuesta: limpiar la fecha de desactivación y conservar el historial del evento en la auditoría.*

## 8. F6 — Perfil Superadmin

### Objetivo
Reservar la consulta de los logs de acceso (F4) y de la auditoría (F5) a un perfil superadministrador, distinto del administrador actual, para que quien administra usuarios y permisos no pueda revisar ni exportar el rastro de sus propias acciones.

### Alcance (incluye)
- Indicador propio de superadministrador en el usuario (`AUGE_SISUSUARIO`), independiente de los ítems de menú y de los roles de F1.
- Pantalla exclusiva del superadministrador para otorgar y retirar el perfil a otros usuarios.
- Script de despliegue que carga el primer superadministrador.
- Restricción de la consulta y exportación de F4 y F5 al superadministrador.
- Registro de las asignaciones y retiros del perfil en la auditoría (F5) y de los inicios de sesión del superadministrador en los logs de acceso (F4).

### Fuera de alcance
- Gestión de roles (F1), Módulo de Seguridad (F2) y restablecimiento del doble factor (F3): siguen a cargo de los administradores.
- Otros niveles o jerarquías de perfiles adicionales.

### Requerimientos funcionales

| ID | Requerimiento |
|---|---|
| RF-F6-1 | El usuario tiene un indicador de superadministrador en `AUGE_SISUSUARIO`, independiente de los ítems de menú (`AUGE_MENU`) y de los roles (F1); ningún menú ni rol otorga este perfil. |
| RF-F6-2 | El primer superadministrador se carga mediante el script de despliegue en la base de datos. |
| RF-F6-3 | Solo un superadministrador puede otorgar o retirar el perfil de superadministrador a otro usuario, desde una pantalla exclusiva. |
| RF-F6-4 | Un administrador que no es superadministrador no puede ver, otorgar ni retirar el perfil; el servidor rechaza la solicitud con acceso denegado aunque se invoque el API directamente. |
| RF-F6-5 | Siempre debe existir al menos un superadministrador activo: el sistema impide retirar el perfil o desactivar al último superadministrador activo, con un mensaje claro. |
| RF-F6-6 | Cada asignación o retiro del perfil queda registrado en la auditoría (F5) con quién realizó el cambio, a qué usuario, valor anterior, valor nuevo y fecha-hora. |
| RF-F6-7 | Los inicios de sesión de un superadministrador quedan registrados en los logs de acceso (F4). |
| RF-F6-8 | El superadministrador es el único perfil que puede ver y exportar los logs de acceso (F4) y la auditoría (F5). |

### Reglas de negocio
- El perfil de superadministrador no es un ítem de menú ni un rol de F1: un administrador podría otorgarse a sí mismo un menú o un rol, pero no este perfil.
- El perfil solo se otorga o retira desde la pantalla exclusiva o, para el primer superadministrador, desde el script de despliegue.

### Requerimientos no funcionales
- **Seguridad:** la verificación del perfil se hace en el servidor en cada endpoint de F4, F5 y de la pantalla de superadministrador; ocultar el menú no es suficiente.
- **Rendimiento:** la verificación del perfil no agrega una latencia perceptible al inicio de sesión ni a las consultas.
- **Retención:** el historial de asignaciones y retiros del perfil se conserva según F5.
- **Compatibilidad:** los administradores existentes conservan sus funciones actuales (F1, F2, F3), salvo la consulta de logs y auditoría.

### Criterios de aceptación
- **Dado** el despliegue de F6, **cuando** se ejecuta el script, **entonces** existe exactamente el superadministrador inicial definido y ningún otro usuario tiene el perfil.
- **Dado** un superadministrador, **cuando** otorga el perfil a otro usuario desde la pantalla exclusiva, **entonces** ese usuario puede consultar F4 y F5 y queda un registro en la auditoría.
- **Dado** un administrador que no es superadministrador, **cuando** intenta ver, otorgar o retirar el perfil, incluso invocando el API directamente, **entonces** recibe acceso denegado y nada cambia.
- **Dado** un administrador, **cuando** se asigna a sí mismo cualquier ítem de menú o rol, **entonces** no obtiene el perfil de superadministrador.
- **Dado** un único superadministrador activo, **cuando** se intenta retirarle el perfil o desactivarlo, **entonces** el sistema lo impide.
- **Dado** un superadministrador, **cuando** inicia sesión, **entonces** el evento queda en los logs de acceso (F4).

### Decisiones que requiere el cliente
Las decisiones de esta funcionalidad ya fueron tomadas por el cliente:
- **D12.** ¿Qué queda exclusivo del superadministrador? *Decidido: solo logs (F4) y auditoría (F5); los administradores mantienen la gestión de roles (F1), el Módulo de Seguridad (F2) y el restablecimiento del doble factor (F3).*
- **D13.** ¿Cómo se nombra a un superadministrador? *Decidido: otro superadministrador desde la aplicación, en una pantalla exclusiva; el primero se carga mediante el script de despliegue y toda asignación queda auditada.*

## 9. Requerimientos transversales

| ID | Requerimiento |
|---|---|
| RT-1 | Los cambios en Oracle se entregan como scripts DDL versionados, con su script de reversión y con un respaldo previo de las tablas afectadas. |
| RT-2 | Los usuarios, permisos directos, sistemas y APS existentes se conservan sin cambios tras la migración. |
| RT-3 | Se ejecutan pruebas de regresión del login, logout, cambio y restablecimiento de contraseña y del menú por usuario. |
| RT-4 | Cada funcionalidad cuenta con pruebas de los criterios de aceptación de este documento. |
| RT-5 | Se actualizan la documentación y la ayuda para administradores y usuarios. |
| RT-6 | El despliegue sigue el proceso de entrega existente, con verificación posterior (humo) del inicio de sesión. |

## 10. Supuestos y exclusiones

**Supuestos**
1. El doble factor es TOTP (sección 5).
2. La política de contraseñas se limita a lo listado en F2.
3. Los permisos se gestionan a nivel de menú.
4. Los cambios en Oracle se aplican sin esperar aprobación del DBA.
5. El trabajo lo realiza un desarrollador.

**Exclusiones**
- Expiración, historial y bloqueo por intentos fallidos (salvo decisión D4).
- Inicio de sesión con Google (SSO), SMS y correo como segundo factor (salvo decisión D7).
- Control de acciones por endpoint (salvo decisión D2).
- Auditoría de datos de negocio de otros módulos.

## 11. Decisiones pendientes del cliente

| ID | Decisión | Opción propuesta por defecto | Impacto en esfuerzo |
|---|---|---|---|
| D1 | Un rol o varios por usuario | Varios roles por usuario | Un solo rol reduce ligeramente el esfuerzo de F1 |
| D2 | Roles controlan acciones por endpoint | No; solo a nivel de menú | +1–2 semanas si se incluye |
| D3 | Definición de carácter especial | Cualquier carácter que no sea letra ni número | Ninguno |
| D4 | Extras: expiración, historial, bloqueo por intentos | No incluidos | Bloqueo por intentos: +3–5 días; otros extras por estimar |
| D5 | Obligatoriedad del doble factor | Opcional; obligatorio por rol en fase posterior | Obligatorio por rol o para todos: por estimar |
| D6 | Ventana de tolerancia del código TOTP | ±1 intervalo de 30 s | Ninguno |
| D7 | Método de segundo factor | TOTP | Correo: requiere servicio SMTP; SMS: proveedor y costo por mensaje (por estimar) |
| D8 | Incluir F3 en esta fase | Sí | Sin F3: 17–24 días; con F3: 22–31 días |
| D9 | Retención de logs de acceso | 12 meses | Ninguno |
| D10 | Fecha de creación de usuarios existentes | "No disponible" | Ninguno |
| D11 | Regla de fecha de desactivación al reactivar | Limpiar la fecha y conservar historial en auditoría | Ninguno |

## 12. Matriz de aprobación

Marque una opción por funcionalidad.

| Funcionalidad | Aprobado | Aprobado con cambios | Rechazado | Observaciones |
|---|---|---|---|---|
| F1 — Roles | ☐ | ☐ | ☐ | |
| F2 — Contraseñas seguras (Módulo de Seguridad) | ☐ | ☐ | ☐ | |
| F3 — Doble factor (TOTP) | ☐ | ☐ | ☐ | |
| F4 — Logs de acceso | ☐ | ☐ | ☐ | |
| F5 — Auditoría de cambios y fechas de usuario | ☐ | ☐ | ☐ | |
| F6 — Perfil Superadmin | ☐ | ☐ | ☐ | |

**Se incluye F3 Doble factor en esta fase:** ☐ Sí  ☐ No (fase 2)

### Firmas

| | Cliente | Proveedor |
|---|---|---|
| Nombre | | |
| Cargo | | |
| Fecha | | |
| Firma | | |
