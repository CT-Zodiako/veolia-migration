import { aIso, cap, dos, fLarga, hace, sumarDias } from '../../superadmin-panel/superadmin-panel.util';

/**
 * Pure helpers of the shared bitácora (odd/tasks/control-bitacora.md T1, S2; artboard
 * design/control-tablas/02-bitacora-por-dia.html). Rows carry `fecha` as the stored wall-clock
 * AAAA-MM-DDTHH:mm:ss the API returns; days are AAAA-MM-DD.
 */

/** Longest gap between two consecutive attempts of one burst (artboard: "menos de 5 minutos"). */
export const VENTANA_RAFAGA_MS = 5 * 60 * 1000;

export interface DiaBitacora<T> {
  /** AAAA-MM-DD. */
  dia: string;
  /** "Hoy · martes 1 de diciembre", "Ayer · …" or "Martes 24 de noviembre de 2026". */
  titulo: string;
  filas: T[];
}

/** Rows grouped by their local day, in the order the server sent them (newest first). */
export function agruparPorDia<T extends { fecha: string }>(filas: T[], hoy: string): DiaBitacora<T>[] {
  const dias = new Map<string, T[]>();
  for (const fila of filas) {
    const dia = fila.fecha.slice(0, 10);
    dias.set(dia, [...(dias.get(dia) ?? []), fila]);
  }
  return Array.from(dias, ([dia, filasDia]) => ({ dia, titulo: tituloDia(dia, hoy), filas: filasDia }));
}

export function tituloDia(dia: string, hoy: string): string {
  const largo = fLarga(dia);
  if (dia === hoy) return `Hoy · ${sinAnio(largo)}`;
  if (dia === sumarDias(hoy, -1)) return `Ayer · ${sinAnio(largo)}`;
  return cap(largo);
}

const sinAnio = (fechaLarga: string): string => fechaLarga.replace(/ de \d{4}$/, '');

/**
 * Consecutive rows with the same non-null `clave` (e.g. account + event + result + reason of a failed
 * attempt) less than `ventanaMs` apart collapse into one group; a null key never groups.
 */
export function agruparRafagas<T extends { fecha: string }>(
  filas: T[],
  clave: (fila: T) => string | null,
  ventanaMs = VENTANA_RAFAGA_MS
): T[][] {
  const grupos: T[][] = [];
  for (const fila of filas) {
    const grupo = grupos[grupos.length - 1];
    const previa = grupo?.[grupo.length - 1];
    const k = clave(fila);
    if (previa && k !== null && clave(previa) === k && Math.abs(ms(previa.fecha) - ms(fila.fecha)) < ventanaMs) {
      grupo.push(fila);
    } else {
      grupos.push([fila]);
    }
  }
  return grupos;
}

/** "3 veces en 41 s" / "2 veces en 1 min 5 s": from the newest to the oldest attempt of the burst. */
export function textoRafaga(grupo: { fecha: string }[]): string {
  const seg = Math.round(Math.abs(ms(grupo[0].fecha) - ms(grupo[grupo.length - 1].fecha)) / 1000);
  const duracion = seg < 60 ? `${seg} s` : `${Math.floor(seg / 60)} min ${seg % 60} s`;
  return `${grupo.length} veces en ${duracion}`;
}

/** "hace 3 min" for today's rows; '' for other days, whose header already names the day. */
export function relativoHoy(fecha: string, ahora: string): string {
  return fecha.slice(0, 10) === ahora.slice(0, 10) ? hace(fecha, ahora) : '';
}

/** A system's name from the allSistemas names (the list APIs return only its id); "Sistema N" when unknown. */
export function nombreSistema(id: number, nombres: ReadonlyMap<number, string>): string {
  return nombres.get(id) || `Sistema ${id}`;
}

/** The browser's wall-clock now as AAAA-MM-DDTHH:mm:ss (the list APIs send no server time). */
export function ahoraLocal(): string {
  const d = new Date();
  return `${aIso(d)}T${dos(d.getHours())}:${dos(d.getMinutes())}:${dos(d.getSeconds())}`;
}

const ms = (fecha: string): number => new Date(fecha).getTime();
