import { HttpInterceptorFn, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { environment } from '../../environments/environment';
import { AuthService } from './auth.service';
import { NotificationService } from './notification.service';
import { PresenciaService } from './presencia.service';

// Verifier probes, odd/tasks/conectados.md T3 (S7): the heartbeat never goes through the app interceptors, sends
// the token only to the presence URL, and nothing keeps running after logout (timers, listeners, pending request).
const PRESENCIA = `${environment.apiBaseUrl}/api/v1/auth/presencia`;
let visibilidad: DocumentVisibilityState = 'visible';

function setup() {
  localStorage.clear();
  localStorage.setItem('jwtOken', 'tok-secreto');
  const vistos: string[] = [];
  const espia: HttpInterceptorFn = (req, next) => {
    vistos.push(req.url);
    return next(req);
  };
  const router = { url: '/panel', navigate: vi.fn(() => Promise.resolve(true)) };
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(withInterceptors([espia])),
      provideHttpClientTesting(),
      { provide: Router, useValue: router },
      { provide: NotificationService, useValue: { error: vi.fn(), success: vi.fn(), info: vi.fn(), warn: vi.fn() } }
    ]
  });
  return {
    service: TestBed.inject(PresenciaService),
    http: TestBed.inject(HttpTestingController),
    auth: TestBed.inject(AuthService),
    vistos
  };
}

describe('PresenciaService verifier probes (conectados T3, S7)', () => {
  beforeEach(() => {
    visibilidad = 'visible';
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => visibilidad });
    vi.useFakeTimers();
  });

  afterEach(() => {
    TestBed.inject(PresenciaService).detener();
    TestBed.inject(HttpTestingController).verify();
    vi.useRealTimers();
    delete (document as unknown as Record<string, unknown>)['visibilityState'];
    localStorage.clear();
  });

  it('sends the token only to the presence URL and never through an app interceptor', () => {
    const { service, http, vistos } = setup();
    service.iniciar();
    const req = http.expectOne(() => true);
    expect(req.request.url).toBe(PRESENCIA);
    expect(req.request.headers.get('x-access-token')).toBe('tok-secreto');
    expect(req.request.withCredentials).toBe(false);
    req.flush(null, { status: 204, statusText: 'No Content' });
    expect(vistos).toEqual([]);
  });

  it('logout cancels a pending heartbeat and nothing fires afterwards (timer, visibility, interaction)', () => {
    const { service, http, auth } = setup();
    service.iniciar();
    const pendiente = http.expectOne(PRESENCIA);

    auth.logout('tok-secreto').subscribe();
    expect(pendiente.cancelled).toBe(true);
    http.expectOne((r) => r.url.endsWith('/logout')).flush({});

    document.dispatchEvent(new Event('pointerdown'));
    visibilidad = 'hidden';
    document.dispatchEvent(new Event('visibilitychange'));
    vi.advanceTimersByTime(30_000);
    visibilidad = 'visible';
    document.dispatchEvent(new Event('visibilitychange'));
    vi.advanceTimersByTime(600_000);
    http.expectNone(PRESENCIA);
  });

  it('a 401 heartbeat stops it without touching the session; a new token after re-login restarts it', () => {
    const { service, http } = setup();
    service.iniciar();
    http.expectOne(PRESENCIA).flush({ message: 'No Autorizado!' }, { status: 401, statusText: 'Unauthorized' });
    expect(localStorage.getItem('jwtOken')).toBe('tok-secreto');
    vi.advanceTimersByTime(300_000);
    http.expectNone(PRESENCIA);

    service.detener();
    localStorage.setItem('jwtOken', 'tok-nuevo');
    service.iniciar();
    const req = http.expectOne(PRESENCIA);
    expect(req.request.headers.get('x-access-token')).toBe('tok-nuevo');
    req.flush(null, { status: 204, statusText: 'No Content' });
  });

  it('after switchSistema the next tick carries the new token (read per tick, not cached)', () => {
    const { service, http } = setup();
    service.iniciar();
    http.expectOne(PRESENCIA).flush(null, { status: 204, statusText: 'No Content' });
    localStorage.setItem('jwtOken', 'tok-sistema-2');
    vi.advanceTimersByTime(60_000);
    const req = http.expectOne(PRESENCIA);
    expect(req.request.headers.get('x-access-token')).toBe('tok-sistema-2');
    req.flush(null, { status: 204, statusText: 'No Content' });
  });
});
