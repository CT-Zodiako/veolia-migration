import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES } from '../interceptors/http-context.tokens';
import { EstadoSegundoFactor } from './usuarios.service';

/**
 * F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6;
 * odd/tasks/seguridad.md S1, S4). Only a superadmin may call it (403 otherwise, on the server); the
 * server refuses to revoke the last active superadmin (409) and audits every grant and revocation.
 * T8b (S6, L57 "Desde Superadministradores"): it also resets the password of, and deactivates or
 * reactivates, superadmin accounts; normal accounts stay with the admins in Usuarios (400).
 * odd/tasks/doble-factor.md T5 (S7): the list carries each account's second-factor state, and a superadmin resets the
 * second factor of another superadmin account (own account 400, normal account 400, nothing to reset 409).
 * odd/tasks/doble-factor-por-usuario.md T4b (S4, S5): the list also says whether the login asks each user for the second
 * factor (`dobleFactor`), and only here a superadmin turns it on or off for any user but themselves (own account 400,
 * unknown user 404, busy 409; turning it off deletes the user's enrolment on the server).
 */
export interface UsuarioPerfil {
  sisuId: number;
  nombre: string;
  apellido: string;
  correo: string;
  activo: boolean;
  superAdmin: boolean;
  segundoFactor?: EstadoSegundoFactor | null;
  /** AAAA-MM-DDTHH:mm:ss of the activation; null while pending or not enrolled. */
  segundoFactorActivoDesde?: string | null;
  /**
   * SISU_DOBLEFACTOR = 1: the login asks this user for the second factor (decided by a superadmin; off by default).
   * Missing = unknown: the screen shows "—" and does not offer the on/off action.
   */
  dobleFactor?: boolean;
  /** odd/tasks/politica-clave-parametrizable.md T2 (S5): locked by failed passwords (SISU_BLOQUEADO = 1). */
  bloqueado?: boolean;
}

/** T8b: the screen shows these answers (policy, target, last superadmin) with the server message, without a toast. */
const RESPUESTAS_DE_PANTALLA_CLAVE = [400, 404];
const RESPUESTAS_DE_PANTALLA_ESTADO = [400, 404, 409];

@Injectable({ providedIn: 'root' })
export class SuperAdminPerfilService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/api/v1/auth/superadmin`;

  listar(): Observable<UsuarioPerfil[]> {
    return this.http.get<UsuarioPerfil[]>(`${this.url}/usuarios`);
  }

  otorgar(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/otorgar`, { sisuId });
  }

  retirar(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/retirar`, { sisuId });
  }

  /** New password of another superadmin account; the server validates it with the active F2 policy. */
  restablecerClave(sisuId: number, password: string): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/restablecerClave`, { sisuId, password }, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_CLAVE)
    });
  }

  /** T5: the other superadmin account enrols again at its next login; audited by the server. */
  restablecerSegundoFactor(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/restablecerSegundoFactor`, { sisuId }, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_ESTADO)
    });
  }

  /** doble-factor-por-usuario T4b: the login asks this user for the second factor from the next login; audited. */
  activarDobleFactor(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/activarDobleFactor`, { sisuId }, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_ESTADO)
    });
  }

  /** doble-factor-por-usuario T4b (S4): no second factor at login; the server deletes the user's enrolment; audited. */
  desactivarDobleFactor(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/desactivarDobleFactor`, { sisuId }, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_ESTADO)
    });
  }

  /** politica-clave-parametrizable T2 (S5): unlocks another superadmin account locked by failed passwords; audited. */
  desbloquear(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/desbloquear`, { sisuId }, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_ESTADO)
    });
  }

  desactivar(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/desactivar`, { sisuId }, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_ESTADO)
    });
  }

  reactivar(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.url}/reactivar`, { sisuId }, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_ESTADO)
    });
  }
}
