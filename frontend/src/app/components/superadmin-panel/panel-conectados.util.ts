import { ConectadoUsuario, EstadoConectado } from '../../services/superadmin-panel.service';

/**
 * Pure helpers of the "Conectados ahora" card and side panel (odd/tasks/conectados.md T4, S2/S4/S7).
 * Timestamps of the API are ISO 8601 UTC; they are shown in the browser's local time.
 */

/** Number of system colours (--sis-0..2 of panel-conectados.component.css); the name always goes next to it. */
const COLORES_SISTEMA = 3;

export interface SistemaConectado {
  sistema: string;
  cantidad: number;
  activos: number;
  inactivos: number;
  /** 0..COLORES_SISTEMA-1: class s0/s1/s2. */
  color: number;
  /** Bar width against the busiest system, 0-100. */
  ancho: number;
}

export type FiltroEstado = '' | EstadoConectado;

const dos = (n: number) => String(n).padStart(2, '0');

/** Lowercase without accents, for the search. */
export function normalizar(texto: string | null | undefined): string {
  return (texto ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
}

/** "recién" under 5 s, then "hace 12 s", "hace 3 min", "hace 2 h 5 min". */
export function haceTexto(ms: number): string {
  const s = Math.max(0, Math.round(ms / 1000));
  if (s < 5) return 'recién';
  if (s < 60) return `hace ${s} s`;
  const m = Math.floor(s / 60);
  if (m < 60) return `hace ${m} min`;
  const h = Math.floor(m / 60);
  const resto = m % 60;
  return `hace ${h} h${resto ? ` ${resto} min` : ''}`;
}

/** HH:mm local. */
export function horaLocal(iso: string): string {
  const d = new Date(iso);
  return `${dos(d.getHours())}:${dos(d.getMinutes())}`;
}

/** dd/mm/aaaa HH:mm:ss local: the exact time shown on hover. */
export function fechaHoraExacta(iso: string): string {
  const d = new Date(iso);
  return `${dos(d.getDate())}/${dos(d.getMonth() + 1)}/${d.getFullYear()} ${horaLocal(iso)}:${dos(d.getSeconds())}`;
}

/** "Desde": HH:mm today, "ayer HH:mm" yesterday, "dd/mm HH:mm" before. */
export function desdeTexto(iso: string, ahora: number): string {
  const d = new Date(iso);
  const hoy = new Date(ahora);
  const ayer = new Date(hoy.getFullYear(), hoy.getMonth(), hoy.getDate() - 1);
  if (d.toDateString() === hoy.toDateString()) return horaLocal(iso);
  if (d.toDateString() === ayer.toDateString()) return `ayer ${horaLocal(iso)}`;
  return `${dos(d.getDate())}/${dos(d.getMonth() + 1)} ${horaLocal(iso)}`;
}

/** Two initials of the name (or of the e-mail when there is no name). */
export function iniciales(u: Pick<ConectadoUsuario, 'nombre' | 'correo'>): string {
  const base = (u.nombre ?? '').trim() || (u.correo ?? '').split('@')[0].replace(/[._-]+/g, ' ');
  return base
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((p) => p.charAt(0))
    .join('')
    .toUpperCase();
}

/** Per-system counts derived from `usuarios` (activos/inactivos included), busiest first, with a stable colour each. */
export function porSistemaDe(usuarios: ConectadoUsuario[]): SistemaConectado[] {
  const grupos = new Map<string, { cantidad: number; activos: number }>();
  for (const u of usuarios) {
    const g = grupos.get(u.sistema) ?? { cantidad: 0, activos: 0 };
    g.cantidad++;
    if (u.estado === 'ACTIVO') g.activos++;
    grupos.set(u.sistema, g);
  }
  const lista = [...grupos].sort(([a, x], [b, y]) => y.cantidad - x.cantidad || a.localeCompare(b, 'es'));
  const maximo = Math.max(1, ...lista.map(([, g]) => g.cantidad));
  return lista.map(([sistema, g], i) => ({
    sistema,
    cantidad: g.cantidad,
    activos: g.activos,
    inactivos: g.cantidad - g.activos,
    color: i % COLORES_SISTEMA,
    ancho: Math.round((g.cantidad / maximo) * 100)
  }));
}

/** "3 activos · 1 inactivo" (only the non-zero parts). */
export function detalleEstados(activos: number, inactivos: number): string {
  const partes: string[] = [];
  if (activos) partes.push(`${activos} ${activos === 1 ? 'activo' : 'activos'}`);
  if (inactivos) partes.push(`${inactivos} ${inactivos === 1 ? 'inactivo' : 'inactivos'}`);
  return partes.join(' · ');
}

/** Search (name or e-mail, without accents) and system filter; the estado filter is applied apart for its counts. */
export function filtrarConectados(usuarios: ConectadoUsuario[], busqueda: string, sistema: string): ConectadoUsuario[] {
  const q = normalizar(busqueda.trim());
  return usuarios.filter(
    (u) => (!q || normalizar(u.nombre).includes(q) || normalizar(u.correo).includes(q)) && (!sistema || u.sistema === sistema)
  );
}

/** The most recent activity first (the API already orders ACTIVO first, then by ultimaActividad desc). */
export function masRecientes(usuarios: ConectadoUsuario[], cantidad: number): ConectadoUsuario[] {
  return [...usuarios].sort((a, b) => Date.parse(b.ultimaActividad) - Date.parse(a.ultimaActividad)).slice(0, cantidad);
}
