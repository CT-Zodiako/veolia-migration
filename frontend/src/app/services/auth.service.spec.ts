import { HttpErrorResponse, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { environment } from '../../environments/environment';
import { AuthState } from '../state';
import { AuthService } from './auth.service';
import { httpErrorInterceptor } from '../interceptors/http-error.interceptor';
import { NotificationService } from './notification.service';

// F6 Perfil Superadmin (odd/tasks/seguridad.md T1, S1): the login response carries the additive
// usuario.esSuperAdmin flag so later screens can show superadmin-only menus. It only drives the UI;
// the server checks the flag on every superadmin endpoint.
describe('AuthService superadmin flag', () => {
  const loginUrl = `${environment.apiBaseUrl}/api/v1/auth/login`;

  function setup() {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()]
    });
    return {
      service: TestBed.inject(AuthService),
      backend: TestBed.inject(HttpTestingController),
      state: TestBed.inject(AuthState)
    };
  }

  afterEach(() => localStorage.clear());

  function login(usuario: object) {
    const ctx = setup();
    ctx.service.login({ correo: 'ana@veolia.com', pass: 'x', idSistema: 1 }).subscribe();
    ctx.backend.expectOne(loginUrl).flush({
      status: 200,
      message: 'OK',
      usuario,
      auth_token: 'token',
      sistema: { SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }
    });
    return ctx;
  }

  it('reports a superadmin when the login response says so', () => {
    const { service } = login({ SISU_ID: 9, SISU_CORREO: 'ana@veolia.com', esSoporte: false, esSuperAdmin: true });

    expect(service.isSuperAdmin()).toBe(true);
  });

  it('keeps the existing usuario fields in the session', () => {
    const { state } = login({ SISU_ID: 9, SISU_NOMBRE: 'Ana', SISU_CORREO: 'ana@veolia.com', esSoporte: true, esSuperAdmin: false });

    expect(state.user()).toEqual({ SISU_ID: 9, SISU_NOMBRE: 'Ana', SISU_CORREO: 'ana@veolia.com', esSoporte: true, esSuperAdmin: false });
  });

  it('is not superadmin when the flag is false or missing (sessions from before F6)', () => {
    expect(login({ SISU_ID: 9, esSuperAdmin: false }).service.isSuperAdmin()).toBe(false);
    TestBed.resetTestingModule();
    expect(login({ SISU_ID: 9 }).service.isSuperAdmin()).toBe(false);
  });

  // T4b (L16): after revoking their own profile the session drops the flag (state and storage) and tells
  // the layout, so the superadmin menu disappears and SuperAdminGuard redirects.
  it('drops the superadmin flag from the session and notifies the change', () => {
    const { service, state } = login({ SISU_ID: 9, SISU_CORREO: 'ana@veolia.com', esSuperAdmin: true });
    const avisos: unknown[] = [];
    service.perfilSesionCambiado$.subscribe((v) => avisos.push(v));

    service.quitarSuperAdminDeSesion();

    expect(service.isSuperAdmin()).toBe(false);
    expect((state.user() as { esSuperAdmin?: boolean }).esSuperAdmin).toBe(false);
    expect(JSON.parse(localStorage.getItem('usuario')!)).toEqual({ SISU_ID: 9, SISU_CORREO: 'ana@veolia.com', esSuperAdmin: false });
    expect(service.sisuIdSesion()).toBe(9);
    expect(avisos).toHaveLength(1);
  });

  it('reads the flag from the stored session after a reload', () => {
    localStorage.setItem('usuario', JSON.stringify({ SISU_ID: 9, esSuperAdmin: true }));
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });

    expect(TestBed.inject(AuthService).isSuperAdmin()).toBe(true);
  });

  it('is not superadmin without a session or with a corrupt stored session', () => {
    expect(setup().service.isSuperAdmin()).toBe(false);
    TestBed.resetTestingModule();
    localStorage.setItem('usuario', '{not json');
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });

    expect(TestBed.inject(AuthService).isSuperAdmin()).toBe(false);
  });
});

// odd/tasks/superadmin-multisistema.md T4 (S4): a superadmin picks either the "Control" option (SIST_ID -1,
// esModoSuperAdmin) or one of their normal systems; the session is in superadmin mode only in the first case.
describe('AuthService superadmin mode (superadmin-multisistema S4)', () => {
  const base = `${environment.apiBaseUrl}/api/v1/auth`;
  const OPCION_SUPERADMIN = { SIST_ID: -1, SIST_NOMBRE: 'Control', esModoSuperAdmin: true };

  function setup() {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    return { service: TestBed.inject(AuthService), backend: TestBed.inject(HttpTestingController) };
  }

  function login(usuario: object, sistema: object) {
    localStorage.clear();
    const ctx = setup();
    ctx.service.login({ correo: 'ana@veolia.com', pass: 'x', idSistema: (sistema as { SIST_ID: number }).SIST_ID }).subscribe();
    ctx.backend.expectOne(`${base}/login`).flush({ status: 200, message: 'OK', usuario, auth_token: 'token', sistema });
    return ctx;
  }

  afterEach(() => localStorage.clear());

  it('is in superadmin mode after a superadmin logs into the "Control" option', () => {
    expect(login({ SISU_ID: 9, esSuperAdmin: true }, OPCION_SUPERADMIN).service.isModoSuperAdmin()).toBe(true);
  });

  it('is not in superadmin mode when a superadmin logs into a normal system', () => {
    const { service } = login({ SISU_ID: 9, esSuperAdmin: true }, { SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' });
    expect(service.isSuperAdmin()).toBe(true);
    expect(service.isModoSuperAdmin()).toBe(false);
  });

  it('recognises the option by its reserved id when the flag is missing', () => {
    expect(login({ SISU_ID: 9, esSuperAdmin: true }, { SIST_ID: -1, SIST_NOMBRE: 'Control' }).service.isModoSuperAdmin()).toBe(true);
  });

  it('reads the mode from the stored session after a reload', () => {
    localStorage.setItem('usuario', JSON.stringify({ SISU_ID: 9, esSuperAdmin: true }));
    localStorage.setItem('sistema', JSON.stringify(OPCION_SUPERADMIN));
    expect(setup().service.isModoSuperAdmin()).toBe(true);
    TestBed.resetTestingModule();
    localStorage.setItem('sistema', JSON.stringify({ SIST_ID: 3, SIST_NOMBRE: 'SUI853' }));
    expect(setup().service.isModoSuperAdmin()).toBe(false);
  });

  it('follows a system switch into and out of the "Control" option', () => {
    const { service, backend } = login({ SISU_ID: 9, esSuperAdmin: true }, { SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' });
    service.switchSistema(-1).subscribe();
    backend.expectOne(`${base}/switchSistema`).flush({ status: 200, message: 'OK', auth_token: 'token-sa', sistema: OPCION_SUPERADMIN });
    expect(service.isModoSuperAdmin()).toBe(true);
    service.switchSistema(1).subscribe();
    backend.expectOne(`${base}/switchSistema`).flush({ status: 200, message: 'OK', auth_token: 'token-n', sistema: { SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' } });
    expect(service.isModoSuperAdmin()).toBe(false);
  });

  // T4b (L16) kept: a superadmin who revokes their own profile leaves superadmin mode at once.
  it('leaves superadmin mode when the session drops the superadmin flag', () => {
    const { service } = login({ SISU_ID: 9, esSuperAdmin: true }, OPCION_SUPERADMIN);
    service.quitarSuperAdminDeSesion();
    expect(service.isModoSuperAdmin()).toBe(false);
  });

  it('is not in superadmin mode without a session', () => {
    localStorage.clear();
    expect(setup().service.isModoSuperAdmin()).toBe(false);
  });
});

// odd/tasks/doble-factor.md T6 over the T4 contract (L14): validate-credentials answers {sistemas, segundoFactor}
// and POST login carries the second-factor proof; its 401 SEGUNDO_FACTOR_REQUERIDO reaches the login screen with
// the body (no toast, no session end) so the screen shows the server message.
describe('AuthService second-factor login contract', () => {
  const base = `${environment.apiBaseUrl}/api/v1/auth`;

  function setupConInterceptor() {
    localStorage.clear();
    const notification = { error: vi.fn(), success: vi.fn(), warn: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([httpErrorInterceptor])),
        provideHttpClientTesting(),
        { provide: NotificationService, useValue: notification }
      ]
    });
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    return { service: TestBed.inject(AuthService), backend: TestBed.inject(HttpTestingController), notification, navigate };
  }

  afterEach(() => localStorage.clear());

  it('returns the systems and the pending second-factor step from validate-credentials', () => {
    const { service, backend } = setupConInterceptor();
    let r: unknown;
    service.validateCredentials('ana@veolia.com', 'x').subscribe(v => (r = v));
    const req = backend.expectOne(`${base}/validate-credentials`);
    expect(req.request.body).toEqual({ correo: 'ana@veolia.com', pass: 'x' });
    req.flush({
      sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }],
      segundoFactor: { token: 'paso', estado: 'ACTIVO', requiereEnrolamiento: false, expiraEnSegundos: 300 }
    });
    expect(r).toEqual({
      sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }],
      segundoFactor: { token: 'paso', estado: 'ACTIVO', requiereEnrolamiento: false, expiraEnSegundos: 300 }
    });
  });

  it('reports a missing second-factor step as null (the login screen then refuses to continue)', () => {
    const { service, backend } = setupConInterceptor();
    let r: unknown;
    service.validateCredentials('ana@veolia.com', 'x').subscribe(v => (r = v));
    backend.expectOne(`${base}/validate-credentials`).flush([{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }]);
    expect(r).toEqual({ sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], segundoFactor: null });
  });

  // odd/tasks/doble-factor-por-usuario.md T4a (S6, T2 contract L6): a user without second factor gets a proof
  // minted by the server after the password check. Review R2-004 (T4b): only the token is handed to the screen; its
  // expiry is enforced by the server, so expiraEnSegundos is neither required nor passed on.
  it('returns the server-minted proof when the user has no second factor (requerido: false)', () => {
    const { service, backend } = setupConInterceptor();
    for (const segundoFactor of [
      { requerido: false, segundoFactorToken: 'prueba-servidor', expiraEnSegundos: 300 },
      { requerido: false, segundoFactorToken: 'prueba-servidor' }
    ]) {
      let r: unknown;
      service.validateCredentials('ana@veolia.com', 'x').subscribe(v => (r = v));
      backend.expectOne(`${base}/validate-credentials`).flush({ sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], segundoFactor });
      expect(r).toStrictEqual({
        sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }],
        segundoFactor: { requerido: false, segundoFactorToken: 'prueba-servidor' }
      });
    }
  });

  it('keeps the pending step of a user with second factor (requerido: true) unchanged', () => {
    const { service, backend } = setupConInterceptor();
    let r: unknown;
    service.validateCredentials('ana@veolia.com', 'x').subscribe(v => (r = v));
    const paso = { requerido: true, token: 'paso', estado: 'SIN_ENROLAR', requiereEnrolamiento: true, expiraEnSegundos: 300 };
    backend.expectOne(`${base}/validate-credentials`).flush({ sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], segundoFactor: paso });
    expect(r).toEqual({ sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], segundoFactor: paso });
  });

  it('reports a missing or invalid second factor as null (no proof, or an object without segundoFactor)', () => {
    const respuestas = [
      { sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }] },
      { sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], segundoFactor: { requerido: false, expiraEnSegundos: 300 } },
      { sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], segundoFactor: { requerido: false, segundoFactorToken: '', expiraEnSegundos: 300 } },
      { sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], segundoFactor: { requerido: true, segundoFactorToken: 'prueba', expiraEnSegundos: 300 } }
    ];
    const { service, backend } = setupConInterceptor();
    for (const respuesta of respuestas) {
      let r: unknown;
      service.validateCredentials('ana@veolia.com', 'x').subscribe(v => (r = v));
      backend.expectOne(`${base}/validate-credentials`).flush(respuesta);
      expect(r).toEqual({ sistemas: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }], segundoFactor: null });
    }
  });

  // odd/tasks/politica-clave-parametrizable.md T3 (S6): a correct but non-compliant password gets only the change token and
  // the policy; an incomplete answer is not a forced change (the screen then refuses to continue as before).
  it('returns the forced password change (token and policy) with no systems nor second factor', () => {
    const { service, backend } = setupConInterceptor();
    const politica = {
      longitudMinima: 15, minimoNumeros: 3, minimoEspeciales: 3, intentosBloqueo: 3,
      longitudMinimaPiso: 10, longitudMinimaTecho: 72, intentosBloqueoMinimo: 1, intentosBloqueoMaximo: 10
    };
    let r: unknown;
    service.validateCredentials('ana@veolia.com', 'x').subscribe(v => (r = v));
    backend.expectOne(`${base}/validate-credentials`).flush({ cambioClave: { requerido: true, token: 'cambio', expiraEnSegundos: 300, politica } });
    // T3b (L10 item 8): the lifetime is kept so the screen knows when the change expired.
    expect(r).toStrictEqual({ sistemas: [], segundoFactor: null, cambioClave: { requerido: true, token: 'cambio', expiraEnSegundos: 300, politica } });

    for (const cambioClave of [
      { requerido: true, politica, expiraEnSegundos: 300 }, { requerido: true, token: '', politica, expiraEnSegundos: 300 },
      { requerido: true, token: 'cambio', expiraEnSegundos: 300 }, { requerido: true, token: 'cambio', politica }
    ]) {
      let incompleto: unknown;
      service.validateCredentials('ana@veolia.com', 'x').subscribe(v => (incompleto = v));
      backend.expectOne(`${base}/validate-credentials`).flush({ cambioClave });
      expect(incompleto).toEqual({ sistemas: [], segundoFactor: null });
    }
  });

  it('posts the forced change with the token, and hands its 400 and 401 to the screen without toast or session end', () => {
    const { service, backend, notification, navigate } = setupConInterceptor();
    localStorage.setItem('jwtOken', 'otra-sesion');
    let ok: unknown;
    service.cambiarClaveObligatoria('cambio', 'nueva', 'nueva').subscribe(v => (ok = v));
    const req = backend.expectOne(`${base}/cambioClaveObligatorio`);
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ cambioClaveToken: 'cambio', newPass: 'nueva', confirmPass: 'nueva' });
    expect(req.request.headers.has('x-access-token')).toBe(false);
    req.flush({ status: 200, message: 'Contraseña actualizada' });
    expect(ok).toEqual({ status: 200, message: 'Contraseña actualizada' });

    for (const [status, body] of [
      [400, { status: 400, message: 'La nueva contraseña debe ser distinta de la actual.', codigo: 'CLAVE_REPETIDA' }],
      [401, { status: 401, message: 'El cambio de contraseña venció. Vuelva a ingresar su contraseña.', codigo: 'CAMBIO_CLAVE_VENCIDO' }]
    ] as const) {
      let recibido: unknown;
      service.cambiarClaveObligatoria('cambio', 'nueva', 'nueva').subscribe({ error: e => (recibido = e) });
      backend.expectOne(`${base}/cambioClaveObligatorio`).flush(body, { status, statusText: 'x' });
      expect(recibido).toBeInstanceOf(HttpErrorResponse);
      expect((recibido as HttpErrorResponse).error).toEqual(body);
    }
    expect(notification.error).not.toHaveBeenCalled();
    expect(navigate).not.toHaveBeenCalled();
    expect(localStorage.getItem('jwtOken')).toBe('otra-sesion');
  });

  it('sends the proof in POST login', () => {
    const { service, backend } = setupConInterceptor();
    service.login({ correo: 'ana@veolia.com', pass: 'x', idSistema: 1, segundoFactorToken: 'prueba' }).subscribe();
    const req = backend.expectOne(`${base}/login`);
    expect(req.request.body).toEqual({ correo: 'ana@veolia.com', pass: 'x', idSistema: 1, segundoFactorToken: 'prueba' });
    req.flush({ status: 200, message: 'OK', usuario: { SISU_ID: 9 }, auth_token: 't', sistema: { SIST_ID: 1 } });
  });

  it('hands a login 404 (inactive user) to the screen with its status, without toast', () => {
    const { service, backend, notification } = setupConInterceptor();
    let recibido: unknown;
    service.login({ correo: 'ana@veolia.com', pass: 'x', idSistema: 1, segundoFactorToken: 'p' }).subscribe({ error: e => (recibido = e) });
    backend.expectOne(`${base}/login`).flush({ status: 404, message: 'Usuario no existe o inactivo' }, { status: 404, statusText: 'x' });

    expect((recibido as HttpErrorResponse).status).toBe(404);
    expect(notification.error).not.toHaveBeenCalled();
  });

  it('still toasts a login server error (500) like every other request', () => {
    const { service, backend, notification } = setupConInterceptor();
    service.login({ correo: 'ana@veolia.com', pass: 'x', idSistema: 1, segundoFactorToken: 'p' }).subscribe({ error: () => undefined });
    backend.expectOne(`${base}/login`).flush({ status: 500, message: 'Error de autenticación' }, { status: 500, statusText: 'x' });

    expect(notification.error).toHaveBeenCalledWith('Error de autenticación');
  });

  it('hands the 401 SEGUNDO_FACTOR_REQUERIDO body to the screen without toast or session end', () => {
    const { service, backend, notification, navigate } = setupConInterceptor();
    localStorage.setItem('jwtOken', 'otra-sesion');
    let recibido: unknown;
    service.login({ correo: 'ana@veolia.com', pass: 'x', idSistema: 1, segundoFactorToken: 'vencida' }).subscribe({ error: e => (recibido = e) });
    const body = { status: 401, message: 'Complete la verificación en dos pasos para iniciar sesión.', codigo: 'SEGUNDO_FACTOR_REQUERIDO' };
    backend.expectOne(`${base}/login`).flush(body, { status: 401, statusText: 'x' });

    expect(recibido).toBeInstanceOf(HttpErrorResponse);
    expect((recibido as HttpErrorResponse).error).toEqual(body);
    expect(notification.error).not.toHaveBeenCalled();
    expect(navigate).not.toHaveBeenCalled();
    expect(localStorage.getItem('jwtOken')).toBe('otra-sesion');
  });
});

// odd/tasks/conectados.md T3 (S7): the presence heartbeat reads the session token from AuthService and stops
// as soon as logout starts, before the logout request, so no heartbeat re-adds the user after logout.
describe('AuthService session hooks for the presence heartbeat', () => {
  const base = `${environment.apiBaseUrl}/api/v1/auth`;

  function setup() {
    localStorage.clear();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    return { service: TestBed.inject(AuthService), backend: TestBed.inject(HttpTestingController), state: TestBed.inject(AuthState) };
  }

  afterEach(() => localStorage.clear());

  it('exposes the stored session token, or null without a session', () => {
    const { service } = setup();
    expect(service.tokenSesion()).toBeNull();
    localStorage.setItem('jwtOken', 'tok-ana');
    expect(service.tokenSesion()).toBe('tok-ana');
    localStorage.setItem('jwtOken', '');
    expect(service.tokenSesion()).toBeNull();
  });

  it('announces the session end when logout is called, before the logout request answers', () => {
    const { service, backend } = setup();
    let avisos = 0;
    service.sesionCerrada$.subscribe(() => avisos++);
    service.logout('tok').subscribe();
    expect(avisos).toBe(1);
    backend.expectOne(`${base}/logout`).flush({});
    expect(avisos).toBe(1);
    backend.verify();
  });

  it('keeps logout posting with the given token and clearing the session state', () => {
    const { service, backend, state } = setup();
    state.setToken('tok');
    state.setUser({ SISU_ID: 9, SISU_NOMBRE: 'Ana', SISU_APELLIDO: 'P', SISU_CORREO: 'ana@veolia.com', SISU_ESTADO: 1 });
    service.logout('tok').subscribe();
    const req = backend.expectOne(`${base}/logout`);
    expect(req.request.method).toBe('POST');
    expect(req.request.headers.get('x-access-token')).toBe('tok');
    req.flush({});
    expect(state.isAuthenticated()).toBe(false);
    backend.verify();
  });
});

// odd/tasks/roles-prevalecen.md T2 (S5): uptUserMenu answers 409 { message } when a role of the user prevails in that
// system; the Permisos screen needs the status and the server message (no global toast) to reload roles and
// permissions. Every other error keeps the global behavior (toast, Error with the message).
describe('AuthService uptUserMenu rejection (roles-prevalecen S5)', () => {
  const url = `${environment.apiBaseUrl}/api/v1/auth/uptUserMenu`;
  const MENSAJE = 'Este usuario tiene un rol asignado: sus permisos los define el rol. Retire el rol para editar los permisos individuales.';

  function setupConInterceptor() {
    localStorage.clear();
    const notification = { error: vi.fn(), success: vi.fn(), warn: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([httpErrorInterceptor])),
        provideHttpClientTesting(),
        { provide: NotificationService, useValue: notification }
      ]
    });
    return { service: TestBed.inject(AuthService), backend: TestBed.inject(HttpTestingController), notification };
  }

  afterEach(() => localStorage.clear());

  it('passes a 409 to the screen with its status and server message, without the global toast', () => {
    const { service, backend, notification } = setupConInterceptor();
    let error: unknown;
    service.uptUserMenu(7, [201], 1).subscribe({ error: (e) => (error = e) });
    const req = backend.expectOne(url);
    expect(req.request.body).toEqual({ id: 7, options: [201], sistema: 1 });
    req.flush({ message: MENSAJE }, { status: 409, statusText: 'Conflict' });

    expect(error).toBeInstanceOf(HttpErrorResponse);
    expect((error as HttpErrorResponse).status).toBe(409);
    expect((error as HttpErrorResponse).error).toEqual({ message: MENSAJE });
    expect(notification.error).not.toHaveBeenCalled();
    backend.verify();
  });

  it('keeps the global toast for any other error', () => {
    const { service, backend, notification } = setupConInterceptor();
    let error: unknown;
    service.uptUserMenu(7, [201], 1).subscribe({ error: (e) => (error = e) });
    backend.expectOne(url).flush({ message: 'Fallo' }, { status: 500, statusText: 'Server Error' });

    expect(notification.error).toHaveBeenCalledWith('Fallo');
    expect((error as Error).message).toBe('Fallo');
    backend.verify();
  });
});
