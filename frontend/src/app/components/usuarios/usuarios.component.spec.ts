import { ApplicationRef, CUSTOM_ELEMENTS_SCHEMA, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Subject, from, of, throwError } from 'rxjs';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { Table } from 'primeng/table';
import { Tooltip } from 'primeng/tooltip';
import { UsuariosComponent } from './usuarios.component';
import { AuthService, Usuario } from '../../services/auth.service';
import { PermisosComponent } from './permisos/permisos.component';
import { AsignacionSistemaComponent } from './asignacion-sistema/asignacion-sistema.component';
import { ApsxUsuarioComponent } from './apsx-usuario/apsx-usuario.component';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClaveService } from '../../services/politica-clave.service';
import { RolDeUsuario, RolesService, UsuarioConRoles } from '../../services/roles.service';
import { SegundoFactorUsuario, UsuariosService } from '../../services/usuarios.service';

const usuarios: Usuario[] = [
  { SISU_ID: 1, SISU_NOMBRE: 'Ana', SISU_APELLIDO: 'Zuluaga', SISU_CORREO: 'ana@veolia.com', SISU_ESTADO: 1 },
  { SISU_ID: 2, SISU_NOMBRE: 'Luis', SISU_APELLIDO: 'Arango', SISU_CORREO: 'luis@otra.com', SISU_ESTADO: 1 },
  { SISU_ID: 3, SISU_NOMBRE: 'Marta', SISU_APELLIDO: 'Méndez', SISU_CORREO: 'marta@veolia.com', SISU_ESTADO: 0 }
];

function render(opts: {
  registro?: () => unknown;
  obtenerVigente?: () => unknown;
  getAllUsers?: () => unknown;
  updateUsuario?: () => unknown;
  resetPass?: () => unknown;
  rolesPorUsuario?: () => unknown;
  estadosSegundoFactor?: () => unknown;
  restablecerSegundoFactor?: (sisuId: number) => unknown;
  desbloquear?: (sisuId: number) => unknown;
  getUserbyId?: () => unknown;
  sisuIdSesion?: number;
  /** Renders the real APS, Sistemas and Permisos tabs instead of stubbing them out. */
  pestanas?: boolean;
  /** Bootstraps like main.ts (no provideZoneChangeDetection): only notified views re-render (roles-prevalecen L11). */
  zoneless?: boolean;
} = {}) {
  const auth = {
    getAllUsers: vi.fn(opts.getAllUsers ?? (() => of(usuarios.map((u) => ({ ...u }))))),
    updateUsuario: vi.fn(opts.updateUsuario ?? (() => of({ rowsAffected: 1 }))),
    resetPass: vi.fn(opts.resetPass ?? (() => of('Nueva123'))),
    registro: vi.fn(opts.registro ?? (() => of({ rowsAffected: 1 }))),
    getUserbyId: vi.fn(opts.getUserbyId ?? (() => of([]))),
    sisuIdSesion: vi.fn(() => opts.sisuIdSesion ?? 99),
    // Read by the APS, Sistemas and Permisos tabs when they are rendered (pestanas).
    getApsAsignadas: vi.fn(() => of({ asignadas: [{ APSA_ID: 1, APSA_NOMAPS: 'Bogotá' }], sinAsignar: [] })),
    getSistemasPorUsuario: vi.fn(() => of({ asignados: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], sinAsignar: [] })),
    getMenuUserOptions: vi.fn(() => of([])),
    getMenuCatalog: vi.fn(() => of([]))
  };
  // UsuariosService. odd/tasks/doble-factor.md T5/T6: "Doble factor" column; by default nobody is enrolled.
  const usuariosService = {
    estadosSegundoFactor: vi.fn(opts.estadosSegundoFactor ?? (() => of([]))),
    restablecerSegundoFactor: vi.fn(opts.restablecerSegundoFactor ?? (() => of({ message: 'Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.' }))),
    // odd/tasks/politica-clave-parametrizable.md T2 (S5): manual unlock.
    desbloquear: vi.fn(opts.desbloquear ?? (() => of({ message: 'Usuario desbloqueado: ya puede ingresar con su contraseña.' })))
  };
  const confirmation = { confirm: vi.fn() };
  const politicaClave = { obtenerVigente: vi.fn(opts.obtenerVigente ?? (() => of({ ...POLITICA_CLAVE_POR_DEFECTO }))) };
  // F1 (odd/tasks/roles.md T4, T3b): roles column read in one request; by default nobody holds a role.
  const roles = {
    listar: vi.fn(() => of([])),
    rolesDeUsuario: vi.fn(() => of([])),
    rolesPorUsuario: vi.fn(opts.rolesPorUsuario ?? (() => of([])))
  };
  TestBed.configureTestingModule({
    imports: [UsuariosComponent],
    providers: [
      ...(opts.zoneless ? [provideZonelessChangeDetection()] : []),
      { provide: AuthService, useValue: auth },
      { provide: RolesService, useValue: roles },
      { provide: UsuariosService, useValue: usuariosService },
      { provide: ConfirmationService, useValue: confirmation },
      { provide: PoliticaClaveService, useValue: politicaClave }
    ]
  });
  if (!opts.pestanas) {
    TestBed.overrideComponent(UsuariosComponent, {
      remove: { imports: [PermisosComponent, AsignacionSistemaComponent, ApsxUsuarioComponent] },
      add: { schemas: [CUSTOM_ELEMENTS_SCHEMA] }
    });
  }
  const fixture = TestBed.createComponent(UsuariosComponent);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, auth, confirmation, politicaClave, roles, usuariosService };
}

// Sorted by surname: Arango (2), Méndez (3), Zuluaga (1).
const ESTADOS: SegundoFactorUsuario[] = [
  { sisuId: 1, estado: 'ACTIVO', activoDesde: '2026-11-20T14:05:00' },
  { sisuId: 3, estado: 'PENDIENTE', activoDesde: null }
];

function celdasSegundoFactor(fixture: ReturnType<typeof render>['fixture']): string[] {
  const filas = fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>;
  return Array.from(filas).map((tr) => tr.querySelector('.segundo-factor-cell')?.textContent?.replace(/\s+/g, ' ').trim() ?? '');
}

function botonesSegundoFactor(fixture: ReturnType<typeof render>['fixture']): (HTMLButtonElement | null)[] {
  const filas = fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>;
  return Array.from(filas).map((tr) => tr.querySelector('.accion-segundo-factor button') as HTMLButtonElement | null);
}

function apellidos(fixture: ReturnType<typeof render>['fixture']): string[] {
  const filas = fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>;
  return Array.from(filas).map((tr) => tr.cells[1]?.textContent?.trim() ?? '');
}

// Renders the whole tabbed screen; give it room when the machine is under load.
const RENDER_TIMEOUT = 20000;

describe('UsuariosComponent', () => {
  afterEach(() => vi.restoreAllMocks());

  // Legacy GestionUsuarios.vue:13-97: 15 rows, [15,30,50,100], sorted by surname, filters on surname, name and email.
  it('restores legacy paging, surname sort and the surname/name/email filters', () => {
    const { fixture, component } = render();
    const table = fixture.debugElement.query(By.directive(Table)).componentInstance as Table;
    const sortables = Array.from(fixture.nativeElement.querySelectorAll('th[psortablecolumn]') as NodeListOf<HTMLElement>)
      .map((th) => th.getAttribute('psortablecolumn'));
    const filtros = fixture.nativeElement.querySelectorAll('tr.filter-row input') as NodeListOf<HTMLInputElement>;

    expect(table.rows).toBe(15);
    expect(table.rowsPerPageOptions).toEqual([15, 30, 50, 100]);
    expect(table.sortField).toBe('SISU_APELLIDO');
    expect(sortables).toEqual(['SISU_APELLIDO', 'SISU_NOMBRE', 'SISU_CORREO', 'SISU_ESTADO']);
    expect(filtros).toHaveLength(3);
    expect(apellidos(fixture)).toEqual(['Arango', 'Méndez', 'Zuluaga']);

    component.apellidoFilter = 'u';
    fixture.detectChanges();
    expect(apellidos(fixture)).toEqual(['Zuluaga']);

    component.apellidoFilter = '';
    component.correoFilter = '@veolia';
    fixture.detectChanges();
    expect(apellidos(fixture)).toEqual(['Méndez', 'Zuluaga']);

    component.nombreFilter = 'mar';
    fixture.detectChanges();
    expect(apellidos(fixture)).toEqual(['Méndez']);
  }, RENDER_TIMEOUT);

  // Legacy GestionUsuarios.vue:139-150,202-207: confirm, then a "Reinicio de Clave" dialog with the new password.
  it('resets the password through the confirm dialog and shows the new password in a dialog, not alert()', () => {
    const alertSpy = vi.spyOn(window, 'alert').mockImplementation(() => undefined);
    const confirmSpy = vi.spyOn(window, 'confirm').mockImplementation(() => true);
    const { fixture, component, auth, confirmation } = render();

    component.resetPassword(component.usuarios.find((u) => u.SISU_ID === 1)!);
    expect(confirmation.confirm).toHaveBeenCalledTimes(1);
    expect(auth.resetPass).not.toHaveBeenCalled();

    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    fixture.detectChanges();

    expect(auth.resetPass).toHaveBeenCalledWith(1);
    expect(component.showResetDialog).toBe(true);
    expect(component.nuevaClave).toBe('Nueva123');
    expect(alertSpy).not.toHaveBeenCalled();
    expect(confirmSpy).not.toHaveBeenCalled();
  }, RENDER_TIMEOUT);

  // F2 (odd/tasks/seguridad.md S2, RF-F2-6): the new-user form mirrors the server policy before sending.
  // odd/tasks/politica-clave-parametrizable.md S8: the message states the counts (defaults 15, 3, 3).
  // Fake test values only: runs of "a" plus digits and specials.
  it('blocks a new user whose password breaks the policy, with the server message', () => {
    const { fixture, component, auth, politicaClave } = render();
    expect(politicaClave.obtenerVigente).toHaveBeenCalledTimes(1);
    component.openNewForm();
    component.nombre = 'Ada';
    component.apellido = 'Lovelace';
    component.correo = 'ada@veolia.com';
    component.password = 'Abcdefghij12!!';
    component.confirmPassword = 'Abcdefghij12!!';

    component.saveUsuario();
    fixture.detectChanges();

    const msg = 'La contraseña no cumple la política de seguridad: debe tener al menos 15 caracteres; '
      + 'debe incluir al menos 3 números; debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número).';
    expect(auth.registro).not.toHaveBeenCalled();
    expect(component.error).toBe(msg);
    expect(fixture.nativeElement.querySelector('.modal-content .error-message')?.textContent?.trim()).toBe(msg);
  }, RENDER_TIMEOUT);

  it('sends a new user whose password complies with the policy', () => {
    const { component, auth } = render();
    component.openNewForm();
    component.nombre = 'Ada';
    component.apellido = 'Lovelace';
    component.correo = 'ada@veolia.com';
    component.password = 'a'.repeat(9) + '123#$%';
    component.confirmPassword = 'a'.repeat(9) + '123#$%';

    component.saveUsuario();

    expect(auth.registro).toHaveBeenCalledWith(expect.objectContaining({ correo: 'ada@veolia.com', password: 'a'.repeat(9) + '123#$%' }));
  }, RENDER_TIMEOUT);

  // RF-F2-7: strength indicator and checklist in the new-user form and in the reset dialog.
  it('shows the strength indicator in the new-user form and for the reset password', () => {
    const { fixture, component, confirmation } = render();
    component.openNewForm();
    component.password = 'a'.repeat(3);
    fixture.detectChanges();

    const formulario = fixture.nativeElement.querySelector('.modal-content') as HTMLElement;
    expect(formulario.querySelectorAll('.clave-requisitos li')).toHaveLength(3);
    expect(formulario.querySelector('.fortaleza-etiqueta')?.textContent?.trim()).toBe('Fortaleza: Débil');

    component.closeForm();
    component.resetPassword(component.usuarios.find((u) => u.SISU_ID === 1)!);
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    fixture.detectChanges();

    expect(component.nuevaClave).toBe('Nueva123');
    expect(document.body.querySelector('.reset-fortaleza .fortaleza-etiqueta')?.textContent?.trim()).toMatch(/^Fortaleza: /);
  }, RENDER_TIMEOUT);

  // T2b (L9 R4-002/R3-003): without the policy the form does not block with guessed defaults; the server
  // decides and its 400 message is shown.
  it('sends the new user when the policy cannot be read and shows the server rejection', () => {
    const msg = 'La contraseña no cumple la política de seguridad: debe tener al menos 10 caracteres.';
    const { component, auth } = render({
      obtenerVigente: () => throwError(() => ({ status: 0 })),
      registro: () => throwError(() => ({ status: 400, error: { message: msg, incumplimientos: ['debe tener al menos 10 caracteres'] } }))
    });
    component.openNewForm();
    component.nombre = 'Ada';
    component.apellido = 'Lovelace';
    component.correo = 'ada@veolia.com';
    component.password = 'a'.repeat(4);
    component.confirmPassword = 'a'.repeat(4);

    component.saveUsuario();

    expect(auth.registro).toHaveBeenCalledWith(expect.objectContaining({ password: 'a'.repeat(4) }));
    expect(component.error).toBe(msg);
  }, RENDER_TIMEOUT);

  // F5 RF-F5-6 + criterios D10/D11 (odd/tasks/seguridad.md T4); T10 (S4, L74): the three dates live in one compact
  // "Fechas" column: last change (or creation) first, then deactivation or creation muted; every date in full on hover.
  // A user created before F5 shows "No disponible" once; an active user has no deactivation date.
  it('shows the user dates in one "Fechas" column, with "No disponible" once for dates the system never recorded', () => {
    const { fixture } = render({
      getAllUsers: () => of([
        { ...usuarios[1], SISU_FECHA_CREACION: '2026-11-20T08:15:00', SISU_FECHA_MODIFICACION: '2026-11-25T10:30:00', SISU_FECHA_DESACTIVACION: null },
        { ...usuarios[0], SISU_FECHA_CREACION: null, SISU_FECHA_MODIFICACION: null, SISU_FECHA_DESACTIVACION: null },
        { ...usuarios[2], SISU_FECHA_CREACION: null, SISU_FECHA_MODIFICACION: '2026-11-24T17:00:00', SISU_FECHA_DESACTIVACION: '2026-11-24T17:00:00' },
        { SISU_ID: 4, SISU_NOMBRE: 'Pía', SISU_APELLIDO: 'Bernal', SISU_CORREO: 'pia@veolia.com', SISU_ESTADO: 1,
          SISU_FECHA_CREACION: '2026-11-22T09:00:00', SISU_FECHA_MODIFICACION: null, SISU_FECHA_DESACTIVACION: null }
      ])
    });
    const headers = Array.from(fixture.nativeElement.querySelectorAll('thead tr:first-child th') as NodeListOf<HTMLElement>).map((th) => th.textContent?.trim());
    const celdas = Array.from(fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>).map((tr) => tr.cells[5]);
    const lineas = celdas.map((td) => Array.from(td.querySelectorAll('.fecha-principal, .fecha-secundaria')).map((l) => l.textContent?.trim()));

    expect(headers[5]).toBe('Fechas');
    expect(headers).not.toContain('Creación');
    expect(headers).not.toContain('Último cambio');
    expect(headers).not.toContain('Desactivación');
    // Sorted by surname: Arango, Bernal (never changed), Méndez (inactive, deactivated after F5), Zuluaga (created before F5).
    expect(lineas).toEqual([
      ['Modificado 25/11/2026', 'Creado 20/11/2026'],
      ['Creado 22/11/2026'],
      ['Modificado 24/11/2026', 'Desactivado 24/11/2026'],
      ['No disponible']
    ]);
    expect(celdas.map((td) => td.querySelectorAll('.fecha-secundaria').length)).toEqual([1, 0, 1, 0]);
    expect(celdas[3].querySelector('.fecha-principal')?.classList.contains('no-disponible')).toBe(true);
    expect(celdas.map((td) => (td.textContent?.match(/No disponible/g) ?? []).length)).toEqual([0, 0, 0, 1]);
    expect(celdas.map((td) => td.querySelector('.fechas')?.getAttribute('title'))).toEqual([
      'Creación: 20/11/2026 08:15\nÚltimo cambio: 25/11/2026 10:30',
      'Creación: 22/11/2026 09:00\nÚltimo cambio: No disponible',
      'Creación: No disponible\nÚltimo cambio: 24/11/2026 17:00\nDesactivación: 24/11/2026 17:00',
      'Creación: No disponible\nÚltimo cambio: No disponible'
    ]);
  }, RENDER_TIMEOUT);

  // T10 (L74): nine columns that fit the card, one row height for every cell, no frozen column, actions in a flex
  // wrapper inside the cell (a flex <td> was what misaligned the Acciones column), e-mail with its full value on hover.
  it('renders the compact column set without frozen columns, each row with one cell per header', () => {
    const { fixture } = render();
    const el = fixture.nativeElement as HTMLElement;
    const headers = Array.from(el.querySelectorAll('thead tr:first-child th') as NodeListOf<HTMLElement>).map((th) => th.textContent?.trim());
    const filas = Array.from(el.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>);

    expect(headers).toEqual(['ID', 'Apellido', 'Nombre', 'Correo', 'Estado', 'Fechas', 'Roles', 'Doble factor', 'Acciones']);
    expect(el.querySelectorAll('tr.filter-row th')).toHaveLength(9);
    expect(filas.map((tr) => tr.cells.length)).toEqual([9, 9, 9]);
    expect(el.querySelector('[pfrozencolumn], .p-datatable-frozen-column, [alignfrozen]')).toBeNull();
    expect(filas.every((tr) => tr.cells[8].classList.contains('actions-cell') && !!tr.cells[8].querySelector(':scope > .acciones button'))).toBe(true);
    expect(filas[0].cells[3].textContent?.trim()).toBe('luis@otra.com');
    expect(filas[0].cells[3].querySelector('.correo')?.getAttribute('title')).toBe('luis@otra.com');
    expect(filas[0].cells[3].querySelector('wbr')).not.toBeNull();
    const tabla = el.querySelector('table') as HTMLTableElement;
    expect(tabla.style.tableLayout).toBe('fixed');
    expect(tabla.style.minWidth).toBe('60rem');
  }, RENDER_TIMEOUT);

  // T10 (L74): when the card is narrower than the table, the hidden side is marked so the CSS fades that edge.
  it('marks the table card while columns are hidden to the right or to the left, and clears it when everything fits', () => {
    const { fixture } = render();
    const tarjeta = fixture.nativeElement.querySelector('.table-container') as HTMLElement;
    const contenedor = tarjeta.querySelector('.p-datatable-table-container') as HTMLElement;
    const medir = (scrollWidth: number, clientWidth: number, scrollLeft: number) => {
      Object.defineProperty(contenedor, 'scrollWidth', { configurable: true, value: scrollWidth });
      Object.defineProperty(contenedor, 'clientWidth', { configurable: true, value: clientWidth });
      contenedor.scrollLeft = scrollLeft;
      contenedor.dispatchEvent(new Event('scroll'));
      return ['desborda-izquierda', 'desborda-derecha'].filter((c) => tarjeta.classList.contains(c));
    };

    expect(medir(1200, 800, 0)).toEqual(['desborda-derecha']);
    expect(medir(1200, 800, 200)).toEqual(['desborda-izquierda', 'desborda-derecha']);
    expect(medir(1200, 800, 400)).toEqual(['desborda-izquierda']);
    expect(medir(1000, 1000, 0)).toEqual([]);
  }, RENDER_TIMEOUT);

  // F6 RF-F6-5: deactivating the last active superadmin is refused by the server with a clear message;
  // the screen shows it and keeps the user active; a successful toggle reloads the list (fresh dates).
  it('shows the last-superadmin refusal when toggling, and reloads the dates after a successful toggle', () => {
    const msg = 'No se puede desactivar al último superadministrador activo: otorgue el perfil a otro usuario antes de desactivarlo.';
    const rechazo = render({ updateUsuario: () => throwError(() => ({ status: 409, error: { message: msg } })) });
    const ana = rechazo.component.usuarios.find((u) => u.SISU_ID === 1)!;

    rechazo.component.toggleEstado(ana);

    expect(rechazo.component.error).toBe(msg);
    expect(ana.SISU_ESTADO).toBe(1);

    TestBed.resetTestingModule();
    const exito = render();
    exito.component.toggleEstado(exito.component.usuarios.find((u) => u.SISU_ID === 1)!);
    expect(exito.auth.getAllUsers).toHaveBeenCalledTimes(2);
  }, RENDER_TIMEOUT);

  // T4b (L17) as amended by superadmin-multisistema T2/T6 (S5): nobody edits or resets a superadmin from Usuarios.
  // The server marks those rows (SISU_PROTEGIDO): no edit/reset, the state button is disabled, the lock explains
  // where the account is managed, and a 403 shows its message.
  it('hides edit/reset and disables the state on protected rows, and shows the server 403 message', () => {
    const msg = 'Esta cuenta es de superadministrador: se gestiona desde Superadministradores, en el modo Control. Desde Usuarios solo se le pueden asignar sistemas, menús y roles.';
    const { fixture, component } = render({
      getAllUsers: () => of([{ ...usuarios[1], SISU_PROTEGIDO: 1 }, { ...usuarios[0], SISU_PROTEGIDO: 0 }]),
      resetPass: () => throwError(() => ({ status: 403, error: { message: msg } }))
    });
    const filas = Array.from(fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>);
    const estado = (tr: HTMLTableRowElement) => tr.cells[4].querySelector('button') as HTMLButtonElement;

    expect(filas[0].querySelector('.pi-pencil, .pi-key')).toBeNull();
    expect(filas[0].querySelector('.pi-lock')).not.toBeNull();
    expect(filas[0].querySelector('.pi-lock')!.getAttribute('ptooltip')).toBe(msg);
    expect(estado(filas[0]).disabled).toBe(true);
    expect(filas[1].querySelectorAll('.pi-pencil, .pi-key')).toHaveLength(2);
    expect(estado(filas[1]).disabled).toBe(false);

    (component as any).confirmarResetPassword(2);
    expect(component.error).toBe(msg);
  }, RENDER_TIMEOUT);

  // User report: on the right edge of the table the row tooltips were squeezed one word per line. The row actions
  // (second-factor reset and the protected-account padlock) open their tooltip to the left, where there is room.
  it('opens the row action tooltips to the left', () => {
    const { fixture } = render({ getAllUsers: () => of([{ ...usuarios[1], SISU_PROTEGIDO: 1 }, { ...usuarios[0] }, { ...usuarios[2] }]) });
    const tooltips = fixture.debugElement.queryAll(By.directive(Tooltip))
      .filter((d) => (d.nativeElement as HTMLElement).closest('.actions-cell'));

    expect(tooltips.map((d) => (d.nativeElement as HTMLElement).className)).toEqual(['pi pi-lock protegido', 'accion-segundo-factor', 'accion-segundo-factor']);
    expect(tooltips.map((d) => d.injector.get(Tooltip).tooltipPosition)).toEqual(['left', 'left', 'left']);
  }, RENDER_TIMEOUT);

  // Usted register in the confirmation (T4b, L16).
  it('asks for the reset confirmation in the usted register', () => {
    const { component, confirmation } = render();

    component.resetPassword(component.usuarios[0]);

    expect((confirmation.confirm.mock.calls[0][0] as Confirmation).message).toMatch(/^¿Seguro que desea reiniciar la contraseña de /);
  }, RENDER_TIMEOUT);

  // F1 (odd/tasks/roles.md T4, S1 RF-F1-7, S5): a "Roles" column with one chip per role (an inactive one is marked).
  // T3b (L16): read for every user in ONE request (GET roles/usuarios), never one per user; a user missing from the
  // answer holds no role. T4b (L20): roles are assigned in the Permisos tab, not from the table.
  it('shows the roles of each user as chips from one request, marking inactive roles', () => {
    const porUsuario: UsuarioConRoles[] = [{ sisuId: 1, roles: [{ id: 1, nombre: 'Analista', activo: true }, { id: 2, nombre: 'Histórico', activo: false }] }];
    const { fixture, roles } = render({ rolesPorUsuario: () => of(porUsuario) });
    fixture.detectChanges();

    const headers = Array.from(fixture.nativeElement.querySelectorAll('thead tr:first-child th') as NodeListOf<HTMLElement>).map((th) => th.textContent?.trim());
    expect(headers.slice(6)).toEqual(['Roles', 'Doble factor', 'Acciones']);
    expect(roles.rolesPorUsuario).toHaveBeenCalledTimes(1);
    expect(roles.rolesDeUsuario).not.toHaveBeenCalled();
    expect(roles.listar).not.toHaveBeenCalled();
    // Sorted by surname: Arango (2), Méndez (3), Zuluaga (1).
    const celdas = Array.from(fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>).map((tr) => tr.cells[6]);
    expect(celdas.map((td) => Array.from(td.querySelectorAll('.rol-tag, .sin-roles')).map((c) => c.textContent?.trim()).join(' | ')))
      .toEqual(['Sin roles', 'Sin roles', 'Analista | Histórico']);
    expect(Array.from(celdas[2].querySelectorAll('.rol-tag')).map((c) => c.classList.contains('inactivo'))).toEqual([false, true]);
  }, RENDER_TIMEOUT);

  // T10 (L74): at most two chips per row; the rest collapse into a "+N" chip whose hover lists them.
  it('shows at most two role chips and a "+N" chip with the remaining roles on hover', () => {
    const porUsuario: UsuarioConRoles[] = [
      { sisuId: 1, roles: [
        { id: 1, nombre: 'Analista', activo: true }, { id: 2, nombre: 'Histórico', activo: false },
        { id: 3, nombre: 'Consulta', activo: true }, { id: 4, nombre: 'Auditor', activo: false }
      ] },
      { sisuId: 2, roles: [{ id: 1, nombre: 'Analista', activo: true }, { id: 3, nombre: 'Consulta', activo: true }] }
    ];
    const { fixture } = render({ rolesPorUsuario: () => of(porUsuario) });
    fixture.detectChanges();

    // Sorted by surname: Arango (2), Méndez (3), Zuluaga (1).
    const celdas = Array.from(fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>).map((tr) => tr.cells[6]);
    expect(celdas.map((td) => Array.from(td.querySelectorAll('.rol-tag, .rol-mas, .sin-roles')).map((c) => c.textContent?.trim()).join(' | ')))
      .toEqual(['Analista | Consulta', 'Sin roles', 'Analista | Histórico | +2']);
    expect(celdas[0].querySelector('.rol-mas')).toBeNull();
    expect(celdas[2].querySelector('.rol-mas')?.getAttribute('title')).toBe('Más roles: Consulta, Auditor (inactivo)');
  }, RENDER_TIMEOUT);

  it('shows "—" in the roles column when the roles cannot be read, without blocking the list', () => {
    const { fixture, roles } = render({ rolesPorUsuario: () => throwError(() => ({ status: 500 })) });
    fixture.detectChanges();

    expect(roles.rolesPorUsuario).toHaveBeenCalledTimes(1);
    const celdas = Array.from(fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>).map((tr) => tr.cells[6]);
    expect(celdas.map((td) => td.textContent?.trim())).toEqual(['—', '—', '—']);
    expect(celdas[0].querySelector('.sin-roles')?.getAttribute('aria-label')).toBe('Roles no disponibles');
    expect(celdas.length).toBe(3);
  }, RENDER_TIMEOUT);

  it('has no roles action nor side panel in the table, and refreshes the chips when the Permisos tab changes roles', () => {
    const { fixture } = render({ getAllUsers: () => of([{ ...usuarios[0], SISU_PROTEGIDO: 1 }, { ...usuarios[1] }]) });
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('tbody .pi-shield')).toBeNull();
    expect(el.querySelector('app-roles-usuario-panel')).toBeNull();
    expect(Array.from(el.querySelectorAll('tbody tr')).map((tr) => tr.querySelectorAll('.actions-cell button').length)).toEqual([3, 0]);

    // The Permisos tab emits (rolesCambiados) with { sisuId, roles } after an assignment or removal.
    const permisos = el.querySelector('app-permisos') as HTMLElement;
    expect(permisos).not.toBeNull();
    const roles: RolDeUsuario[] = [{ id: 3, nombre: 'Consulta', descripcion: null, estado: 1, activo: true, items: [] }];
    permisos.dispatchEvent(Object.assign(new Event('rolesCambiados'), { sisuId: 1, roles }));
    fixture.detectChanges();
    // Sorted by surname: Arango (2), Zuluaga (1).
    const celdas = Array.from(el.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>).map((tr) => tr.cells[6].textContent?.trim());
    expect(celdas).toEqual(['Sin roles', 'Consulta']);
  }, RENDER_TIMEOUT);

  // ---------- odd/tasks/doble-factor.md T5/T6 (S7, S8 artboard 03 section d): "Doble factor" column + reset ----------

  // T10 (L74): compact badge "Activo · dd/mm"; the full "Activo desde dd/mm/aaaa" stays on hover.
  it('shows the "Doble factor" column as a compact badge: Activo · dd/mm, Pendiente or Sin activar', () => {
    const { fixture, usuariosService } = render({ estadosSegundoFactor: () => of(ESTADOS) });

    const headers = Array.from(fixture.nativeElement.querySelectorAll('thead tr:first-child th') as NodeListOf<HTMLElement>).map((th) => th.textContent?.trim());
    expect(headers.slice(7)).toEqual(['Doble factor', 'Acciones']);
    expect(usuariosService.estadosSegundoFactor).toHaveBeenCalledTimes(1);
    expect(celdasSegundoFactor(fixture)).toEqual(['Sin activar', 'Pendiente', 'Activo · 20/11']);
    const badges = Array.from(fixture.nativeElement.querySelectorAll('tbody .segundo-factor-cell .dfa') as NodeListOf<HTMLElement>);
    expect(badges.map((b) => b.getAttribute('title'))).toEqual(['Sin activar', 'Pendiente', 'Activo desde 20/11/2026']);
    expect(badges.map((b) => b.className.split(' ').filter((c) => c.startsWith('dfa-')))).toEqual([['dfa-sin-activar'], ['dfa-pendiente'], ['dfa-activo']]);
  }, RENDER_TIMEOUT);

  it('shows "—" in the column and disables the action when the states cannot be read, without blocking the list', () => {
    const { fixture, component } = render({ estadosSegundoFactor: () => throwError(() => ({ status: 500 })) });

    expect(celdasSegundoFactor(fixture)).toEqual(['—', '—', '—']);
    expect(component.usuarios).toHaveLength(3);
    expect(botonesSegundoFactor(fixture).every((b) => b?.disabled)).toBe(true);
    expect(component.motivoSinRestablecer(component.usuarios[0])).toBe('Estado del doble factor no disponible');
  }, RENDER_TIMEOUT);

  it('enables the reset on active and pending users only; disabled with a reason on the own row and without second factor', () => {
    const { fixture, component } = render({
      estadosSegundoFactor: () => of([...ESTADOS, { sisuId: 2, estado: 'ACTIVO', activoDesde: '2026-11-21T08:00:00' }]),
      sisuIdSesion: 2
    });
    const [arango, mendez, zuluaga] = botonesSegundoFactor(fixture);

    // Arango (2) is the signed-in admin; Méndez (3) pending; Zuluaga (1) active.
    expect([arango?.disabled, mendez?.disabled, zuluaga?.disabled]).toEqual([true, false, false]);
    const por = (id: number) => component.usuarios.find((u) => u.SISU_ID === id)!;
    expect(component.motivoSinRestablecer(por(2))).toBe('No puede restablecer su propio doble factor: pídaselo a otro administrador.');
    expect(component.motivoSinRestablecer(por(1))).toBeNull();
    expect(zuluaga?.getAttribute('aria-label')).toBe('Restablecer doble factor de Ana Zuluaga');
    expect(arango?.getAttribute('aria-label')).toBe('Restablecer doble factor (no disponible: No puede restablecer su propio doble factor: pídaselo a otro administrador.)');

    TestBed.resetTestingModule();
    const sinFactor = render({ estadosSegundoFactor: () => of([]) });
    expect(botonesSegundoFactor(sinFactor.fixture).every((b) => b?.disabled)).toBe(true);
    expect(sinFactor.component.motivoSinRestablecer(sinFactor.component.usuarios[0]))
      .toBe('Sin doble factor activo ni pendiente: no hay nada que restablecer. Si un superadministrador le exige el doble factor, se le pedirá activarlo en su próximo ingreso.');
  }, RENDER_TIMEOUT);

  it('has no reset action on protected (superadmin) rows', () => {
    const { fixture } = render({
      getAllUsers: () => of([{ ...usuarios[1], SISU_PROTEGIDO: 1 }, { ...usuarios[0] }]),
      estadosSegundoFactor: () => of([{ sisuId: 2, estado: 'ACTIVO', activoDesde: '2026-11-21T08:00:00' }, ESTADOS[0]])
    });

    expect(botonesSegundoFactor(fixture).map((b) => !!b)).toEqual([false, true]);
    expect(celdasSegundoFactor(fixture)).toEqual(['Activo · 21/11', 'Activo · 20/11']);
  }, RENDER_TIMEOUT);

  it('asks for a confirmation, then resets, shows the server message and reloads the column', () => {
    const { fixture, component, confirmation, usuariosService } = render({ estadosSegundoFactor: () => of(ESTADOS) });

    component.restablecerSegundoFactor(component.usuarios.find((u) => u.SISU_ID === 1)!);
    const confirmacion = confirmation.confirm.mock.calls[0][0] as Confirmation;
    expect(confirmacion.header).toBe('Restablecer doble factor');
    expect(confirmacion.message).toBe('¿Seguro que desea restablecer el doble factor de Ana Zuluaga (ana@veolia.com)? Su app autenticadora y sus '
      + 'códigos de recuperación dejarán de servir y deberá activarlo de nuevo en su próximo ingreso. La acción queda registrada en la auditoría.');
    expect(confirmacion.acceptLabel).toBe('Restablecer');
    expect(usuariosService.restablecerSegundoFactor).not.toHaveBeenCalled();

    confirmacion.accept!();
    fixture.detectChanges();

    expect(usuariosService.restablecerSegundoFactor).toHaveBeenCalledWith(1);
    expect(component.success).toBe('Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.');
    expect(fixture.nativeElement.querySelector('.success-message')?.textContent?.trim()).toBe(component.success);
    expect(usuariosService.estadosSegundoFactor).toHaveBeenCalledTimes(2);
  }, RENDER_TIMEOUT);

  it('does not reset when the confirmation is rejected, nor from a disabled row', () => {
    const { component, confirmation, usuariosService } = render({ estadosSegundoFactor: () => of(ESTADOS), sisuIdSesion: 1 });

    component.restablecerSegundoFactor(component.usuarios.find((u) => u.SISU_ID === 1)!);
    component.restablecerSegundoFactor(component.usuarios.find((u) => u.SISU_ID === 2)!);
    expect(confirmation.confirm).not.toHaveBeenCalled();

    component.restablecerSegundoFactor(component.usuarios.find((u) => u.SISU_ID === 3)!);
    (confirmation.confirm.mock.calls[0][0] as Confirmation).reject?.();
    expect(usuariosService.restablecerSegundoFactor).not.toHaveBeenCalled();
  }, RENDER_TIMEOUT);

  it.each([
    [400, 'No puede restablecer su propio doble factor: pídaselo a otro administrador.'],
    [403, 'Esta cuenta es de superadministrador: se gestiona desde Superadministradores, en el modo Control. Desde Usuarios solo se le pueden asignar sistemas, menús y roles.'],
    [409, 'El usuario no tiene doble factor activo ni pendiente: no hay nada que restablecer.']
  ])('shows the server %s message when the reset is refused', (status, message) => {
    const { fixture, component, confirmation } = render({
      estadosSegundoFactor: () => of(ESTADOS),
      restablecerSegundoFactor: () => throwError(() => ({ status, error: { message } }))
    });

    component.restablecerSegundoFactor(component.usuarios.find((u) => u.SISU_ID === 1)!);
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    fixture.detectChanges();

    expect(component.error).toBe(message);
    expect(component.success).toBe('');
    expect(fixture.nativeElement.querySelector('.error-message')?.textContent?.trim()).toBe(message);
  }, RENDER_TIMEOUT);

  // ---------- odd/tasks/politica-clave-parametrizable.md T2 (S5): accounts locked by failed passwords ----------

  function botonesDesbloquear(fixture: ReturnType<typeof render>['fixture']): boolean[] {
    const filas = fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>;
    return Array.from(filas).map((tr) => !!tr.querySelector('.accion-desbloquear button'));
  }

  function etiquetasBloqueo(fixture: ReturnType<typeof render>['fixture']): string[] {
    const filas = fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>;
    return Array.from(filas).map((tr) => tr.querySelector('.bloqueado')?.textContent?.trim() ?? '');
  }

  // Sorted by surname: Arango (2, locked), Méndez (3), Zuluaga (1, locked superadmin row: protected).
  it('marks locked users as "Bloqueado" and offers "Desbloquear" only on locked rows the admin may change', () => {
    const { fixture } = render({
      getAllUsers: () => of([{ ...usuarios[0], SISU_BLOQUEADO: 1, SISU_PROTEGIDO: 1 }, { ...usuarios[1], SISU_BLOQUEADO: 1 }, { ...usuarios[2], SISU_BLOQUEADO: 0 }])
    });

    expect(etiquetasBloqueo(fixture)).toEqual(['Bloqueado', '', 'Bloqueado']);
    expect(botonesDesbloquear(fixture)).toEqual([true, false, false]);
    const boton = fixture.nativeElement.querySelector('.accion-desbloquear button') as HTMLButtonElement;
    expect(boton.getAttribute('aria-label')).toBe('Desbloquear la cuenta de Luis Arango');
  }, RENDER_TIMEOUT);

  it('unlocks after a confirmation, shows the server message and reloads the list', () => {
    const { fixture, component, confirmation, usuariosService, auth } = render({
      getAllUsers: () => of([{ ...usuarios[1], SISU_BLOQUEADO: 1 }])
    });

    component.desbloquear(component.usuarios[0]);
    const confirmacion = confirmation.confirm.mock.calls[0][0] as Confirmation;
    expect(confirmacion.header).toBe('Desbloquear cuenta');
    expect(confirmacion.message).toBe('¿Seguro que desea desbloquear la cuenta de Luis Arango (luis@otra.com)? Podrá volver a ingresar con su contraseña '
      + 'actual y el contador de intentos fallidos vuelve a cero. La acción queda registrada en la auditoría.');
    expect(confirmacion.acceptLabel).toBe('Desbloquear');
    expect(usuariosService.desbloquear).not.toHaveBeenCalled();

    confirmacion.accept!();
    fixture.detectChanges();

    expect(usuariosService.desbloquear).toHaveBeenCalledWith(2);
    expect(component.success).toBe('Usuario desbloqueado: ya puede ingresar con su contraseña.');
    expect(fixture.nativeElement.querySelector('.success-message')?.textContent?.trim()).toBe(component.success);
    expect(auth.getAllUsers).toHaveBeenCalledTimes(2);
  }, RENDER_TIMEOUT);

  // T2b (review): a row that is not locked opens no dialog; a dialog that is rejected (closed without "Desbloquear")
  // sends nothing, and only its accept sends the unlock, so the "not called" check is not vacuous.
  it('does not unlock when the confirmation is rejected, nor a row that is not locked', () => {
    const { component, confirmation, usuariosService } = render({ getAllUsers: () => of([{ ...usuarios[1], SISU_BLOQUEADO: 1 }, { ...usuarios[0] }]) });
    expect(component.usuarios.map((u) => [u.SISU_ID, u.SISU_BLOQUEADO ?? 0])).toEqual([[2, 1], [1, 0]]);

    component.desbloquear(component.usuarios[1]);
    expect(confirmation.confirm).not.toHaveBeenCalled();

    component.desbloquear(component.usuarios[0]);
    expect(confirmation.confirm).toHaveBeenCalledTimes(1);
    const dialogo = confirmation.confirm.mock.calls[0][0] as Confirmation;
    dialogo.reject?.();
    expect(usuariosService.desbloquear).not.toHaveBeenCalled();

    dialogo.accept!();
    expect(usuariosService.desbloquear).toHaveBeenCalledExactlyOnceWith(2);
  }, RENDER_TIMEOUT);

  // L8 ("Prohibirlo también al admin"): nobody unlocks their own account; the own locked row offers no "Desbloquear".
  it('does not offer nor send the unlock of the own account', () => {
    const { fixture, component, confirmation, usuariosService } = render({
      getAllUsers: () => of([{ ...usuarios[1], SISU_BLOQUEADO: 1 }, { ...usuarios[2], SISU_BLOQUEADO: 1 }]),
      sisuIdSesion: 2
    });

    expect(etiquetasBloqueo(fixture)).toEqual(['Bloqueado', 'Bloqueado']);
    expect(botonesDesbloquear(fixture)).toEqual([false, true]);
    component.desbloquear(component.usuarios[0]);
    expect(confirmation.confirm).not.toHaveBeenCalled();
    expect(usuariosService.desbloquear).not.toHaveBeenCalled();
  }, RENDER_TIMEOUT);

  it.each([
    [404, 'Usuario no encontrado'],
    [400, 'No puede desbloquear su propia cuenta: pídaselo a otro administrador.'],
    [409, 'El desbloqueo no está disponible: falta aplicar en la base de datos el script F9-T2-SISU_BLOQUEO.sql (bloqueo por intentos fallidos). Solicítelo al administrador de la base de datos.'],
    [403, 'Esta cuenta es de superadministrador: se gestiona desde Superadministradores, en el modo Control. Desde Usuarios solo se le pueden asignar sistemas, menús y roles.']
  ])('shows the server %s message when the unlock is refused', (status, message) => {
    const { fixture, component, confirmation } = render({
      getAllUsers: () => of([{ ...usuarios[1], SISU_BLOQUEADO: 1 }]),
      desbloquear: () => throwError(() => ({ status, error: { message } }))
    });

    component.desbloquear(component.usuarios[0]);
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    fixture.detectChanges();

    expect(component.error).toBe(message);
    expect(component.success).toBe('');
    expect(fixture.nativeElement.querySelector('.error-message')?.textContent?.trim()).toBe(message);
  }, RENDER_TIMEOUT);
});

// odd/tasks/roles-prevalecen.md L11 follow-up: the app is zoneless (main.ts has no provideZoneChangeDetection). A state
// change made from the confirmation dialog's `accept` (a listener of the dialog's view) or from an API answer re-renders
// this view only when it is announced; otherwise the view stays stale and the dev-mode check throws NG0100.
describe('UsuariosComponent in a zoneless app (roles-prevalecen L11)', () => {
  // The tabs read ResizeObserver (absent in jsdom) after the view is created: tear the fixture down before restoring it.
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  async function renderZoneless(opts: Parameters<typeof render>[0] = {}) {
    vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} });
    const r = render({ ...opts, zoneless: true });
    const appRef = TestBed.inject(ApplicationRef);
    r.fixture.autoDetectChanges();
    await r.fixture.whenStable();
    const el = r.fixture.nativeElement as HTMLElement;
    const fila = (apellido: string) => Array.from(el.querySelectorAll<HTMLTableRowElement>('tbody tr')).find((tr) => tr.cells[1]?.textContent?.trim() === apellido)!;
    const textos = (sel: string) => Array.from(el.querySelectorAll(sel)).map((n) => (n.textContent ?? '').trim());
    return { ...r, appRef, el, fila, textos };
  }

  const MENSAJE_2FA = 'Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.';

  it('clears the previous message as soon as a second-factor reset is confirmed, then shows the new answer', async () => {
    const respuestas = [new Subject<{ message: string }>(), new Subject<{ message: string }>()];
    const { fixture, appRef, confirmation, usuariosService, fila, textos } = await renderZoneless({
      estadosSegundoFactor: () => of(ESTADOS),
      restablecerSegundoFactor: (sisuId: number) => respuestas[sisuId === 1 ? 0 : 1]
    });

    (fila('Zuluaga').querySelector('.accion-segundo-factor button') as HTMLButtonElement).click();
    await fixture.whenStable();
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    appRef.tick();
    respuestas[0].next({ message: MENSAJE_2FA });
    respuestas[0].complete();
    await fixture.whenStable();
    expect(textos('.success-message')).toEqual([MENSAJE_2FA]);

    (fila('Méndez').querySelector('.accion-segundo-factor button') as HTMLButtonElement).click();
    await fixture.whenStable();
    // The dialog's accept button: its click is a listener of the dialog's view, which schedules the tick.
    (confirmation.confirm.mock.calls[1][0] as Confirmation).accept!();
    appRef.tick();
    expect(usuariosService.restablecerSegundoFactor).toHaveBeenLastCalledWith(3);
    expect(textos('.success-message')).toEqual([]);

    respuestas[1].next({ message: 'Restablecido' });
    respuestas[1].complete();
    await fixture.whenStable();
    expect(textos('.success-message')).toEqual(['Restablecido']);
  }, RENDER_TIMEOUT);

  it('resets a password from the row and shows the new password once the API answers', async () => {
    const respuesta = new Subject<string>();
    const { fixture, appRef, auth, confirmation, fila } = await renderZoneless({ resetPass: () => respuesta });

    (fila('Zuluaga').querySelector('button[aria-label="Reiniciar contraseña"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    appRef.tick();
    expect(auth.resetPass).toHaveBeenCalledWith(1);

    respuesta.next('Nueva123');
    respuesta.complete();
    await fixture.whenStable();
    expect(document.body.querySelector('.nueva-clave')?.textContent?.trim()).toBe('Nueva123');
  }, RENDER_TIMEOUT);

  it.each([
    ['the user reloaded by ID arrives', (r: Subject<Usuario[]>) => r.next([{ ...usuarios[0], SISU_NOMBRE: 'Ana María' }]), 'Ana María'],
    ['reloading the user by ID fails (the listed row is used)', (r: Subject<Usuario[]>) => r.error({ status: 500 }), 'Ana']
  ])('fills the edit form when %s', async (_caso, responder, nombre) => {
    const recargado = new Subject<Usuario[]>();
    const { fixture, appRef, el, fila } = await renderZoneless({ getUserbyId: () => recargado });

    (fila('Zuluaga').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    responder(recargado);
    recargado.complete();
    appRef.tick();
    await fixture.whenStable();
    const valor = (campo: string) => (el.querySelector(`.modal-content input[name="${campo}"]`) as HTMLInputElement).value;
    expect([valor('nombre'), valor('apellido'), valor('correo')]).toEqual([nombre, 'Zuluaga', 'ana@veolia.com']);
  }, RENDER_TIMEOUT);

  // A slow reload by ID (flaky DB link) must not leave the edit form blank: it opens with the row and refreshes after.
  function formularioEdicion(el: HTMLElement) {
    const valor = (campo: string) => (el.querySelector(`.modal-content input[name="${campo}"]`) as HTMLInputElement).value;
    const guardar = el.querySelector('.modal-content button[type="submit"]') as HTMLButtonElement;
    return {
      campos: [valor('nombre'), valor('apellido'), valor('correo')],
      aviso: (el.querySelector('.modal-content .cargando-usuario')?.textContent ?? '').trim(),
      guardarDeshabilitado: guardar.disabled
    };
  }

  it.each([
    ['arrives, its values replace the row ones', (r: Subject<Usuario[]>) => r.next([{ ...usuarios[0], SISU_NOMBRE: 'Ana María', SISU_CORREO: 'ana.maria@veolia.com' }]),
      ['Ana María', 'Zuluaga', 'ana.maria@veolia.com']],
    ['fails, the row values stay', (r: Subject<Usuario[]>) => r.error({ status: 500 }), ['Ana', 'Zuluaga', 'ana@veolia.com']]
  ])('opens the edit form with the row values at once, Guardar disabled while the user reloads; when the reload %s', async (_caso, responder, campos) => {
    const recargado = new Subject<Usuario[]>();
    const { fixture, appRef, el, fila } = await renderZoneless({ getUserbyId: () => recargado });

    (fila('Zuluaga').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(formularioEdicion(el)).toEqual({
      campos: ['Ana', 'Zuluaga', 'ana@veolia.com'], aviso: 'Actualizando datos del usuario…', guardarDeshabilitado: true
    });

    responder(recargado);
    appRef.tick();
    await fixture.whenStable();
    expect(formularioEdicion(el)).toEqual({ campos, aviso: '', guardarDeshabilitado: false });
  }, RENDER_TIMEOUT);

  it('keeps what the user typed while the user reloads and refreshes only the untouched fields', async () => {
    const recargado = new Subject<Usuario[]>();
    const { fixture, appRef, el, fila } = await renderZoneless({ getUserbyId: () => recargado });
    (fila('Zuluaga').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    const nombre = el.querySelector('.modal-content input[name="nombre"]') as HTMLInputElement;
    nombre.value = 'Anita';
    nombre.dispatchEvent(new Event('input'));
    await fixture.whenStable();

    recargado.next([{ ...usuarios[0], SISU_NOMBRE: 'Ana María', SISU_APELLIDO: 'Zuluaga Ruiz' }]);
    appRef.tick();
    await fixture.whenStable();
    expect(formularioEdicion(el).campos).toEqual(['Anita', 'Zuluaga Ruiz', 'ana@veolia.com']);
  }, RENDER_TIMEOUT);

  it('ignores the late reload of a user whose form was closed when another user is opened', async () => {
    const recargas = new Map([[1, new Subject<Usuario[]>()], [2, new Subject<Usuario[]>()]]);
    const { fixture, appRef, el, fila } = await renderZoneless({ getUserbyId: ((id: number) => recargas.get(id)) as () => unknown });
    (fila('Zuluaga').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (el.querySelector('.modal-overlay') as HTMLElement).click();
    await fixture.whenStable();
    (fila('Arango').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();

    recargas.get(1)!.next([{ ...usuarios[0] }]);
    appRef.tick();
    await fixture.whenStable();
    expect(formularioEdicion(el)).toEqual({
      campos: ['Luis', 'Arango', 'luis@otra.com'], aviso: 'Actualizando datos del usuario…', guardarDeshabilitado: true
    });
  }, RENDER_TIMEOUT);

  // Fake test values only: runs of "a" plus "1" and "#".
  async function enviarNuevoUsuario(ctx: Awaited<ReturnType<typeof renderZoneless>>) {
    const { fixture, el } = ctx;
    (Array.from(el.querySelectorAll('button')).find((b) => b.textContent!.trim() === 'Nuevo Usuario') as HTMLButtonElement).click();
    await fixture.whenStable();
    const escribir = (campo: string, valor: string) => {
      const input = el.querySelector(`.modal-content input[name="${campo}"]`) as HTMLInputElement;
      input.value = valor;
      input.dispatchEvent(new Event('input'));
    };
    escribir('nombre', 'Ada');
    escribir('apellido', 'Lovelace');
    escribir('correo', 'ada@veolia.com');
    escribir('password', 'a'.repeat(9) + '123#$%');
    escribir('confirmPassword', 'a'.repeat(9) + '123#$%');
    await fixture.whenStable();
    (el.querySelector('.modal-content button[type="submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(ctx.auth.registro).toHaveBeenCalledWith(expect.objectContaining({ correo: 'ada@veolia.com' }));
  }

  it('shows the server rejection of a new user in the form', async () => {
    const registro = new Subject<unknown>();
    const ctx = await renderZoneless({ registro: () => registro });
    await enviarNuevoUsuario(ctx);

    registro.error({ status: 400, error: { message: 'El correo ya existe' } });
    ctx.appRef.tick();
    await ctx.fixture.whenStable();
    expect(ctx.textos('.modal-content .error-message')).toEqual(['El correo ya existe']);
    expect(ctx.textos('.modal-content button[type="submit"]')).toEqual(['Guardar']);
  }, RENDER_TIMEOUT);

  it('closes the form as soon as the new user is created, while the list reloads', async () => {
    const registro = new Subject<unknown>();
    const recarga = new Subject<Usuario[]>();
    const ctx = await renderZoneless({ registro: () => registro });
    await enviarNuevoUsuario(ctx);

    ctx.auth.getAllUsers.mockImplementation(() => recarga);
    registro.next({ rowsAffected: 1 });
    registro.complete();
    ctx.appRef.tick();
    await ctx.fixture.whenStable();
    expect(ctx.el.querySelector('.modal-content')).toBeNull();

    recarga.next([...usuarios, { SISU_ID: 4, SISU_NOMBRE: 'Ada', SISU_APELLIDO: 'Lovelace', SISU_CORREO: 'ada@veolia.com', SISU_ESTADO: 1 }]);
    recarga.complete();
    await ctx.fixture.whenStable();
    expect(ctx.fila('Lovelace').cells[2].textContent?.trim()).toBe('Ada');
  }, RENDER_TIMEOUT);

  it('shows the server rejection of an edited user in the form', async () => {
    const actualizar = new Subject<unknown>();
    const { fixture, appRef, el, fila, textos } = await renderZoneless({
      getUserbyId: () => of([{ ...usuarios[0] }]),
      updateUsuario: () => actualizar
    });
    (fila('Zuluaga').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (el.querySelector('.modal-content button[type="submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(textos('.modal-content button[type="submit"]')).toEqual(['Guardando...']);

    actualizar.error({ status: 409, error: { message: 'El correo ya existe' } });
    appRef.tick();
    await fixture.whenStable();
    expect(textos('.modal-content .error-message')).toEqual(['El correo ya existe']);
    expect(textos('.modal-content button[type="submit"]')).toEqual(['Guardar']);
  }, RENDER_TIMEOUT);

  // ---------- One selected user shared by the Usuarios, APS, Sistemas and Permisos tabs ----------

  /** Selected user of a tab's list (its email), the panel title, and the tab's user search box. */
  function seleccionDe(el: HTMLElement, pestana: string) {
    const host = el.querySelector(pestana) as HTMLElement;
    return {
      seleccionado: Array.from(host.querySelectorAll('.usuario-item.selected .usuario-correo')).map((n) => n.textContent?.trim()),
      panel: host.querySelector('.panel-usuario-nombre')?.textContent?.trim(),
      busqueda: (host.querySelector('input[aria-label="Buscar usuario"]') as HTMLInputElement).value
    };
  }

  // The users arrive asynchronously, like the HTTP answer: Permisos reads them from its constructor, before it has a view.
  const usuariosAsincronos = () => from(Promise.resolve(usuarios.map((u) => ({ ...u }))));

  async function abrirPestana(ctx: Awaited<ReturnType<typeof renderZoneless>>, nombre: string) {
    (Array.from(ctx.el.querySelectorAll<HTMLElement>('p-tab')).find((t) => t.textContent?.trim() === nombre)!).click();
    await ctx.fixture.whenStable();
  }

  it('shows the user picked in the Usuarios table already selected, with its data, in the APS, Sistemas and Permisos tabs', async () => {
    const ctx = await renderZoneless({ pestanas: true, getAllUsers: usuariosAsincronos });
    const { fixture, auth, el, fila } = ctx;

    // Clicking the row selects the user (and highlights it).
    (fila('Zuluaga').cells[1] as HTMLElement).click();
    await fixture.whenStable();
    expect(fila('Zuluaga').classList).toContain('p-datatable-row-selected');

    await abrirPestana(ctx, 'APS');
    expect(seleccionDe(el, 'app-apsx-usuario')).toEqual({ seleccionado: ['ana@veolia.com'], panel: 'Ana Zuluaga', busqueda: 'ana@veolia.com' });
    expect(auth.getApsAsignadas).toHaveBeenLastCalledWith(1);
    expect(el.querySelector('app-apsx-usuario .aps-tile')?.textContent).toContain('Bogotá');

    await abrirPestana(ctx, 'Sistemas');
    expect(seleccionDe(el, 'app-asignacion-sistema')).toEqual({ seleccionado: ['ana@veolia.com'], panel: 'Ana Zuluaga', busqueda: 'ana@veolia.com' });
    expect(auth.getSistemasPorUsuario).toHaveBeenLastCalledWith('ana@veolia.com');
    expect(el.querySelector('app-asignacion-sistema .sistema-nombre')?.textContent?.trim()).toBe('VEO-Regulator');

    await abrirPestana(ctx, 'Permisos');
    expect(seleccionDe(el, 'app-permisos')).toEqual({ seleccionado: ['ana@veolia.com'], panel: 'Ana Zuluaga', busqueda: 'ana@veolia.com' });
    expect(auth.getMenuUserOptions).toHaveBeenLastCalledWith(1);

    // Opening another user to edit it selects that user everywhere, once each tab is opened.
    await abrirPestana(ctx, 'Usuarios');
    (fila('Arango').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (el.querySelector('.modal-overlay') as HTMLElement).click();
    await fixture.whenStable();
    await abrirPestana(ctx, 'Permisos');
    expect(seleccionDe(el, 'app-permisos').seleccionado).toEqual(['luis@otra.com']);
    await abrirPestana(ctx, 'APS');
    expect(seleccionDe(el, 'app-apsx-usuario').seleccionado).toEqual(['luis@otra.com']);
    expect(auth.getApsAsignadas).toHaveBeenLastCalledWith(2);
  }, RENDER_TIMEOUT);

  it('loads nothing in the hidden APS, Sistemas and Permisos tabs on a selection; each loads that user when opened', async () => {
    const ctx = await renderZoneless({ pestanas: true, getAllUsers: usuariosAsincronos });
    const { fixture, auth, roles, el, fila } = ctx;
    const cargasPestanas = () => ({
      aps: auth.getApsAsignadas.mock.calls.length,
      sistemas: auth.getSistemasPorUsuario.mock.calls.length,
      opciones: auth.getMenuUserOptions.mock.calls.length,
      catalogo: auth.getMenuCatalog.mock.calls.length,
      roles: roles.rolesDeUsuario.mock.calls.length
    });
    const ninguna = { aps: 0, sistemas: 0, opciones: 0, catalogo: 0, roles: 0 };

    (fila('Zuluaga').cells[1] as HTMLElement).click();
    await fixture.whenStable();
    (fila('Arango').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(auth.getUserbyId).toHaveBeenCalledWith(2);
    expect(cargasPestanas()).toEqual(ninguna);
    (el.querySelector('.modal-overlay') as HTMLElement).click();
    await fixture.whenStable();

    await abrirPestana(ctx, 'APS');
    expect(cargasPestanas()).toEqual({ ...ninguna, aps: 1 });
    expect(auth.getApsAsignadas).toHaveBeenCalledWith(2);
    expect(seleccionDe(el, 'app-apsx-usuario').seleccionado).toEqual(['luis@otra.com']);

    await abrirPestana(ctx, 'Usuarios');
    (fila('Méndez').cells[1] as HTMLElement).click();
    await fixture.whenStable();
    expect(cargasPestanas()).toEqual({ ...ninguna, aps: 1 });

    await abrirPestana(ctx, 'Sistemas');
    expect(auth.getSistemasPorUsuario.mock.calls).toEqual([['marta@veolia.com']]);
    expect(cargasPestanas()).toEqual({ ...ninguna, aps: 1, sistemas: 1, opciones: 1, catalogo: 1 });
    expect(seleccionDe(el, 'app-asignacion-sistema').seleccionado).toEqual(['marta@veolia.com']);
  }, RENDER_TIMEOUT);

  it('shows the user picked in the Permisos list already selected in the Sistemas tab and the Usuarios table', async () => {
    const ctx = await renderZoneless({ pestanas: true, getAllUsers: usuariosAsincronos });
    const { fixture, auth, el, fila } = ctx;

    await abrirPestana(ctx, 'Permisos');
    (Array.from(el.querySelectorAll<HTMLButtonElement>('app-permisos .usuario-item')).find((b) => b.textContent?.includes('marta@veolia.com'))!).click();
    await fixture.whenStable();
    expect(seleccionDe(el, 'app-permisos')).toEqual({ seleccionado: ['marta@veolia.com'], panel: 'Marta Méndez', busqueda: '' });

    await abrirPestana(ctx, 'Sistemas');
    expect(seleccionDe(el, 'app-asignacion-sistema')).toEqual({ seleccionado: ['marta@veolia.com'], panel: 'Marta Méndez', busqueda: 'marta@veolia.com' });
    expect(auth.getSistemasPorUsuario).toHaveBeenLastCalledWith('marta@veolia.com');

    await abrirPestana(ctx, 'Usuarios');
    expect(fila('Méndez').classList).toContain('p-datatable-row-selected');
    expect(fila('Zuluaga').classList).not.toContain('p-datatable-row-selected');
  }, RENDER_TIMEOUT);

  it('closes the form as soon as the edited user is saved, while the list reloads', async () => {
    const actualizar = new Subject<unknown>();
    const recarga = new Subject<Usuario[]>();
    const { fixture, appRef, auth, el, fila } = await renderZoneless({
      getUserbyId: () => of([{ ...usuarios[0] }]),
      updateUsuario: () => actualizar
    });
    (fila('Zuluaga').querySelector('button[aria-label="Editar usuario"]') as HTMLButtonElement).click();
    await fixture.whenStable();
    (el.querySelector('.modal-content button[type="submit"]') as HTMLButtonElement).click();
    await fixture.whenStable();

    auth.getAllUsers.mockImplementation(() => recarga);
    actualizar.next({ rowsAffected: 1 });
    actualizar.complete();
    appRef.tick();
    await fixture.whenStable();
    expect(el.querySelector('.modal-content')).toBeNull();

    recarga.next(usuarios.map((u) => ({ ...u, SISU_NOMBRE: `${u.SISU_NOMBRE}.` })));
    recarga.complete();
    await fixture.whenStable();
    expect(auth.getAllUsers).toHaveBeenCalledTimes(2);
    expect(fila('Zuluaga').cells[2].textContent?.trim()).toBe('Ana.');
  }, RENDER_TIMEOUT);
});
