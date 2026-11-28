import { HttpErrorResponse, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Observable } from 'rxjs';
import { Router, provideRouter } from '@angular/router';
import { environment } from '../../environments/environment';
import { httpErrorInterceptor } from '../interceptors/http-error.interceptor';
import { NotificationService } from './notification.service';
import { SegundoFactorService } from './segundo-factor.service';

// odd/tasks/doble-factor.md T6 (S3, S5, S7) over the T4 contract (L14): every step route sends the pending token
// in x-segundo-factor-token; step errors reach the login screen with their body (codigo, intentosRestantes,
// segundosRestantes) and never end a session nor toast — the screen shows the server message inline.
describe('SegundoFactorService', () => {
  const base = `${environment.apiBaseUrl}/api/v1/auth/segundoFactor`;

  function setup() {
    localStorage.clear();
    localStorage.setItem('jwtOken', 'sesion-previa');
    const notification = { error: vi.fn(), success: vi.fn(), warn: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([httpErrorInterceptor])),
        provideHttpClientTesting(),
        { provide: NotificationService, useValue: notification }
      ]
    });
    const router = TestBed.inject(Router);
    const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
    return { service: TestBed.inject(SegundoFactorService), backend: TestBed.inject(HttpTestingController), notification, navigate };
  }

  afterEach(() => localStorage.clear());

  it('GET estado with the pending token header', () => {
    const { service, backend } = setup();
    let r: unknown;
    service.estado('paso-1').subscribe(v => (r = v));
    const req = backend.expectOne(`${base}/estado`);
    expect(req.request.method).toBe('GET');
    expect(req.request.headers.get('x-segundo-factor-token')).toBe('paso-1');
    req.flush({ estado: 'ACTIVO', requiereEnrolamiento: false });
    expect(r).toEqual({ estado: 'ACTIVO', requiereEnrolamiento: false });
  });

  it('starts the enrolment and returns the otpauth URI and the manual key', () => {
    const { service, backend } = setup();
    let r: unknown;
    service.iniciarEnrolamiento('paso-1').subscribe(v => (r = v));
    const req = backend.expectOne(`${base}/enrolamiento/iniciar`);
    expect(req.request.method).toBe('POST');
    expect(req.request.headers.get('x-segundo-factor-token')).toBe('paso-1');
    req.flush({ otpauthUri: 'otpauth://totp/Veolia:a@b.co?secret=ABC&issuer=Veolia', claveManual: 'ABC' });
    expect(r).toEqual({ otpauthUri: 'otpauth://totp/Veolia:a@b.co?secret=ABC&issuer=Veolia', claveManual: 'ABC' });
  });

  it.each([
    ['confirmarEnrolamiento', 'enrolamiento/confirmar'],
    ['verificar', 'verificar'],
    ['recuperacion', 'recuperacion']
  ] as const)('%s posts {codigoSecreto} with the pending token header', (metodo, ruta) => {
    const { service, backend } = setup();
    (service[metodo]('paso-1', '123456') as Observable<unknown>).subscribe();
    const req = backend.expectOne(`${base}/${ruta}`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ codigoSecreto: '123456' });
    expect(req.request.headers.get('x-segundo-factor-token')).toBe('paso-1');
    req.flush({ segundoFactorToken: 'prueba', expiraEnSegundos: 300 });
  });

  it.each([
    [400, { status: 400, message: 'El código no es correcto. Le quedan 4 intentos.', codigo: 'CODIGO_INVALIDO', intentosRestantes: 4 }],
    [429, { status: 429, message: 'Demasiados intentos fallidos. Podrá intentar de nuevo en 5 minutos.', codigo: 'BLOQUEADO', segundosRestantes: 300 }],
    [409, { status: 409, message: 'La verificación en dos pasos ya está activa. Ingrese el código de la app.', codigo: 'YA_ACTIVO' }],
    [401, { status: 401, message: 'La verificación venció. Vuelva a ingresar su contraseña.', codigo: 'PASO_VENCIDO' }]
  ])('hands a %i step error with its body to the screen, without toast, logout or navigation', (status, body) => {
    const { service, backend, notification, navigate } = setup();
    let recibido: unknown;
    service.verificar('paso-1', '000000').subscribe({ error: e => (recibido = e) });
    backend.expectOne(`${base}/verificar`).flush(body, { status, statusText: 'x' });

    expect(recibido).toBeInstanceOf(HttpErrorResponse);
    expect((recibido as HttpErrorResponse).error).toEqual(body);
    expect(notification.error).not.toHaveBeenCalled();
    expect(navigate).not.toHaveBeenCalled();
    expect(localStorage.getItem('jwtOken')).toBe('sesion-previa');
  });
});
