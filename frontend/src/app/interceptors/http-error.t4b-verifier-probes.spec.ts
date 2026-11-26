import { HttpClient, HttpErrorResponse, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { httpErrorInterceptor } from './http-error.interceptor';
import { NotificationService } from '../services/notification.service';

// odd/tasks/seguridad.md T4b verifier probes: only 401 or the exact middleware 403 ends the session.
describe('httpErrorInterceptor T4b verifier probes', () => {
  function run(url: string, status: number, body: unknown) {
    localStorage.setItem('jwtOken', 'tok');
    const notification = { error: vi.fn(), success: vi.fn(), warn: vi.fn() };
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(withInterceptors([httpErrorInterceptor])), provideHttpClientTesting(),
        { provide: NotificationService, useValue: notification }]
    });
    const http = TestBed.inject(HttpClient);
    const backend = TestBed.inject(HttpTestingController);
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    let received: unknown;
    http.post(url, {}).subscribe({ error: (e) => (received = e) });
    backend.expectOne(url).flush(body as object, { status, statusText: 'x' });
    return { notification, navigate, received, sesion: localStorage.getItem('jwtOken') };
  }

  afterEach(() => { localStorage.removeItem('jwtOken'); localStorage.removeItem('usuario'); });

  it('near-miss middleware text (trailing space) does not log out', () => {
    const r = run('/api/v1/auth/getAllUsers', 403, { message: 'No existe token de verificacion ' });
    expect([r.sesion, r.navigate.mock.calls.length]).toEqual(['tok', 0]);
  });

  it('403 without body / string body does not log out and reaches the caller as HttpErrorResponse', () => {
    const r = run('/api/v1/sui853/x', 403, 'Forbidden');
    expect(r.sesion).toBe('tok');
    expect(r.received).toBeInstanceOf(HttpErrorResponse);
  });

  it('sui853 WRONG_SYSTEM 403 keeps the session', () => {
    const r = run('/api/v1/sui853/cargas', 403, { status: 403, data: { ok: false, code: 'WRONG_SYSTEM' } });
    expect(r.sesion).toBe('tok');
  });

  it('/auth/login 403 with middleware text still does not log out (unchanged exclusion)', () => {
    const r = run('/api/v1/auth/login', 403, { message: 'No existe token de verificacion' });
    expect([r.sesion, r.navigate.mock.calls.length]).toEqual(['tok', 0]);
  });

  it('401 on getSistemasByCorreo unchanged (no logout, Error with message)', () => {
    const r = run('/api/v1/auth/getSistemasByCorreo', 401, { message: 'Correo inválido' });
    expect(r.sesion).toBe('tok');
    expect(r.received).toBeInstanceOf(Error);
    expect(r.received).not.toBeInstanceOf(HttpErrorResponse);
  });

  it.each([400, 404, 409, 500])('status %s unchanged: toast + plain Error', (status) => {
    const r = run('/api/v1/auth/updateUsuario', status, { message: 'm' });
    expect(r.sesion).toBe('tok');
    expect(r.notification.error).toHaveBeenCalledWith('m');
    expect(r.received).not.toBeInstanceOf(HttpErrorResponse);
    expect((r.received as Error).message).toBe('m');
  });

  // Updated after the T4b follow-up: the toast shows the server text carried in `msg`, not the generic 403 text.
  it('setChangePass wrong current password (403 {msg}) keeps the session; toast shows the server text', () => {
    const r = run('/api/v1/auth/setChangePass', 403, { status: 403, response: 'Contraseña actual inválida', msg: 'Contraseña actual inválida' });
    expect(r.sesion).toBe('tok');
    expect(r.notification.error).toHaveBeenCalledWith('Contraseña actual inválida');
  });
});
