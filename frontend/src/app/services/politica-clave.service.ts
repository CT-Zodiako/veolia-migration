import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';

/**
 * F2 Contraseñas seguras (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2).
 * Mirrors the server rules and messages of PoliticaClaveValidator.cs so the forms can show what is
 * missing before sending (RF-F2-6) and a strength indicator (RF-F2-7). It is only a help: the server
 * validates registro, cambio and restablecimiento and is the authority.
 */
export interface PoliticaClave {
  longitudMinima: number;
  exigirNumeros: boolean;
  exigirEspecial: boolean;
  longitudMinimaPiso: number;
  longitudMinimaTecho: number;
}

export type PoliticaClaveParametros = Pick<PoliticaClave, 'longitudMinima' | 'exigirNumeros' | 'exigirEspecial'>;

export interface RequisitoClave {
  texto: string;
  cumple: boolean;
}

export interface FortalezaClave {
  nivel: 0 | 1 | 2 | 3;
  etiqueta: 'Débil' | 'Aceptable' | 'Buena' | 'Fuerte';
}

/** Doc defaults, also used when the active policy cannot be read (the server still decides). */
export const POLITICA_CLAVE_POR_DEFECTO: PoliticaClave = {
  longitudMinima: 10,
  exigirNumeros: true,
  exigirEspecial: true,
  longitudMinimaPiso: 10,
  longitudMinimaTecho: 72
};

const PREFIJO_RECHAZO = 'La contraseña no cumple la política de seguridad: ';
const REGLA_NUMERO = 'debe incluir al menos un número';
const REGLA_ESPECIAL = 'debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número)';
const reglaLongitud = (n: number) => `debe tener al menos ${n} caracteres`;

// Same classification as .NET char.IsLetter / char.IsDigit, one UTF-16 unit at a time like the server.
const LETRA = /\p{L}/u;
const DIGITO = /\p{Nd}/u;

function caracteres(clave: string): string[] {
  return Array.from({ length: clave.length }, (_, i) => clave.charAt(i));
}

const tieneDigito = (clave: string) => caracteres(clave).some((c) => DIGITO.test(c));
/** D3 default: anything that is not a letter or a digit. */
const tieneEspecial = (clave: string) => caracteres(clave).some((c) => !LETRA.test(c) && !DIGITO.test(c));

/** Unmet rules in the server order (length, number, special character); empty when compliant. */
export function incumplimientosClave(clave: string | null | undefined, politica: PoliticaClave): string[] {
  const valor = clave ?? '';
  const incumplimientos: string[] = [];
  if (valor.length < politica.longitudMinima) incumplimientos.push(reglaLongitud(politica.longitudMinima));
  if (politica.exigirNumeros && !tieneDigito(valor)) incumplimientos.push(REGLA_NUMERO);
  if (politica.exigirEspecial && !tieneEspecial(valor)) incumplimientos.push(REGLA_ESPECIAL);
  return incumplimientos;
}

/** Same message the server returns, or null when the password complies. */
export function mensajeRechazoClave(clave: string | null | undefined, politica: PoliticaClave): string | null {
  const incumplimientos = incumplimientosClave(clave, politica);
  return incumplimientos.length ? `${PREFIJO_RECHAZO}${incumplimientos.join('; ')}.` : null;
}

/** Active requirements with their current state, for the live checklist. */
export function requisitosClave(clave: string | null | undefined, politica: PoliticaClave): RequisitoClave[] {
  const valor = clave ?? '';
  const requisitos: RequisitoClave[] = [
    { texto: `Al menos ${politica.longitudMinima} caracteres`, cumple: valor.length >= politica.longitudMinima }
  ];
  if (politica.exigirNumeros) requisitos.push({ texto: 'Al menos un número', cumple: tieneDigito(valor) });
  if (politica.exigirEspecial) {
    requisitos.push({ texto: 'Al menos un carácter especial (no letra ni número)', cumple: tieneEspecial(valor) });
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
    tieneDigito(valor) && tieneEspecial(valor)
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

  /** Módulo de Seguridad screen load; the server answers 403 to non-admins. */
  obtenerAdmin(): Observable<PoliticaClave> {
    return this.http.get<PoliticaClave>(`${this.baseUrl}/seguridad/politicaClave`);
  }

  guardar(parametros: PoliticaClaveParametros): Observable<{ message: string; politica: PoliticaClave }> {
    return this.http.put<{ message: string; politica: PoliticaClave }>(`${this.baseUrl}/seguridad/politicaClave`, parametros);
  }
}
