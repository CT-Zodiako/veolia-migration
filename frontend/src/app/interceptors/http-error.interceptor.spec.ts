import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { httpErrorInterceptor } from './http-error.interceptor';
import { KEEP_ERROR_BODY } from './http-context.tokens';
import { NotificationService } from '../services/notification.service';
import { SupportErrorLogService } from '../services/support-error-log.service';

describe('httpErrorInterceptor', () => {
  const detail = {
    operacion: 'PK_LIQUIDAR.fauco_calculartarifas',
    oraCode: 'ORA-00001',
    constraint: 'VEOLIA.PK_AUCO_TARIFAS',
    oracleMessage: 'ORA-00001: unique constraint (VEOLIA.PK_AUCO_TARIFAS) violated'
  };

  function setup(esSoporte: boolean) {
    localStorage.setItem('usuario', JSON.stringify({ esSoporte }));
    const notification = { error: vi.fn(), success: vi.fn(), warn: vi.fn() };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([httpErrorInterceptor])),
        provideHttpClientTesting(),
        { provide: NotificationService, useValue: notification }
      ]
    });
    return {
      http: TestBed.inject(HttpClient),
      backend: TestBed.inject(HttpTestingController),
      notification,
      supportLog: TestBed.inject(SupportErrorLogService)
    };
  }

  afterEach(() => localStorage.removeItem('usuario'));

  function fail(status: number, body: object, esSoporte = false) {
    const ctx = setup(esSoporte);
    ctx.http.post('/api/v1/costos/calculartarifas', {}).subscribe({ error: () => undefined });
    ctx.backend.expectOne('/api/v1/costos/calculartarifas').flush(body, { status, statusText: 'x' });
    return ctx;
  }

  it('appends the support code (traceId) to server error toasts', () => {
    const { notification } = fail(500, { status: 'error', message: 'Oracle rechazó datos duplicados.', traceId: '0HN8:00000002' });

    expect(notification.error).toHaveBeenCalledWith('Oracle rechazó datos duplicados. Código de soporte: 0HN8:00000002');
  });

  it('keeps the toast unchanged when the server sent no traceId', () => {
    const { notification } = fail(500, { status: 'error', message: 'Oracle rechazó datos duplicados.' });

    expect(notification.error).toHaveBeenCalledWith('Oracle rechazó datos duplicados.');
  });

  it('keeps business (4xx) toasts unchanged even with a traceId', () => {
    const { notification } = fail(409, { status: 'error', message: 'El período ya se encuentra certificado.', traceId: '0HN8:00000003' });

    expect(notification.error).toHaveBeenCalledWith('El período ya se encuentra certificado.');
  });

  it('stores traceId and the Oracle detail in the support log for support users', () => {
    const { supportLog } = fail(
      500,
      { status: 'error', message: 'Oracle rechazó datos duplicados.', traceId: '0HN8:00000002', oraCode: 'ORA-00001', detail },
      true
    );

    expect(supportLog.logs()).toHaveLength(1);
    expect(supportLog.logs()[0]).toMatchObject({
      method: 'POST',
      url: '/api/v1/costos/calculartarifas',
      status: 500,
      message: 'Oracle rechazó datos duplicados.',
      oraCode: 'ORA-00001',
      traceId: '0HN8:00000002',
      detalle: detail,
      origen: 'db'
    });
  });

  it('does not store anything in the support log for regular users', () => {
    const { supportLog } = fail(500, { status: 'error', message: 'x', traceId: '0HN8:00000002', detail });

    expect(supportLog.logs()).toHaveLength(0);
  });

  function failCapturing(keepBody: boolean) {
    const ctx = setup(true);
    let received: unknown;
    const context = keepBody ? new HttpContext().set(KEEP_ERROR_BODY, true) : undefined;
    ctx.http.post('/api/v1/sui853Configuracion/cargueResiduos', {}, { context }).subscribe({ error: (e) => (received = e) });
    ctx.backend
      .expectOne('/api/v1/sui853Configuracion/cargueResiduos')
      .flush({ status: 500, data: { type: 'DB_ERROR', message: 'Fila 37 inválida', rowNumber: 37 }, message: 'Fila 37 inválida', traceId: '0HN8:9' }, { status: 500, statusText: 'x' });
    return { ...ctx, received };
  }

  it('hands the original HttpErrorResponse to callers that ask for KEEP_ERROR_BODY, still toasting and logging', () => {
    const { received, notification, supportLog } = failCapturing(true);

    expect(received).toBeInstanceOf(HttpErrorResponse);
    expect((received as HttpErrorResponse).error.data.rowNumber).toBe(37);
    expect(notification.error).toHaveBeenCalledWith('Fila 37 inválida Código de soporte: 0HN8:9');
    expect(supportLog.logs()).toHaveLength(1);
    expect(supportLog.logs()[0].traceId).toBe('0HN8:9');
  });

  it('keeps rethrowing a plain Error with the toast message for every other request', () => {
    const { received } = failCapturing(false);

    expect(received).not.toBeInstanceOf(HttpErrorResponse);
    expect((received as Error).message).toBe('Fila 37 inválida Código de soporte: 0HN8:9');
  });

  // odd/tasks/seguridad.md T4b (L16/L17): only an invalid or missing token ends the session. A 403 from an
  // authorization rule (L17, superadmin screens, user admin) reaches the screen with its message.
  describe('session end vs. authorization denial', () => {
    const TOKEN_MESSAGE = 'No existe token de verificacion';

    function deny(url: string, status: number, body: object) {
      localStorage.setItem('jwtOken', 'tok');
      const ctx = setup(false);
      const router = TestBed.inject(Router);
      const navigate = vi.spyOn(router, 'navigate').mockResolvedValue(true);
      let received: unknown;
      ctx.http.post(url, {}).subscribe({ error: (e) => (received = e) });
      ctx.backend.expectOne(url).flush(body, { status, statusText: 'x' });
      return { ...ctx, navigate, received, sesion: localStorage.getItem('jwtOken') };
    }

    afterEach(() => localStorage.removeItem('jwtOken'));

    it.each([
      ['401', 401, { message: 'No Autorizado!' }],
      ['403 from the token middleware', 403, { message: TOKEN_MESSAGE }]
    ])('ends the session and goes to /login on %s', (_caso, status, body) => {
      const { navigate, sesion, notification } = deny('/api/v1/auth/getAllUsers', status, body);

      expect(sesion).toBeNull();
      expect(navigate).toHaveBeenCalledWith(['/login']);
      expect(notification.error).not.toHaveBeenCalled();
    });

    it.each([
      ['L17 superadmin target', 'Solo un superadministrador puede modificar, restablecer la contraseña o cambiar las asignaciones de otro superadministrador.'],
      ['superadmin-only screen', 'Acceso denegado: esta opción es exclusiva del superadministrador'],
      ['user admin', 'No tiene permisos para administrar usuarios']
    ])('keeps the session on an authorization 403 (%s) and hands the error with its message to the caller', (_caso, message) => {
      const { navigate, sesion, notification, received } = deny('/api/v1/auth/resetPass', 403, { message });

      expect(sesion).toBe('tok');
      expect(navigate).not.toHaveBeenCalled();
      expect(notification.error).toHaveBeenCalledWith(message);
      expect(received).toBeInstanceOf(HttpErrorResponse);
      expect([(received as HttpErrorResponse).status, (received as HttpErrorResponse).error.message]).toEqual([403, message]);
    });

    // T4b follow-up: the change-password contract answers {status, response, msg} (no `message`); the toast
    // uses that server text instead of the generic 403 text. `message` still wins when present.
    it.each([
      ['msg', { status: 403, response: 'detalle técnico', msg: 'Contraseña actual inválida' }, 'Contraseña actual inválida'],
      ['response', { status: 403, response: 'Las contraseñas no coinciden' }, 'Las contraseñas no coinciden'],
      ['message over msg', { message: 'Mensaje principal', msg: 'Otro' }, 'Mensaje principal']
    ])('toasts the server text carried in %s', (_caso, body, esperado) => {
      const { notification, sesion } = deny('/api/v1/auth/setChangePass', 403, body);

      expect(sesion).toBe('tok');
      expect(notification.error).toHaveBeenCalledWith(esperado);
    });

    // odd/tasks/seguridad.md T8, S6: the exclusive-profile 403 and the fail-closed 503 of the profile check are
    // shown once with the server text; the session stays and nothing navigates (no redirect loop).
    it.each([
      ['403 exclusive profile', 403, 'El perfil superadministrador solo puede acceder a la sección de superadministración.'],
      ['503 profile check unavailable', 503, 'No se pudo verificar el perfil del usuario. Intente de nuevo en unos minutos.']
    ])('toasts the %s message once, keeps the session and does not navigate', (_caso, status, message) => {
      const { navigate, sesion, notification, received } = deny('/api/v1/auth/getAllUsers', status, { message });

      expect(sesion).toBe('tok');
      expect(navigate).not.toHaveBeenCalled();
      expect(notification.error).toHaveBeenCalledTimes(1);
      expect(notification.error).toHaveBeenCalledWith(message);
      expect(received).toBeDefined();
    });

    // odd/tasks/doble-factor.md T6 (T4 contract): a 401 of a second-factor step is an expired pending step
    // (PASO_VENCIDO), never a session end — even when an old session token is still stored.
    it.each([
      '/api/v1/auth/segundoFactor/verificar',
      '/api/v1/auth/segundoFactor/recuperacion',
      '/api/v1/auth/segundoFactor/enrolamiento/confirmar',
      '/api/v1/auth/segundoFactor/estado'
    ])('keeps the session and does not navigate on a 401 from %s', (url) => {
      const { navigate, sesion } = deny(url, 401, { status: 401, message: 'La verificación venció. Vuelva a ingresar su contraseña.', codigo: 'PASO_VENCIDO' });

      expect(sesion).toBe('tok');
      expect(navigate).not.toHaveBeenCalled();
    });

    it('keeps /auth/login 401s as invalid credentials, not a session end', () => {
      const { navigate, sesion, notification } = deny('/api/v1/auth/login', 401, { message: 'Correo o contraseña inválida' });

      expect(sesion).toBe('tok');
      expect(navigate).not.toHaveBeenCalled();
      expect(notification.error).toHaveBeenCalledWith('Correo o contraseña inválida');
    });
  });
});
