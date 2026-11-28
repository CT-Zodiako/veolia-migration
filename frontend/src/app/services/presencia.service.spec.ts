import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, TestRequest } from '@angular/common/http/testing';
import { NgZone } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { environment } from '../../environments/environment';
import { authTokenInterceptor } from '../interceptors/auth-token.interceptor';
import { httpErrorInterceptor } from '../interceptors/http-error.interceptor';
import { AuthService } from './auth.service';
import { NotificationService } from './notification.service';
import { PresenciaService } from './presencia.service';

// odd/tasks/conectados.md T3 (S7): the open page sends POST api/v1/auth/presencia {activo} every 60 s while a
// session is open (not on /login), immediately when the tab becomes visible again (at most once per 20 s), and
// stops on logout. activo = the user interacted with a visible page since the previous heartbeat. Heartbeat
// errors are silent: no toast, no logout, no retry; 401/403 stop it until the next session.
// The real interceptors are registered to prove the heartbeat bypasses them (parent decision B).

const PRESENCIA = `${environment.apiBaseUrl}/api/v1/auth/presencia`;
const LOGOUT = `${environment.apiBaseUrl}/api/v1/auth/logout`;
const ACTIVIDAD = ['pointerdown', 'keydown', 'wheel', 'scroll', 'touchstart'];

let visibilidad: DocumentVisibilityState = 'visible';

function setup(opts: { url?: string; token?: string | null } = {}) {
  localStorage.clear();
  if (opts.token !== null) {
    localStorage.setItem('jwtOken', opts.token ?? 'tok');
  }
  const router = { url: opts.url ?? '/', navigate: vi.fn(() => Promise.resolve(true)) };
  const notifications = { error: vi.fn(), success: vi.fn(), info: vi.fn(), warn: vi.fn() };
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(withInterceptors([authTokenInterceptor, httpErrorInterceptor])),
      provideHttpClientTesting(),
      { provide: Router, useValue: router },
      { provide: NotificationService, useValue: notifications }
    ]
  });
  const service = TestBed.inject(PresenciaService);
  const http = TestBed.inject(HttpTestingController);
  const auth = TestBed.inject(AuthService);
  // The test environment schedules timers of its own; count only the live intervals (the heartbeat timer).
  const vivos = new Set<unknown>();
  const crear = globalThis.setInterval;
  const borrar = globalThis.clearInterval;
  vi.spyOn(globalThis, 'setInterval').mockImplementation(((...args: Parameters<typeof setInterval>) => {
    const id = crear(...args);
    vivos.add(id);
    return id;
  }) as typeof setInterval);
  vi.spyOn(globalThis, 'clearInterval').mockImplementation((id?: Parameters<typeof clearInterval>[0]) => {
    vivos.delete(id);
    borrar(id);
  });
  const timers = () => vivos.size;
  return { service, http, auth, router, notifications, timers };
}

function latido(http: HttpTestingController): TestRequest {
  return http.expectOne((r) => r.url === PRESENCIA);
}

function sinLatido(http: HttpTestingController): void {
  http.expectNone((r) => r.url === PRESENCIA);
}

function ok(req: TestRequest): void {
  req.flush(null, { status: 204, statusText: 'No Content' });
}

function cambiarVisibilidad(estado: DocumentVisibilityState): void {
  visibilidad = estado;
  document.dispatchEvent(new Event('visibilitychange'));
}

describe('PresenciaService (heartbeat, odd/tasks/conectados.md T3 S7)', () => {
  beforeEach(() => {
    visibilidad = 'visible';
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => visibilidad });
    vi.useFakeTimers();
  });

  afterEach(() => {
    TestBed.inject(PresenciaService).detener();
    TestBed.inject(HttpTestingController).verify();
    vi.restoreAllMocks();
    vi.useRealTimers();
    delete (document as unknown as Record<string, unknown>)['visibilityState'];
    localStorage.clear();
  });

  it('sends a heartbeat when the session starts and then every 60 s, with the session token in x-access-token', () => {
    const { service, http } = setup({ token: 'tok-ana' });
    service.iniciar();

    const primero = latido(http);
    expect(primero.request.method).toBe('POST');
    expect(primero.request.headers.get('x-access-token')).toBe('tok-ana');
    expect(primero.request.body).toEqual({ activo: true });
    ok(primero);

    vi.advanceTimersByTime(59_999);
    sinLatido(http);
    vi.advanceTimersByTime(1);
    const segundo = latido(http);
    expect(segundo.request.headers.get('x-access-token')).toBe('tok-ana');
    expect(segundo.request.body).toEqual({ activo: false });
    ok(segundo);

    vi.advanceTimersByTime(60_000);
    ok(latido(http));
  });

  it.each(ACTIVIDAD)('marks activo after a %s on a visible page and resets it after each heartbeat', (evento) => {
    const { service, http } = setup();
    service.iniciar();
    ok(latido(http));

    document.dispatchEvent(new Event(evento));
    vi.advanceTimersByTime(60_000);
    const conUso = latido(http);
    expect(conUso.request.body).toEqual({ activo: true });
    ok(conUso);

    vi.advanceTimersByTime(60_000);
    const sinUso = latido(http);
    expect(sinUso.request.body).toEqual({ activo: false });
    ok(sinUso);
  });

  it('does not count interaction while the page is hidden', () => {
    const { service, http } = setup();
    service.iniciar();
    ok(latido(http));

    visibilidad = 'hidden';
    document.dispatchEvent(new Event('pointerdown'));
    document.dispatchEvent(new Event('keydown'));
    vi.advanceTimersByTime(60_000);
    const req = latido(http);
    expect(req.request.body).toEqual({ activo: false });
    ok(req);
  });

  it('registers passive interaction listeners and removes every listener and timer on stop', () => {
    const add = vi.spyOn(document, 'addEventListener');
    const remove = vi.spyOn(document, 'removeEventListener');
    const { service, http, timers } = setup();
    service.iniciar();
    ok(latido(http));

    for (const evento of ACTIVIDAD) {
      const llamada = add.mock.calls.find(([tipo]) => tipo === evento);
      expect(llamada, evento).toBeDefined();
      expect((llamada![2] as AddEventListenerOptions).passive, evento).toBe(true);
    }
    expect(timers()).toBe(1);

    service.detener();
    for (const tipo of [...ACTIVIDAD, 'visibilitychange']) {
      const agregado = add.mock.calls.find(([t]) => t === tipo)!;
      const quitado = remove.mock.calls.find(([t]) => t === tipo);
      expect(quitado, tipo).toBeDefined();
      expect(quitado![1]).toBe(agregado[1]);
    }
    expect(timers()).toBe(0);

    document.dispatchEvent(new Event('pointerdown'));
    cambiarVisibilidad('hidden');
    cambiarVisibilidad('visible');
    vi.advanceTimersByTime(180_000);
    sinLatido(http);
    add.mockRestore();
    remove.mockRestore();
  });

  it('sends immediately when the tab becomes visible again, at most once per 20 s', () => {
    const { service, http } = setup();
    service.iniciar();
    ok(latido(http));

    vi.advanceTimersByTime(19_999);
    cambiarVisibilidad('hidden');
    cambiarVisibilidad('visible');
    sinLatido(http);

    vi.advanceTimersByTime(1);
    cambiarVisibilidad('hidden');
    sinLatido(http);
    cambiarVisibilidad('visible');
    ok(latido(http));

    vi.advanceTimersByTime(5_000);
    cambiarVisibilidad('hidden');
    cambiarVisibilidad('visible');
    sinLatido(http);
  });

  it('carries the interaction flag on the visibility heartbeat and resets it', () => {
    const { service, http } = setup();
    service.iniciar();
    ok(latido(http));

    document.dispatchEvent(new Event('keydown'));
    vi.advanceTimersByTime(30_000);
    cambiarVisibilidad('hidden');
    cambiarVisibilidad('visible');
    const visible = latido(http);
    expect(visible.request.body).toEqual({ activo: true });
    ok(visible);

    vi.advanceTimersByTime(30_000);
    const siguiente = latido(http);
    expect(siguiente.request.body).toEqual({ activo: false });
    ok(siguiente);
  });

  it('never runs on /login', () => {
    const { service, http, timers } = setup({ url: '/login' });
    service.iniciar();
    sinLatido(http);
    expect(timers()).toBe(0);
    vi.advanceTimersByTime(180_000);
    cambiarVisibilidad('hidden');
    cambiarVisibilidad('visible');
    sinLatido(http);
  });

  it('never runs without a token', () => {
    const { service, http, timers } = setup({ token: null });
    service.iniciar();
    sinLatido(http);
    expect(timers()).toBe(0);
    vi.advanceTimersByTime(180_000);
    sinLatido(http);
  });

  it('stops when the session ends while running (token removed or route back to /login)', () => {
    const { service, http, router, timers } = setup();
    service.iniciar();
    ok(latido(http));

    localStorage.removeItem('jwtOken');
    vi.advanceTimersByTime(60_000);
    sinLatido(http);
    expect(timers()).toBe(0);

    localStorage.setItem('jwtOken', 'tok');
    service.iniciar();
    ok(latido(http));
    router.url = '/login';
    vi.advanceTimersByTime(60_000);
    sinLatido(http);
    expect(timers()).toBe(0);
  });

  it('stops on logout before the logout request, and restarts on a new login', () => {
    const { service, http, auth, timers } = setup();
    service.iniciar();
    ok(latido(http));

    auth.logout('tok').subscribe();
    expect(timers()).toBe(0);
    http.expectOne(LOGOUT).flush({});
    localStorage.removeItem('jwtOken');
    vi.advanceTimersByTime(180_000);
    sinLatido(http);

    localStorage.setItem('jwtOken', 'tok-nuevo');
    service.iniciar();
    const req = latido(http);
    expect(req.request.headers.get('x-access-token')).toBe('tok-nuevo');
    ok(req);
  });

  it('starting twice keeps a single timer and a single heartbeat per tick', () => {
    const { service, http, timers } = setup();
    service.iniciar();
    ok(latido(http));
    service.iniciar();
    sinLatido(http);
    expect(timers()).toBe(1);
    vi.advanceTimersByTime(60_000);
    ok(latido(http));
  });

  it('does not stack a new heartbeat while the previous one is still pending', () => {
    const { service, http } = setup();
    service.iniciar();
    const pendiente = latido(http);
    vi.advanceTimersByTime(60_000);
    sinLatido(http);
    ok(pendiente);
    vi.advanceTimersByTime(60_000);
    ok(latido(http));
  });

  it.each([
    ['server error', 500],
    ['not found', 404],
    ['network error', 0]
  ])('keeps a %s silent: no toast, no logout, no retry, next tick still sends', (_nombre, status) => {
    const { service, http, router, notifications } = setup();
    service.iniciar();
    const req = latido(http);
    if (status === 0) {
      req.error(new ProgressEvent('error'));
    } else {
      req.flush({ message: 'fallo' }, { status, statusText: 'Error' });
    }

    expect(notifications.error).not.toHaveBeenCalled();
    expect(router.navigate).not.toHaveBeenCalled();
    expect(localStorage.getItem('jwtOken')).toBe('tok');
    sinLatido(http);
    vi.advanceTimersByTime(59_999);
    sinLatido(http);
    vi.advanceTimersByTime(1);
    ok(latido(http));
  });

  it.each([
    [401, { message: 'Token invalido' }],
    [403, { message: 'No existe token de verificacion' }]
  ])('a heartbeat %s does not clear the session nor navigate; it stops until the next session', (status, cuerpo) => {
    const { service, http, router, notifications, timers } = setup();
    localStorage.setItem('usuario', JSON.stringify({ SISU_ID: 9 }));
    service.iniciar();
    latido(http).flush(cuerpo, { status, statusText: 'Error' });

    expect(localStorage.getItem('jwtOken')).toBe('tok');
    expect(localStorage.getItem('usuario')).not.toBeNull();
    expect(router.navigate).not.toHaveBeenCalled();
    expect(notifications.error).not.toHaveBeenCalled();
    expect(timers()).toBe(0);
    vi.advanceTimersByTime(180_000);
    cambiarVisibilidad('hidden');
    cambiarVisibilidad('visible');
    sinLatido(http);

    service.iniciar();
    sinLatido(http);

    localStorage.setItem('jwtOken', 'tok-nuevo');
    service.iniciar();
    ok(latido(http));
  });

  it('schedules its timer and listeners outside the Angular zone', () => {
    const { service, http } = setup();
    const zona = TestBed.inject(NgZone);
    const fuera = vi.spyOn(zona, 'runOutsideAngular');
    service.iniciar();
    expect(fuera).toHaveBeenCalled();
    ok(latido(http));
  });
});
