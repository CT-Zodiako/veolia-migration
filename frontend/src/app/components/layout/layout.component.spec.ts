import { Component, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { MessageService } from 'primeng/api';
import { LayoutComponent } from './layout.component';
import { AuthService } from '../../services/auth.service';
import { routes } from '../../app.routes';
import { AuthGuard } from '../../guards/auth.guard';
import { RolesComponent } from '../roles/roles.component';
import { PresenciaService } from '../../services/presencia.service';

// Legacy: front-tarificador/src/App.vue (menu built on mount, App.vue:79-82),
// service/MenuService.js (getMenu filters the static tree by getUserMenu MENU_IDs, MenuService.js:652-696),
// back-tarificador/src/modules/auth/routes.js:78-84 (getUserMenu per user + idSistema from the token).
// Approved deviations: titles in the layout top bar (parity-review-all L20); menu tree read from
// AUGE_MENU per selected system (T13 R3). The system switcher and support panel have no legacy
// equivalent: those tests pin current behavior.

const TREE = [
  { id: 100, label: 'Inicio', children: [] },
  { id: 200, label: 'Configuración', children: [{ id: 201, label: 'APS' }, { id: 202, label: 'Empresas' }, { id: 204, label: 'Usuarios' }] },
  { id: 300, label: 'Suministros', children: [{ id: 301, label: 'Indices CRA' }] }
];

// odd/tasks/superadmin-multisistema.md T4 (S4): a superadmin session in the "Control" option.
const modoSuperAdmin = () => ({ isSuperAdmin: vi.fn(() => true), isModoSuperAdmin: vi.fn(() => true) });
// The same superadmin working in one of their normal systems.
const superAdminEnSistemaNormal = () => ({ isSuperAdmin: vi.fn(() => true), isModoSuperAdmin: vi.fn(() => false) });
const OPCION_SUPERADMIN = { SIST_ID: -1, SIST_NOMBRE: 'Control', esModoSuperAdmin: true };

function setup(opts: { url?: string; sistema?: object | null; usuario?: object | null; auth?: Record<string, unknown> } = {}) {
  localStorage.clear();
  localStorage.setItem('jwtOken', 'tok');
  if (opts.usuario !== null) {
    localStorage.setItem('usuario', JSON.stringify(opts.usuario ?? { SISU_ID: 9, SISU_CORREO: 'ana@veolia.com' }));
  }
  if (opts.sistema !== null) {
    localStorage.setItem('sistema', JSON.stringify(opts.sistema ?? { SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }));
  }
  const authService = {
    getUserMenu: vi.fn(() => of([{ MENU_ID: 100 }, { MENU_ID: 200 }, { MENU_ID: 201 }, { MENU_ID: 204 }])),
    getGeneralMenuTree: vi.fn(() => of(TREE)),
    getSistemasByCorreo: vi.fn(() => of([{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }, { SIST_ID: 3, SIST_NOMBRE: 'SUI853' }])),
    switchSistema: vi.fn(() => of({})),
    isSuperAdmin: vi.fn(() => false),
    isModoSuperAdmin: vi.fn(() => false),
    perfilSesionCambiado$: new Subject<void>(),
    ...opts.auth
  };
  const router = { url: opts.url ?? '/', navigate: vi.fn(() => Promise.resolve(true)) };
  const presencia = { iniciar: vi.fn(), detener: vi.fn() };
  TestBed.configureTestingModule({
    imports: [LayoutComponent],
    providers: [
      { provide: AuthService, useValue: authService },
      { provide: Router, useValue: router },
      { provide: PresenciaService, useValue: presencia }
    ]
  });
  TestBed.overrideComponent(LayoutComponent, { set: { template: '', imports: [] } });
  const fixture = TestBed.createComponent(LayoutComponent);
  fixture.detectChanges();
  return { component: fixture.componentInstance, authService, router, presencia, fixture };
}

describe('LayoutComponent (legacy App.vue + MenuService.js)', () => {
  afterEach(() => localStorage.clear());

  // Legacy MenuService.js:652-696: only menu ids returned by getUserMenu are shown, grouped under their parent.
  it('shows only the options whose MENU_ID the user holds, grouped under their parent', () => {
    const { component, authService } = setup();
    expect(authService.getUserMenu).toHaveBeenCalledTimes(1);
    expect(authService.getGeneralMenuTree).toHaveBeenCalledWith(1);
    expect(component.menuGroups.map(g => [g.label, g.children.map(c => [c.label, c.path])])).toEqual([
      ['Inicio', [['Inicio', '/']]],
      ['Configuración', [['APS', '/aps'], ['Usuarios', '/usuarios']]]
    ]);
  });

  // User: "cuadno yo tneogun opcion selecioanda tambien seleccione al padre para saber ne qu epadre estoy".
  it('marks and opens the parent of the selected option, ignoring the query string', () => {
    const { component } = setup({ url: '/usuarios?aps=1020&mes=11' });
    const [inicio, configuracion] = component.menuGroups;

    expect(component.isActive('/usuarios')).toBe(true);
    expect(component.isActive('/aps')).toBe(false);
    expect(component.isGroupActive(configuracion)).toBe(true);
    expect(component.isGroupActive(inicio)).toBe(false);
    expect(component.menuGroups.map((g) => [g.label, g.expanded])).toEqual([['Inicio', false], ['Configuración', true]]);
  });

  // Legacy routes.js:78-84 needs a token with idSistema; without a session system nothing is requested.
  it('shows no menu and requests nothing without a session system', () => {
    const { component, authService } = setup({ sistema: null });
    expect(authService.getUserMenu).not.toHaveBeenCalled();
    expect(component.menuGroups).toEqual([]);
  });

  // Legacy MenuService.js:657 (if (usrMenu)): a failing menu request leaves the menu empty.
  it('leaves the menu empty when the menu request fails', () => {
    const { component } = setup({ auth: { getUserMenu: vi.fn(() => throwError(() => ({ status: 500 }))) } });
    expect(component.menuGroups).toEqual([]);
  });

  // Approved deviation parity-review-all L20: page titles live in the top bar.
  it.each([
    ['/', 'Inicio'],
    ['/usuarios', 'Gestión de Usuarios'],
    ['/cambiar-clave', 'Cambiar Contraseña'],
    // F2 (odd/tasks/seguridad.md S2): Módulo de Seguridad, superadmin screen since T9 (title unchanged).
    ['/seguridad', 'Módulo de Seguridad'],
    // F4 (odd/tasks/seguridad.md S3): Logs de Acceso, superadmin screen.
    ['/logs-acceso', 'Logs de Acceso'],
    // superadmin-panel S1: Panel, superadmin landing page.
    ['/panel', 'Panel'],
    // odd/tasks/apikeys.md T4 (S1): Llaves de API, superadmin screen.
    ['/llaves-api', 'Llaves de API'],
    // F1 (odd/tasks/roles.md T4, S5): Configuración › Roles, admin screen.
    ['/roles', 'Roles'],
    ['/cssaprovechamiento', 'SUI 853 - Estimación CSS'],
    ['/cargueResiduos', 'SUI 853 - Cargue Residuos'],
    ['/informesGenerados', 'SUI 853 - Cargue Facturación'],
    ['/informesGeneradosMes?x=1', 'SUI 853 - Cargue Facturación Mes'],
    ['/ruta-sin-titulo', '']
  ])('top-bar title for %s is "%s"', (url, title) => {
    const { component } = setup({ url });
    expect(component.getPageTitle()).toBe(title);
  });

  // F1 (odd/tasks/roles.md T4, S1 RF-F1-10): /roles lives in the authenticated shell and is protected like
  // /usuarios (the API answers 403 to non-admins); the sidebar entry comes from AUGE_MENU, not from the routes.
  it('serves /roles in the authenticated shell with the same guards as /usuarios', async () => {
    const shell = routes.find((r) => r.path === '' && r.children)!;
    const roles = shell.children!.find((r) => r.path === 'roles')!;
    const usuarios = shell.children!.find((r) => r.path === 'usuarios')!;

    expect(shell.canActivate).toContain(AuthGuard);
    expect(roles).toBeDefined();
    expect(roles.canActivate).toEqual(usuarios.canActivate);
    expect(await roles.loadComponent!()).toBe(RolesComponent);
  });

  // No legacy equivalent (pinned): sidebar header shows the session system name.
  it('shows the session system name, with a generic fallback', () => {
    expect(setup().component.nombreSistema).toBe('VEO-Regulator');
    TestBed.resetTestingModule();
    expect(setup({ sistema: null }).component.nombreSistema).toBe('Sistema de Gestión');
  });

  // No legacy equivalent (pinned): system switcher lists the user's systems and switches through the API.
  it('switches system through switchSistema and reloads the menu', async () => {
    const { component, authService, router } = setup();
    expect(authService.getSistemasByCorreo).toHaveBeenCalledWith('ana@veolia.com');
    expect(component.sistemasDisponibles.map(s => s.SIST_ID)).toEqual([1, 3]);
    component.cambiarSistema(3);
    expect(authService.switchSistema).toHaveBeenCalledWith(3);
    expect(component.sistemaSeleccionadoId).toBe(3);
    expect(router.navigate).toHaveBeenCalledWith(['/']);
    await Promise.resolve();
    expect(authService.getUserMenu).toHaveBeenCalledTimes(2);
  });

  // Pinned: a failed switch keeps the previous system; switching to the current one does nothing.
  it('keeps the previous system when the switch fails', () => {
    const { component, authService } = setup({ auth: { switchSistema: vi.fn(() => throwError(() => ({ status: 403 }))) } });
    component.cambiarSistema(1);
    expect(authService.switchSistema).not.toHaveBeenCalled();
    component.cambiarSistema(3);
    expect(component.sistemaSeleccionadoId).toBe(1);
    expect(component.cambiandoSistema).toBe(false);
  });

  // Pinned: sidebar collapse state persists in localStorage.
  it('persists the collapsed sidebar', () => {
    const { component } = setup();
    component.toggleSidebar();
    expect(localStorage.getItem('sidebarCollapsed')).toBe('true');
  });

  // Shell redesign S3: the permitted groups are shown under sections, Inicio on top without heading.
  it('organises the permitted groups into sections', () => {
    const { component } = setup();
    expect(component.menuSections.map((s) => [s.label, s.groups.map((g) => g.label)])).toEqual([
      [null, ['Inicio']],
      ['SISTEMA', ['Configuración']]
    ]);
  });

  it('has no sections when the menu request fails', () => {
    const { component } = setup({ auth: { getUserMenu: vi.fn(() => throwError(() => ({ status: 500 }))) } });
    expect(component.menuSections).toEqual([]);
  });

  // Shell redesign S3: breadcrumb above the title names the parent group of the current option.
  it.each([
    ['/usuarios?aps=1020', 'Configuración'],
    ['/aps', 'Configuración'],
    ['/', ''],
    ['/ruta-fuera-del-menu', '']
  ])('breadcrumb for %s is "%s"', (url, breadcrumb) => {
    const { component } = setup({ url });
    expect(component.getBreadcrumb()).toBe(breadcrumb);
  });

  // Shell redesign S3: user card at the bottom of the sidebar.
  it('shows the session user initial and name in the user card', () => {
    const { component } = setup({ usuario: { SISU_ID: 9, SISU_NOMBRE: 'soporte', SISU_CORREO: 'soporte@veolia.com' } });
    expect(component.usuarioNombre).toBe('soporte');
    expect(component.usuarioInicial).toBe('S');
  });

  // F6 (RF-F6-8, odd/tasks/seguridad.md S1): the superadmin group comes from the session, not from AUGE_MENU.
  // T8 (S6) narrowed by superadmin-multisistema S4: superadmin mode is exclusive, so it shows only the
  // Control group, even when the menu API returned normal items.
  it('shows superadmin mode only the Control group, under SISTEMA, even if the menu API returned items', () => {
    const { component } = setup({ sistema: OPCION_SUPERADMIN, auth: modoSuperAdmin() });
    expect(component.menuGroups.map((g) => g.label)).toEqual(['Control']);
    expect(component.menuSections.map((s) => [s.label, s.groups.map((g) => g.label)])).toEqual([
      ['SISTEMA', ['Control']]
    ]);
  });

  // T9 (S2, S6): an admin still holding AUGE_MENU 205 no longer gets Módulo de Seguridad under Configuración.
  it('no longer shows Módulo de Seguridad under Configuración to an admin holding menu 205', () => {
    const tree = [{ id: 200, label: 'Configuración', children: [{ id: 204, label: 'Usuarios' }, { id: 205, label: 'Módulo de Seguridad' }] }];
    const { component } = setup({
      auth: {
        getGeneralMenuTree: vi.fn(() => of(tree)),
        getUserMenu: vi.fn(() => of([{ MENU_ID: 200 }, { MENU_ID: 204 }, { MENU_ID: 205 }]))
      }
    });
    expect(component.menuGroups.map((g) => [g.label, g.children.map((c) => c.path)])).toEqual([['Configuración', ['/usuarios']]]);
  });

  it('keeps the normal menu, without the superadmin group, for everyone else', () => {
    const { component } = setup();
    expect(component.menuGroups.map((g) => g.label)).toEqual(['Inicio', 'Configuración']);
  });

  // superadmin-multisistema S4/S3 ("cada uno separado"): in a normal system a superadmin gets only that system's
  // AUGE_MENU groups, without the Control group, and Inicio as home.
  it('shows a superadmin in a normal system only the normal menu, without the Control group', () => {
    const { component, authService } = setup({ auth: superAdminEnSistemaNormal() });
    expect(authService.getGeneralMenuTree).toHaveBeenCalledWith(1);
    expect(component.menuGroups.map((g) => g.label)).toEqual(['Inicio', 'Configuración']);
    expect(component.menuSections.flatMap((s) => s.groups.map((g) => g.label))).not.toContain('Control');
    expect(component.rutaInicio).toBe('/');
  });

  // T8 (S6) by mode (superadmin-multisistema S4): Inicio of superadmin mode is its Panel; everyone else keeps "/".
  it('uses /panel as the home route in superadmin mode and "/" for everyone else', () => {
    expect(setup({ sistema: OPCION_SUPERADMIN, auth: modoSuperAdmin() }).component.rutaInicio).toBe('/panel');
    TestBed.resetTestingModule();
    expect(setup().component.rutaInicio).toBe('/');
  });

  // superadmin-multisistema S4: the selector moves a superadmin into the "Control" option and back.
  it('switches a superadmin into the "Control" option: /panel and only the Control group', async () => {
    const auth = superAdminEnSistemaNormal();
    const { component, authService, router } = setup({
      auth: {
        ...auth,
        getSistemasByCorreo: vi.fn(() => of([{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }, OPCION_SUPERADMIN])),
        switchSistema: vi.fn(() => { auth.isModoSuperAdmin.mockReturnValue(true); return of({}); })
      }
    });
    expect(component.sistemasDisponibles.map((s) => s.SIST_ID)).toEqual([1, -1]);
    component.cambiarSistema(-1);
    expect(authService.switchSistema).toHaveBeenCalledWith(-1);
    expect(component.sistemaSeleccionadoId).toBe(-1);
    expect(router.navigate).toHaveBeenCalledWith(['/panel']);
    await Promise.resolve();
    expect(component.menuGroups.map((g) => g.label)).toEqual(['Control']);
  });

  it('switches a superadmin out of the "Control" option: Inicio and the normal menu', async () => {
    const auth = modoSuperAdmin();
    const { component, router } = setup({
      sistema: OPCION_SUPERADMIN,
      auth: { ...auth, switchSistema: vi.fn(() => { auth.isModoSuperAdmin.mockReturnValue(false); return of({}); }) }
    });
    expect(component.menuGroups.map((g) => g.label)).toEqual(['Control']);
    component.cambiarSistema(3);
    expect(router.navigate).toHaveBeenCalledWith(['/']);
    expect(router.navigate).not.toHaveBeenCalledWith(['/panel']);
    await Promise.resolve();
    expect(component.menuGroups.map((g) => g.label)).toEqual(['Inicio', 'Configuración']);
  });

  // T4b (L16): a superadmin who revokes their own profile loses the group without reloading the page;
  // T8 (S6): the normal menu is read again, since the superadmin session had none.
  it('removes the superadmin group and reloads the normal menu when the session leaves superadmin mode', () => {
    const auth = modoSuperAdmin();
    const { component, authService } = setup({ auth });
    auth.isModoSuperAdmin.mockReturnValue(false);

    (authService.perfilSesionCambiado$ as Subject<void>).next();

    expect(authService.getUserMenu).toHaveBeenCalledTimes(2);
    expect(component.menuGroups.map((g) => g.label)).toEqual(['Inicio', 'Configuración']);
    expect(component.menuSections.flatMap((s) => s.groups.map((g) => g.label))).not.toContain('Control');
  });

  it('keeps the superadmin group when the AUGE_MENU request fails', () => {
    const { component } = setup({
      auth: { ...modoSuperAdmin(), getUserMenu: vi.fn(() => throwError(() => ({ status: 500 }))) }
    });
    expect(component.menuGroups.map((g) => g.label)).toEqual(['Control']);
  });

  it('opens the superadmin group on its page', () => {
    const { component } = setup({ url: '/logs-acceso', auth: modoSuperAdmin() });
    expect(component.getBreadcrumb()).toBe('Control');
    expect(component.menuGroups.find((g) => g.label === 'Control')?.expanded).toBe(true);
  });

  it('falls back to "Usuario" without a session user', () => {
    const { component } = setup({ usuario: null });
    expect(component.usuarioNombre).toBe('Usuario');
    expect(component.usuarioInicial).toBe('U');
  });

  // odd/tasks/conectados.md T3 (S7): the authenticated shell owns the presence heartbeat lifecycle; it is
  // destroyed on logout or session end (navigation to /login) and created again after a new login.
  it('starts the presence heartbeat when the session shell opens and stops it when the shell closes', () => {
    const { presencia, fixture } = setup();
    expect(presencia.iniciar).toHaveBeenCalledTimes(1);
    expect(presencia.detener).not.toHaveBeenCalled();
    fixture.destroy();
    expect(presencia.detener).toHaveBeenCalledTimes(1);
  });
});

@Component({ standalone: true, template: '' })
class BlankPageComponent {}

// Shell redesign S3 rendered with the real template.
describe('LayoutComponent shell (rendered)', () => {
  afterEach(() => localStorage.clear());

  async function render(url: string, enModoSuperAdmin = false, sistemas: object[] = [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }]) {
    localStorage.clear();
    localStorage.setItem('jwtOken', 'tok');
    localStorage.setItem('usuario', JSON.stringify({ SISU_ID: 9, SISU_NOMBRE: 'Ana', SISU_APELLIDO: 'Pérez', SISU_CORREO: 'ana@veolia.com' }));
    localStorage.setItem('sistema', JSON.stringify(enModoSuperAdmin ? OPCION_SUPERADMIN : { SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }));
    TestBed.configureTestingModule({
      imports: [LayoutComponent],
      providers: [
        // The app is zoneless (main.ts): render the shell the same way.
        provideZonelessChangeDetection(),
        provideRouter([{ path: '**', component: BlankPageComponent }]),
        MessageService,
        {
          provide: AuthService,
          useValue: {
            getUserMenu: vi.fn(() => of([{ MENU_ID: 100 }, { MENU_ID: 200 }, { MENU_ID: 201 }, { MENU_ID: 204 }])),
            getGeneralMenuTree: vi.fn(() => of(TREE)),
            getSistemasByCorreo: vi.fn(() => of(sistemas)),
            switchSistema: vi.fn(() => of({})),
            logout: vi.fn(() => of({})),
            isSuperAdmin: vi.fn(() => enModoSuperAdmin),
            isModoSuperAdmin: vi.fn(() => enModoSuperAdmin),
            perfilSesionCambiado$: new Subject<void>()
          }
        },
        { provide: PresenciaService, useValue: { iniciar: vi.fn(), detener: vi.fn() } }
      ]
    });
    await TestBed.inject(Router).navigateByUrl(url);
    const fixture = TestBed.createComponent(LayoutComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    const texts = (selector: string) => Array.from(el.querySelectorAll(selector)).map((n) => n.textContent?.replace(/\s+/g, ' ').trim());
    return { fixture, el, texts };
  }

  it('renders section headings only for non-empty sections, Inicio without heading', async () => {
    const { texts } = await render('/');
    expect(texts('.menu-section-title')).toEqual(['SISTEMA']);
    expect(texts('.menu-section .nav-label')).toEqual(['Inicio', 'Configuración']);
  });

  it('marks the active parent and child and shows the breadcrumb over the title', async () => {
    const { texts } = await render('/usuarios?aps=1020');
    expect(texts('.menu-parent.parent-active .nav-label')).toEqual(['Configuración']);
    expect(texts('.submenu-item.active')).toEqual(['Usuarios']);
    expect(texts('.top-bar-breadcrumb')).toEqual(['Configuración']);
    expect(texts('.top-bar-title')).toEqual(['Gestión de Usuarios']);
  });

  it('shows no breadcrumb for a route outside the menu', async () => {
    const { el } = await render('/ruta-fuera-del-menu');
    expect(el.querySelector('.top-bar-breadcrumb')).toBeNull();
  });

  it('renders the Control entry only in superadmin mode', async () => {
    const admin = await render('/');
    expect(admin.texts('.menu-section .nav-label')).not.toContain('Control');
    TestBed.resetTestingModule();
    const superAdmin = await render('/logs-acceso', true);
    expect(superAdmin.texts('.menu-section .nav-label')).toContain('Control');
    expect(superAdmin.texts('.submenu-item.active')).toEqual(['Logs de Acceso']);
    expect(superAdmin.texts('.top-bar-title')).toEqual(['Logs de Acceso']);
  });

  // T8 (S6): a superadmin's sidebar is only the Control section (no Inicio, no AUGE_MENU groups).
  it('renders only the Control section in superadmin mode', async () => {
    const { texts } = await render('/panel', true);
    expect(texts('.menu-section-title')).toEqual(['SISTEMA']);
    expect(texts('.menu-section .nav-label')).toEqual(['Control']);
    expect(texts('.submenu-item')).toEqual(['Panel', 'Logs de Acceso', 'Auditoría', 'Superadministradores', 'Módulo de Seguridad', 'Llaves de API']);
  });

  // odd/tasks/apikeys.md T4 (S1): Llaves de API is a Control entry with its top-bar title.
  it('marks Llaves de API active under Control for a superadmin', async () => {
    const { texts } = await render('/llaves-api', true);
    expect(texts('.submenu-item.active')).toEqual(['Llaves de API']);
    expect(texts('.top-bar-title')).toEqual(['Llaves de API']);
    expect(texts('.top-bar-breadcrumb')).toEqual(['Control']);
  });

  // T9 (S2, S6): the Módulo de Seguridad is a Control entry: active there, same top-bar title.
  it('marks Módulo de Seguridad active under Control for a superadmin', async () => {
    const { texts } = await render('/seguridad', true);
    expect(texts('.submenu-item.active')).toEqual(['Módulo de Seguridad']);
    expect(texts('.top-bar-title')).toEqual(['Módulo de Seguridad']);
    expect(texts('.top-bar-breadcrumb')).toEqual(['Control']);
  });

  // T8 (S6): the logo is the superadmin's way back to its Panel; for everyone else the header is unchanged.
  it('links the logo to /panel in superadmin mode only', async () => {
    const superAdmin = await render('/auditoria', true);
    expect(superAdmin.el.querySelector('a.sidebar-home-link')?.getAttribute('href')).toBe('/panel');
    expect(superAdmin.el.querySelector('a.sidebar-home-link img.sidebar-logo')).not.toBeNull();
    TestBed.resetTestingModule();
    const normal = await render('/');
    expect(normal.el.querySelector('a.sidebar-home-link')).toBeNull();
    expect(normal.el.querySelector('img.sidebar-logo')).not.toBeNull();
  });

  // superadmin-multisistema S4: the system selector shows the "Control" option apart, with a shield.
  it('shows the "Control" option in the system selector, marked with a shield', async () => {
    const { fixture, el, texts } = await render('/', false, [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }, OPCION_SUPERADMIN]);
    expect(el.querySelector('.sistema-switch-button .pi-building')).not.toBeNull();
    (el.querySelector('.sistema-switch-button') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(texts('.sistema-dropdown-item')).toEqual(['VEO-Regulator', 'Control']);
    const [normal, superAdmin] = Array.from(el.querySelectorAll('.sistema-dropdown-item'));
    expect(normal.classList.contains('active')).toBe(true);
    expect(normal.querySelector('.pi-building')).not.toBeNull();
    expect(normal.classList.contains('sistema-dropdown-item-superadmin')).toBe(false);
    expect(superAdmin.querySelector('.pi-shield')).not.toBeNull();
    expect(superAdmin.classList.contains('sistema-dropdown-item-superadmin')).toBe(true);
  });

  // User: "arregla esto cuando doy clic en otor lado no se cierra": the system selector closes on a click
  // anywhere outside it and on Escape, but not on a click inside its own panel.
  const DOS_SISTEMAS = [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }, { SIST_ID: 3, SIST_NOMBRE: 'SUI853' }];

  async function abrirSelectorSistema() {
    const r = await render('/', false, DOS_SISTEMAS);
    r.fixture.autoDetectChanges();
    const trigger = r.el.querySelector('.sistema-switch-button') as HTMLButtonElement;
    trigger.click();
    await r.fixture.whenStable();
    expect(r.el.querySelector('.sistema-dropdown')).not.toBeNull();
    return { ...r, trigger };
  }

  it('closes the system selector on a click anywhere outside it', async () => {
    const { fixture, el } = await abrirSelectorSistema();
    document.body.click();
    await fixture.whenStable();
    expect(el.querySelector('.sistema-dropdown')).toBeNull();
  });

  it('keeps the system selector open on a click inside it until a system is chosen', async () => {
    const { fixture, el } = await abrirSelectorSistema();
    (el.querySelector('.sistema-dropdown') as HTMLElement).click();
    await fixture.whenStable();
    expect(el.querySelector('.sistema-dropdown')).not.toBeNull();
    (el.querySelectorAll('.sistema-dropdown-item')[1] as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(TestBed.inject(AuthService).switchSistema).toHaveBeenCalledWith(3);
    expect(el.querySelector('.sistema-dropdown')).toBeNull();
  });

  it('closes the system selector on Escape and returns focus to its button', async () => {
    const { fixture, el, trigger } = await abrirSelectorSistema();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await fixture.whenStable();
    expect(el.querySelector('.sistema-dropdown')).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });

  it('marks the current "Control" option in the selector button with a shield', async () => {
    const { el, texts } = await render('/panel', true, [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }, OPCION_SUPERADMIN]);
    expect(texts('.sistema-switch-button')).toEqual(['Control']);
    expect(el.querySelector('.sistema-switch-button .pi-shield')).not.toBeNull();
    expect(el.querySelector('.sistema-switch-button .pi-building')).toBeNull();
  });

  it('has no floating help button', async () => {
    const { el } = await render('/');
    expect(el.querySelector('.ayuda-flotante')).toBeNull();
  });

  it('shows the user card with initial, name and "Sesión activa"', async () => {
    const { texts } = await render('/');
    expect(texts('.sidebar-user-avatar')).toEqual(['A']);
    expect(texts('.sidebar-user-name')).toEqual(['Ana']);
    expect(texts('.sidebar-user-status')).toEqual(['Sesión activa']);
  });
});
