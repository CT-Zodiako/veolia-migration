import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES } from '../interceptors/http-context.tokens';

/**
 * odd/tasks/apikeys.md T4 (S1, S3, S5, S8, S9): API keys that the clients of APItarifasOCI send in `X-Api-Key`.
 * Superadmin only (403 otherwise, checked on the server); the token is added by authTokenInterceptor.
 * Veolia stores only the SHA-256 of each key: the full key (`llave`) comes back once, in the issue answer, and the
 * screen keeps it only in memory while the delivery modal is open.
 */
export type EstadoLlave = 'ACTIVA' | 'VENCIDA' | 'REVOCADA';

export interface LlaveApi {
  id: number;
  cliente: string;
  descripcion: string | null;
  /** First 12 characters of the key, e.g. `ato_AbC1d2E3`. */
  prefijo: string;
  fechaCreacion: string;
  /** E-mail of the superadmin who issued it. */
  creadoPor: string | null;
  /** null = no expiry. */
  vence: string | null;
  revocada: boolean;
  fechaRevocacion: string | null;
  revocadaPor: string | null;
  motivoRevocacion: string | null;
  /** Written by APItarifasOCI (S8); null = never used. */
  ultimoUso: string | null;
  estado: EstadoLlave;
}

export interface EmitirLlave {
  cliente: string;
  descripcion: string | null;
  /** AAAA-MM-DD in the future, or null for no expiry (S3). */
  vence: string | null;
}

export interface LlaveEmitida {
  id: number;
  /** Full key: shown once, never stored. */
  llave: string;
  prefijo: string;
  cliente: string;
  vence: string | null;
}

/** The screen shows these answers in its own form or dialog, without the global toast. */
const RESPUESTAS_DE_PANTALLA_EMITIR = [400];
const RESPUESTAS_DE_PANTALLA_REVOCAR = [400, 404, 409];

@Injectable({ providedIn: 'root' })
export class LlavesApiService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/api/v1/auth/apikeys`;

  listar(): Observable<LlaveApi[]> {
    return this.http.get<LlaveApi[]>(this.url);
  }

  emitir(datos: EmitirLlave): Observable<LlaveEmitida> {
    return this.http.post<LlaveEmitida>(this.url, datos, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_EMITIR)
    });
  }

  /** 200 {message}; 404 unknown key, 409 already revoked (both with {message}). */
  revocar(id: number, motivo: string | null): Observable<{ message?: string } | null> {
    return this.http.post<{ message?: string } | null>(`${this.url}/${id}/revocar`, { motivo }, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, RESPUESTAS_DE_PANTALLA_REVOCAR)
    });
  }
}
