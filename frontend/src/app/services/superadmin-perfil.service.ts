import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';

/**
 * F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6;
 * odd/tasks/seguridad.md S1, S4). Only a superadmin may call it (403 otherwise, on the server); the
 * server refuses to revoke the last active superadmin (409) and audits every grant and revocation.
 */
export interface UsuarioPerfil {
  sisuId: number;
  nombre: string;
  apellido: string;
  correo: string;
  activo: boolean;
  superAdmin: boolean;
}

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
}
