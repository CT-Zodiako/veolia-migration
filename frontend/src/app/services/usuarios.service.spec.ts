import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES, KEEP_ERROR_BODY } from '../interceptors/http-context.tokens';
import { UsuariosService, etiquetaSegundoFactor, fechaCorta } from './usuarios.service';

// odd/tasks/doble-factor.md T5/T6 (S7): second factor of the users in Usuarios.
// Contract: UsuariosSegundoFactorController.cs (GET getSegundoFactorUsuarios, POST restablecerSegundoFactor { id }).

const URL = `${environment.apiBaseUrl}/api/v1/auth`;

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { service: TestBed.inject(UsuariosService), http: TestBed.inject(HttpTestingController) };
}

describe('UsuariosService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('reads the second-factor state of every enrolled user, keeping the error body', () => {
    const { service, http } = setup();
    let filas: unknown;
    service.estadosSegundoFactor().subscribe((r) => (filas = r));

    const req = http.expectOne(`${URL}/getSegundoFactorUsuarios`);
    expect(req.request.method).toBe('GET');
    expect(req.request.context.get(KEEP_ERROR_BODY)).toBe(true);
    req.flush([{ sisuId: 7, estado: 'ACTIVO', activoDesde: '2026-11-20T14:05:00' }]);
    expect(filas).toEqual([{ sisuId: 7, estado: 'ACTIVO', activoDesde: '2026-11-20T14:05:00' }]);
  });

  it('resets the second factor of a user, treating 400/404/409 as screen messages', () => {
    const { service, http } = setup();
    let message = '';
    service.restablecerSegundoFactor(44).subscribe((r) => (message = r.message));

    const req = http.expectOne(`${URL}/restablecerSegundoFactor`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ id: 44 });
    expect(req.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    expect(req.request.context.get(KEEP_ERROR_BODY)).toBe(true);
    req.flush({ message: 'Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.' });
    expect(message).toBe('Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.');
  });

  // odd/tasks/politica-clave-parametrizable.md T2 (S5): UsuariosDesbloqueoController.cs (POST desbloquearUsuario { id }).
  // T2b (L7): 403 (superadmin account, L17) and 409 (F9-T2 not applied) are screen messages too, like the doc comment says.
  it('unlocks a user locked by failed passwords, treating 400/403/404/409 as screen messages', () => {
    const { service, http } = setup();
    let message = '';
    service.desbloquear(44).subscribe((r) => (message = r.message));

    const req = http.expectOne(`${URL}/desbloquearUsuario`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ id: 44 });
    expect(req.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 403, 404, 409]);
    expect(req.request.context.get(KEEP_ERROR_BODY)).toBe(true);
    req.flush({ message: 'Usuario desbloqueado: ya puede ingresar con su contraseña.' });
    expect(message).toBe('Usuario desbloqueado: ya puede ingresar con su contraseña.');
  });
});

describe('etiquetaSegundoFactor', () => {
  it('labels the column as "Activo desde dd/mm/aaaa", "Pendiente" or "Sin activar", reading the date as written', () => {
    expect(etiquetaSegundoFactor('ACTIVO', '2026-11-20T23:59:00')).toEqual({ texto: 'Activo desde 20/11/2026', clase: 'activo' });
    expect(etiquetaSegundoFactor('ACTIVO', null)).toEqual({ texto: 'Activo', clase: 'activo' });
    expect(etiquetaSegundoFactor('PENDIENTE', null)).toEqual({ texto: 'Pendiente', clase: 'pendiente' });
    expect(etiquetaSegundoFactor('SIN_ENROLAR')).toEqual({ texto: 'Sin activar', clase: 'sin-activar' });
    expect(fechaCorta('no es fecha')).toBeNull();
  });
});
