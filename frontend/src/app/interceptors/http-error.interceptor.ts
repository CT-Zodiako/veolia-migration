import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { ErrorUxService } from '../services/error-ux.service';
import { NotificationService } from '../services/notification.service';
import { AuthState } from '../state/auth.state';
import { SupportErrorLogService } from '../services/support-error-log.service';
import { EXPECTED_ERROR_STATUSES, KEEP_ERROR_BODY } from './http-context.tokens';

export const httpErrorInterceptor: HttpInterceptorFn = (req, next) => {
  const errorUx = inject(ErrorUxService);
  const notifications = inject(NotificationService);
  const authState = inject(AuthState);
  const supportErrorLog = inject(SupportErrorLogService);
  const router = inject(Router);

  return next(req).pipe(
    catchError((error) => {
      // Paridad legacy AuthControl.verificarStatusCode: token inválido, muerto
      // o ausente -> limpiar sesión y volver al login (antes solo mostraba un
      // toast y la página quedaba "cargando sin datos" con el token muerto).
      if (esErrorDeAutenticacion(error, req.url)) {
        limpiarSesionLocal();
        if (!router.url.startsWith('/login')) {
          router.navigate(['/login']);
        }
        return throwError(() => error);
      }

      // El consumidor declaró este status como estado válido (ej. 404 = "sin
      // datos para el período"). Sin toast ni log de soporte; el error sigue
      // llegando al suscriptor del componente, que decide cómo mostrarlo.
      if (req.context.get(EXPECTED_ERROR_STATUSES).includes(error.status)) {
        return throwError(() => error);
      }

      const message = conCodigoDeSoporte(
        req.url.includes('filecargue') ? errorUx.uploadMessage(error) : errorUx.toUserMessage(error),
        error
      );

      notifications.error(message);

      if (esUsuarioSoporte(authState)) {
        supportErrorLog.push({
          method: req.method,
          url: req.url,
          status: error.status,
          message: error.error?.message ?? error.message,
          oraCode: error.error?.oraCode,
          traceId: error.error?.traceId,
          detalle: error.error?.detail
        });
      }

      // T4b (L16/L17): an authorization 403 (not a session end) keeps its status and body for the screen,
      // which shows the server message (e.g. "Solo un superadministrador puede…") or its access denial.
      const conservarCuerpo = req.context.get(KEEP_ERROR_BODY) || error.status === 403;
      return throwError(() => (conservarCuerpo ? error : new Error(message)));
    })
  );
};

// En errores de servidor el traceId es el código que el usuario le pasa a soporte: con él se
// encuentra la línea exacta del log del backend (operación Oracle, parámetros, usuario).
function conCodigoDeSoporte(message: string, error: { status?: number; error?: { traceId?: unknown } }): string {
  const traceId = error.error?.traceId;
  if ((error.status ?? 0) < 500 || typeof traceId !== 'string' || !traceId) {
    return message;
  }
  return `${message} Código de soporte: ${traceId}`;
}

// Mensaje del middleware de token (AuthJwtParityMiddleware) cuando la petición no trae token.
const TOKEN_AUSENTE = 'No existe token de verificacion';

// 401 = token inválido/muerto; 403 solo cuando es el middleware avisando que falta el token.
// Cualquier otro 403 es una regla de autorización (administrador, superadministrador, L17 en
// odd/tasks/seguridad.md T4b): la sesión sigue y el error llega a la pantalla con su mensaje.
// Se excluyen los endpoints públicos de auth (login, sistemas por correo):
// un 401 ahí es "credenciales inválidas", no sesión expirada.
// Tampoco los pasos del doble factor (odd/tasks/doble-factor.md T6): su 401 es PASO_VENCIDO, el paso
// pendiente del login venció; no hay sesión que cerrar y la pantalla de login muestra el mensaje.
// Ni el cambio obligatorio de contraseña del login (odd/tasks/politica-clave-parametrizable.md T3): su 401 es
// CAMBIO_CLAVE_VENCIDO, venció el token de cambio, tampoco hay sesión.
function esErrorDeAutenticacion(error: { status?: number; error?: { message?: unknown } }, url: string): boolean {
  const sesionInvalida = error.status === 401 || (error.status === 403 && error.error?.message === TOKEN_AUSENTE);
  if (!sesionInvalida) {
    return false;
  }
  return !url.includes('/auth/login') && !url.includes('/auth/getSistemasByCorreo') && !url.includes('/auth/segundoFactor/')
    && !url.includes('/auth/cambioClaveObligatorio');
}

// Solo claves de sesión: no borrar tema oscuro, presets de tablas ni
// parámetros de consulta guardados (son preferencias, no sesión).
function limpiarSesionLocal(): void {
  localStorage.removeItem('jwtOken');
  localStorage.removeItem('token');
  localStorage.removeItem('usuario');
  localStorage.removeItem('sistema');
}

// Igual que auth.guard.ts / auth-token.interceptor.ts: se lee localStorage
// directo en vez de depender de AuthState.user(), que solo se hidrata cuando
// AuthService/LayoutComponent se instancian (puede no haber corrido aún).
function esUsuarioSoporte(authState: AuthState): boolean {
  if (authState.user()?.esSoporte === true) {
    return true;
  }

  try {
    const usuarioStr = localStorage.getItem('usuario');
    return usuarioStr ? JSON.parse(usuarioStr)?.esSoporte === true : false;
  } catch {
    return false;
  }
}
