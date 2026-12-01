import { ApplicationRef, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Observable, Subject, of, throwError } from 'rxjs';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { RolesComponent } from './roles.component';
import { AuthService, MenuCatalogItem } from '../../services/auth.service';
import { Rol, RolDetalle, RolRespuesta, RolesService } from '../../services/roles.service';

// odd/tasks/roles.md T4 (S1 RF-F1-1..6/9, S3 D1/D2, S5 artboard design/roles/03-tarjetas-matriz.html):
// role cards (state, users, items, coverage per system), roles × menu-items matrix saved per role,
// create/edit with the server messages, deactivate/reactivate/delete rules, empty and error states.

const CATALOGO: MenuCatalogItem[] = [
  { id: 100, label: 'Inicio', parentId: null, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 200, label: 'Configuración', parentId: null, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 201, label: 'APS', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 202, label: 'Empresas', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 204, label: 'Usuarios', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 800, label: 'Sui', parentId: null, sistemaId: 3, sistemaNombre: 'SUI 853' },
  { id: 801, label: 'Formatos y Formularios', parentId: 800, sistemaId: 3, sistemaNombre: 'SUI 853' },
  { id: 802, label: 'Cargue Complementario', parentId: 800, sistemaId: 3, sistemaNombre: 'SUI 853' }
];

const ANALISTA: RolDetalle = {
  id: 1, nombre: 'Analista tarifas', descripcion: 'Cálculo y consulta', estado: 1, activo: true,
  usuariosAsignados: 2, cantidadItems: 4, items: [100, 200, 201, 202]
};
const AUDITOR: RolDetalle = {
  id: 2, nombre: 'Auditor histórico', descripcion: null, estado: 0, activo: false,
  usuariosAsignados: 0, cantidadItems: 2, items: [800, 801]
};

function resumen({ items, ...rol }: RolDetalle): Rol {
  return rol;
}

type Respuesta<T> = () => Observable<T>;

function render(opts: {
  roles?: RolDetalle[];
  listar?: Respuesta<Rol[]>;
  crear?: Respuesta<unknown>;
  editar?: Respuesta<unknown>;
  eliminar?: Respuesta<unknown>;
} = {}) {
  const detalles = opts.roles ?? [ANALISTA, AUDITOR];
  const roles = {
    listar: vi.fn(opts.listar ?? (() => of(detalles.map(resumen)))),
    obtener: vi.fn((id: number) => of({ ...detalles.find((r) => r.id === id)! })),
    crear: vi.fn(opts.crear ?? (() => of({ id: 9, message: 'Rol creado' }))),
    editar: vi.fn(opts.editar ?? (() => of({ message: 'Rol actualizado' }))),
    desactivar: vi.fn(() => of({ message: 'Rol desactivado' })),
    reactivar: vi.fn(() => of({ message: 'Rol reactivado' })),
    eliminar: vi.fn(opts.eliminar ?? (() => of({ message: 'Rol eliminado' })))
  };
  const auth = { getMenuCatalog: vi.fn(() => of(CATALOGO)) };
  const confirmation = { confirm: vi.fn() };
  TestBed.configureTestingModule({
    imports: [RolesComponent],
    providers: [
      { provide: RolesService, useValue: roles },
      { provide: AuthService, useValue: auth },
      { provide: ConfirmationService, useValue: confirmation }
    ]
  });
  const fixture = TestBed.createComponent(RolesComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const texto = (sel: string) => Array.from(el.querySelectorAll(sel)).map((n) => (n.textContent ?? '').replace(/\s+/g, ' ').trim());
  // Text of each element's children joined by a blank (cells laid out in a grid without text between them).
  const partes = (sel: string) => Array.from(el.querySelectorAll(sel))
    .map((n) => Array.from(n.children).map((c) => (c.textContent ?? '').trim()).filter(Boolean).join(' '));
  return { fixture, component: fixture.componentInstance, roles, auth, confirmation, el, texto, partes };
}

function ultimaConfirmacion(confirmation: { confirm: ReturnType<typeof vi.fn> }): Confirmation {
  return confirmation.confirm.mock.calls.at(-1)![0] as Confirmation;
}

describe('RolesComponent', () => {
  it('shows one card per role with state, description, users, items and coverage per system', () => {
    const { texto, partes, roles, el } = render();

    expect(roles.obtener).toHaveBeenCalledTimes(2);
    expect(texto('.rol-card h3')).toEqual(['Analista tarifas', 'Auditor histórico']);
    expect(texto('.rol-card .pill')).toEqual(['Activo', 'Inactivo']);
    expect(texto('.rol-card .rol-desc')).toEqual(['Cálculo y consulta', 'Sin descripción']);
    expect(texto('.rol-card:first-child .rol-stat')).toEqual(['2 usuarios', '3 ítems de menú']);
    expect(partes('.rol-card:first-child .cobertura-fila')).toEqual(['VEO-REGULATOR 3/4', 'SUI 853 0/2']);
    expect(partes('.rol-card:nth-child(2) .cobertura-fila')).toEqual(['VEO-REGULATOR 0/4', 'SUI 853 1/2']);
    expect(el.querySelector('.rol-card:nth-child(2)')?.classList.contains('inactivo')).toBe(true);
    expect(texto('.rol-card .rol-nota')).toEqual(['Con usuarios: no se elimina, se desactiva', 'Sin usuarios: se puede eliminar']);
  });

  it('filters the cards by state and by name, description or menu item, with an empty-search state', () => {
    const { component, fixture, texto } = render();

    component.filtroEstado = 'activos';
    fixture.detectChanges();
    expect(texto('.rol-card h3')).toEqual(['Analista tarifas']);

    component.filtroEstado = 'todos';
    component.busqueda = 'formularios';
    fixture.detectChanges();
    expect(texto('.rol-card h3')).toEqual(['Auditor histórico']);

    component.busqueda = 'zzz';
    fixture.detectChanges();
    expect(texto('.estado-vacio h4')).toEqual(['Ningún rol coincide']);
    component.limpiarFiltros();
    fixture.detectChanges();
    expect(texto('.rol-card h3')).toHaveLength(2);
  });

  it('shows the empty state when there are no roles, without reading role details', () => {
    const { texto, roles } = render({ roles: [] });

    expect(roles.obtener).not.toHaveBeenCalled();
    expect(texto('.estado-vacio h4')).toEqual(['Todavía no hay roles']);
    expect(texto('.estado-vacio button')).toEqual(['Crear el primer rol']);
  });

  it('shows the load error with the server message, and an access denial for a non-admin', () => {
    const fallo = render({ listar: () => throwError(() => ({ status: 500, error: { message: 'Error al consultar los roles' } })) });
    expect(fallo.texto('.error-message')).toEqual(['Error al consultar los roles']);
    expect(fallo.texto('.rol-card')).toEqual([]);

    TestBed.resetTestingModule();
    const denegado = render({ listar: () => throwError(() => ({ status: 403, error: { message: 'No tiene permisos de administrador' } })) });
    expect(denegado.texto('.acceso-denegado h4')).toEqual(['Acceso denegado']);
    expect(denegado.texto('.acceso-denegado p')[0]).toContain('No tiene permisos de administrador');
  });

  it('creates a role with the trimmed name and its items plus their parents', () => {
    const { component, fixture, roles, texto } = render();
    component.nuevoRol();
    component.formNombre = '  Consulta   SUI ';
    component.formDescripcion = ' Solo SUI ';
    component.alternarHoja(801);
    fixture.detectChanges();
    expect(texto('.drawer-resumen')).toEqual(['1 ítem en 1 sistema']);

    component.guardarFormulario();

    expect(roles.crear).toHaveBeenCalledWith({ nombre: 'Consulta SUI', descripcion: 'Solo SUI', items: [800, 801] });
    expect(component.formularioAbierto).toBe(false);
    expect(roles.listar).toHaveBeenCalledTimes(2);
    fixture.detectChanges();
    expect(texto('.success-message')).toEqual(['Rol creado']);
  });

  it('rejects a duplicate name (case and blanks insensitive) before sending, with the server wording', () => {
    const { component, fixture, roles, texto } = render();
    component.nuevoRol();
    component.formNombre = ' ANALISTA   tarifas';
    component.guardarFormulario();
    fixture.detectChanges();

    expect(roles.crear).not.toHaveBeenCalled();
    expect(texto('.field-error')).toEqual(['Ya existe un rol con ese nombre']);
  });

  it('shows the API 409 and 400 messages in the form and keeps it open', () => {
    const conflicto = render({ crear: () => throwError(() => ({ status: 409, error: { message: 'Ya existe un rol con ese nombre' } })) });
    conflicto.component.nuevoRol();
    conflicto.component.formNombre = 'Nuevo';
    conflicto.component.guardarFormulario();
    conflicto.fixture.detectChanges();
    expect(conflicto.component.formularioAbierto).toBe(true);
    expect(conflicto.texto('.drawer .error-message')).toEqual(['Ya existe un rol con ese nombre']);

    TestBed.resetTestingModule();
    const msg = 'El nombre del rol es demasiado largo: máximo 100 caracteres (las letras con tilde cuentan como 2)';
    const invalido = render({ editar: () => throwError(() => ({ status: 400, error: { message: msg } })) });
    invalido.component.editarRol(invalido.component.roles[0]);
    invalido.component.formNombre = 'Otro nombre';
    invalido.component.guardarFormulario();
    invalido.fixture.detectChanges();
    expect(invalido.roles.editar).toHaveBeenCalledWith(1, { nombre: 'Otro nombre', descripcion: 'Cálculo y consulta', items: [100, 200, 201, 202] });
    expect(invalido.texto('.drawer .error-message')).toEqual([msg]);
  });

  it('asks before deactivating, explaining that access stops at the next login or menu query', () => {
    const { component, roles, confirmation } = render();
    component.desactivar(component.roles[0]);

    const confirmacion = ultimaConfirmacion(confirmation);
    expect(confirmacion.header).toBe('Desactivar rol');
    expect(confirmacion.message).toBe('«Analista tarifas» deja de otorgar acceso a 2 usuarios desde su próximo inicio de sesión o consulta de menú. '
      + 'Los permisos directos y los demás roles no cambian. El rol se conserva y se puede reactivar.');
    expect(roles.desactivar).not.toHaveBeenCalled();
    confirmacion.accept!();
    expect(roles.desactivar).toHaveBeenCalledWith(1);

    component.reactivar(component.roles[1]);
    expect(ultimaConfirmacion(confirmation).message).toBe('«Auditor histórico» vuelve a otorgar acceso a 0 usuarios desde su próximo inicio de sesión o consulta de menú.');
    ultimaConfirmacion(confirmation).accept!();
    expect(roles.reactivar).toHaveBeenCalledWith(2);
  });

  it('never deletes a role with users: it explains and offers to deactivate it instead', () => {
    const { component, roles, confirmation } = render();
    component.eliminar(component.roles[0]);

    const confirmacion = ultimaConfirmacion(confirmation);
    expect(confirmacion.header).toBe('No se puede eliminar el rol');
    expect(confirmacion.message).toBe('«Analista tarifas» está asignado a 2 usuarios. Un rol con usuarios no se elimina: '
      + 'desactívelo para que deje de otorgar acceso; se conserva y se puede reactivar.');
    expect(confirmacion.acceptLabel).toBe('Desactivar rol');
    confirmacion.accept!();
    expect(roles.eliminar).not.toHaveBeenCalled();
    expect(roles.desactivar).toHaveBeenCalledWith(1);
  });

  it('deletes a role without users after confirming, and shows the API 409 when it got users meanwhile', () => {
    const msg = 'No se puede eliminar el rol porque está asignado a 1 usuario(s). Desactívelo en su lugar.';
    const { component, fixture, roles, confirmation, texto } = render({ eliminar: () => throwError(() => ({ status: 409, error: { message: msg } })) });
    component.eliminar(component.roles[1]);

    expect(ultimaConfirmacion(confirmation).header).toBe('Eliminar rol');
    ultimaConfirmacion(confirmation).accept!();
    fixture.detectChanges();
    expect(roles.eliminar).toHaveBeenCalledWith(2);
    expect(texto('.error-message')).toEqual([msg]);
  });

  it('edits several roles in the matrix by system, with tri-state groups, and saves each role with PUT and its items', () => {
    const { component, fixture, roles, el, texto } = render();
    component.cambiarVista('matriz');
    fixture.detectChanges();

    expect(texto('.matriz thead th.col-rol b')).toEqual(['Analista tarifas', 'Auditor histórico']);
    expect(texto('.matriz tr.fila-sistema th')).toEqual(['VEO-REGULATOR', 'SUI 853']);
    const grupo = el.querySelector('input[data-celda-grupo="1:g200"]') as HTMLInputElement;
    expect(grupo.indeterminate).toBe(true);
    expect(grupo.checked).toBe(false);

    component.alternarGrupoMatriz(1, component.catalogo.sistemas[0].grupos[0]);
    component.alternarCelda(2, 802);
    fixture.detectChanges();
    expect((el.querySelector('input[data-celda-grupo="1:g200"]') as HTMLInputElement).checked).toBe(true);
    expect(texto('.matriz-barra .cambios')).toEqual(['2 cambios sin guardar en «Analista tarifas», «Auditor histórico»']);

    component.guardarRolMatriz(component.roles[0]);
    expect(roles.editar).toHaveBeenCalledWith(1, { nombre: 'Analista tarifas', descripcion: 'Cálculo y consulta', items: [100, 200, 201, 202, 204] });
    fixture.detectChanges();
    expect(texto('.matriz-barra .cambios')).toEqual(['1 cambio sin guardar en «Auditor histórico»']);

    component.guardarMatriz();
    expect(roles.editar).toHaveBeenLastCalledWith(2, { nombre: 'Auditor histórico', descripcion: null, items: [800, 801, 802] });
    fixture.detectChanges();
    expect(texto('.matriz-barra .cambios')).toEqual(['Sin cambios']);
  });

  it('discards the matrix changes', () => {
    const { component, fixture, texto } = render();
    component.cambiarVista('matriz');
    component.alternarCelda(1, 204);
    fixture.detectChanges();
    expect(texto('.matriz-barra .cambios')).toEqual(['1 cambio sin guardar en «Analista tarifas»']);

    component.descartarMatriz();
    fixture.detectChanges();
    expect(texto('.matriz-barra .cambios')).toEqual(['Sin cambios']);
  });
});

// odd/tasks/roles-prevalecen.md L11 follow-up: the app is zoneless (main.ts has no provideZoneChangeDetection), so a state
// change made from the confirmation dialog's `accept` (a listener of the dialog's view) or from the API answer re-renders
// this view only when it is announced; otherwise the view stays stale and the dev-mode check throws NG0100.
describe('RolesComponent confirmed changes in a zoneless app (roles-prevalecen L11)', () => {
  it('deactivates a role from its card: disables the actions, shows the answer while reloading, then the reloaded card', async () => {
    const desactivar$ = new Subject<RolRespuesta>();
    const listarDespues$ = new Subject<Rol[]>();
    const roles = {
      listar: vi.fn((): Observable<Rol[]> => of([resumen(ANALISTA), resumen(AUDITOR)])),
      obtener: vi.fn((id: number) => of({ ...[ANALISTA, AUDITOR].find((r) => r.id === id)! })),
      desactivar: vi.fn(() => desactivar$)
    };
    const confirmation = { confirm: vi.fn() };
    TestBed.configureTestingModule({
      imports: [RolesComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: RolesService, useValue: roles },
        { provide: AuthService, useValue: { getMenuCatalog: vi.fn(() => of(CATALOGO)) } },
        { provide: ConfirmationService, useValue: confirmation }
      ]
    });
    const appRef = TestBed.inject(ApplicationRef);
    const fixture = TestBed.createComponent(RolesComponent);
    fixture.autoDetectChanges();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const boton = (etiqueta: string) => el.querySelector(`button[aria-label="${etiqueta}"]`) as HTMLButtonElement;
    const texto = (sel: string) => Array.from(el.querySelectorAll(sel)).map((n) => (n.textContent ?? '').trim());

    boton('Desactivar Analista tarifas').click();
    await fixture.whenStable();
    expect(roles.desactivar).not.toHaveBeenCalled();
    // The dialog's accept button: its click is a listener of the dialog's view, which schedules the tick.
    ultimaConfirmacion(confirmation).accept!();
    appRef.tick();
    expect(roles.desactivar).toHaveBeenCalledWith(1);
    expect(boton('Desactivar Analista tarifas').disabled).toBe(true);

    roles.listar.mockImplementation(() => listarDespues$);
    desactivar$.next({ message: 'Rol desactivado' });
    desactivar$.complete();
    appRef.tick();
    await fixture.whenStable();
    expect(texto('.success-message')).toEqual(['Rol desactivado']);
    expect(boton('Desactivar Analista tarifas').disabled).toBe(false);

    listarDespues$.next([{ ...resumen(ANALISTA), estado: 0, activo: false }, resumen(AUDITOR)]);
    listarDespues$.complete();
    await fixture.whenStable();
    expect(roles.listar).toHaveBeenCalledTimes(2);
    expect(texto('.rol-card .pill')).toEqual(['Inactivo', 'Inactivo']);
    expect(texto('.success-message')).toEqual(['Rol desactivado']);
  });

  it('creates a role from the side panel: closes it and shows the answer while the list reloads', async () => {
    const crear$ = new Subject<RolRespuesta>();
    const listarDespues$ = new Subject<Rol[]>();
    const roles = {
      listar: vi.fn((): Observable<Rol[]> => of([resumen(ANALISTA)])),
      obtener: vi.fn((id: number) => of({ ...[ANALISTA, AUDITOR].find((r) => r.id === id)! })),
      crear: vi.fn(() => crear$)
    };
    TestBed.configureTestingModule({
      imports: [RolesComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: RolesService, useValue: roles },
        { provide: AuthService, useValue: { getMenuCatalog: vi.fn(() => of(CATALOGO)) } },
        { provide: ConfirmationService, useValue: { confirm: vi.fn() } }
      ]
    });
    const appRef = TestBed.inject(ApplicationRef);
    const fixture = TestBed.createComponent(RolesComponent);
    fixture.autoDetectChanges();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const texto = (sel: string) => Array.from(el.querySelectorAll(sel)).map((n) => (n.textContent ?? '').trim());
    const botonTexto = (t: string) => Array.from(el.querySelectorAll('button')).find((b) => b.textContent!.trim() === t)!;

    botonTexto('Nuevo rol').click();
    await fixture.whenStable();
    const nombre = el.querySelector('#rol-nombre') as HTMLInputElement;
    nombre.value = 'Auditor histórico';
    nombre.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    botonTexto('Crear rol').click();
    await fixture.whenStable();
    expect(roles.crear).toHaveBeenCalledWith({ nombre: 'Auditor histórico', descripcion: null, items: [] });
    expect(el.querySelector('.drawer')).not.toBeNull();

    roles.listar.mockImplementation(() => listarDespues$);
    crear$.next({ message: 'Rol creado' });
    crear$.complete();
    appRef.tick();
    await fixture.whenStable();
    expect(el.querySelector('.drawer')).toBeNull();
    expect(texto('.success-message')).toEqual(['Rol creado']);

    listarDespues$.next([resumen(ANALISTA), resumen(AUDITOR)]);
    listarDespues$.complete();
    await fixture.whenStable();
    expect(texto('.rol-card h3')).toEqual(['Analista tarifas', 'Auditor histórico']);
  });
});
