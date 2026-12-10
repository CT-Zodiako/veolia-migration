import { Routes } from '@angular/router';
import { routes } from '../../app.routes';
import { SidebarMenuService, SidebarMenuItem } from '../sidebar-menu.service';
import { RUTAS_SUPERADMIN } from '../../guards/super-admin-exclusivo.guard';
import { BUSQUEDAS_POPULARES_SUPERADMIN } from '../../components/documentacion/documentacion-page.component';
import {
  ArticuloDocumentacion,
  CATEGORIA_FAQ,
  CATEGORIAS_DOCUMENTACION,
  DOCUMENTACION,
  slugDocumentacion,
  visibleParaPerfil
} from './index';

// Integrity of the REAL Centro de documentación content (odd/tasks/documentacion-sistema.md S1-S4).
// The page itself is tested with fixtures in documentacion-page.component.spec.ts.

/** Every navigable path of the router config, as '/a/b' ('' -> '/'). */
function rutasDeclaradas(config: Routes, padre = ''): string[] {
  return config.flatMap(route => {
    if (route.path === undefined || route.path === '**') return [];
    const ruta = [padre, route.path].filter(Boolean).join('/');
    return ['/' + ruta, ...rutasDeclaradas(route.children ?? [], ruta)];
  });
}

const textoDe = (a: ArticuloDocumentacion) =>
  [
    a.titulo,
    a.contenido,
    a.sistema ?? '',
    ...(a.secciones ?? []).flatMap(s => [s.titulo, ...s.parrafos]),
    ...(a.pasos ?? []),
    ...(a.notas ?? [])
  ].join(' ');

describe('Contenido del Centro de documentación', () => {
  const declaradas = new Set(rutasDeclaradas(routes));

  it('has unique titles and slugs', () => {
    const titulos = DOCUMENTACION.map(a => a.titulo);
    const slugs = titulos.map(slugDocumentacion);
    expect(titulos.filter((t, i) => titulos.indexOf(t) !== i)).toEqual([]);
    expect(slugs.filter((s, i) => slugs.indexOf(s) !== i)).toEqual([]);
  });

  it('only uses the allowed categories', () => {
    const permitidas: readonly string[] = CATEGORIAS_DOCUMENTACION;
    expect(DOCUMENTACION.filter(a => !permitidas.includes(a.categoria)).map(a => `${a.titulo}: ${a.categoria}`)).toEqual([]);
  });

  it('gives every article a non-empty summary', () => {
    expect(DOCUMENTACION.filter(a => !a.contenido.trim()).map(a => a.titulo)).toEqual([]);
  });

  it('points every ruta to a route declared in app.routes.ts', () => {
    const invalidas = DOCUMENTACION.filter(a => a.ruta !== undefined && !declaradas.has(a.ruta)).map(
      a => `${a.titulo}: ${a.ruta}`
    );
    expect(invalidas).toEqual([]);
  });

  it('documents every screen of the general area (Inicio + Configuración)', () => {
    const documentadas = new Set(DOCUMENTACION.map(a => a.ruta));
    const generales = ['/', '/usuarios', '/aps', '/empresas', '/rellenos', '/validaciones', '/cambiar-clave'];
    expect(generales.filter(path => !documentadas.has(path))).toEqual([]);
  });

  // Se habilita cuando se publiquen las demás áreas en index.ts (odd/tasks/documentacion-sistema.md, T3–T6).
  it.skip('documents every sidebar screen that is a declared route', () => {
    // routeCatalog is private in SidebarMenuService; bracket access reads it without widening
    // its public API just for this coverage check.
    const catalogo = new SidebarMenuService()['routeCatalog'] as SidebarMenuItem[];
    const documentadas = new Set(DOCUMENTACION.map(a => a.ruta));
    const faltantes = [...new Set(catalogo.map(item => item.path))].filter(
      path => declaradas.has(path) && !documentadas.has(path)
    );
    expect(faltantes, `Pantallas del menú sin artículo: ${faltantes.join(', ')}`).toEqual([]);
  });

  it('no longer contains simulated content', () => {
    expect(DOCUMENTACION.filter(a => /simulad/i.test(textoDe(a))).map(a => a.titulo)).toEqual([]);
  });
});

// Ayuda de las funciones de seguridad (odd/tasks/seguridad.md RT-5; roles.md, doble-factor.md, superadmin-panel.md).
describe('Contenido del Centro de documentación: seguridad', () => {
  const PARA_TODOS = [
    'Activar la verificación en dos pasos',
    'Ingresar con el código de tu app autenticadora',
    'Guardar y usar los códigos de recuperación',
    'Si perdiste o cambiaste el celular',
    'Crear una contraseña segura'
  ];
  const PARA_ADMINISTRADORES = [
    'Crear y administrar roles',
    'Editar roles con la matriz de menús',
    'Asignar roles a un usuario',
    'Restablecer el doble factor de un usuario'
  ];
  const PARA_SUPERADMINISTRADORES = [
    'Qué ve y qué hace un superadministrador',
    'Consultar el Panel de uso',
    'Consultar los logs de acceso',
    'Consultar la auditoría de cambios',
    'Gestionar los superadministradores',
    'Configurar la política de contraseñas',
    'Emitir y administrar las llaves de API'
  ];
  const TODOS = [...PARA_TODOS, ...PARA_ADMINISTRADORES, ...PARA_SUPERADMINISTRADORES];

  const articulo = (titulo: string) => DOCUMENTACION.find(a => a.titulo === titulo);
  const articulos = () => TODOS.map(articulo).filter((a): a is ArticuloDocumentacion => !!a);

  it('publishes the Seguridad and Control sections with their articles', () => {
    expect(CATEGORIAS_DOCUMENTACION).toContain('Seguridad');
    expect(CATEGORIAS_DOCUMENTACION).toContain('Control');
    expect(CATEGORIAS_DOCUMENTACION).not.toContain('Superadministrador');
    expect(PARA_TODOS.filter(t => articulo(t)?.categoria !== 'Seguridad')).toEqual([]);
    expect(PARA_SUPERADMINISTRADORES.filter(t => articulo(t)?.categoria !== 'Control')).toEqual([]);
  });

  it('puts the administrator articles in Configuración, next to Usuarios', () => {
    expect(PARA_ADMINISTRADORES.filter(t => articulo(t)?.categoria !== 'Configuración')).toEqual([]);
  });

  it('gives every security article a summary and a step-by-step guide', () => {
    expect(TODOS.filter(t => !articulo(t))).toEqual([]);
    const incompletos = articulos().filter(a => !a.contenido.trim() || !a.pasos?.length || a.pasos.some(p => !p.trim()));
    expect(incompletos.map(a => a.titulo)).toEqual([]);
  });

  it('links the administrator and password articles to their real screens', () => {
    expect(articulo('Crear y administrar roles')?.ruta).toBe('/roles');
    expect(articulo('Editar roles con la matriz de menús')?.ruta).toBe('/roles');
    expect(articulo('Asignar roles a un usuario')?.ruta).toBe('/usuarios');
    expect(articulo('Restablecer el doble factor de un usuario')?.ruta).toBe('/usuarios');
    expect(articulo('Crear una contraseña segura')?.ruta).toBe('/cambiar-clave');
  });

  // Solo los ve un superadministrador (audiencia 'superadmin'), que sí puede abrir esas pantallas.
  it('links the superadmin articles to their screens', () => {
    expect(Object.fromEntries(PARA_SUPERADMINISTRADORES.map(t => [t, articulo(t)?.ruta]))).toEqual({
      'Qué ve y qué hace un superadministrador': '/panel',
      'Consultar el Panel de uso': '/panel',
      'Consultar los logs de acceso': '/logs-acceso',
      'Consultar la auditoría de cambios': '/auditoria',
      'Gestionar los superadministradores': '/superadministradores',
      'Configurar la política de contraseñas': '/seguridad',
      'Emitir y administrar las llaves de API': '/llaves-api'
    });
  });

  it('states the rules users and administrators rely on', () => {
    const texto = (titulo: string) => (articulo(titulo) ? textoDe(articulo(titulo)!) : '');
    expect(texto('Activar la verificación en dos pasos')).toMatch(/Google Authenticator/);
    expect(texto('Activar la verificación en dos pasos')).toMatch(/Microsoft Authenticator/);
    expect(texto('Ingresar con el código de tu app autenticadora')).toMatch(/5 códigos incorrectos.*5 minutos/);
    expect(texto('Si perdiste o cambiaste el celular')).toMatch(/administrador.*restablezca/);
    expect(texto('Restablecer el doble factor de un usuario')).toMatch(/tu propia cuenta/);
    expect(texto('Gestionar los superadministradores')).toMatch(/al menos dos superadministradores/);
    // odd/tasks/apikeys.md T4 (S3, S5, S8): shown once, expiry options, revocation delay, last use.
    expect(texto('Emitir y administrar las llaves de API')).toMatch(/una sola vez/);
    expect(texto('Emitir y administrar las llaves de API')).toMatch(/Sin vencimiento.*90 días.*1 año/);
    expect(texto('Emitir y administrar las llaves de API')).toMatch(/hasta 1 minuto/);
    expect(texto('Emitir y administrar las llaves de API')).toMatch(/Sin uso todavía/);
    expect(texto('Qué ve y qué hace un superadministrador')).toMatch(/Llaves de API/);
    // odd/tasks/conectados.md T4 (S2-S5): what "Conectados ahora" counts, the 5-minute window, Activo vs Inactivo, restart.
    expect(texto('Consultar el Panel de uso')).toMatch(/Conectados ahora/);
    expect(texto('Consultar el Panel de uso')).toMatch(/no depende del período ni de los filtros/);
    expect(texto('Consultar el Panel de uso')).toMatch(/Activo.*últimos 5 minutos/);
    expect(texto('Consultar el Panel de uso')).toMatch(/Inactivo.*más de 5 minutos/);
    expect(texto('Consultar el Panel de uso')).toMatch(/reinicia.*1 minuto/);
  });

  // odd/tasks/doble-factor-por-usuario.md T4b (S2, S4, S5, S7): the second factor is no longer mandatory for every account;
  // off by default, decided per user by a superadmin in Superadministradores, and turning it off deletes the enrolment.
  it('states the per-user second-factor rule instead of a mandatory one', () => {
    const texto = (titulo: string) => (articulo(titulo) ? textoDe(articulo(titulo)!) : '');
    expect(articulos().filter(a => /obligatori[oa] para todas las cuentas/i.test(textoDe(a))).map(a => a.titulo)).toEqual([]);
    expect(texto('Activar la verificación en dos pasos')).toMatch(/por defecto está desactivad[oa]/);
    expect(texto('Activar la verificación en dos pasos')).toMatch(/superadministrador.*Superadministradores/);
    expect(texto('Activar la verificación en dos pasos')).toMatch(/próximo ingreso/);
    expect(texto('Restablecer el doble factor de un usuario')).toMatch(/desde Usuarios no se puede activar ni desactivar/);
    expect(texto('Gestionar los superadministradores')).toMatch(/Activar doble factor.*Desactivar doble factor/);
    expect(texto('Gestionar los superadministradores')).toMatch(/Por defecto el doble factor está desactivado/);
    expect(texto('Gestionar los superadministradores')).toMatch(/Al desactivarlo se borra su enrolamiento.*nuevo código QR/);
    expect(texto('Gestionar los superadministradores')).toMatch(/No podés cambiar tu propio doble factor/);
  });

  // odd/tasks/politica-clave-parametrizable.md T2 (S4, S5): the lockout by failed passwords, the manual unlock in Usuarios
  // (another superadmin for a superadmin account, nobody their own: L8) and that a password reset does not unlock.
  // T2b (L8): the help says the account locks and an administrator unlocks it, but never promises a locked message: the
  // login screen keeps the generic "Usuario o Pass Incorrecto".
  // odd/tasks/politica-clave-parametrizable.md T3 (S6, "Forzar cambio en el próximo login"): no article still says that a
  // non-compliant password keeps working; the login and policy articles say it must be changed at the next login.
  it('explains the forced change of a password that does not comply with the policy', () => {
    const texto = (titulo: string) => (articulo(titulo) ? textoDe(articulo(titulo)!) : '');
    const todo = DOCUMENTACION.map(textoDe).join(' ');
    expect(todo).not.toMatch(/nadie (es obligado|te obliga) a cambiarla/);
    expect(todo).not.toMatch(/Tu contraseña actual sigue sirviendo/);
    expect(texto('Ingresar y elegir el sistema')).toMatch(/ya no cumple la política de contraseñas vigente, antes de seguir la pantalla te pide una nueva/);
    expect(texto('Ingresar y elegir el sistema')).toMatch(/"Cambiar y continuar"/);
    // T3b (L10 item 1): with the second factor on, the code comes before the new password.
    expect(texto('Ingresar y elegir el sistema')).toMatch(/Si tenés la verificación en dos pasos, primero te pide el código de la app y recién después la contraseña nueva/);
    expect(texto('Crear una contraseña segura')).toMatch(/en tu próximo ingreso la pantalla te pide una nueva antes de entrar/);
    expect(texto('Configurar la política de contraseñas')).toMatch(/no cumpla la política vigente debe cambiarla en ese ingreso/);
  });

  it('explains the lockout by failed passwords and the manual unlock', () => {
    const texto = (titulo: string) => (articulo(titulo) ? textoDe(articulo(titulo)!) : '');
    expect(texto('Ingresar y elegir el sistema')).toMatch(/tu cuenta se bloquea/);
    expect(texto('Ingresar y elegir el sistema')).toMatch(/la pantalla no avisa del bloqueo: seguís viendo "Usuario o Pass Incorrecto"/);
    expect(texto('Crear y editar usuarios')).toMatch(/No podés desbloquear tu propia cuenta/);
    const todo = DOCUMENTACION.map(textoDe).join(' ');
    expect(todo).not.toMatch(/Su cuenta está bloqueada/);
    expect(texto('Crear y editar usuarios')).toMatch(/"Bloqueado"/);
    expect(texto('Crear y editar usuarios')).toMatch(/"Desbloquear"/);
    expect(texto('Crear y editar usuarios')).toMatch(/reiniciar la contraseña no la desbloquea/);
    expect(texto('Gestionar los superadministradores')).toMatch(/"Desbloquear".*otro superadministrador/);
    expect(texto('Configurar la política de contraseñas')).toMatch(/no se desbloquea sola/);
    const faq = articulo('¿Qué hago si mi cuenta quedó bloqueada?');
    expect(faq?.categoria).toBe(CATEGORIA_FAQ);
    expect(textoDe(faq!)).toMatch(/administrador.*Desbloquear/);
  });

  // odd/tasks/roles-prevalecen.md T2/T3 (S7, rule S2-S5 with S4 as rewritten by L14; supersedes the union of roles.md
  // S1/S2): a user with an active role has only the options of their roles, in every system (none where the roles have
  // none); assigning it turns off every individual permission outside the roles, in all systems, and removing it does
  // not restore them; the switches of every system are locked.
  it('states that the role prevails over the individual permissions instead of the union', () => {
    const texto = (titulo: string) => (articulo(titulo) ? textoDe(articulo(titulo)!) : '');
    const asignar = texto('Asignar roles a un usuario');
    expect(asignar).toMatch(/manda el rol en todos los sistemas/);
    expect(asignar).toMatch(/solo las opciones de sus roles/);
    expect(asignar).toMatch(/donde sus roles no tienen opciones no tiene ninguna/);
    expect(asignar).toMatch(/se desactivan todos sus permisos individuales que no son de sus roles, en todos los sistemas/);
    expect(asignar).toMatch(/Retirar el rol no devuelve los permisos individuales/);
    expect(asignar).toMatch(/interruptores de todos los sistemas quedan bloqueados/);
    expect(asignar).toMatch(/Sin roles.*cualquier opción/);
    expect(asignar).not.toMatch(/unión|Ambos|nunca quita los permisos directos|siguen valiendo sus permisos individuales|en los sistemas del rol/);
    const permisos = texto('Configurar los permisos de menú de un usuario');
    expect(permisos).toMatch(/manda el rol en todos los sistemas/);
    expect(permisos).not.toMatch(/Ambos|rol activo con opciones/);
    const faqTexto = texto('¿Por qué no veo una pantalla en el menú o un APS en la lista?');
    expect(faqTexto).toMatch(/manda el rol en todos los sistemas/);
    expect(faqTexto).not.toMatch(/En un sistema donde tenés un rol con opciones/);
    expect(texto('¿Por qué no veo una pantalla en el menú o un APS en la lista?')).not.toMatch(/salvo que también las tengas como permiso directo/);
    // Verifier follow-up A1: removing or deactivating the role keeps the options also held as individual permissions
    // (they were role options, so S2 left them on); the ones turned off at assignment do not come back.
    const faq = texto('¿Por qué no veo una pantalla en el menú o un APS en la lista?');
    expect(faq).toMatch(/Si el rol se desactiva o te lo retiran, seguís viendo las opciones que también tenías como permiso individual \(porque eran del rol\)/);
    expect(faq).toMatch(/los permisos individuales que se desactivaron al asignarte el rol no vuelven/);
    expect(faq).not.toMatch(/dejás de verlas/);
  });

  // odd/tasks/control-bitacora.md (S2, L2-L4): Logs de acceso and Auditoría are logs grouped by day with one sentence per
  // event or change, and Superadministradores is a list grouped by profile; the help no longer describes table columns.
  it('describes the Control logs grouped by day and Superadministradores grouped by profile', () => {
    const texto = (titulo: string) => (articulo(titulo) ? textoDe(articulo(titulo)!) : '');
    const logs = texto('Consultar los logs de acceso');
    expect(logs).toMatch(/"Bitácora de accesos"/);
    expect(logs).toMatch(/agrupados por día/);
    expect(logs).toMatch(/una frase por evento/);
    expect(logs).toMatch(/"3 veces en 41 s"/);
    expect(logs).toMatch(/"Ver los 3 intentos"/);
    expect(logs).toMatch(/filtros aplicados.*cruz/);
    expect(logs).not.toMatch(/Fecha y hora, evento, resultado, motivo/);

    const auditoria = texto('Consultar la auditoría de cambios');
    expect(auditoria).toMatch(/"Bitácora de cambios"/);
    expect(auditoria).toMatch(/agrupados por día/);
    expect(auditoria).toMatch(/una frase por cambio/);
    expect(auditoria).toMatch(/antes → después/);
    expect(auditoria).toMatch(/filtros aplicados.*cruz/);
    expect(auditoria).not.toMatch(/Realizado por, Usuario afectado, Qué cambió, Valor anterior y Valor nuevo/);

    const superadmins = texto('Gestionar los superadministradores');
    expect(superadmins).toMatch(/dos grupos: "Superadministradores".*"Otros usuarios"/);
    expect(superadmins).not.toMatch(/Superadministrador \(Sí o No\)/);

    const conColumnas = ['Consultar los logs de acceso', 'Consultar la auditoría de cambios', 'Gestionar los superadministradores'].filter(t =>
      /columna|\bfila\b/i.test(texto(t))
    );
    expect(conColumnas).toEqual([]);
  });

  it('contains no e-mail addresses', () => {
    const conCorreo = articulos().filter(a => /[\w.+-]+@[\w-]+\.[\w.]+/.test(textoDe(a)));
    expect(conCorreo.map(a => a.titulo)).toEqual([]);
  });
});

// odd/tasks/superadmin-multisistema.md T5 (S7, rule S2-S5; supersedes seguridad.md S6): a superadmin chooses
// "Control" (superadmin screens only) or one of their assigned systems (own menus and roles, like any user),
// switching with the system selector; admins and superadmins assign systems, menus and roles to superadmin accounts,
// while edit, password reset, deactivation, APS and second-factor reset stay restricted.
describe('Contenido del Centro de documentación: superadministrador en varios sistemas', () => {
  const articulo = (titulo: string) => DOCUMENTACION.find(a => a.titulo === titulo);
  const texto = (titulo: string) => (articulo(titulo) ? textoDe(articulo(titulo)!) : '');

  it('no longer describes the superadmin profile as exclusive', () => {
    const exclusivos = DOCUMENTACION.filter(a =>
      /perfil exclusivo|deja de ver el sistema normal|sin este perfil|no usás el resto del sistema/i.test(textoDe(a))
    );
    expect(exclusivos.map(a => a.titulo)).toEqual([]);
  });

  it('explains the two modes and the system selector to the superadmin', () => {
    const t = texto('Qué ve y qué hace un superadministrador');
    expect(t).toMatch(/elegís "Control" o uno de los sistemas que tenés asignados/);
    expect(t).toMatch(/tus propios menús y roles de ese sistema, como cualquier usuario/);
    expect(t).toMatch(/selector de sistema/);
    expect(t).toMatch(/Si no tenés ningún sistema asignado, igual podés entrar como "Control"/);
  });

  // T6 (S5 clarified, L12): assignment stays in Configuración > Usuarios of the normal system, done by whoever has
  // administrator access there (a superadmin too, when working there with that access); the superadmin mode has none.
  it('says where and by whom systems, menus and roles of a superadmin account are assigned', () => {
    const donde = /Configuración > Usuarios del sistema normal \(pestañas Sistemas y Permisos, con su sección Roles\)/;
    const sinPantallas = /Con "Control" no hay pantallas de asignación/;

    const propio = texto('Qué ve y qué hace un superadministrador');
    expect(propio).toMatch(donde);
    expect(propio).toMatch(/lo hace quien tenga acceso de administrador en ese sistema, también vos si trabajás en él con ese acceso/);
    expect(propio).toMatch(sinPantallas);

    const gestion = texto('Gestionar los superadministradores');
    expect(gestion).toMatch(donde);
    expect(gestion).toMatch(/lo hace quien tenga acceso de administrador en ese sistema, también un superadministrador que trabaje en él con ese acceso/);
    expect(gestion).toMatch(sinPantallas);

    const usuarios = texto('Crear y editar usuarios');
    expect(usuarios).toMatch(/lo hace quien tenga acceso de administrador en este sistema, también un superadministrador que trabaje acá con ese acceso/);
    expect(usuarios).toMatch(/con "Control" no hay pantallas de asignación/);

    expect(DOCUMENTACION.filter(a => /un administrador o un superadministrador desde Configuración > Usuarios/.test(textoDe(a))).map(a => a.titulo)).toEqual([]);
  });

  it('tells a superadmin working in a normal system how to get back', () => {
    expect(texto('Ingresar y elegir el sistema')).toMatch(/superadministrador.*"Control".*como cualquier usuario/);
    expect(texto('Cambiar de sistema sin cerrar sesión')).toMatch(/superadministrador.*"Control"/);
  });

  // L15 (rename): the system option, its mode and the sidebar group are called "Control"; the profile keeps its name.
  it('names the system option, its mode and the menu group "Control"', () => {
    const viejo = /"Superadministrador"|(modo|sección|grupo|opción) Superadministrador\b/;
    expect(DOCUMENTACION.filter(a => viejo.test(textoDe(a))).map(a => a.titulo)).toEqual([]);
    expect(texto('Qué ve y qué hace un superadministrador')).toMatch(/solo ves la sección Control/);
  });

  it('lets admins assign systems, menus and roles to superadmin accounts and keeps the rest restricted', () => {
    const usuarios = texto('Crear y editar usuarios');
    expect(usuarios).toMatch(/cuenta de superadministrador podés asignar sistemas, permisos y roles/);
    expect(usuarios).toMatch(/no podés editarla, reiniciarle la contraseña, desactivarla, cambiarle los APS ni restablecerle el doble factor/);
    expect(usuarios).not.toMatch(/no se modifican desde acá/);
    expect(texto('Asignar roles a un usuario')).toMatch(/cuenta de superadministrador/);
    expect(texto('Restablecer el doble factor de un usuario')).toMatch(/cuentas de superadministrador no podés hacerlo/);
    expect(texto('Gestionar los superadministradores')).toMatch(/conserva sus sistemas, menús y roles/);
  });
});

// Visibilidad por modo (superadmin-multisistema S4; reemplaza a seguridad.md S6): en modo Control solo se
// ven Seguridad, esa sección y la pregunta del doble factor; en un sistema normal nunca se ve la sección Control.
describe('Contenido del Centro de documentación: audiencia', () => {
  const visibles = (modoSuperAdmin: boolean) => DOCUMENTACION.filter(a => visibleParaPerfil(a, modoSuperAdmin));
  const categorias = (lista: ArticuloDocumentacion[]) => [...new Set(lista.map(a => a.categoria))];
  const SOLO_SUPERADMIN = new Set([...RUTAS_SUPERADMIN].filter(r => r !== 'cambiar-clave' && r !== 'documentacion').map(r => '/' + r));

  it('shows the superadmin mode only Seguridad, Control and the two-step FAQ', () => {
    const lista = visibles(true);
    expect(categorias(lista).sort()).toEqual(['Control', 'Preguntas frecuentes', 'Seguridad']);
    expect(lista.filter(a => a.categoria === CATEGORIA_FAQ).map(a => a.titulo)).toEqual([
      '¿Qué hago si perdí el celular con la app autenticadora?'
    ]);
    expect(lista.filter(a => a.categoria === 'Seguridad').length).toBe(DOCUMENTACION.filter(a => a.categoria === 'Seguridad').length);
    expect(lista.filter(a => a.categoria === 'Control').length).toBe(7);
  });

  it('hides the Control section from every normal-system session and keeps the rest', () => {
    const lista = visibles(false);
    expect(categorias(lista)).not.toContain('Control');
    expect(lista.length).toBe(DOCUMENTACION.filter(a => a.categoria !== 'Control').length);
  });

  it('only links each profile to screens it can open', () => {
    const permitidasSuperAdmin = new Set([...RUTAS_SUPERADMIN].map(r => '/' + r));
    expect(visibles(true).filter(a => a.ruta && !permitidasSuperAdmin.has(a.ruta)).map(a => `${a.titulo}: ${a.ruta}`)).toEqual([]);
    expect(visibles(false).filter(a => a.ruta && SOLO_SUPERADMIN.has(a.ruta)).map(a => `${a.titulo}: ${a.ruta}`)).toEqual([]);
  });

  it('offers a superadmin popular searches that find something', () => {
    const texto = (a: ArticuloDocumentacion) => textoDe(a).normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase();
    const sinResultados = BUSQUEDAS_POPULARES_SUPERADMIN.filter(b => {
      const termino = b.normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase();
      return !visibles(true).some(a => texto(a).includes(termino));
    });
    expect(BUSQUEDAS_POPULARES_SUPERADMIN.length).toBeGreaterThan(0);
    expect(sinResultados).toEqual([]);
  });
});
