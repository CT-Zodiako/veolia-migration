import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext, HttpHeaders } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES } from '../interceptors/http-context.tokens';
import type { CambioClaveObligatorio } from './auth.service';

export type EstadoSegundoFactor = 'SIN_ENROLAR' | 'PENDIENTE' | 'ACTIVO';

/** "segundoFactor" of a successful validate-credentials (odd/tasks/doble-factor.md L14). */
export interface PasoSegundoFactor {
  token: string;
  estado: EstadoSegundoFactor;
  requiereEnrolamiento: boolean;
  expiraEnSegundos: number;
}

export interface SegundoFactorEstado {
  estado: EstadoSegundoFactor;
  requiereEnrolamiento: boolean;
}

export interface SegundoFactorEnrolamiento {
  otpauthUri: string;
  claveManual: string;
}

export interface SegundoFactorComprobante {
  segundoFactorToken: string;
  expiraEnSegundos: number;
  codigosRecuperacionRestantes?: number;
}

export interface SegundoFactorActivado {
  codigosRecuperacion: string[];
  segundoFactorToken: string;
  expiraEnSegundos: number;
}

/**
 * odd/tasks/politica-clave-parametrizable.md T3b (L10 item 1): the password of this login must be changed, so the accepted
 * code (or recovery code) answers the change token instead of the proof. Read with `leerCambioClave` (auth.service).
 */
export interface SegundoFactorCambioClave {
  cambioClave: CambioClaveObligatorio;
  codigosRecuperacionRestantes?: number;
}

/** T3b: first enrolment code when the password must be changed: the recovery codes and the change token, no proof. */
export interface SegundoFactorActivadoCambioClave {
  codigosRecuperacion: string[];
  cambioClave: CambioClaveObligatorio;
}

/** Body of a step error: 400 CODIGO_INVALIDO/CODIGO_YA_USADO, 401 PASO_VENCIDO, 409 *, 429 BLOQUEADO. */
export interface SegundoFactorError {
  status: number;
  message: string;
  codigo: string;
  intentosRestantes?: number;
  segundosRestantes?: number;
}

export const CABECERA_PASO_SEGUNDO_FACTOR = 'x-segundo-factor-token';

/**
 * Second-factor login steps (odd/tasks/doble-factor.md T6 over T4). The pending token travels only in the
 * x-segundo-factor-token header; tokens, codes and the otpauth URI are never stored nor logged here.
 * Step errors are expected outcomes the login screen shows inline, so the error interceptor neither toasts
 * them nor replaces the body (EXPECTED_ERROR_STATUSES).
 */
@Injectable({ providedIn: 'root' })
export class SegundoFactorService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = `${environment.apiBaseUrl}/api/v1/auth/segundoFactor`;

  estado(token: string): Observable<SegundoFactorEstado> {
    return this.http.get<SegundoFactorEstado>(`${this.baseUrl}/estado`, this.opciones(token));
  }

  iniciarEnrolamiento(token: string): Observable<SegundoFactorEnrolamiento> {
    return this.http.post<SegundoFactorEnrolamiento>(`${this.baseUrl}/enrolamiento/iniciar`, {}, this.opciones(token));
  }

  confirmarEnrolamiento(token: string, codigoSecreto: string): Observable<SegundoFactorActivado | SegundoFactorActivadoCambioClave> {
    return this.http.post<SegundoFactorActivado | SegundoFactorActivadoCambioClave>(`${this.baseUrl}/enrolamiento/confirmar`, { codigoSecreto }, this.opciones(token));
  }

  verificar(token: string, codigoSecreto: string): Observable<SegundoFactorComprobante | SegundoFactorCambioClave> {
    return this.http.post<SegundoFactorComprobante | SegundoFactorCambioClave>(`${this.baseUrl}/verificar`, { codigoSecreto }, this.opciones(token));
  }

  recuperacion(token: string, codigoSecreto: string): Observable<SegundoFactorComprobante | SegundoFactorCambioClave> {
    return this.http.post<SegundoFactorComprobante | SegundoFactorCambioClave>(`${this.baseUrl}/recuperacion`, { codigoSecreto }, this.opciones(token));
  }

  private opciones(token: string) {
    return {
      headers: new HttpHeaders({ [CABECERA_PASO_SEGUNDO_FACTOR]: token }),
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, [400, 401, 409, 429])
    };
  }
}
