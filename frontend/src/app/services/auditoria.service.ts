import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, map } from 'rxjs';
import { environment } from '../../environments/environment';

/**
 * F5 Auditoría (docs/requerimientos-seguridad-accesos.md §7 RF-F5-10, RF-F5-11; odd/tasks/seguridad.md S4).
 * Read-only: the audit is insert-only. Every endpoint answers only superadmins (403 otherwise, checked
 * on the server); the token is added by authTokenInterceptor.
 */
export interface AuditoriaFiltro {
  /** AAAA-MM-DD, inclusive; '' = sin límite. */
  desde: string;
  /** AAAA-MM-DD, inclusive; '' = sin límite. */
  hasta: string;
  /** Parte del correo de quien hizo el cambio; '' = todos. */
  usuario: string;
  /** Código del tipo de cambio; '' = todos. */
  tipo: string;
}

export interface AuditoriaFila {
  id: number;
  /** AAAA-MM-DDTHH:mm:ss, hora del servidor de base de datos. */
  fecha: string;
  tipo: string;
  tipoEtiqueta: string;
  actorSisuId: number;
  actorCorreo: string | null;
  objetivoSisuId: number | null;
  objetivoCorreo: string | null;
  campo: string;
  valorAnterior: string | null;
  valorNuevo: string | null;
}

export interface AuditoriaPagina {
  filas: AuditoriaFila[];
  total: number;
  pagina: number;
  tamanoPagina: number;
}

export interface AuditoriaTipo {
  codigo: string;
  etiqueta: string;
}

/** KPI cards: every row the filters match (not just a page). */
export interface AuditoriaResumen {
  total: number;
  /** Distinct users who made the changes. */
  actores: number;
  /** Distinct affected users (role and password-policy changes have none). */
  afectados: number;
  /** Count per change type present, most frequent first (equal counts by code). */
  tipos: (AuditoriaTipo & { cantidad: number })[];
}

@Injectable({ providedIn: 'root' })
export class AuditoriaService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/api/v1/auth/auditoria`;

  consultar(filtro: AuditoriaFiltro, pagina: number, tamanoPagina: number): Observable<AuditoriaPagina> {
    const params = this.params(filtro).set('pagina', String(pagina)).set('tamanoPagina', String(tamanoPagina));
    return this.http.get<AuditoriaPagina>(this.url, { params });
  }

  exportar(filtro: AuditoriaFiltro): Observable<{ archivo: Blob; truncado: boolean }> {
    return this.http
      .get(`${this.url}/exportar`, { params: this.params(filtro), responseType: 'blob', observe: 'response' })
      .pipe(map((response) => ({
        archivo: response.body ?? new Blob([]),
        truncado: response.headers.get('X-Auditoria-Truncado') === 'true'
      })));
  }

  /** KPI summary of the same filtered set as consultar (one aggregate on the server). */
  resumen(filtro: AuditoriaFiltro): Observable<AuditoriaResumen> {
    return this.http.get<AuditoriaResumen>(`${this.url}/resumen`, { params: this.params(filtro) });
  }

  /** Change types with their Spanish labels, defined once on the server. */
  tipos(): Observable<AuditoriaTipo[]> {
    return this.http.get<AuditoriaTipo[]>(`${this.url}/tipos`);
  }

  private params(filtro: AuditoriaFiltro): HttpParams {
    let params = new HttpParams();
    for (const clave of ['desde', 'hasta', 'usuario', 'tipo'] as const) {
      const valor = (filtro[clave] ?? '').trim();
      if (valor) {
        params = params.set(clave, valor);
      }
    }
    return params;
  }
}
