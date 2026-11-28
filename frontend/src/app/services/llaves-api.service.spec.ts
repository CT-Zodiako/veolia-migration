import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES } from '../interceptors/http-context.tokens';
import { LlavesApiService } from './llaves-api.service';

// odd/tasks/apikeys.md T4 (S9): superadmin-only contract of the API keys of APItarifasOCI. The token
// (x-access-token) is added by authTokenInterceptor; the server answers 403 to anyone else.

const URL = `${environment.apiBaseUrl}/api/v1/auth/apikeys`;

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { service: TestBed.inject(LlavesApiService), http: TestBed.inject(HttpTestingController) };
}

describe('LlavesApiService (S9)', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('lists every key with GET api/v1/auth/apikeys', () => {
    const { service, http } = setup();
    let total = -1;

    service.listar().subscribe((llaves) => (total = llaves.length));

    const req = http.expectOne(URL);
    expect(req.request.method).toBe('GET');
    req.flush([{ id: 1, cliente: 'Portal', estado: 'ACTIVA' }]);
    expect(total).toBe(1);
  });

  it('issues a key with POST {cliente, descripcion, vence} and returns the key once', () => {
    const { service, http } = setup();
    let llave = '';

    service.emitir({ cliente: 'Portal web', descripcion: null, vence: '2027-11-27' }).subscribe((r) => (llave = r.llave));

    const req = http.expectOne(URL);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ cliente: 'Portal web', descripcion: null, vence: '2027-11-27' });
    // The issue form shows the 400 message (e.g. a past date) itself, without the global toast.
    expect(req.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400]);
    // L11: the API answers 201 Created with the key.
    req.flush({ id: 9, llave: 'ato_x', prefijo: 'ato_xxxxxxxx', cliente: 'Portal web', vence: '2027-11-27' }, { status: 201, statusText: 'Created' });
    expect(llave).toBe('ato_x');
  });

  it('revokes a key with POST api/v1/auth/apikeys/{id}/revocar {motivo}', () => {
    const { service, http } = setup();
    let hecho = false;

    service.revocar(7, 'Terminó el contrato').subscribe(() => (hecho = true));

    const req = http.expectOne(`${URL}/7/revocar`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ motivo: 'Terminó el contrato' });
    expect(req.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    // L11: the API answers 200 {message}.
    req.flush({ message: 'Llave de API revocada' });
    expect(hecho).toBe(true);
  });

  it('sends motivo null when no reason was given', () => {
    const { service, http } = setup();

    service.revocar(3, null).subscribe();

    const req = http.expectOne(`${URL}/3/revocar`);
    expect(req.request.body).toEqual({ motivo: null });
    req.flush(null);
  });
});
