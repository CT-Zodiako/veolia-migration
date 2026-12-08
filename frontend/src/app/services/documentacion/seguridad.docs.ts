import { ArticuloDocumentacion } from './documentacion.model';

/** Documentación de seguridad y accesos (odd/tasks/seguridad.md RT-5): verificación en dos pasos y contraseñas
 *  para todos, roles y doble factor para administradores, y la sección Control.
 *  Audiencia por modo (superadmin-multisistema S4, reemplaza a seguridad.md S6): Seguridad y la pregunta del doble
 *  factor son para 'todos'; Control solo para el modo 'superadmin', con enlace a sus pantallas;
 *  Configuración, para las sesiones en un sistema normal (valor por defecto). */
export const DOCS_SEGURIDAD: ArticuloDocumentacion[] = [
  // ---------------------------------------------------------- Seguridad (todos los usuarios)
  {
    categoria: 'Seguridad',
    audiencia: 'todos',
    titulo: 'Activar la verificación en dos pasos',
    contenido: 'La verificación en dos pasos (doble factor) se pide solo a las cuentas que un superadministrador eligió desde Superadministradores: por defecto está desactivada. Si te la activan, en tu próximo ingreso, después de validar tu contraseña, la aplicación te guía para vincular tu celular con una app autenticadora. Tarda unos 2 minutos.',
    secciones: [
      {
        titulo: 'Para qué sirve',
        parrafos: [
          'Además de tu contraseña, en cada ingreso te pide un código de 6 dígitos que genera tu celular. Así, aunque alguien conozca tu contraseña, no puede entrar sin tu teléfono.'
        ]
      },
      {
        titulo: 'Qué necesitás',
        parrafos: [
          'Un celular (Android o iPhone) con una app autenticadora gratuita: Google Authenticator o Microsoft Authenticator. También sirve cualquier app compatible con códigos TOTP. No necesitás cuenta de Google ni de Microsoft.'
        ]
      }
    ],
    pasos: [
      'Escribí tu correo, tocá "Continuar", escribí tu contraseña y tocá "Validar".',
      'En "Doble factor obligatorio", instalá la app autenticadora en tu celular (si ya tenés una, usala) y tocá "Ya tengo la app".',
      'En la app tocá "+" y elegí "Escanear un código QR". Apuntá la cámara al código QR de la pantalla: aparece una entrada nueva llamada "Veolia".',
      'Si no podés escanear, cargá a mano la "Clave de configuración" (con "Copiar clave") y elegí el tipo "Basada en el tiempo".',
      'Tocá "Ya la agregué" y escribí el código de 6 dígitos que muestra la app en la entrada Veolia.',
      'Cuando veas "Doble factor activado", tocá "Ver mis códigos" y guardá tus códigos de recuperación.',
      'Marcá "Ya los guardé en un lugar seguro", tocá "Continuar" y elegí el sistema.'
    ],
    notas: [
      'El doble factor se activa recién cuando el primer código es válido. Hasta ese momento no se inicia ninguna sesión.',
      'Si tocás "Salir sin ingresar", en tu próximo ingreso la aplicación te vuelve a pedir que lo actives.',
      'El paso de verificación dura pocos minutos. Si pasa demasiado tiempo, vas a ver "Pasó demasiado tiempo" y tenés que volver a escribir tu contraseña.',
      'No hay opción de "recordar este equipo": el código se pide en cada ingreso.',
      'Si no tenés el doble factor activado, ingresás solo con tu contraseña y elegís el sistema. Si un superadministrador te lo desactiva, se borra tu vinculación: si después te lo vuelve a activar, vas a tener que escanear un nuevo código QR.'
    ]
  },
  {
    categoria: 'Seguridad',
    audiencia: 'todos',
    titulo: 'Ingresar con el código de tu app autenticadora',
    contenido: 'Con el doble factor activo, después de la contraseña la aplicación te pide el código de 6 dígitos de la entrada Veolia de tu app autenticadora. Se pide en cada ingreso.',
    pasos: [
      'Escribí tu correo y tu contraseña como siempre.',
      'Abrí la app autenticadora en tu celular y buscá la entrada "Veolia" con tu correo.',
      'Escribí o pegá el código de 6 dígitos: se verifica solo al completar el último dígito.',
      'Elegí el sistema con el que querés trabajar.'
    ],
    notas: [
      'El código cambia cada 30 segundos. Si está por vencer (el círculo de la app casi vacío), esperá el siguiente.',
      'Cada código sirve una sola vez: si ya lo usaste, esperá a que la app muestre uno nuevo.',
      'Si escribís 5 códigos incorrectos seguidos, la verificación se bloquea 5 minutos y vas a ver "Verificación bloqueada" con una cuenta regresiva. Mientras dure, no se aceptan códigos de la app ni códigos de recuperación.',
      'Si los códigos nunca coinciden, revisá que la fecha y la hora de tu celular estén en automático.',
      'Si no tenés el celular a mano, tocá "Usar un código de recuperación".'
    ]
  },
  {
    categoria: 'Seguridad',
    audiencia: 'todos',
    titulo: 'Guardar y usar los códigos de recuperación',
    contenido: 'Al activar el doble factor recibís 10 códigos de recuperación de un solo uso. Sirven para entrar si no tenés tu celular, y se muestran una sola vez.',
    secciones: [
      {
        titulo: 'Dónde guardarlos',
        parrafos: [
          'En tu gestor de contraseñas o impresos, siempre fuera del celular de la app: si perdés el teléfono, los códigos tienen que seguir a mano.'
        ]
      }
    ],
    pasos: [
      'Cuando aparece la lista, tocá "Copiar los 10 códigos" o "Descargar .txt" y guardalos en un lugar seguro.',
      'Marcá "Ya los guardé en un lugar seguro" y tocá "Continuar".',
      'Para usar uno, en el paso del código tocá "Usar un código de recuperación".',
      'Escribí uno de tus códigos (formato XXXX-XXXX).',
      'Tachalo de tu lista: ese código ya no sirve.'
    ],
    notas: [
      'No se vuelven a mostrar. Si los perdés, pedile a un administrador que restablezca tu doble factor.',
      'Después de entrar con un código, la aplicación te avisa cuántos te quedan.',
      'Los códigos de recuperación incorrectos cuentan para el mismo bloqueo de 5 minutos que los de la app.'
    ]
  },
  {
    categoria: 'Seguridad',
    audiencia: 'todos',
    titulo: 'Si perdiste o cambiaste el celular',
    contenido: 'Si ya no tenés la app autenticadora, entrá con un código de recuperación o pedile a un administrador que restablezca tu doble factor. En tu próximo ingreso lo activás de nuevo con el celular nuevo.',
    pasos: [
      'Si tenés tus códigos de recuperación, ingresá con uno: en el paso del código, tocá "Usar un código de recuperación".',
      'Si no tenés ni el celular ni los códigos, pedile a un administrador que restablezca tu doble factor. Si tu cuenta es de superadministrador, pedíselo a otro superadministrador.',
      'Volvé a ingresar con tu correo y tu contraseña.',
      'Activá el doble factor de nuevo con el celular nuevo (ver "Activar la verificación en dos pasos") y guardá los códigos de recuperación nuevos.'
    ],
    notas: [
      'Al restablecerlo, la entrada Veolia de la app anterior y tus códigos de recuperación dejan de servir.',
      'Si sospechás que otra persona tiene tu celular o tus códigos, avisale a un administrador cuanto antes y cambiá tu contraseña.'
    ]
  },
  {
    categoria: 'Seguridad',
    audiencia: 'todos',
    titulo: 'Crear una contraseña segura',
    contenido: 'Las contraseñas nuevas tienen que cumplir la política de seguridad vigente: por defecto, al menos 15 caracteres, 3 números y 3 caracteres especiales. Mientras escribís, la pantalla te muestra qué requisito falta y cuántos caracteres de cada tipo pide.',
    ruta: '/cambiar-clave',
    secciones: [
      {
        titulo: 'Qué pide la política',
        parrafos: [
          'Una longitud mínima, que nunca es menor a 10 caracteres (por defecto 15).',
          'Una cantidad mínima de números (por defecto 3), si la política la exige.',
          'Una cantidad mínima de caracteres especiales (por defecto 3), si la política la exige: cualquier carácter que no sea letra ni número, por ejemplo ! # $ % o un guion.'
        ]
      }
    ],
    pasos: [
      'Tocá tu nombre, arriba a la derecha, y elegí "Cambiar Clave".',
      'Escribí tu contraseña actual.',
      'Escribí la nueva contraseña y mirá la lista de requisitos: cada uno se marca cuando se cumple.',
      'Confirmala y tocá "Cambiar Contraseña". Después volvés a ingresar con la contraseña nueva.'
    ],
    notas: [
      'La política se aplica a las contraseñas nuevas: al crear un usuario, al cambiarla vos y cuando un administrador la restablece. Si tu contraseña actual no cumple la política vigente, en tu próximo ingreso la pantalla te pide una nueva antes de entrar (ver "Ingresar y elegir el sistema").',
      'Si la contraseña no cumple, vas a ver un mensaje que empieza con "La contraseña no cumple la política de seguridad:" y dice qué falta, por ejemplo "debe incluir al menos 3 números".',
      'Una frase larga y fácil de recordar es más segura que una palabra corta con símbolos. No reutilices la contraseña de otros servicios ni la compartas.'
    ]
  },

  // ---------------------------------------------------------- Configuración (administradores)
  {
    categoria: 'Configuración',
    titulo: 'Crear y administrar roles',
    contenido: 'Un rol agrupa opciones del menú para asignarlas a varios usuarios de una vez. En Configuración > Roles creás, editás, desactivás, reactivás y eliminás roles.',
    sistema: 'VEO-Regulator',
    ruta: '/roles',
    secciones: [
      {
        titulo: 'Qué muestra la pantalla',
        parrafos: [
          'Una tarjeta por rol con su estado, cuántos usuarios lo tienen, cuántos ítems de menú incluye y su cobertura por sistema.',
          'Arriba podés buscar por nombre, descripción o ítem de menú, filtrar por estado y cambiar entre las vistas "Tarjetas" y "Matriz".'
        ]
      }
    ],
    pasos: [
      'Entrá a Configuración > Roles y tocá "Nuevo rol".',
      'Escribí el Nombre y, si querés, una Descripción.',
      'Marcá en el árbol las opciones del menú que va a otorgar el rol (podés usar "Buscar ítem de menú") y tocá "Guardar".',
      'Para cambiar un rol, tocá "Editar" en su tarjeta.',
      'Para que deje de otorgar acceso, tocá "Desactivar"; con "Reactivar" vuelve a otorgarlo.',
      'Para borrarlo, tocá "Eliminar" en su tarjeta y confirmá.'
    ],
    notas: [
      'El nombre no se puede repetir, sin importar mayúsculas y minúsculas.',
      'Un rol con usuarios asignados no se puede eliminar: desactivalo. Un rol desactivado se conserva y se puede reactivar.',
      'Los cambios se aplican a los usuarios del rol en su próximo inicio de sesión o consulta de menú.',
      'Un rol sin ítems de menú no otorga acceso.',
      'Solo los administradores gestionan roles. Para asignarlos, ver "Asignar roles a un usuario".'
    ]
  },
  {
    categoria: 'Configuración',
    titulo: 'Editar roles con la matriz de menús',
    contenido: 'La vista Matriz muestra los roles en columnas y las opciones del menú en filas, agrupadas por sistema, para cambiar qué otorga cada rol desde una sola pantalla.',
    sistema: 'VEO-Regulator',
    ruta: '/roles',
    pasos: [
      'En Configuración > Roles, tocá "Matriz".',
      'Marcá o desmarcá la casilla de cada rol en cada opción. La fila de un grupo marca o desmarca todas sus opciones.',
      'Tocá "Guardar matriz" para aplicar los cambios, o "Descartar" para volver a lo guardado.'
    ],
    notas: [
      'Una casilla de grupo a medio marcar indica que el rol tiene solo algunas opciones de ese grupo.',
      'Los cambios se aplican a los usuarios de cada rol en su próximo inicio de sesión o consulta de menú.'
    ]
  },
  {
    categoria: 'Configuración',
    titulo: 'Asignar roles a un usuario',
    contenido: 'En Configuración > Usuarios, pestaña Permisos, asignás y retirás roles al usuario elegido. Si el usuario tiene un rol activo, manda el rol en todos los sistemas: puede usar solo las opciones de sus roles.',
    sistema: 'VEO-Regulator',
    ruta: '/usuarios',
    secciones: [
      {
        titulo: 'Manda el rol: roles y permisos individuales',
        parrafos: [
          'Sin roles, el usuario puede tener cualquier opción con sus permisos individuales (directos). Con un rol activo, manda el rol en todos los sistemas: el usuario puede usar solo las opciones de sus roles y sus permisos individuales no suman nada; en un sistema donde sus roles no tienen opciones no tiene ninguna. Si tiene varios roles, se juntan las opciones de todos. Un rol inactivo no cuenta.',
          'Al asignar un rol se desactivan todos sus permisos individuales que no son de sus roles, en todos los sistemas. Retirar el rol no devuelve los permisos individuales que se desactivaron al asignarlo.',
          'Cada opción muestra su origen: "Rol" con el nombre del rol, o "Directo" si es un permiso individual. Mientras tenga un rol activo, los interruptores de todos los sistemas quedan bloqueados y muestran las opciones de sus roles; para editar permisos individuales, primero quitá el rol.',
          'También vale para las opciones de administración (Usuarios, Roles): si sus roles no las tienen, el usuario las pierde.'
        ]
      }
    ],
    pasos: [
      'Entrá a Configuración > Usuarios y abrí la pestaña "Permisos".',
      'Elegí el usuario en la lista de la izquierda.',
      'En la sección "Roles", elegí un rol activo en la lista, tocá "Asignar" y confirmá.',
      'Para quitar un rol, tocá "Retirar" junto a ese rol y confirmá.',
      'Revisá el origen de cada opción. Si el usuario no tiene un rol activo, ajustá sus permisos individuales con los interruptores y "Guardar permisos".'
    ],
    notas: [
      'Antes de asignar un rol, revisá qué opciones tiene: los permisos individuales que queden afuera, de cualquier sistema, se desactivan y no vuelven aunque después retires el rol.',
      'También podés asignar roles a una cuenta de superadministrador: los usa cuando trabaja en ese sistema, no en la sección Control.',
      'Un usuario puede tener varios roles. También los ves, como etiquetas, en la columna "Roles" de la pestaña Usuarios.',
      'El usuario ve el cambio la próxima vez que ingresa, recarga la página o cambia de sistema.',
      'Los roles se crean en Configuración > Roles (ver "Crear y administrar roles").'
    ]
  },
  {
    categoria: 'Configuración',
    titulo: 'Restablecer el doble factor de un usuario',
    contenido: 'Si un usuario perdió el celular y sus códigos de recuperación, restablecé su doble factor desde Configuración > Usuarios: en su próximo ingreso lo activa de nuevo.',
    sistema: 'VEO-Regulator',
    ruta: '/usuarios',
    secciones: [
      {
        titulo: 'Qué indica la columna "Doble factor"',
        parrafos: [
          '"Activo desde" y una fecha: el usuario lo tiene activo. "Pendiente": empezó a activarlo y no terminó. "Sin activar": todavía no lo activó; se le va a pedir en su próximo ingreso solo si un superadministrador le activó el doble factor.'
        ]
      }
    ],
    pasos: [
      'Confirmá la identidad de la persona antes de hacer nada, por ejemplo con una llamada o en persona.',
      'Entrá a Configuración > Usuarios, pestaña Usuarios, y buscá al usuario.',
      'En Acciones, tocá el botón del celular ("Restablecer doble factor").',
      'Leé el aviso y confirmá con "Restablecer".',
      'Avisale al usuario que en su próximo ingreso va a tener que activarlo de nuevo.'
    ],
    notas: [
      'La app autenticadora y los códigos de recuperación del usuario dejan de servir. La acción queda registrada en la auditoría.',
      'No podés restablecer el doble factor de tu propia cuenta: pedíselo a otro administrador.',
      'En las cuentas de superadministrador no podés hacerlo: lo hace otro superadministrador desde su sección.',
      'Si el usuario no tiene el doble factor activo ni pendiente, el botón queda deshabilitado: no hay nada que restablecer.',
      'Si el usuario olvidó la contraseña, usá la llave (reinicio de clave), no este botón.',
      'Exigir o no el doble factor a un usuario lo decide un superadministrador desde Superadministradores: desde Usuarios no se puede activar ni desactivar.'
    ]
  },

  // ---------------------------------------------------------- Control
  {
    categoria: 'Control',
    audiencia: 'superadmin',
    titulo: 'Qué ve y qué hace un superadministrador',
    contenido: 'Al ingresar elegís "Control" o uno de los sistemas que tenés asignados. Con "Control" solo ves la sección Control, tu ayuda en este Centro de documentación y el cambio de tu contraseña; en un sistema asignado trabajás con tus propios menús y roles de ese sistema, como cualquier usuario. Pasás de uno a otro con el selector de sistema.',
    ruta: '/panel',
    secciones: [
      {
        titulo: 'Qué incluye la sección',
        parrafos: [
          'Panel, Logs de Acceso, Auditoría, Superadministradores, Módulo de Seguridad y Llaves de API. Además, puede cambiar su propia contraseña desde "Cambiar Clave".'
        ]
      },
      {
        titulo: 'Qué no incluye',
        parrafos: [
          'La sección no da funciones de administración: con "Control" no gestionás usuarios, roles ni permisos, ni ves las pantallas de operación. Ser administrador tampoco da acceso a esta sección.'
        ]
      },
      {
        titulo: 'Tus sistemas asignados',
        parrafos: [
          'Tus sistemas, menús y roles se asignan en Configuración > Usuarios del sistema normal (pestañas Sistemas y Permisos, con su sección Roles), igual que a cualquier usuario: lo hace quien tenga acceso de administrador en ese sistema, también vos si trabajás en él con ese acceso. Con "Control" no hay pantallas de asignación. Dentro de un sistema normal ser superadministrador no te da nada extra y no ves la sección Control.',
          'Si no tenés ningún sistema asignado, igual podés entrar como "Control".'
        ]
      }
    ],
    pasos: [
      'Ingresá con tu correo, tu contraseña y, si tenés el doble factor activado, el código de tu app autenticadora.',
      'En la lista de sistemas elegí "Control": la aplicación te lleva directo al Panel.',
      'Usá el menú lateral para moverte entre las pantallas de la sección Control.',
      'Para trabajar en uno de tus sistemas, elegilo en el selector de sistema de la barra superior; para volver, elegí "Control" en el mismo selector.'
    ],
    notas: [
      'Con "Control", si abrís la dirección de otra pantalla, la aplicación te devuelve al Panel.',
      'Cada opción es separada: las pantallas de la sección Control solo funcionan con "Control", y las de un sistema solo dentro de ese sistema.',
      'Recomendamos tener al menos dos superadministradores activos, para que uno pueda ayudar al otro (por ejemplo, restablecer su contraseña o su doble factor).'
    ]
  },
  {
    categoria: 'Control',
    audiencia: 'superadmin',
    titulo: 'Consultar el Panel de uso',
    contenido: 'El Panel resume el uso del sistema en un período: quién está conectado ahora, tarjetas con indicadores, la actividad reciente, un mapa de calor del último año y pestañas con el detalle.',
    ruta: '/panel',
    secciones: [
      {
        titulo: 'Qué muestra',
        parrafos: [
          'Conectados ahora: cuántas personas tienen Veolia abierto en este momento, en todos los sistemas, cuántas están activas e inactivas y cuántas hay en cada sistema. Es en vivo: no depende del período ni de los filtros de la consulta.',
          'Tarjetas: Ingresos, Intentos fallidos (con el motivo principal), Usuarios activos únicos y Cambios auditados del período.',
          'Actividad reciente: los últimos eventos del período, accesos y cambios mezclados, los más recientes primero.',
          'Pestañas: Uso por día (mapa de calor con los ingresos de cada día de los últimos 12 meses, ingresos por hora y motivos de fallos), Sistemas, Usuarios, Lista de accesos y Cambios auditados.'
        ]
      },
      {
        titulo: 'Conectados ahora',
        parrafos: [
          'Cuenta a cada persona con una sesión abierta en Veolia: la página abierta avisa sola cada minuto que sigue ahí. Si alguien tiene varias pestañas o equipos, cuenta una sola vez.',
          'Activo: usó Veolia en los últimos 5 minutos. Inactivo: tiene Veolia abierto pero no lo usa hace más de 5 minutos.',
          'Quien cierra la pestaña o el navegador sale de la lista en hasta 5 minutos; quien cierra sesión, al instante.',
          'La tarjeta se actualiza sola cada 30 segundos mientras tenés el Panel a la vista. "Ver los" abre al costado la lista completa: nombre y correo, sistema, desde cuándo está conectado y su última actividad (pasá el mouse sobre la hora para ver la fecha y hora exactas). Podés buscar por nombre o correo y filtrar por estado o por sistema; tu propia sesión aparece marcada como "Vos".'
        ]
      }
    ],
    pasos: [
      'En "Consulta", elegí el período con un rango rápido (Hoy, 7 días, 30 días o Este mes) o con Desde y Hasta; si querés, acotá las horas.',
      'Si necesitás, filtrá por Sistema o Tipo de usuario.',
      'Revisá las tarjetas y la Actividad reciente. Para ver quién está conectado, tocá "Ver los" en Conectados ahora; Esc cierra la lista.',
      'En Uso por día, elegí un día del mapa de calor para ver sus ingresos por hora.',
      'Abrí las otras pestañas para ver el detalle, o tocá "Ver en Logs de Acceso" o "Ver en Auditoría" para ir a la pantalla completa.'
    ],
    notas: [
      'Los cambios auditados no dependen de los filtros Sistema ni Tipo de usuario.',
      'Conectados ahora se guarda solo en la memoria del servidor: si la API se reinicia, la lista queda vacía y se vuelve a completar sola en alrededor de 1 minuto.',
      'Si el servidor no responde, Conectados ahora muestra "Sin conexión" con la última lectura correcta atenuada y vuelve a intentar cada 30 segundos (o tocá Reintentar).',
      'El Panel solo consulta: no modifica datos.'
    ]
  },
  {
    categoria: 'Control',
    audiencia: 'superadmin',
    titulo: 'Consultar los logs de acceso',
    contenido: 'Logs de Acceso es un registro de solo lectura de los ingresos exitosos y fallidos, los cierres de sesión y los eventos de la verificación en dos pasos. Se puede filtrar y exportar a CSV.',
    ruta: '/logs-acceso',
    secciones: [
      {
        titulo: 'Qué muestra',
        parrafos: [
          'La "Bitácora de accesos" muestra los registros agrupados por día: cada día tiene un encabezado ("Hoy", "Ayer" o la fecha) con cuántos eventos hay en esa página y cuántos fallaron.',
          'Hay una frase por evento: quién (el correo, con la marca "Superadmin" si la cuenta lo es) y qué pasó, por ejemplo "inició sesión" o "no pudo iniciar sesión". Junto a la frase ves la hora, el resultado (Exitoso o Fallido), el motivo si falló (por ejemplo, contraseña incorrecta), el sistema y la IP; en los eventos de hoy, también hace cuánto pasaron.',
          'Los intentos fallidos seguidos de una misma cuenta, con el mismo motivo y a menos de 5 minutos uno de otro, se juntan en una sola frase con cuántas veces pasó y en cuánto tiempo, por ejemplo "3 veces en 41 s". Tocá "Ver los 3 intentos" para ver la hora, el motivo y la IP de cada uno.',
          'Los filtros aplicados aparecen como etiquetas junto al título: tocá la cruz de una para quitar ese filtro y volver a buscar.'
        ]
      }
    ],
    pasos: [
      'Elegí Desde y Hasta y, si querés, filtrá por Usuario (correo) y Resultado.',
      'Tocá "Buscar". "Limpiar" vuelve a los filtros iniciales.',
      'Recorré la bitácora día por día. Si no hay registros, tocá "Limpiar filtros"; si no se pudo cargar, tocá "Reintentar".',
      'Tocá "Exportar CSV" para descargar todos los registros del último filtro buscado.'
    ],
    notas: [
      'Los registros no se pueden modificar ni borrar desde la aplicación y se conservan al menos 12 meses.',
      'También quedan registrados los intentos con correos que no existen en el sistema.',
      'Revisá los intentos fallidos repetidos sobre una misma cuenta: pueden indicar que alguien intenta adivinar la contraseña.'
    ]
  },
  {
    categoria: 'Control',
    audiencia: 'superadmin',
    titulo: 'Consultar la auditoría de cambios',
    contenido: 'Auditoría es un registro de solo lectura de los cambios de usuarios, asignaciones, roles, doble factor, política de contraseñas y perfil de superadministrador: quién hizo cada cambio, sobre quién y qué valor cambió.',
    ruta: '/auditoria',
    secciones: [
      {
        titulo: 'Qué muestra',
        parrafos: [
          'La "Bitácora de cambios" muestra los cambios agrupados por día: cada día tiene un encabezado ("Hoy", "Ayer" o la fecha) con cuántos cambios hay en esa página y cuántos son de seguridad.',
          'Hay una frase por cambio: quién lo hizo, qué hizo y sobre quién o qué, con la hora y el tipo de cambio. Los cambios de seguridad llevan la marca "Cambio de seguridad".',
          'Debajo de cada frase se ve qué cambió, sin abrir nada: el valor anterior y el nuevo separados por una flecha (antes → después). En las listas, como los roles o los menús, cada elemento agregado se marca con + y cada quitado con −.',
          'Los filtros aplicados aparecen como etiquetas junto al título: tocá la cruz de una para quitar ese filtro y volver a buscar.'
        ]
      }
    ],
    pasos: [
      'Elegí Desde y Hasta y, si querés, filtrá por "Realizado por (correo)" y "Tipo de cambio".',
      'Tocá "Buscar". "Limpiar" vuelve a los filtros iniciales.',
      'Recorré la bitácora día por día: leé quién hizo cada cambio, sobre quién y el valor antes → después. Si no hay registros, tocá "Limpiar filtros"; si no se pudo cargar, tocá "Reintentar".',
      'Tocá "Exportar CSV" para descargar todos los registros del último filtro buscado.'
    ],
    notas: [
      'Las contraseñas nunca se registran: solo queda constancia de que se cambiaron o se restablecieron.',
      'Los registros no se pueden modificar ni borrar desde la aplicación.'
    ]
  },
  {
    categoria: 'Control',
    audiencia: 'superadmin',
    titulo: 'Gestionar los superadministradores',
    contenido: 'En Superadministradores otorgás o retirás el perfil, decidís a qué usuarios se les pide el doble factor al ingresar y, en las cuentas de otros superadministradores, restablecés la contraseña o el doble factor y las desactivás o reactivás. Recomendamos tener al menos dos superadministradores activos.',
    ruta: '/superadministradores',
    secciones: [
      {
        titulo: 'Qué muestra la pantalla',
        parrafos: [
          'La lista "Usuarios y perfil", en dos grupos: "Superadministradores" (siempre debe quedar al menos uno activo) y "Otros usuarios", cada uno con su cantidad. Arriba podés buscar por nombre y por correo; si la lista es larga, se pagina de a 10.',
          'Cada usuario muestra sus iniciales, su nombre y su correo (tu cuenta lleva la marca "Tú"), su estado (Activo o Inactivo), su doble factor y, a la derecha, los botones de acción.',
          'La línea "Doble factor" indica si se le pide al ingresar ("Exigido" o "No exigido") y el estado de su vinculación: "Activo desde" y una fecha, "Pendiente" o "Sin activar".'
        ]
      }
    ],
    pasos: [
      'Buscá al usuario por nombre o correo.',
      'Para dar el perfil, tocá "Otorgar perfil" y confirmá con "Otorgar". Solo se otorga a usuarios activos.',
      'Para quitarlo, tocá "Retirar perfil" y confirmá con "Retirar".',
      'Junto a otro superadministrador, tocá "Restablecer contraseña", escribí la nueva contraseña dos veces (cumpliendo la política) y confirmá con "Restablecer".',
      'Para su doble factor, tocá el botón del celular ("Restablecer doble factor") y confirmá.',
      'Para bloquear o habilitar su cuenta, tocá "Desactivar" o "Reactivar".',
      'Si una cuenta de otro superadministrador muestra "Bloqueado" (contraseñas incorrectas seguidas), tocá el candado abierto "Desbloquear" y confirmá. Solo otro superadministrador puede desbloquear una cuenta de superadministrador; las demás cuentas las desbloquea un administrador desde Configuración > Usuarios.',
      'Para pedirle o dejar de pedirle el doble factor a cualquier usuario, tocá el botón del candado ("Activar doble factor" o "Desactivar doble factor") y confirmá.'
    ],
    notas: [
      'Por defecto el doble factor está desactivado. Al activarlo, si el usuario no lo tiene vinculado, en su próximo ingreso va a tener que escanear el código QR.',
      'Al desactivarlo se borra su enrolamiento (app autenticadora y códigos de recuperación): si se vuelve a activar, va a tener que escanear un nuevo código QR.',
      'No podés cambiar tu propio doble factor: pedíselo a otro superadministrador. Solo se decide en esta pantalla, no en Usuarios.',
      'Siempre tiene que quedar al menos un superadministrador activo: el último no se puede retirar ni desactivar.',
      'Con un solo superadministrador, si pierde la contraseña o el celular nadie puede ayudarlo desde la aplicación.',
      'Sobre tu propia cuenta no podés restablecer la contraseña (usá "Cambiar Clave") ni el doble factor (pedíselo a otro superadministrador).',
      'Al otorgar el perfil, esa cuenta suma la opción "Control" al elegir el sistema y conserva sus sistemas, menús y roles asignados.',
      'Los sistemas, menús y roles de una cuenta de superadministrador se asignan en Configuración > Usuarios del sistema normal (pestañas Sistemas y Permisos, con su sección Roles), como a cualquier usuario: lo hace quien tenga acceso de administrador en ese sistema, también un superadministrador que trabaje en él con ese acceso. Con "Control" no hay pantallas de asignación.',
      'El doble factor de las cuentas que no son de superadministrador lo restablece un administrador desde Configuración > Usuarios.',
      'Cada cambio queda registrado en la auditoría.'
    ]
  },
  {
    categoria: 'Control',
    audiencia: 'superadmin',
    titulo: 'Configurar la política de contraseñas',
    contenido: 'En Módulo de Seguridad el superadministrador define la política de contraseñas: la longitud mínima, la cantidad mínima de números y de caracteres especiales de las contraseñas nuevas, y los intentos fallidos antes de bloquear una cuenta.',
    ruta: '/seguridad',
    pasos: [
      'Abrí Módulo de Seguridad en la sección Control.',
      'Fijá la "Longitud mínima": entre 10 y 72 caracteres (por defecto 15).',
      'Fijá el "Mínimo de números" y el "Mínimo de caracteres especiales" (por defecto 3 cada uno; 0 = no se exige). Su suma no puede superar la longitud mínima.',
      'Fijá los "Intentos fallidos antes del bloqueo": entre 1 y 10 (por defecto 3), la cantidad de intentos de contraseña fallidos seguidos antes de bloquear la cuenta.',
      'Tocá "Guardar". Si un valor está fuera de esos límites, la pantalla te dice cuál y no se guarda nada.'
    ],
    notas: [
      'La longitud y los mínimos se aplican a las contraseñas nuevas: registro de usuarios, cambio de contraseña y restablecimiento. Quien ingrese con una contraseña que no cumpla la política vigente debe cambiarla en ese ingreso, antes de entrar al sistema; el cambio queda en el log de acceso y en la auditoría.',
      'Carácter especial es cualquier carácter que no sea letra ni número.',
      'Si la política no se pudo cargar, "Guardar" queda deshabilitado: tocá "Reintentar".',
      'Una cuenta bloqueada por intentos fallidos no se desbloquea sola: la desbloquea un administrador desde Configuración > Usuarios ("Desbloquear"), o otro superadministrador desde Superadministradores si es una cuenta de superadministrador. Una contraseña correcta antes de llegar al límite vuelve a cero los intentos.',
      'Cada cambio de la política queda registrado en la auditoría, con el valor anterior y el nuevo de cada campo.'
    ]
  },
  // odd/tasks/apikeys.md T4 (S1, S3, S5, S8): llaves de API de APItarifasOCI.
  {
    categoria: 'Control',
    audiencia: 'superadmin',
    titulo: 'Emitir y administrar las llaves de API',
    contenido: 'En Llaves de API emitís, reemplazás y revocás las llaves con las que los clientes externos (portal web, app móvil, consultoras) consultan APItarifasOCI. La llave completa se muestra una sola vez, al emitirla.',
    ruta: '/llaves-api',
    secciones: [
      {
        titulo: 'Qué muestra',
        parrafos: [
          'Una tarjeta por cliente con su llave vigente: el identificador (los primeros caracteres de la llave, por ejemplo ato_AbC1d2E3…), el estado (Activa, Vencida o Revocada), el vencimiento con una barra de vida, el último uso y quién la emitió. Debajo, el historial plegable con las llaves anteriores y el motivo de cada revocación.',
          'Arriba aparecen los clientes que piden atención: un cambio de llave sin terminar, una llave que vence en 30 días o menos, o una llave vencida sin reemplazo.',
          'Último uso es la última consulta que registró APItarifasOCI con esa llave; se actualiza cada pocos minutos. "Sin uso todavía" indica que el cliente aún no la usó.'
        ]
      },
      {
        titulo: 'Vencimiento',
        parrafos: [
          'Al emitir elegís Sin vencimiento, 90 días, 1 año (recomendado) o una fecha posterior a hoy. Al llegar esa fecha la llave deja de funcionar sola. Siempre la podés revocar antes, tenga o no vencimiento.'
        ]
      }
    ],
    pasos: [
      'Tocá "Emitir llave", escribí el cliente o sistema que la va a usar y, si querés, una descripción con el contacto.',
      'Elegí el vencimiento y tocá "Emitir llave".',
      'En "Entregá la llave", tocá "Copiar" y enviala por un canal seguro (gestor de contraseñas compartido o mensaje cifrado al responsable técnico del cliente). Después tocá "Ya la copié".',
      'Para cambiar la llave de un cliente, tocá "Reemplazar" en su tarjeta y emití la nueva: la anterior sigue funcionando y la tarjeta muestra "Cambio de llave en curso".',
      'Cuando el cliente ya use la nueva, tocá "Revocar la anterior".',
      'Para cortar el acceso de una llave, tocá "Revocar", escribí el motivo si querés y confirmá con "Revocar llave".'
    ],
    notas: [
      'La llave completa se muestra una sola vez: Veolia guarda solo una huella (SHA-256). Si se pierde, revocala y emití otra.',
      'No la envíes por correo, tickets, actas ni chats grupales. El cliente la guarda como variable de entorno o en su bóveda de secretos y la manda en el encabezado X-Api-Key de cada consulta.',
      'Una llave nueva empieza a funcionar, y una revocada deja de funcionar, en hasta 1 minuto. La revocación no se puede deshacer.',
      'Las llaves configuradas directamente en el servidor de APItarifasOCI siguen funcionando y no se administran desde esta pantalla.',
      'Cada emisión y revocación queda registrada en la auditoría, sin la llave.'
    ]
  },

  // ---------------------------------------------------------- Preguntas frecuentes
  {
    categoria: 'Preguntas frecuentes',
    audiencia: 'todos',
    titulo: '¿Qué hago si perdí el celular con la app autenticadora?',
    contenido: 'Entrá con uno de tus códigos de recuperación. Si tampoco los tenés, pedile a un administrador que restablezca tu doble factor (si tu cuenta es de superadministrador, a otro superadministrador) y activalo de nuevo en tu próximo ingreso.'
  }
];
