import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES } from '../interceptors/http-context.tokens';

/**
 * F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6;
 * odd/tasks/seguridad.md S1, S4). Only a superadmin may call it (403 otherwise, on the server); the
 * server refuses to revoke the last active superadmin (409) and audits every grant and revocation.
 * T8b (S6, L57 "Desde Superadministradores"): it also resets the password of, and deactivates or
 * reactivates, superadmin accounts; normal accounts stay with the admins in Usuarios (400).
 */
export interface UsuarioPerfil {
  sisuId: number;
  nombre: string;
  apellido: string;
  correo: string;
  activo: boolean;
  superAdmin: boolean;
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
