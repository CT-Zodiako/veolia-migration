import { EstadoLlave, LlaveApi } from '../../services/llaves-api.service';

/**
 * odd/tasks/apikeys.md T4 (S3, S7, S8, S9): pure rules of the "Llaves de API" screen (artboard 02, cards per client).
 * The API returns a flat list of keys; the screen groups them by `cliente` and puts first the clients that need
 * attention: a rotation in progress, a key expiring within DIAS_AVISO days, or only an expired key.
 * A rotation has no field of its own in the contract (S9): two or more active keys of the same client mean that a new
 * key was issued and the previous one is still to be revoked.
 */
export const DIAS_AVISO = 30;

const DIA_MS = 86_400_000;

export type OpcionVencimiento = 'nunca' | '90' | '365' | 'fecha';

export type Atencion = 'cambio' | 'por-vencer' | 'vencida';

export interface CambioDeLlave {
  /** Newest active key: the one already delivered. */
  nueva: LlaveApi;
  /** Older active keys, still working until revoked. */
  anteriores: LlaveApi[];
}

export interface GrupoCliente {
  /** Name as written in the newest key. */
  nombre: string;
  descripcion: string | null;
  /** All keys of the client, newest first. */
  llaves: LlaveApi[];
  activas: LlaveApi[];
  /** Current key: the active one, or the expired one when none is active; null during a rotation or when all are revoked. */
  vigente: LlaveApi | null;
  cambio: CambioDeLlave | null;
  historial: LlaveApi[];
  atencion: Atencion | null;
  prioridad: number;
}

export interface EtiquetaEstado {
  texto: string;
  clase: string;
  icono: string | null;
}

const dos = (n: number) => String(n).padStart(2, '0');

/**
 * Reads the server timestamps ('AAAA-MM-DD', 'AAAA-MM-DDTHH:mm:ss[.fff]') as local time; values with an explicit zone
 * ('Z', '+hh:mm') keep their zone. `new Date('AAAA-MM-DD')` alone would read UTC and move the day.
 */
export function aFecha(valor: string | null | undefined): Date | null {
  if (!valor) return null;
  const partes = /^(\d{4})-(\d{2})-(\d{2})(?:[T ](\d{2}):(\d{2})(?::(\d{2}))?(?:\.\d+)?)?(Z|[+-]\d{2}:?\d{2})?$/.exec(valor.trim());
  if (!partes) {
    const d = new Date(valor);
    return isNaN(d.getTime()) ? null : d;
  }
  if (partes[7]) return new Date(valor);
  const [, a, m, d, h, mi, s] = partes;
  return new Date(+a, +m - 1, +d, +(h ?? 0), +(mi ?? 0), +(s ?? 0));
}

const sinHora = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate());

export function isoDia(d: Date): string {
  return `${d.getFullYear()}-${dos(d.getMonth() + 1)}-${dos(d.getDate())}`;
}

/** Calendar days from today to the date (negative: in the past). */
export function diasHasta(valor: string, hoy: Date): number {
  const fecha = aFecha(valor);
  return fecha ? Math.round((sinHora(fecha).getTime() - sinHora(hoy).getTime()) / DIA_MS) : 0;
}

export function formatoFecha(valor: string | null): string {
  const d = aFecha(valor);
  return d ? `${dos(d.getDate())}/${dos(d.getMonth() + 1)}/${d.getFullYear()}` : '';
}

export function formatoHora(valor: string | null): string {
  const d = aFecha(valor);
  return d ? `${dos(d.getHours())}:${dos(d.getMinutes())}` : '';
}

/** S3: value of `vence` for the chosen option (AAAA-MM-DD or null). */
export function vencimientoPara(opcion: OpcionVencimiento, fecha: string, hoy: Date): string | null {
  const d = sinHora(hoy);
  switch (opcion) {
    case 'nunca':
      return null;
    case '90':
      d.setDate(d.getDate() + 90);
      return isoDia(d);
    case '365':
      d.setFullYear(d.getFullYear() + 1);
      return isoDia(d);
    default:
      return fecha || null;
  }
}

export function porVencer(llave: LlaveApi, hoy: Date): boolean {
  return llave.estado === 'ACTIVA' && !!llave.vence && diasHasta(llave.vence, hoy) <= DIAS_AVISO;
}

export function etiquetaEstado(estado: EstadoLlave): EtiquetaEstado {
  switch (estado) {
    case 'REVOCADA':
      return { texto: 'Revocada', clase: 'st-revocada', icono: 'pi-ban' };
    case 'VENCIDA':
      return { texto: 'Vencida', clase: 'st-vencida', icono: 'pi-exclamation-triangle' };
    default:
      return { texto: 'Activa', clase: 'st-activa', icono: null };
  }
}

/** "Vence hoy" / "Vence mañana" / "Vence en N días". */
export function avisoVencimiento(llave: LlaveApi, hoy: Date): string {
  const n = llave.vence ? diasHasta(llave.vence, hoy) : 0;
  return n === 0 ? 'Vence hoy' : n === 1 ? 'Vence mañana' : `Vence en ${n} días`;
}

export function etiquetaVencimiento(llave: LlaveApi): string {
  if (!llave.vence) return 'Sin vencimiento';
  const fecha = formatoFecha(llave.vence);
  return llave.estado === 'VENCIDA' ? `Venció el ${fecha}` : fecha;
}

/** S8: last use written by APItarifasOCI. */
export function etiquetaUltimoUso(ultimoUso: string | null, hoy: Date): string {
  if (!ultimoUso) return 'Sin uso todavía';
  const n = -diasHasta(ultimoUso, hoy);
  if (n === 0) return `Hoy, ${formatoHora(ultimoUso)}`;
  if (n === 1) return `Ayer, ${formatoHora(ultimoUso)}`;
  return formatoFecha(ultimoUso);
}

/** Same, inside a sentence: "hoy a las 09:41", "el 30/10/2026", "todavía no registra consultas". */
export function fraseUltimoUso(ultimoUso: string | null, hoy: Date): string {
  if (!ultimoUso) return 'todavía no registra consultas';
  const n = -diasHasta(ultimoUso, hoy);
  if (n === 0) return `hoy a las ${formatoHora(ultimoUso)}`;
  if (n === 1) return `ayer a las ${formatoHora(ultimoUso)}`;
  return `el ${formatoFecha(ultimoUso)}`;
}

/** Remaining share (0–100) of the lifetime of a key with expiry; null without expiry. */
export function vidaRestante(llave: LlaveApi, hoy: Date): number | null {
  if (!llave.vence) return null;
  const total = Math.max(1, diasHasta(llave.vence, hoy) - diasHasta(llave.fechaCreacion, hoy));
  const resto = Math.max(0, diasHasta(llave.vence, hoy));
  return Math.min(100, Math.round((100 * resto) / total));
}

/** Length in UTF-8 bytes, the unit of the VARCHAR2 columns and of the server checks (an accented letter counts as 2). */
export function bytesUtf8(texto: string): number {
  return new TextEncoder().encode(texto ?? '').length;
}

export const prefijoVisible = (llave: { prefijo: string }) => `${llave.prefijo}…`;

export function claveCliente(cliente: string): string {
  return (cliente ?? '').trim().toLocaleLowerCase('es');
}

const masNueva = (a: LlaveApi, b: LlaveApi) =>
  (aFecha(b.fechaCreacion)?.getTime() ?? 0) - (aFecha(a.fechaCreacion)?.getTime() ?? 0) || b.id - a.id;

export function agruparPorCliente(llaves: LlaveApi[], hoy: Date): GrupoCliente[] {
  const porCliente = new Map<string, LlaveApi[]>();
  for (const llave of llaves ?? []) {
    const clave = claveCliente(llave.cliente);
    porCliente.set(clave, [...(porCliente.get(clave) ?? []), llave]);
  }

  return [...porCliente.values()]
    .map((lista) => {
      const ordenadas = [...lista].sort(masNueva);
      const activas = ordenadas.filter((k) => k.estado === 'ACTIVA');
      const cambio = activas.length > 1 ? { nueva: activas[0], anteriores: activas.slice(1) } : null;
      const vigente = cambio ? null : activas[0] ?? ordenadas.find((k) => k.estado === 'VENCIDA') ?? null;
      const historial = ordenadas.filter((k) => k !== vigente && !(cambio && activas.includes(k)));
      const atencion: Atencion | null = cambio
        ? 'cambio'
        : activas.some((k) => porVencer(k, hoy))
          ? 'por-vencer'
          : !activas.length && vigente
            ? 'vencida'
            : null;
      const prioridad = atencion === 'cambio' ? 0 : atencion === 'por-vencer' ? 1 : atencion === 'vencida' ? 2 : activas.length ? 3 : 4;
      return {
        nombre: ordenadas[0].cliente.trim(),
        descripcion: ordenadas[0].descripcion,
        llaves: ordenadas,
        activas,
        vigente,
        cambio,
        historial,
        atencion,
        prioridad
      };
    })
    .sort((a, b) => a.prioridad - b.prioridad || a.nombre.localeCompare(b.nombre, 'es'));
}

/** Initials of the avatar: first letters of the first two words, before any "—" or "(". */
export function iniciales(nombre: string): string {
  return nombre
    .replace(/[—(].*$/, '')
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((w) => w.charAt(0))
    .join('')
    .toUpperCase();
}
