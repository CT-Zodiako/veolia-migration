import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES, KEEP_ERROR_BODY } from '../interceptors/http-context.tokens';

/**
 * odd/tasks/doble-factor.md T5/T6 (S7; RF-F3-8): second factor of the users in Usuarios. API of
 * backend/Veolia.Api/Modules/Auth/Usuarios/UsuariosSegundoFactorController.cs, user admins only (menu 204, 403 otherwise,
 * checked on the server): the state of every enrolled user and the reset of a normal account. The server refuses the
 * admin's own account (400), a superadmin account (403), a user without second factor (409); the screen shows those
 * messages, so 400/404/409 skip the global toast.
 */

/** ACTIVO | PENDIENTE | SIN_ENROLAR (SegundoFactorRespuestas on the server). */
export type EstadoSegundoFactor = 'ACTIVO' | 'PENDIENTE' | 'SIN_ENROLAR';

/** One enrolled user; a user missing from the list has no second factor (SIN_ENROLAR). */
export interface SegundoFactorUsuario {
  sisuId: number;
  estado: EstadoSegundoFactor;
  /** SEFA_FECHA_CONFIRMACION as AAAA-MM-DDTHH:mm:ss; null while pending. */
  activoDesde: string | null;
}

/** Text of the "Doble factor" column (artboard 03, section d). */
export interface EtiquetaSegundoFactor {
  texto: string;
  clase: 'activo' | 'pendiente' | 'sin-activar';
}

/** dd/mm/aaaa of an AAAA-MM-DD… date, read as written (no time-zone shift). */
export function fechaCorta(valor: string | null | undefined): string | null {
  const partes = /^(\d{4})-(\d{2})-(\d{2})/.exec(valor ?? '');
  return partes ? `${partes[3]}/${partes[2]}/${partes[1]}` : null;
}

/** "Activo desde dd/mm/aaaa" · "Pendiente" · "Sin activar". */
export function etiquetaSegundoFactor(estado: EstadoSegundoFactor, activoDesde?: string | null): EtiquetaSegundoFactor {
  if (estado === 'ACTIVO') {
    const fecha = fechaCorta(activoDesde);
    return { texto: fecha ? `Activo desde ${fecha}` : 'Activo', clase: 'activo' };
  }
  return estado === 'PENDIENTE' ? { texto: 'Pendiente', clase: 'pendiente' } : { texto: 'Sin activar', clase: 'sin-activar' };
}

/**
 * A reset only makes sense on an active or pending second factor. doble-factor-por-usuario T6 (R2-006): enrolment at the next
 * login happens only when a superadmin requires the second factor (same rule as the help in seguridad.docs.ts).
 */
export const MOTIVO_SIN_SEGUNDO_FACTOR = 'Sin doble factor activo ni pendiente: no hay nada que restablecer. '
  + 'Si un superadministrador le exige el doble factor, se le pedirá activarlo en su próximo ingreso.';

@Injectable({ providedIn: 'root' })
export class UsuariosService {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiBaseUrl}/api/v1/auth`;

  estadosSegundoFactor(): Observable<SegundoFactorUsuario[]> {
    return this.http.get<SegundoFactorUsuario[]>(`${this.base}/getSegundoFactorUsuarios`, {
      context: new HttpContext().set(KEEP_ERROR_BODY, true)
    });
  }

  restablecerSegundoFactor(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.base}/restablecerSegundoFactor`, { id: sisuId }, {
      context: new HttpContext().set(KEEP_ERROR_BODY, true).set(EXPECTED_ERROR_STATUSES, [400, 404, 409])
    });
  }

  /**
   * odd/tasks/politica-clave-parametrizable.md T2 (S5): unlocks an account locked by failed passwords
   * (UsuariosDesbloqueoController.cs). Audited by the server; a superadmin account answers 403 (L17), the own account 400
   * (L8) and a database without F9-T2-SISU_BLOQUEO.sql 409 (T2b): the screen shows each server message, without a toast.
   */
  desbloquear(sisuId: number): Observable<{ message: string }> {
    return this.http.post<{ message: string }>(`${this.base}/desbloquearUsuario`, { id: sisuId }, {
      context: new HttpContext().set(KEEP_ERROR_BODY, true).set(EXPECTED_ERROR_STATUSES, [400, 403, 404, 409])
    });
  }
}
