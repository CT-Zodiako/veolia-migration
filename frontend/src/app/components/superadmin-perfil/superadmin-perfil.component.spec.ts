import { TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { of, throwError } from 'rxjs';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { Router } from '@angular/router';
import { AuthService } from '../../services/auth.service';
import { NotificationService } from '../../services/notification.service';
import { SuperAdminPerfilComponent } from './superadmin-perfil.component';
import { SuperAdminPerfilService, UsuarioPerfil } from '../../services/superadmin-perfil.service';
import { PoliticaClave, PoliticaClaveService } from '../../services/politica-clave.service';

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

const POLITICA: PoliticaClave = { longitudMinima: 12, exigirNumeros: true, exigirEspecial: true, longitudMinimaPiso: 10, longitudMinimaTecho: 72 };

function setup(servicio: Partial<Record<keyof SuperAdminPerfilService, unknown>> = {}, politicaGet: () => unknown = () => of(POLITICA)) {
  const perfil = {
    listar: vi.fn(() => of(USUARIOS.map((u) => ({ ...u })))),
    otorgar: vi.fn(() => of({ message: 'Perfil de superadministrador otorgado' })),
    retirar: vi.fn(() => of({ message: 'Perfil de superadministrador retirado' })),
    restablecerClave: vi.fn(() => of({ message: 'Contraseña restablecida' })),
    restablecerSegundoFactor: vi.fn(() => of({ message: 'Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.' })),
    desactivar: vi.fn(() => of({ message: 'Superadministrador desactivado' })),
    reactivar: vi.fn(() => of({ message: 'Superadministrador reactivado' })),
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
  const filas = () => Array.from(el.querySelectorAll('tbody tr')).map((n) => n.textContent?.replace(/\s+/g, ' ').trim() ?? '');
  return { fixture, component: fixture.componentInstance, perfil, confirmation, el, filas, auth, notificaciones, router, politica };
}

function setupCuentas(servicio: Partial<Record<keyof SuperAdminPerfilService, unknown>> = {}, politicaGet?: () => unknown) {
  const ctx = setup({ listar: vi.fn(() => of(CUENTAS.map((u) => ({ ...u })))), ...servicio }, politicaGet);
  ctx.auth.sisuIdSesion.mockReturnValue(303);
  ctx.fixture.detectChanges();
  const acciones = () => Array.from(ctx.el.querySelectorAll('tbody tr')).map((tr) => ({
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
    expect(filas()[0]).toContain('Sí');
    expect(filas()[2]).toContain('Inactivo');

    component.correoFilter = 'ADA@';
    fixture.detectChanges();
    expect(filas()).toEqual([expect.stringContaining('Ada Lovelace')]);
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

    expect(el.querySelector('p-table')).toBeNull();
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('Acceso denegado: esta opción es exclusiva del superadministrador');
  });

  // Only active users can receive the profile (the server also refuses it).
  it('offers grant only to active non-superadmins and revoke only to superadmins', () => {
    const { el } = setup();
    const botones = Array.from(el.querySelectorAll('tbody tr')).map((tr) => ({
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
    expect(requisitos).toEqual(['Al menos 12 caracteres', 'Al menos un número', 'Al menos un carácter especial (no letra ni número)']);
    expect(dialogo.textContent).toContain('Fortaleza: Débil');
  });

  it('validates the new password on the client with the server rules before sending', () => {
    const { component, perfil } = setupCuentas();
    component.abrirRestablecer(CUENTAS[1]);

    component.restablecer();
    expect(component.errorClave).toBe('Ingrese y confirme la nueva contraseña');

    component.nuevaClave = 'aaaaaaaaaaa1#';
    component.confirmarClave = 'otra';
    component.restablecer();
    expect(component.errorClave).toBe('La nueva contraseña y su confirmación no coinciden');

    component.nuevaClave = 'aaaaaaa1#';
    component.confirmarClave = 'aaaaaaa1#';
    component.restablecer();
    expect(component.errorClave).toBe('La contraseña no cumple la política de seguridad: debe tener al menos 12 caracteres.');
    expect(perfil.restablecerClave).not.toHaveBeenCalled();
  });

  it('sends the reset, closes the dialog and shows the server message', () => {
    const { component, perfil } = setupCuentas();
    component.abrirRestablecer(CUENTAS[1]);
    component.nuevaClave = 'aaaaaaaaaa1#';
    component.confirmarClave = 'aaaaaaaaaa1#';

    component.restablecer();

    expect(perfil.restablecerClave).toHaveBeenCalledWith(304, 'aaaaaaaaaa1#');
    expect(component.dialogoClave).toBe(false);
    expect(component.nuevaClave).toBe('');
    expect(component.confirmarClave).toBe('');
    expect(component.exito).toBe('Contraseña restablecida');
  });

  // The server is the authority: its 400 (policy or target) is shown inside the dialog, which stays open.
  it('shows the server 400 message inside the dialog and keeps it open', () => {
    const mensaje = 'La contraseña no cumple la política de seguridad: debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número).';
    const { component } = setupCuentas({ restablecerClave: vi.fn(() => throwError(() => ({ status: 400, error: { message: mensaje } }))) });
    component.abrirRestablecer(CUENTAS[1]);
    component.nuevaClave = 'aaaaaaaaaa1#';
    component.confirmarClave = 'aaaaaaaaaa1#';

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
    component.nuevaClave = 'aaaaaaaaaa1#';
    component.confirmarClave = 'aaaaaaaaaa1#';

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

  it('does not deactivate when the confirmation is rejected', () => {
    const { component, perfil, confirmation } = setupCuentas();
    confirmation.confirm.mockImplementation(() => undefined);

    component.desactivar(CUENTAS[1]);
    component.reactivar(CUENTAS[2]);

    expect(perfil.desactivar).not.toHaveBeenCalled();
    expect(perfil.reactivar).not.toHaveBeenCalled();
  });

  // ---------- odd/tasks/doble-factor.md T5/T6 (S7, S8 artboard 03 section d): "Restablecer doble factor" ----------

  // 303 (own, active), 304 (active), 305 (pending), 306 (superadmin without second factor), 44 (normal account).
  const CON_FACTOR: UsuarioPerfil[] = [
    { ...CUENTAS[0], segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-18T10:00:00' },
    { ...CUENTAS[1], segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-20T23:30:00' },
    { ...CUENTAS[2], segundoFactor: 'PENDIENTE', segundoFactorActivoDesde: null },
    { sisuId: 306, nombre: 'Uma', apellido: 'Admin', correo: 'uma@veolia.com', activo: true, superAdmin: true, segundoFactor: 'SIN_ENROLAR', segundoFactorActivoDesde: null },
    { ...CUENTAS[3], segundoFactor: 'ACTIVO', segundoFactorActivoDesde: '2026-11-19T09:00:00' }
  ];

  function setupSegundoFactor(servicio: Partial<Record<keyof SuperAdminPerfilService, unknown>> = {}) {
    const ctx = setupCuentas({ listar: vi.fn(() => of(CON_FACTOR.map((u) => ({ ...u })))), ...servicio });
    const filas = () => Array.from(ctx.el.querySelectorAll('tbody tr')) as HTMLTableRowElement[];
    const celdas = () => filas().map((tr) => tr.querySelector('.segundo-factor-cell')?.textContent?.replace(/\s+/g, ' ').trim());
    const botones = () => filas().map((tr) => tr.querySelector('.accion-segundo-factor button') as HTMLButtonElement | null);
    return { ...ctx, celdas, botones };
  }

  it('shows the "Doble factor" column for superadmin accounts; normal accounts are managed in Usuarios', () => {
    const { el, celdas } = setupSegundoFactor();

    const headers = Array.from(el.querySelectorAll('thead tr:first-child th')).map((th) => th.textContent?.trim());
    expect(headers).toEqual(['Nombre', 'Correo', 'Estado', 'Superadministrador', 'Doble factor', 'Acciones']);
    expect(celdas()).toEqual(['Activo desde 18/11/2026', 'Activo desde 20/11/2026', 'Pendiente', 'Sin activar', 'Se gestiona en Usuarios']);
  });

  it('offers the reset on the other superadmin accounts with an active or pending second factor only', () => {
    const { component, botones } = setupSegundoFactor();
    const [propia, activa, pendiente, sinFactor, normal] = botones();

    expect([propia?.disabled, activa?.disabled, pendiente?.disabled, sinFactor?.disabled]).toEqual([true, false, false, true]);
    expect(normal).toBeNull();
    expect(component.motivoSinRestablecer(CON_FACTOR[0])).toBe('No puede restablecer su propio doble factor: pídaselo a otro superadministrador.');
    expect(component.motivoSinRestablecer(CON_FACTOR[3])).toBe('Sin doble factor activo ni pendiente: se le pedirá activarlo en su próximo ingreso.');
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
});
