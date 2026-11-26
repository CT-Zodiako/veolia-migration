import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { Router } from '@angular/router';
import { AuthService } from '../../services/auth.service';
import { NotificationService } from '../../services/notification.service';
import { SuperAdminPerfilComponent } from './superadmin-perfil.component';
import { SuperAdminPerfilService, UsuarioPerfil } from '../../services/superadmin-perfil.service';

// F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6;
// odd/tasks/seguridad.md S1, S4): users with their flag, grant/revoke after a confirmation; the server
// decides the last-superadmin rule (409 with a clear message) and audits every change.

const USUARIOS: UsuarioPerfil[] = [
  { sisuId: 303, nombre: 'Sara', apellido: 'Admin', correo: 'superadmin@veolia.com', activo: true, superAdmin: true },
  { sisuId: 44, nombre: 'Ada', apellido: 'Lovelace', correo: 'ada@veolia.com', activo: true, superAdmin: false },
  { sisuId: 45, nombre: 'Luis', apellido: 'Arango', correo: 'luis@veolia.com', activo: false, superAdmin: false }
];

function setup(servicio: Partial<Record<keyof SuperAdminPerfilService, unknown>> = {}) {
  const perfil = {
    listar: vi.fn(() => of(USUARIOS.map((u) => ({ ...u })))),
    otorgar: vi.fn(() => of({ message: 'Perfil de superadministrador otorgado' })),
    retirar: vi.fn(() => of({ message: 'Perfil de superadministrador retirado' })),
    ...servicio
  };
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
      { provide: Router, useValue: router }
    ]
  });
  const fixture = TestBed.createComponent(SuperAdminPerfilComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const filas = () => Array.from(el.querySelectorAll('tbody tr')).map((n) => n.textContent?.replace(/\s+/g, ' ').trim() ?? '');
  return { fixture, component: fixture.componentInstance, perfil, confirmation, el, filas, auth, notificaciones, router };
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
});
