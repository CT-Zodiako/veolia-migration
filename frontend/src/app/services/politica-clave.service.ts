import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';

/**
 * F2 Contraseñas seguras (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2).
 * Mirrors the server rules and messages of PoliticaClaveValidator.cs so the forms can show what is
 * missing before sending (RF-F2-6) and a strength indicator (RF-F2-7). It is only a help: the server
 * validates registro, cambio and restablecimiento and is the authority.
 * odd/tasks/politica-clave-parametrizable.md S1-S4: minimum length, minimum numbers and minimum special
 * characters (0 = none required), plus the failed attempts before the lockout (stored with the policy).
 */
export interface PoliticaClave {
  longitudMinima: number;
  minimoNumeros: number;
  minimoEspeciales: number;
  intentosBloqueo: number;
  longitudMinimaPiso: number;
  longitudMinimaTecho: number;
  intentosBloqueoMinimo: number;
  intentosBloqueoMaximo: number;
}

export type PoliticaClaveParametros = Pick<PoliticaClave, 'longitudMinima' | 'minimoNumeros' | 'minimoEspeciales' | 'intentosBloqueo'>;

export interface RequisitoClave {
  texto: string;
  cumple: boolean;
}

export interface FortalezaClave {
  nivel: 0 | 1 | 2 | 3;
  etiqueta: 'Débil' | 'Aceptable' | 'Buena' | 'Fuerte';
}

/** S1-S4 defaults, also used when the active policy cannot be read (the server still decides). */
export const POLITICA_CLAVE_POR_DEFECTO: PoliticaClave = {
  longitudMinima: 15,
  minimoNumeros: 3,
  minimoEspeciales: 3,
  intentosBloqueo: 3,
  longitudMinimaPiso: 10,
  longitudMinimaTecho: 72,
  intentosBloqueoMinimo: 1,
  intentosBloqueoMaximo: 10
};

const PREFIJO_RECHAZO = 'La contraseña no cumple la política de seguridad: ';
const DEFINICION_ESPECIAL = '(cualquier carácter que no sea letra ni número)';
const reglaLongitud = (n: number) => `debe tener al menos ${n} caracteres`;
const reglaNumeros = (n: number) => (n === 1 ? 'debe incluir al menos 1 número' : `debe incluir al menos ${n} números`);
const reglaEspeciales = (n: number) =>
  n === 1 ? `debe incluir al menos 1 carácter especial ${DEFINICION_ESPECIAL}` : `debe incluir al menos ${n} caracteres especiales ${DEFINICION_ESPECIAL}`;

// Same classification as .NET Rune.IsLetter / Rune.IsDigit, one code point at a time like the server (T1b: an emoji
// is 1 special; a lone surrogate is 1 special, as the server reads it as U+FFFD). The length stays in UTF-16 units
// like the server's string.Length.
const LETRA = /\p{L}/u;
const DIGITO = /\p{Nd}/u;

function caracteres(clave: string): string[] {
  return Array.from(clave);
}

const contarDigitos = (clave: string) => caracteres(clave).filter((c) => DIGITO.test(c)).length;
/** D3 default: anything that is not a letter or a digit. */
const contarEspeciales = (clave: string) => caracteres(clave).filter((c) => !LETRA.test(c) && !DIGITO.test(c)).length;

/** Unmet rules in the server order (length, numbers, special characters); empty when compliant. */
export function incumplimientosClave(clave: string | null | undefined, politica: PoliticaClave): string[] {
  const valor = clave ?? '';
  const incumplimientos: string[] = [];
  if (valor.length < politica.longitudMinima) incumplimientos.push(reglaLongitud(politica.longitudMinima));
  if (contarDigitos(valor) < politica.minimoNumeros) incumplimientos.push(reglaNumeros(politica.minimoNumeros));
  if (contarEspeciales(valor) < politica.minimoEspeciales) incumplimientos.push(reglaEspeciales(politica.minimoEspeciales));
  return incumplimientos;
}

/** Same message the server returns, or null when the password complies. */
export function mensajeRechazoClave(clave: string | null | undefined, politica: PoliticaClave): string | null {
  const incumplimientos = incumplimientosClave(clave, politica);
  return incumplimientos.length ? `${PREFIJO_RECHAZO}${incumplimientos.join('; ')}.` : null;
}

/** Active requirements with their counts and current state, for the live checklist (S8). */
export function requisitosClave(clave: string | null | undefined, politica: PoliticaClave): RequisitoClave[] {
  const valor = clave ?? '';
  const requisitos: RequisitoClave[] = [
    { texto: `Al menos ${politica.longitudMinima} caracteres`, cumple: valor.length >= politica.longitudMinima }
  ];
  if (politica.minimoNumeros > 0) {
    const texto = politica.minimoNumeros === 1 ? 'Al menos 1 número' : `Al menos ${politica.minimoNumeros} números`;
    requisitos.push({ texto, cumple: contarDigitos(valor) >= politica.minimoNumeros });
  }
  if (politica.minimoEspeciales > 0) {
    const texto = politica.minimoEspeciales === 1
      ? 'Al menos 1 carácter especial (no letra ni número)'
      : `Al menos ${politica.minimoEspeciales} caracteres especiales (no letra ni número)`;
    requisitos.push({ texto, cumple: contarEspeciales(valor) >= politica.minimoEspeciales });
  }
  return requisitos;
}

/** RF-F2-7: a non-compliant password is always "Débil"; extra length, mixed case and digit+special raise it. */
export function fortalezaClave(clave: string | null | undefined, politica: PoliticaClave): FortalezaClave {
  const valor = clave ?? '';
  if (!valor || incumplimientosClave(valor, politica).length) {
    return { nivel: 0, etiqueta: 'Débil' };
  }
  const extras = [
    valor.length >= politica.longitudMinima + 4,
    /\p{Lu}/u.test(valor) && /\p{Ll}/u.test(valor),
    contarDigitos(valor) > 0 && contarEspeciales(valor) > 0
  ].filter(Boolean).length;
  if (extras === 0) return { nivel: 1, etiqueta: 'Aceptable' };
  if (extras === 1) return { nivel: 2, etiqueta: 'Buena' };
  return { nivel: 3, etiqueta: 'Fuerte' };
}

@Injectable({ providedIn: 'root' })
export class PoliticaClaveService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = `${environment.apiBaseUrl}/api/v1/auth`;

  /** Active policy for the registro / cambio de contraseña forms (any signed-in user). */
  obtenerVigente(): Observable<PoliticaClave> {
    return this.http.get<PoliticaClave>(`${this.baseUrl}/politicaClave`);
  }

  /** Módulo de Seguridad screen load; the server answers 403 to non-superadmins. */
  obtenerAdmin(): Observable<PoliticaClave> {
    return this.http.get<PoliticaClave>(`${this.baseUrl}/seguridad/politicaClave`);
  }

  guardar(parametros: PoliticaClaveParametros): Observable<{ message: string; politica: PoliticaClave }> {
    return this.http.put<{ message: string; politica: PoliticaClave }>(`${this.baseUrl}/seguridad/politicaClave`, parametros);
  }
}
