import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES } from '../interceptors/http-context.tokens';
import { SuperAdminPerfilService } from './superadmin-perfil.service';

// F6 Superadministradores screen client (docs/requerimientos-seguridad-accesos.md §8; odd/tasks/seguridad.md S1, S4, S6).
// Contract: SuperAdminController.cs (api/v1/auth/superadmin/*). T8b (L57): password reset and deactivation/reactivation
// of superadmin accounts; their 400/404/409 answers are expected states shown by the screen with the server message.

const URL = `${environment.apiBaseUrl}/api/v1/auth/superadmin`;

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { service: TestBed.inject(SuperAdminPerfilService), http: TestBed.inject(HttpTestingController) };
}

describe('SuperAdminPerfilService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('keeps the list, grant and revoke calls', () => {
    const { service, http } = setup();
    service.listar().subscribe();
    service.otorgar(44).subscribe();
    service.retirar(44).subscribe();

    expect(http.expectOne(`${URL}/usuarios`).request.method).toBe('GET');
    const otorgar = http.expectOne(`${URL}/otorgar`);
    const retirar = http.expectOne(`${URL}/retirar`);
    expect([otorgar.request.method, otorgar.request.body]).toEqual(['POST', { sisuId: 44 }]);
    expect([retirar.request.method, retirar.request.body]).toEqual(['POST', { sisuId: 44 }]);
  });

  it('resets the password of a superadmin account with the new password, treating 400/404 as screen messages', () => {
    const { service, http } = setup();
    let message = '';
    service.restablecerClave(304, 'nueva-Clave1#').subscribe((r) => (message = r.message));

    const req = http.expectOne(`${URL}/restablecerClave`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ sisuId: 304, password: 'nueva-Clave1#' });
    expect(req.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404]);
    req.flush({ message: 'Contraseña restablecida' });
    expect(message).toBe('Contraseña restablecida');
  });

  // odd/tasks/doble-factor.md T5 (S7): second-factor reset of another superadmin account.
  it('resets the second factor of a superadmin account, treating 400/404/409 as screen messages', () => {
    const { service, http } = setup();
    let message = '';
    service.restablecerSegundoFactor(304).subscribe((r) => (message = r.message));

    const req = http.expectOne(`${URL}/restablecerSegundoFactor`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ sisuId: 304 });
    expect(req.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    req.flush({ message: 'Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.' });
    expect(message).toBe('Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.');
  });

  // odd/tasks/doble-factor-por-usuario.md T4b (S4, S5; T3 contract L10): turn a user's second factor on or off.
  it('turns the second factor of a user on and off, treating 400/404/409 as screen messages', () => {
    const { service, http } = setup();
    const mensajes: string[] = [];
    service.activarDobleFactor(44).subscribe((r) => mensajes.push(r.message));
    service.desactivarDobleFactor(45).subscribe((r) => mensajes.push(r.message));

    const activar = http.expectOne(`${URL}/activarDobleFactor`);
    const desactivar = http.expectOne(`${URL}/desactivarDobleFactor`);
    expect([activar.request.method, activar.request.body]).toEqual(['POST', { sisuId: 44 }]);
    expect([desactivar.request.method, desactivar.request.body]).toEqual(['POST', { sisuId: 45 }]);
    expect(activar.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    expect(desactivar.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    activar.flush({ message: 'Doble factor activado' });
    desactivar.flush({ message: 'Doble factor desactivado' });
    expect(mensajes).toEqual(['Doble factor activado', 'Doble factor desactivado']);
  });

  it('deactivates and reactivates a superadmin account, treating 400/404/409 as screen messages', () => {
    const { service, http } = setup();
    service.desactivar(304).subscribe();
    service.reactivar(305).subscribe();

    const desactivar = http.expectOne(`${URL}/desactivar`);
    const reactivar = http.expectOne(`${URL}/reactivar`);
    expect([desactivar.request.method, desactivar.request.body]).toEqual(['POST', { sisuId: 304 }]);
    expect([reactivar.request.method, reactivar.request.body]).toEqual(['POST', { sisuId: 305 }]);
    expect(desactivar.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    expect(reactivar.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
  });

  // odd/tasks/politica-clave-parametrizable.md T2 (S5): unlock of another superadmin account (own/normal account 400, unknown 404).
  it('unlocks a superadmin account locked by failed passwords, treating 400/404/409 as screen messages', () => {
    const { service, http } = setup();
    let message = '';
    service.desbloquear(304).subscribe((r) => (message = r.message));

    const req = http.expectOne(`${URL}/desbloquear`);
    expect([req.request.method, req.request.body]).toEqual(['POST', { sisuId: 304 }]);
    expect(req.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    req.flush({ message: 'Superadministrador desbloqueado: ya puede ingresar con su contraseña.' });
    expect(message).toBe('Superadministrador desbloqueado: ya puede ingresar con su contraseña.');
  });
});
