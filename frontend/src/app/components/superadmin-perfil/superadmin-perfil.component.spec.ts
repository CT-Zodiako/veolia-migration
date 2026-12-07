import { ApplicationRef, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { Observable, Subject, of, throwError } from 'rxjs';
import { By } from '@angular/platform-browser';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { Tooltip } from 'primeng/tooltip';
import { Router } from '@angular/router';
import { AuthService } from '../../services/auth.service';
import { NotificationService } from '../../services/notification.service';
import { SuperAdminPerfilComponent } from './superadmin-perfil.component';
import { SuperAdminPerfilService, UsuarioPerfil } from '../../services/superadmin-perfil.service';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveService } from '../../services/politica-clave.service';

// F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6;
// odd/tasks/seguridad.md S1, S4): users with their flag, grant/revoke after a confirmation; the server
// decides the last-superadmin rule (409 with a clear message) and audits every change.
// T8b (S1, S4, S6; L57 "Desde Superadministradores"): on the other superadmin accounts, "Restablecer contraseña"
// (dialog with the active policy hints, client validation, server message) and "Desactivar"/"Reactivar" after a
// confirmation; normal accounts stay with the admins in Usuarios.

const USUARIOS: UsuarioPerfil[] = [
  { sisuId: 303, nombre: 'Sara', apellido: 'Admin', correo: 'superadmin@veolia.com', activo: true, superAdmin: true },
  { sisuId: 44, nombre: 'Ada', apellido: 'Lovelace', correo: 'ada@veolia.com', activo: true, superAdmin: false },
  { sisuId: 45, nombre: 'Luis', apellido: 'Arango', correo: 'luis@veolia.com', activo: false, superAdmin: false }
];

// Superadmins 303 (active), 304 (active) and 305 (inactive); 44 is a normal account.
const CUENTAS: UsuarioPerfil[] = [
  { sisuId: 303, nombre: 'Sara', apellido: 'Admin', correo: 'superadmin@veolia.com', activo: true, superAdmin: true },
  { sisuId: 304, nombre: 'Sol', apellido: 'Admin', correo: 'sol@veolia.com', activo: true, superAdmin: true },
  { sisuId: 305, nombre: 'Tomas', apellido: 'Admin', correo: 'tomas@veolia.com', activo: false, superAdmin: true },
  { sisuId: 44, nombre: 'Ada', apellido: 'Lovelace', correo: 'ada@veolia.com', activo: true, superAdmin: false }
];

const POLITICA: PoliticaClave = { ...POLITICA_CLAVE_POR_DEFECTO, longitudMinima: 12, minimoNumeros: 1, minimoEspeciales: 2 };

function setup(servicio: Partial<Record<keyof SuperAdminPerfilService, unknown>> = {}, politicaGet: () => unknown = () => of(POLITICA)) {
  const perfil = {
    listar: vi.fn(() => of(USUARIOS.map((u) => ({ ...u })))),
    otorgar: vi.fn(() => of({ message: 'Perfil de superadministrador otorgado' })),
    retirar: vi.fn(() => of({ message: 'Perfil de superadministrador retirado' })),
    restablecerClave: vi.fn(() => of({ message: 'Contraseña restablecida' })),
    restablecerSegundoFactor: vi.fn(() => of({ message: 'Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.' })),
    desactivar: vi.fn(() => of({ message: 'Superadministrador desactivado' })),
    reactivar: vi.fn(() => of({ message: 'Superadministrador reactivado' })),
    activarDobleFactor: vi.fn(() => of({ message: 'Doble factor activado: se pedirá en el próximo ingreso del usuario (si no está enrolado, deberá escanear el código QR).' })),
    desactivarDobleFactor: vi.fn(() => of({ message: 'Doble factor desactivado: se borró su enrolamiento; si se activa de nuevo deberá escanear un nuevo código QR.' })),
    desbloquear: vi.fn(() => of({ message: 'Superadministrador desbloqueado: ya puede ingresar con su contraseña.' })),
    ...servicio
  };
  const politica = { obtenerVigente: vi.fn(politicaGet) };
  const confirmation = { confirm: vi.fn((c: Confirmation) => c.accept?.()) };
  const auth = { sisuIdSesion: vi.fn(() => 999), quitarSuperAdminDeSesion: vi.fn() };
  const notificaciones = { success: vi.fn() };
  const router = { navigate: vi.fn(() => Promise.resolve(true)) };
  TestBed.configureTestingModule({
    imports: [SuperAdminPerfilComponent],
    providers: [
      { provide: SuperAdminPerfilService, useValue: perfil },
      { provide: ConfirmationService, useValue: confirmation },
      { provide: AuthService, useValue: auth },
      { provide: NotificationService, useValue: notificaciones },
      { provide: Router, useValue: router },
      { provide: PoliticaClaveService, useValue: politica },
      provideNoopAnimations()
    ]
  });
  const fixture = TestBed.createComponent(SuperAdminPerfilComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const filas = () => Array.from(el.querySelectorAll('.person')).map((n) => texto(n));
  return { fixture, component: fixture.componentInstance, perfil, confirmation, el, filas, auth, notificaciones, router, politica };
}

const texto = (n: Element | null | undefined) => n?.textContent?.replace(/\s+/g, ' ').trim() ?? '';

/** control-bitacora T3 (S2): the list grouped by profile, as heading + the names of its people. */
function grupos(el: HTMLElement) {
  return Array.from(el.querySelectorAll('.grupo')).map((g) => ({
    titulo: texto(g.querySelector('.grp-h')),
    lista: g.querySelector('[role="list"]')?.getAttribute('aria-label'),
    personas: Array.from(g.querySelectorAll('[role="listitem"] .who-n')).map((n) => texto(n))
  }));
}

function setupCuentas(servicio: Partial<Record<keyof SuperAdminPerfilService, unknown>> = {}, politicaGet?: () => unknown) {
  const ctx = setup({ listar: vi.fn(() => of(CUENTAS.map((u) => ({ ...u })))), ...servicio }, politicaGet);
  ctx.auth.sisuIdSesion.mockReturnValue(303);
  ctx.fixture.detectChanges();
  const acciones = () => Array.from(ctx.el.querySelectorAll('.person')).map((tr) => ({
    clave: !!tr.querySelector('.accion-clave button'),
    desactivar: !!tr.querySelector('.accion-desactivar button'),
    reactivar: !!tr.querySelector('.accion-reactivar button')
  }));
  return { ...ctx, acciones };
}

describe('SuperAdminPerfilComponent', () => {
  it('lists the users with their superadmin flag and state, filterable by name and e-mail', () => {
    const { fixture, component, filas } = setup();

    expect(filas()).toHaveLength(3);
    expect(filas()[0]).toContain('superadmin@veolia.com');
    expect(filas()[2]).toContain('Inactivo');

    component.correoFilter = 'ADA@';
    fixture.detectChanges();
    expect(filas()).toEqual([expect.stringContaining('Ada Lovelace')]);
  });

  // ---------- control-bitacora T3 (S2, S3; artboard 02 "Superadministradores"): a list grouped by profile ----------

  it('groups the people by profile, superadmins first, with their counts and no table', () => {
    const mezclados = [USUARIOS[1], USUARIOS[0], USUARIOS[2]];
    const { el } = setup({ listar: vi.fn(() => of(mezclados.map((u) => ({ ...u })))) });

    expect(el.querySelector('p-table, table')).toBeNull();
    expect(grupos(el)).toEqual([
      { titulo: 'Superadministradores · 1 · siempre debe quedar al menos uno activo', lista: 'Superadministradores', personas: ['Sara Admin'] },
      { titulo: 'Otros usuarios · 2', lista: 'Otros usuarios', personas: ['Ada Lovelace', 'Luis Arango'] }
    ]);
    expect(texto(el.querySelector('.lista-conteo'))).toBe('3 usuarios · 1 superadministradores');
    expect(el.querySelector('.grupo:first-child .grp-h i.pi-shield')).not.toBeNull();
    expect(el.querySelector('.grupo:last-child .grp-h i.pi-users')).not.toBeNull();
  });

  it('shows each person with the avatar initials, name, e-mail and the state with an icon and its label', () => {
    const { el } = setup();
    const personas = Array.from(el.querySelectorAll('.person')).map((p) => ({
      avatar: texto(p.querySelector('.av')),
      superAdmin: p.querySelector('.av')?.classList.contains('sa'),
      oculto: p.querySelector('.av')?.getAttribute('aria-hidden'),
      correo: texto(p.querySelector('.who-s')),
      estado: texto(p.querySelector('.estado')),
      icono: p.querySelector('.estado i.pi-check') ? 'check' : p.querySelector('.estado i.pi-minus') ? 'minus' : null,
      inactiva: p.classList.contains('off')
    }));

    expect(personas).toEqual([
      { avatar: 'SA', superAdmin: true, oculto: 'true', correo: 'superadmin@veolia.com', estado: 'Activo', icono: 'check', inactiva: false },
      { avatar: 'AL', superAdmin: false, oculto: 'true', correo: 'ada@veolia.com', estado: 'Activo', icono: 'check', inactiva: false },
      { avatar: 'LA', superAdmin: false, oculto: 'true', correo: 'luis@veolia.com', estado: 'Inactivo', icono: 'minus', inactiva: true }
    ]);
  });

  it('marks the own account with "Tú"', () => {
    const { el } = setupCuentas();

    expect(Array.from(el.querySelectorAll('.person')).map((p) => texto(p.querySelector('.badge-tu')))).toEqual(['Tú', '', '', '']);
  });

  it('names the grant and revoke actions for screen readers, with the reason when grant is not available', () => {
    const { el } = setup();
    const etiqueta = (sel: string) => Array.from(el.querySelectorAll(`.person ${sel} button`)).map((b) => b.getAttribute('aria-label'));

    expect(etiqueta('.accion-retirar')).toEqual(['Retirar perfil de Sara Admin']);
    expect(etiqueta('.accion-otorgar')).toEqual(['Otorgar perfil de Ada Lovelace', 'Otorgar perfil (no disponible: Solo se otorga a usuarios activos)']);
  });

  it('shows a loading state until the list arrives', () => {
    const lista$ = new Subject<UsuarioPerfil[]>();
    const { fixture, el } = setup({ listar: vi.fn(() => lista$) });

    expect(texto(el.querySelector('.loading-cap[role="status"]'))).toBe('Cargando usuarios…');
    expect(el.querySelectorAll('.sk-person').length).toBeGreaterThan(0);
    expect(el.querySelector('.person')).toBeNull();

    lista$.next(USUARIOS.map((u) => ({ ...u })));
    fixture.detectChanges();

    expect(el.querySelector('.loading-cap')).toBeNull();
    expect(el.querySelector('.sk-person')).toBeNull();
    expect(el.querySelectorAll('.person')).toHaveLength(3);
  });

  it('keeps the filters on no results and offers "Limpiar filtros", which shows everyone again', async () => {
    const { fixture, component, el, filas } = setup();

    component.nombreFilter = 'nadie';
    fixture.detectChanges();
    await fixture.whenStable();

    expect(filas()).toEqual([]);
    expect(texto(el.querySelector('.state b'))).toBe('No hay usuarios para el filtro seleccionado.');
    expect((el.querySelector('input[name="nombreFilter"]') as HTMLInputElement).value).toBe('nadie');
    (el.querySelector('.state .limpiar-filtros button') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(component.nombreFilter).toBe('');
    expect(component.correoFilter).toBe('');
    expect(filas()).toHaveLength(3);
  });

  it('shows the load error in the list with "Reintentar", which loads it again', () => {
    const listar = vi.fn((): Observable<UsuarioPerfil[]> => throwError(() => ({ status: 500 })));
    const { fixture, el, filas } = setup({ listar });

    const estado = el.querySelector('.state.err[role="alert"]');
    expect(texto(estado?.querySelector('b'))).toBe('No se pudieron cargar los usuarios');
    expect(el.querySelector('.error-message')).toBeNull();

    listar.mockImplementation(() => of(USUARIOS.map((u) => ({ ...u }))));
    (estado?.querySelector('.reintentar button') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(listar).toHaveBeenCalledTimes(2);
    expect(el.querySelector('.state.err')).toBeNull();
    expect(filas()).toHaveLength(3);
  });

  it('pages the list ten people at a time, keeping the groups', () => {
    const muchos: UsuarioPerfil[] = Array.from({ length: 12 }, (_, i) => ({
      sisuId: 500 + i, nombre: `N${i}`, apellido: 'X', correo: `n${i}@veolia.com`, activo: true, superAdmin: i < 2
    }));
    const { fixture, el, filas } = setup({ listar: vi.fn(() => of(muchos.map((u) => ({ ...u })))) });

    expect(filas()).toHaveLength(10);
    expect(grupos(el).map((g) => g.titulo)).toEqual(['Superadministradores · 2 · siempre debe quedar al menos uno activo', 'Otros usuarios · 10']);

    (el.querySelector('.p-paginator-next') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(grupos(el)).toEqual([{ titulo: 'Otros usuarios · 10', lista: 'Otros usuarios', personas: ['N10 X', 'N11 X'] }]);
  });

  // Criterio RF-F6-3/6: otorgar desde la pantalla exclusiva, tras confirmar; la lista se recarga.
  it('grants the profile after a confirmation and reloads the list', () => {
    const { component, perfil, confirmation } = setup();

    component.otorgar(USUARIOS[1]);

    expect(confirmation.confirm).toHaveBeenCalledWith(expect.objectContaining({ header: 'Otorgar perfil de superadministrador' }));
    expect(confirmation.confirm.mock.calls[0][0].message).toMatch(/^¿Seguro que desea otorgar el perfil de superadministrador a Ada Lovelace \(ada@veolia\.com\)\?/);
    expect(perfil.otorgar).toHaveBeenCalledWith(44);
    expect(component.exito).toBe('Perfil de superadministrador otorgado');
    expect(perfil.listar).toHaveBeenCalledTimes(2);
  });

  // Criterio RF-F6-5: con un único superadministrador activo, retirarle el perfil se impide con un mensaje claro.
  it('shows the server message when revoking the last active superadmin is refused', () => {
    const mensaje = 'No se puede retirar el perfil al último superadministrador activo: otorgue el perfil a otro usuario antes de retirarlo.';
    const { fixture, component, perfil, el } = setup({ retirar: vi.fn(() => throwError(() => ({ status: 409, error: { message: mensaje } }))) });

    component.retirar(USUARIOS[0]);
    fixture.detectChanges();

    expect(perfil.retirar).toHaveBeenCalledWith(303);
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(mensaje);
    expect(component.usuarios[0].superAdmin).toBe(true);
  });

  // T4b (L16): revoking one's own profile shows the success, drops the session flag (menu and guard follow)
  // and leaves the screen, instead of reloading into an access denial.
  it('after revoking its own profile, updates the session flag and leaves the screen with the success message', () => {
    const { component, perfil, auth, notificaciones, router, confirmation } = setup();
    auth.sisuIdSesion.mockReturnValue(303);

    component.retirar(USUARIOS[0]);

    expect(confirmation.confirm.mock.calls[0][0].message).toMatch(/^¿Seguro que desea retirar /);
    expect(perfil.retirar).toHaveBeenCalledWith(303);
    expect(auth.quitarSuperAdminDeSesion).toHaveBeenCalledTimes(1);
    expect(notificaciones.success).toHaveBeenCalledWith('Perfil de superadministrador retirado');
    expect(router.navigate).toHaveBeenCalledWith(['/']);
    expect(perfil.listar).toHaveBeenCalledTimes(1);
  });

  it('does nothing when the confirmation is rejected', () => {
    const { component, perfil, confirmation } = setup();
    confirmation.confirm.mockImplementation(() => undefined);

    component.retirar(USUARIOS[0]);

    expect(perfil.retirar).not.toHaveBeenCalled();
  });

  // RF-F6-4: an admin who reaches the screen gets the server denial and no table.
  it('shows the access denial and no table when the server answers 403', () => {
    const { fixture, el } = setup({
      listar: vi.fn(() => throwError(() => ({ status: 403, error: { message: 'Acceso denegado: esta opción es exclusiva del superadministrador' } })))
    });
    fixture.detectChanges();

    expect(el.querySelector('.lista-usuarios')).toBeNull();
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('Acceso denegado: esta opción es exclusiva del superadministrador');
  });

  // Only active users can receive the profile (the server also refuses it).
  it('offers grant only to active non-superadmins and revoke only to superadmins', () => {
    const { el } = setup();
    const botones = Array.from(el.querySelectorAll('.person')).map((tr) => ({
      otorgar: tr.querySelector('.accion-otorgar button') as HTMLButtonElement | null,
      retirar: tr.querySelector('.accion-retirar button') as HTMLButtonElement | null
    }));

    expect([botones[0].otorgar, !!botones[0].retirar]).toEqual([null, true]);
    expect([botones[1].otorgar?.disabled, !!botones[1].retirar]).toEqual([false, false]);
    expect(botones[2].otorgar?.disabled).toBe(true);
  });

  // ---------- T8b: superadmin accounts (L57) ----------

  // Other superadmins: reset + deactivate (active) or reactivate (inactive). Own row: Cambiar contraseña and the
  // profile revoke instead. Normal accounts: nothing here (they stay with the admins in Usuarios).
  it('offers reset and deactivate/reactivate only on the other superadmin accounts', () => {
    const { acciones } = setupCuentas();

    expect(acciones()).toEqual([
      { clave: false, desactivar: false, reactivar: false },
      { clave: true, desactivar: true, reactivar: false },
      { clave: true, desactivar: false, reactivar: true },
      { clave: false, desactivar: false, reactivar: false }
    ]);
  });

  // User report: after scrolling, the padlock tooltip at the right edge ("Activar doble factor") was squeezed one word
  // per line. Every row action opens its tooltip to the left, where there is room.
  it('opens every row action tooltip to the left', () => {
    const { fixture } = setupCuentas();
    const tooltips = fixture.debugElement.queryAll(By.directive(Tooltip)).filter((d) => (d.nativeElement as HTMLElement).closest('.acc'));

    // 303 (own): retirar, doble factor, segundo factor; 304/305: + clave and desactivar/reactivar; 44: otorgar, doble factor.
    expect(tooltips).toHaveLength(15);
    expect(new Set(tooltips.map((d) => d.injector.get(Tooltip).tooltipPosition))).toEqual(new Set(['left']));
  });

  it('opens the reset dialog with the active policy hints and the strength indicator', async () => {
    const { fixture, component, politica } = setupCuentas();

    component.abrirRestablecer(CUENTAS[1]);
    component.nuevaClave = 'corta';
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(politica.obtenerVigente).toHaveBeenCalledTimes(1);
    const dialogo = document.body.querySelector('.p-dialog') as HTMLElement;
    expect(dialogo.textContent).toContain('Restablecer contraseña');
    expect(dialogo.textContent).toContain('Sol Admin (sol@veolia.com)');
    const requisitos = Array.from(dialogo.querySelectorAll('.clave-requisitos li')).map((li) => li.textContent?.trim());
    expect(requisitos).toEqual(['Al menos 12 caracteres', 'Al menos 1 número', 'Al menos 2 caracteres especiales (no letra ni número)']);
    expect(dialogo.textContent).toContain('Fortaleza: Débil');
  });

  it('validates the new password on the client with the server rules before sending', () => {
    const { component, perfil } = setupCuentas();
    component.abrirRestablecer(CUENTAS[1]);

    component.restablecer();
    expect(component.errorClave).toBe('Ingrese y confirme la nueva contraseña');

    component.nuevaClave = 'aaaaaaaaaa1##';
    component.confirmarClave = 'otra';
    component.restablecer();
    expect(component.errorClave).toBe('La nueva contraseña y su confirmación no coinciden');

    component.nuevaClave = 'aaaaaa1##';
    component.confirmarClave = 'aaaaaa1##';
    component.restablecer();
    expect(component.errorClave).toBe('La contraseña no cumple la política de seguridad: debe tener al menos 12 caracteres.');
    expect(perfil.restablecerClave).not.toHaveBeenCalled();
  });

  it('sends the reset, closes the dialog and shows the server message', () => {
    const { component, perfil } = setupCuentas();
    component.abrirRestablecer(CUENTAS[1]);
    component.nuevaClave = 'aaaaaaaaa1##';
    component.confirmarClave = 'aaaaaaaaa1##';

    component.restablecer();

    expect(perfil.restablecerClave).toHaveBeenCalledWith(304, 'aaaaaaaaa1##');
    expect(component.dialogoClave).toBe(false);
    expect(component.nuevaClave).toBe('');
    expect(component.confirmarClave).toBe('');
    expect(component.exito).toBe('Contraseña restablecida');
  });

  // The server is the authority: its 400 (policy or target) is shown inside the dialog, which stays open.
  it('shows the server 400 message inside the dialog and keeps it open', () => {
    const mensaje = 'La contraseña no cumple la política de seguridad: debe incluir al menos 2 caracteres especiales (cualquier carácter que no sea letra ni número).';
    const { component } = setupCuentas({ restablecerClave: vi.fn(() => throwError(() => ({ status: 400, error: { message: mensaje } }))) });
    component.abrirRestablecer(CUENTAS[1]);
    component.nuevaClave = 'aaaaaaaaa1##';
    component.confirmarClave = 'aaaaaaaaa1##';

    component.restablecer();

    expect(component.dialogoClave).toBe(true);
    expect(component.errorClave).toBe(mensaje);
    expect(component.exito).toBe('');
  });

  it('closes the dialog and shows the access denial when the server answers 403', () => {
    const { fixture, component, el } = setupCuentas({
      restablecerClave: vi.fn(() => throwError(() => ({ status: 403, error: { message: 'Acceso denegado: esta opción es exclusiva del superadministrador' } })))
    });
    component.abrirRestablecer(CUENTAS[1]);
    component.nuevaClave = 'aaaaaaaaa1##';
    component.confirmarClave = 'aaaaaaaaa1##';

    component.restablecer();
    fixture.detectChanges();

    expect(component.dialogoClave).toBe(false);
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('Acceso denegado: esta opción es exclusiva del superadministrador');
  });

  // T2b (L9): without the active policy the form does not block client-side; the server message decides.
  it('does not block on the client when the policy cannot be read, and retries it on the next opening', () => {
    const { component, perfil, politica } = setupCuentas({}, () => throwError(() => ({ status: 500 })));
    component.abrirRestablecer(CUENTAS[1]);
    component.nuevaClave = 'corta';
    component.confirmarClave = 'corta';

    component.restablecer();

    expect(perfil.restablecerClave).toHaveBeenCalledWith(304, 'corta');
    component.abrirRestablecer(CUENTAS[1]);
    expect(politica.obtenerVigente).toHaveBeenCalledTimes(2);
  });

  it('deactivates a superadmin account after a confirmation and reloads the list', () => {
    const { component, perfil, confirmation } = setupCuentas();

    component.desactivar(CUENTAS[1]);

    expect(confirmation.confirm).toHaveBeenCalledWith(expect.objectContaining({ header: 'Desactivar superadministrador', acceptLabel: 'Desactivar' }));
    expect(confirmation.confirm.mock.calls[0][0].message).toBe('¿Seguro que desea desactivar la cuenta de Sol Admin (sol@veolia.com)? No podrá iniciar sesión hasta que se reactive.');
    expect(perfil.desactivar).toHaveBeenCalledWith(304);
    expect(component.exito).toBe('Superadministrador desactivado');
    expect(perfil.listar).toHaveBeenCalledTimes(2);
  });

  it('reactivates a superadmin account after a confirmation', () => {
    const { component, perfil, confirmation } = setupCuentas();

    component.reactivar(CUENTAS[2]);

    expect(confirmation.confirm).toHaveBeenCalledWith(expect.objectContaining({ header: 'Reactivar superadministrador', acceptLabel: 'Reactivar' }));
    expect(confirmation.confirm.mock.calls[0][0].message).toBe('¿Seguro que desea reactivar la cuenta de Tomas Admin (tomas@veolia.com)? Podrá volver a iniciar sesión.');
    expect(perfil.reactivar).toHaveBeenCalledWith(305);
    expect(component.exito).toBe('Superadministrador reactivado');
  });

  // RF-F6-5: the server keeps one active superadmin (409) or refuses a normal account (400): message shown as is.
  it.each([
    [409, 'No se puede desactivar al último superadministrador activo: otorgue el perfil a otro usuario antes de desactivarlo.'],
    [400, 'El usuario no es superadministrador: su cuenta se administra desde Usuarios.']
  ])('shows the server %s message when the deactivation is refused', (status, mensaje) => {
    const { fixture, component, el } = setupCuentas({ desactivar: vi.fn(() => throwError(() => ({ status, error: { message: mensaje } }))) });

    component.desactivar(CUENTAS[1]);
    fixture.detectChanges();

    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(mensaje);
    expect(component.accesoDenegado).toBe(false);
  });

  // odd/tasks/politica-clave-parametrizable.md T2 (S5): accounts locked by failed passwords. Every locked person shows it; only
  // another superadmin account is unlocked here (normal accounts are unlocked by the admins in Usuarios).
  it('marks locked people and offers "Desbloquear" only on the other locked superadmin accounts', () => {
    const bloqueadas = CUENTAS.map((u) => ({ ...u, bloqueado: u.sisuId !== 305 }));
    const { el } = setupCuentas({ listar: vi.fn(() => of(bloqueadas)) });

    const personas = Array.from(el.querySelectorAll('.person'));
    expect(personas.map((p) => texto(p.querySelector('.st.bloqueado')))).toEqual(['Bloqueado', 'Bloqueado', '', 'Bloqueado']);
    expect(personas.map((p) => !!p.querySelector('.accion-desbloquear button'))).toEqual([false, true, false, false]);
  });

  it('unlocks another superadmin account after a confirmation and reloads the list', () => {
    const { component, perfil, confirmation } = setupCuentas();

    component.desbloquear({ ...CUENTAS[1], bloqueado: true });

    expect(confirmation.confirm).toHaveBeenCalledWith(expect.objectContaining({ header: 'Desbloquear superadministrador', acceptLabel: 'Desbloquear' }));
    expect(confirmation.confirm.mock.calls[0][0].message).toBe('¿Seguro que desea desbloquear la cuenta de Sol Admin (sol@veolia.com)? '
      + 'Podrá volver a ingresar con su contraseña actual. La acción queda registrada en la auditoría.');
    expect(perfil.desbloquear).toHaveBeenCalledWith(304);
    expect(component.exito).toBe('Superadministrador desbloqueado: ya puede ingresar con su contraseña.');
    expect(perfil.listar).toHaveBeenCalledTimes(2);
  });

  it('shows the server 400 message when the unlock is refused', () => {
    const mensaje = 'No puede desbloquear su propia cuenta: pídaselo a otro superadministrador.';
    const { fixture, component, el } = setupCuentas({ desbloquear: vi.fn(() => throwError(() => ({ status: 400, error: { message: mensaje } }))) });

    component.desbloquear({ ...CUENTAS[1], bloqueado: true });
    fixture.detectChanges();

    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(mensaje);
  });

  it('does not deactivate when the confirmation is rejected', () => {
    const { component, perfil, confirmation } = setupCuentas();
    confirmation.confirm.mockImplementation(() => undefined);

    component.desactivar(CUENTAS[1]);
    component.reactivar(CUENTAS[2]);

    expect(perfil.desactivar).not.toHaveBeenCalled();
    expect(perfil.reactivar).not.toHaveBeenCalled();
  });

  // ---------- odd/tasks/doble-factor.md T5/T6 (S7, S8 artboard 03 section d): "Restablecer doble factor" ----------

  // 303 (own, active), 304 (active), 305 (pending), 306 (superadmin without second factor), 44 (normal account);
  // doble-factor-por-usuario: 303, 304 and 44 have it required (dobleFactor), 305 and 306 do not.
  const CON_FACTOR: UsuarioPerfil[] = [
    { ...CUENTAS[0], segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-18T10:00:00', dobleFactor: true },
    { ...CUENTAS[1], segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-20T23:30:00', dobleFactor: true },
    { ...CUENTAS[2], segundoFactor: 'PENDIENTE', segundoFactorActivoDesde: null, dobleFactor: false },
    { sisuId: 306, nombre: 'Uma', apellido: 'Admin', correo: 'uma@veolia.com', activo: true, superAdmin: true, segundoFactor: 'SIN_ENROLAR', segundoFactorActivoDesde: null, dobleFactor: false },
    { ...CUENTAS[3], segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-19T09:00:00', dobleFactor: true }
  ];

  function setupSegundoFactor(servicio: Partial<Record<keyof SuperAdminPerfilService, unknown>> = {}) {
    const ctx = setupCuentas({ listar: vi.fn(() => of(CON_FACTOR.map((u) => ({ ...u })))), ...servicio });
    const filas = () => Array.from(ctx.el.querySelectorAll('.person')) as HTMLElement[];
    const celdas = () => filas().map((tr) => tr.querySelector('.segundo-factor-cell')?.textContent?.replace(/\s+/g, ' ').trim());
    const botones = () => filas().map((tr) => tr.querySelector('.accion-segundo-factor button') as HTMLButtonElement | null);
    return { ...ctx, celdas, botones };
  }

  // doble-factor-por-usuario T4b (S4, S5): every row shows whether the login asks for the second factor and its enrolment.
  it('shows for every user whether the second factor is required, with an icon and its label, and its enrolment state', () => {
    const { el, celdas } = setupSegundoFactor();

    expect(celdas()).toEqual([
      'Doble factor: Exigido · Activo desde 18/11/2026',
      'Doble factor: Exigido · Activo desde 20/11/2026',
      'Doble factor: No exigido · Pendiente',
      'Doble factor: No exigido · Sin activar',
      'Doble factor: Exigido · Activo desde 19/11/2026'
    ]);
    const iconos = Array.from(el.querySelectorAll('.person .segundo-factor-cell i')).map((i) => i.className);
    expect(iconos).toEqual(['pi pi-lock', 'pi pi-lock', 'pi pi-lock-open', 'pi pi-lock-open', 'pi pi-lock']);
  });

  it('offers the reset on the other superadmin accounts with an active or pending second factor only', () => {
    const { component, botones } = setupSegundoFactor();
    const [propia, activa, pendiente, sinFactor, normal] = botones();

    expect([propia?.disabled, activa?.disabled, pendiente?.disabled, sinFactor?.disabled]).toEqual([true, false, false, true]);
    expect(normal).toBeNull();
    expect(component.motivoSinRestablecer(CON_FACTOR[0])).toBe('No puede restablecer su propio doble factor: pídaselo a otro superadministrador.');
    expect(component.motivoSinRestablecer(CON_FACTOR[3])).toBe('Sin doble factor activo ni pendiente: no hay nada que restablecer. Si un superadministrador le exige el doble factor, se le pedirá activarlo en su próximo ingreso.');
    expect(component.motivoSinRestablecer(CON_FACTOR[1])).toBeNull();
    expect(activa?.getAttribute('aria-label')).toBe('Restablecer doble factor de Sol Admin');
  });

  it('resets another superadmin account after a confirmation, shows the server message and reloads the list', () => {
    const { component, perfil, confirmation } = setupSegundoFactor();

    component.restablecerSegundoFactor(CON_FACTOR[1]);

    expect(confirmation.confirm).toHaveBeenCalledWith(expect.objectContaining({ header: 'Restablecer doble factor', acceptLabel: 'Restablecer' }));
    expect(confirmation.confirm.mock.calls[0][0].message).toBe('¿Seguro que desea restablecer el doble factor de la cuenta de superadministrador '
      + 'Sol Admin (sol@veolia.com)? Su app autenticadora y sus códigos de recuperación dejarán de servir y deberá activarlo de nuevo en su próximo '
      + 'ingreso. La acción queda registrada en la auditoría.');
    expect(perfil.restablecerSegundoFactor).toHaveBeenCalledWith(304);
    expect(component.exito).toBe('Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.');
    expect(perfil.listar).toHaveBeenCalledTimes(2);
  });

  it('does not ask nor reset on the own account, a superadmin without second factor or a normal account', () => {
    const { component, perfil, confirmation } = setupSegundoFactor();

    component.restablecerSegundoFactor(CON_FACTOR[0]);
    component.restablecerSegundoFactor(CON_FACTOR[3]);
    component.restablecerSegundoFactor(CON_FACTOR[4]);

    expect(confirmation.confirm).not.toHaveBeenCalled();
    expect(perfil.restablecerSegundoFactor).not.toHaveBeenCalled();
  });

  it.each([
    [400, 'El usuario no es superadministrador: su cuenta se administra desde Usuarios.'],
    [409, 'El usuario no tiene doble factor activo ni pendiente: no hay nada que restablecer.']
  ])('shows the server %s message when the second-factor reset is refused', (status, mensaje) => {
    const { fixture, component, el } = setupSegundoFactor({ restablecerSegundoFactor: vi.fn(() => throwError(() => ({ status, error: { message: mensaje } }))) });

    component.restablecerSegundoFactor(CON_FACTOR[2]);
    fixture.detectChanges();

    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(mensaje);
    expect(component.exito).toBe('');
  });

  // ---------- odd/tasks/doble-factor-por-usuario.md T4b (S4, S5): turn a user's second factor on or off ----------

  describe('per-user second factor (doble-factor-por-usuario)', () => {
    const PROPIO = 'No puede cambiar su propio doble factor: pídaselo a otro superadministrador.';

    function setupToggle(servicio: Partial<Record<keyof SuperAdminPerfilService, unknown>> = {}) {
      const ctx = setupSegundoFactor(servicio);
      const toggles = () => Array.from(ctx.el.querySelectorAll('.person')).map((tr) => {
        const boton = tr.querySelector('.accion-doble-factor button') as HTMLButtonElement | null;
        return boton && { disabled: boton.disabled, etiqueta: boton.getAttribute('aria-label'), icono: boton.querySelector('.pi-lock') ? 'lock' : boton.querySelector('.pi-lock-open') ? 'lock-open' : null };
      });
      return { ...ctx, toggles };
    }

    it('offers the on/off action on every row but the own account, where it is disabled with the reason', () => {
      const { component, toggles } = setupToggle();

      expect(toggles()).toEqual([
        { disabled: true, etiqueta: `Desactivar doble factor (no disponible: ${PROPIO})`, icono: 'lock-open' },
        { disabled: false, etiqueta: 'Desactivar doble factor de Sol Admin', icono: 'lock-open' },
        { disabled: false, etiqueta: 'Activar doble factor de Tomas Admin', icono: 'lock' },
        { disabled: false, etiqueta: 'Activar doble factor de Uma Admin', icono: 'lock' },
        { disabled: false, etiqueta: 'Desactivar doble factor de Ada Lovelace', icono: 'lock-open' }
      ]);
      expect(component.motivoSinCambiarDobleFactor(CON_FACTOR[0])).toBe(PROPIO);
      expect(component.motivoSinCambiarDobleFactor(CON_FACTOR[4])).toBeNull();
    });

    it('turns it on after a confirmation, shows the server message and reloads the list', () => {
      const { component, perfil, confirmation } = setupToggle();

      component.cambiarDobleFactor(CON_FACTOR[3]);

      expect(confirmation.confirm).toHaveBeenCalledWith(expect.objectContaining({
        header: 'Activar doble factor', acceptLabel: 'Activar', rejectLabel: 'Cancelar', icon: 'pi pi-exclamation-triangle'
      }));
      expect(confirmation.confirm.mock.calls[0][0].message).toBe('¿Seguro que desea activar el doble factor de Uma Admin (uma@veolia.com)? '
        + 'En cada ingreso se le pedirá el código de su app autenticadora; si no está enrolado, deberá escanear el código QR en su próximo ingreso. '
        + 'La acción queda registrada en la auditoría.');
      expect(perfil.activarDobleFactor).toHaveBeenCalledWith(306);
      expect(perfil.desactivarDobleFactor).not.toHaveBeenCalled();
      expect(component.exito).toBe('Doble factor activado: se pedirá en el próximo ingreso del usuario (si no está enrolado, deberá escanear el código QR).');
      expect(perfil.listar).toHaveBeenCalledTimes(2);
    });

    // S4 "Se borra": the confirmation warns that the enrolment is deleted and a new QR will be needed.
    it('turns it off after a confirmation that warns the enrolment is deleted, shows the server message and reloads', () => {
      const { component, perfil, confirmation } = setupToggle();

      component.cambiarDobleFactor(CON_FACTOR[4]);

      expect(confirmation.confirm).toHaveBeenCalledWith(expect.objectContaining({
        header: 'Desactivar doble factor', acceptLabel: 'Desactivar', acceptButtonStyleClass: 'p-button-danger'
      }));
      expect(confirmation.confirm.mock.calls[0][0].message).toBe('¿Seguro que desea desactivar el doble factor de Ada Lovelace (ada@veolia.com)? '
        + 'Ingresará solo con su contraseña. Se borrará su enrolamiento (app autenticadora y códigos de recuperación): si se activa de nuevo, '
        + 'deberá escanear un nuevo código QR. La acción queda registrada en la auditoría.');
      expect(perfil.desactivarDobleFactor).toHaveBeenCalledWith(44);
      expect(perfil.activarDobleFactor).not.toHaveBeenCalled();
      expect(component.exito).toBe('Doble factor desactivado: se borró su enrolamiento; si se activa de nuevo deberá escanear un nuevo código QR.');
      expect(perfil.listar).toHaveBeenCalledTimes(2);
    });

    it('does not ask nor change anything on the own account or when the confirmation is rejected', () => {
      const { component, perfil, confirmation } = setupToggle();

      component.cambiarDobleFactor(CON_FACTOR[0]);
      expect(confirmation.confirm).not.toHaveBeenCalled();

      confirmation.confirm.mockImplementation(() => undefined);
      component.cambiarDobleFactor(CON_FACTOR[1]);
      component.cambiarDobleFactor(CON_FACTOR[2]);

      expect(perfil.activarDobleFactor).not.toHaveBeenCalled();
      expect(perfil.desactivarDobleFactor).not.toHaveBeenCalled();
      expect(perfil.listar).toHaveBeenCalledTimes(1);
    });

    it.each([
      [400, 'No puede cambiar su propio doble factor: pídaselo a otro superadministrador.'],
      [404, 'Usuario no encontrado'],
      [409, 'Otra operación del doble factor de este usuario está en curso. Intente de nuevo en unos segundos.']
    ])('shows the server %s message when the change is refused', (status, mensaje) => {
      const { fixture, component, el, perfil } = setupToggle({ desactivarDobleFactor: vi.fn(() => throwError(() => ({ status, error: { message: mensaje } }))) });

      component.cambiarDobleFactor(CON_FACTOR[1]);
      fixture.detectChanges();

      expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(mensaje);
      expect(component.exito).toBe('');
      expect(component.accesoDenegado).toBe(false);
      expect(perfil.listar).toHaveBeenCalledTimes(1);
    });

    // T6 (review R2-001/R3-002): a row without `dobleFactor` is unknown, never "No exigido": the column shows "—" and the
    // padlock is disabled with the reason (fail-closed), so nothing is turned on or off from a guess.
    it('shows an unknown required state and disables the padlock when the server does not send dobleFactor', () => {
      const { dobleFactor: _omitido, ...sinFlag } = CON_FACTOR[1];
      const lista = [CON_FACTOR[0], sinFlag, CON_FACTOR[4]];
      const { component, perfil, confirmation, celdas, toggles } = setupToggle({ listar: vi.fn(() => of(lista.map((u) => ({ ...u })))) });

      expect(celdas()[1]).toBe('Doble factor: — · Activo desde 20/11/2026');
      expect(toggles()[1]).toEqual({ disabled: true, etiqueta: 'Cambiar doble factor (no disponible: Estado del doble factor no disponible)', icono: 'lock' });
      expect(component.motivoSinCambiarDobleFactor(sinFlag)).toBe('Estado del doble factor no disponible');
      expect(celdas()[2]).toBe('Doble factor: Exigido · Activo desde 19/11/2026');
      expect(toggles()[2]?.disabled).toBe(false);

      component.cambiarDobleFactor(sinFlag);

      expect(confirmation.confirm).not.toHaveBeenCalled();
      expect(perfil.activarDobleFactor).not.toHaveBeenCalled();
      expect(perfil.desactivarDobleFactor).not.toHaveBeenCalled();
    });

    it('shows the access denial when the server answers 403', () => {
      const mensaje = 'Acceso denegado: esta opción es exclusiva del superadministrador';
      const { fixture, component, el } = setupToggle({ activarDobleFactor: vi.fn(() => throwError(() => ({ status: 403, error: { message: mensaje } }))) });

      component.cambiarDobleFactor(CON_FACTOR[2]);
      fixture.detectChanges();

      expect(component.accesoDenegado).toBe(true);
      expect(el.querySelector('.lista-usuarios')).toBeNull();
      expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(mensaje);
    });
  });

  // ---------- KPI cards: counts of the whole list (not the table filters), computed client-side ----------

  describe('KPI cards', () => {
    // 6 users: 4 active (1, 2, 4, 6), 2 inactive; superadmins 1, 2 (active) and 3 (inactive); second factor required on
    // 1 (enrolled), 2 (pending) and 4 (not enrolled); not required on 3 and 6 (6 is enrolled anyway); 5 unknown (no flag).
    const KPI: UsuarioPerfil[] = [
      { sisuId: 1, nombre: 'Ana', apellido: 'Uno', correo: 'ana@veolia.com', activo: true, superAdmin: true, segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-18T10:00:00', dobleFactor: true },
      { sisuId: 2, nombre: 'Beto', apellido: 'Dos', correo: 'beto@veolia.com', activo: true, superAdmin: true, segundoFactor: 'PENDIENTE', segundoFactorActivoDesde: null, dobleFactor: true },
      { sisuId: 3, nombre: 'Caro', apellido: 'Tres', correo: 'caro@veolia.com', activo: false, superAdmin: true, segundoFactor: 'SIN_ENROLAR', segundoFactorActivoDesde: null, dobleFactor: false },
      { sisuId: 4, nombre: 'Dani', apellido: 'Cuatro', correo: 'dani@veolia.com', activo: true, superAdmin: false, segundoFactor: 'SIN_ENROLAR', segundoFactorActivoDesde: null, dobleFactor: true },
      { sisuId: 5, nombre: 'Eva', apellido: 'Cinco', correo: 'eva@veolia.com', activo: false, superAdmin: false, segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-19T09:00:00' },
      { sisuId: 6, nombre: 'Fede', apellido: 'Seis', correo: 'fede@veolia.com', activo: true, superAdmin: false, segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-20T09:00:00', dobleFactor: false }
    ];

    const tarjetas = (el: HTMLElement) => Array.from(el.querySelectorAll('.kpi-cards article')).map((a) => ({
      label: a.querySelector('.kpi-label')?.textContent?.replace(/\s+/g, ' ').trim(),
      value: a.querySelector('.kpi-value')?.textContent?.trim(),
      foot: a.querySelector('.kpi-foot')?.textContent?.replace(/\s+/g, ' ').trim()
    }));

    const ESPERADAS = [
      { label: 'Usuarios', value: '6', foot: 'Totales de todos los usuarios; los filtros solo afectan a la tabla.' },
      { label: 'Activos', value: '4', foot: 'Inactivos: 2' },
      { label: 'Superadministradores activos', value: '2', foot: 'Con el perfil, incluidos inactivos: 3' },
      { label: 'Doble factor exigido', value: '3', foot: 'Enrolados: 1 · No exigido: 2 · Sin dato: 1' }
    ];

    it('shows the totals, active/inactive, active superadmins and the required second factor with its enrolment', () => {
      const { el } = setup({ listar: vi.fn(() => of(KPI.map((u) => ({ ...u })))) });

      expect(tarjetas(el)).toEqual(ESPERADAS);
    });

    // A row without `dobleFactor` is unknown: counted as "Sin dato", never as "No exigido" nor as required.
    it('counts an unknown dobleFactor as unknown and hides that count when every flag is known', () => {
      const { el } = setup({ listar: vi.fn(() => of(KPI.filter((u) => u.sisuId !== 5).map((u) => ({ ...u })))) });

      expect(tarjetas(el)[3]).toEqual({ label: 'Doble factor exigido', value: '3', foot: 'Enrolados: 1 · No exigido: 2' });
    });

    it('reflects the whole list, not the table filters', () => {
      const { fixture, component, el, filas } = setup({ listar: vi.fn(() => of(KPI.map((u) => ({ ...u })))) });

      component.nombreFilter = 'ana';
      fixture.detectChanges();

      expect(filas()).toHaveLength(1);
      expect(tarjetas(el)).toEqual(ESPERADAS);
    });

    it('updates after an action reloads the list', () => {
      const listar = vi.fn(() => of(KPI.map((u) => ({ ...u }))));
      const { fixture, component, el, perfil } = setup({ listar });
      listar.mockImplementation(() => of(KPI.map((u) => ({ ...u, dobleFactor: u.sisuId === 6 ? true : u.dobleFactor }))));

      component.cambiarDobleFactor(KPI[5]);
      fixture.detectChanges();

      expect(perfil.activarDobleFactor).toHaveBeenCalledWith(6);
      expect(tarjetas(el)[3]).toEqual({ label: 'Doble factor exigido', value: '4', foot: 'Enrolados: 2 · No exigido: 1 · Sin dato: 1' });
    });

    it('shows no counts until the list has loaded, nor when it could not be loaded', () => {
      const { el } = setup({ listar: vi.fn(() => throwError(() => ({ status: 500 }))) });

      expect(tarjetas(el).map((t) => t.value)).toEqual(['—', '—', '—', '—']);
      expect(tarjetas(el).every((t) => t.foot === undefined)).toBe(true);
    });
  });
});

// odd/tasks/roles-prevalecen.md L11 follow-up: the app is zoneless (main.ts has no provideZoneChangeDetection). A state
// change made from the confirmation dialog's `accept` (a listener of the dialog's view) or from the API answer re-renders
// this view only when it is announced; otherwise the view stays stale and the dev-mode check throws NG0100.
describe('SuperAdminPerfilComponent confirmed changes in a zoneless app (roles-prevalecen L11)', () => {
  it('grants the profile: disables the actions, shows the answer while reloading, then the reloaded list', async () => {
    const otorgar$ = new Subject<{ message: string }>();
    const listarDespues$ = new Subject<UsuarioPerfil[]>();
    const perfil = {
      listar: vi.fn((): Observable<UsuarioPerfil[]> => of(USUARIOS.map((u) => ({ ...u })))),
      otorgar: vi.fn(() => otorgar$)
    };
    const confirmation = { confirm: vi.fn() };
    TestBed.configureTestingModule({
      imports: [SuperAdminPerfilComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: SuperAdminPerfilService, useValue: perfil },
        { provide: ConfirmationService, useValue: confirmation },
        { provide: AuthService, useValue: { sisuIdSesion: vi.fn(() => 999), quitarSuperAdminDeSesion: vi.fn() } },
        { provide: NotificationService, useValue: { success: vi.fn() } },
        { provide: Router, useValue: { navigate: vi.fn(() => Promise.resolve(true)) } },
        { provide: PoliticaClaveService, useValue: { obtenerVigente: vi.fn(() => of(POLITICA)) } },
        provideNoopAnimations()
      ]
    });
    const appRef = TestBed.inject(ApplicationRef);
    const fixture = TestBed.createComponent(SuperAdminPerfilComponent);
    fixture.autoDetectChanges();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const otorgarAda = () => el.querySelectorAll('.person')[1].querySelector('.accion-otorgar button') as HTMLButtonElement;
    const textos = (sel: string) => Array.from(el.querySelectorAll(sel)).map((n) => (n.textContent ?? '').trim());

    otorgarAda().click();
    await fixture.whenStable();
    expect(perfil.otorgar).not.toHaveBeenCalled();
    // The dialog's accept button: its click is a listener of the dialog's view, which schedules the tick.
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    appRef.tick();
    expect(perfil.otorgar).toHaveBeenCalledWith(44);
    expect(otorgarAda().disabled).toBe(true);

    perfil.listar.mockImplementation(() => listarDespues$);
    otorgar$.next({ message: 'Perfil de superadministrador otorgado' });
    otorgar$.complete();
    appRef.tick();
    await fixture.whenStable();
    expect(textos('.success-message')).toEqual(['Perfil de superadministrador otorgado']);

    expect(textos('.kpi-cards article:nth-child(3) .kpi-value')).toEqual(['1']);

    listarDespues$.next(USUARIOS.map((u) => ({ ...u, superAdmin: u.superAdmin || u.sisuId === 44 })));
    listarDespues$.complete();
    await fixture.whenStable();
    expect(grupos(el).map((g) => g.personas)).toEqual([['Sara Admin', 'Ada Lovelace'], ['Luis Arango']]);
    // KPI cards follow the reloaded list without a manual detectChanges.
    expect(textos('.kpi-cards article:nth-child(3) .kpi-value')).toEqual(['2']);
  });
});
