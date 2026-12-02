import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, map } from 'rxjs';
import { environment } from '../../environments/environment';

/**
 * F4 Logs de acceso (docs/requerimientos-seguridad-accesos.md §6 RF-F4-7..9, odd/tasks/seguridad.md S3).
 * Read-only: the log is insert-only, there is nothing to edit or delete. Both endpoints answer only
 * superadmins (403 otherwise, checked on the server); the token is added by authTokenInterceptor.
 */
export interface LogsAccesoFiltro {
  /** AAAA-MM-DD, inclusive; '' = sin límite. */
  desde: string;
  /** AAAA-MM-DD, inclusive; '' = sin límite. */
  hasta: string;
  /** Parte del correo; '' = todos. */
  usuario: string;
  /** 'EXITOSO' | 'FALLIDO' | '' (todos). */
  resultado: string;
}

export interface LogAccesoFila {
  id: number;
  /** AAAA-MM-DDTHH:mm:ss, hora del servidor de base de datos. */
  fecha: string;
  evento: string;
  resultado: string;
  motivo: string | null;
  motivoEtiqueta: string | null;
  sisuId: number | null;
  correo: string | null;
  superAdmin: boolean;
  idSistema: number | null;
  ip: string | null;
  userAgent: string | null;
}

export interface LogsAccesoPagina {
  filas: LogAccesoFila[];
  total: number;
  pagina: number;
  tamanoPagina: number;
}

/**
 * KPI cards (GET logsAcceso/resumen): counted on the server over every row the filters match, not only the page.
 * fallidos = every failed event (login, second-factor and recovery codes, lockouts); bloqueos = second-factor
 * lockouts; usuarios = distinct accounts (an unknown e-mail is not one); ips = distinct client IPs.
 */
export interface LogsAccesoResumen {
  total: number;
  ingresosExitosos: number;
  fallidos: number;
  bloqueos: number;
  usuarios: number;
  ips: number;
}

export interface LogsAccesoExportacion {
  archivo: Blob;
  /** The server capped the export (more rows matched than it sends). */
  truncado: boolean;
}

@Injectable({ providedIn: 'root' })
export class LogsAccesoService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/api/v1/auth/logsAcceso`;

  consultar(filtro: LogsAccesoFiltro, pagina: number, tamanoPagina: number): Observable<LogsAccesoPagina> {
    const params = this.params(filtro).set('pagina', String(pagina)).set('tamanoPagina', String(tamanoPagina));
    return this.http.get<LogsAccesoPagina>(this.url, { params });
  }

  resumir(filtro: LogsAccesoFiltro): Observable<LogsAccesoResumen> {
    return this.http.get<LogsAccesoResumen>(`${this.url}/resumen`, { params: this.params(filtro) });
  }

  exportar(filtro: LogsAccesoFiltro): Observable<LogsAccesoExportacion> {
    return this.http
      .get(`${this.url}/exportar`, { params: this.params(filtro), responseType: 'blob', observe: 'response' })
      .pipe(map((response) => ({
        archivo: response.body ?? new Blob([]),
        truncado: response.headers.get('X-Logs-Truncado') === 'true'
      })));
  }

  private params(filtro: LogsAccesoFiltro): HttpParams {
    let params = new HttpParams();
    for (const clave of ['desde', 'hasta', 'usuario', 'resultado'] as const) {
      const valor = (filtro[clave] ?? '').trim();
      if (valor) {
        params = params.set(clave, valor);
      }
    }
    return params;
  }
}
