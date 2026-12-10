import { PanelCalendario, PanelConsulta } from '../../services/superadmin-panel.service';

/**
 * Pure helpers of the superadmin panel (odd/tasks/superadmin-panel.md T3, S2, S3, S5; artboard
 * design/superadmin-panel/03-tablero-referencia.html): period and quick-range math, validation messages,
 * card variation text, the 53 x 7 heatmap and the Spanish date texts. Days are AAAA-MM-DD strings and
 * date-times AAAA-MM-DDTHH:mm:ss (the stored wall-clock values the API returns).
 */

export type RangoRapido = 'hoy' | '7d' | '30d' | 'mes';

export const RANGOS_RAPIDOS: ReadonlyArray<{ clave: RangoRapido; etiqueta: string }> = [
  { clave: 'hoy', etiqueta: 'Hoy' },
  { clave: '7d', etiqueta: 'Últimos 7 días' },
  { clave: '30d', etiqueta: 'Últimos 30 días' },
  { clave: 'mes', etiqueta: 'Este mes' }
];

/** Longest query period, inclusive days (PanelPeriodo.MaxDias). */
export const MAX_DIAS = 92;
/** Heatmap weeks (PanelPeriodo.SemanasCalendario). */
export const SEMANAS = 53;

const MES = ['ene', 'feb', 'mar', 'abr', 'may', 'jun', 'jul', 'ago', 'sep', 'oct', 'nov', 'dic'];
const MES_L = ['enero', 'febrero', 'marzo', 'abril', 'mayo', 'junio', 'julio', 'agosto', 'septiembre', 'octubre', 'noviembre', 'diciembre'];
export const DIA = ['lun', 'mar', 'mié', 'jue', 'vie', 'sáb', 'dom'];
export const DIA_L = ['lunes', 'martes', 'miércoles', 'jueves', 'viernes', 'sábado', 'domingo'];

// ---------- dates ----------

export const dos = (n: number): string => String(n).padStart(2, '0');

export function aIso(fecha: Date): string {
  return `${fecha.getFullYear()}-${dos(fecha.getMonth() + 1)}-${dos(fecha.getDate())}`;
}

export function deIso(iso: string): Date {
  const [y, m, d] = iso.slice(0, 10).split('-').map(Number);
  return new Date(y, m - 1, d);
}

export function sumarDias(iso: string, dias: number): string {
  const fecha = deIso(iso);
  fecha.setDate(fecha.getDate() + dias);
  return aIso(fecha);
}

/** Calendar days from `a` to `b` (b - a). */
export function diasEntre(a: string, b: string): number {
  return Math.round((deIso(b).getTime() - deIso(a).getTime()) / 86400000);
}

/** Weekday with Monday = 0 … Sunday = 6. */
export function diaSemana(iso: string): number {
  return (deIso(iso).getDay() + 6) % 7;
}

/** HH:mm of a date-time. */
export function horaDe(fechaHora: string): string {
  return fechaHora.slice(11, 16);
}

/** First day inside the 12-month retention (C# AddMonths(-12): 29 Feb falls back to 28 Feb). */
export function retencionDe(hoy: string): string {
  const [y, m, d] = hoy.split('-').map(Number);
  const ultimo = new Date(y - 1, m, 0).getDate();
  return `${y - 1}-${dos(m)}-${dos(Math.min(d, ultimo))}`;
}

/** Monday 52 weeks before the current week: the first heatmap cell. */
export function inicioCalendario(hoy: string): string {
  return sumarDias(hoy, -diaSemana(hoy) - 7 * (SEMANAS - 1));
}

export function rangoRapido(clave: RangoRapido, hoy: string): { desde: string; hasta: string } {
  switch (clave) {
    case 'hoy': return { desde: hoy, hasta: hoy };
    case '7d': return { desde: sumarDias(hoy, -6), hasta: hoy };
    case '30d': return { desde: sumarDias(hoy, -29), hasta: hoy };
    case 'mes': return { desde: hoy.slice(0, 8) + '01', hasta: hoy };
  }
}

/** The quick range matching the dates ('' for a custom range); "Hoy" wins over "Este mes" on the 1st. */
export function rangoRapidoDe(desde: string, hasta: string, hoy: string): RangoRapido | '' {
  const encontrado = RANGOS_RAPIDOS.find(({ clave }) => {
    const r = rangoRapido(clave, hoy);
    return r.desde === desde && r.hasta === hasta;
  });
  return encontrado?.clave ?? '';
}

/** Artboard messages, checked in the artboard order; '' when the query is valid. */
export function validarConsulta(
  c: { desde: string; hasta: string; horaDesde: number; horaHasta: number },
  hoy: string,
  retencion: string
): string {
  if (!c.desde || !c.hasta) return 'Elija la fecha inicial y la final.';
  if (c.desde < retencion) return `El registro de accesos guarda 12 meses: elija una fecha desde el ${fCorta(retencion)}.`;
  if (c.hasta > hoy) return 'La fecha final no puede ser posterior a hoy.';
  if (c.desde > c.hasta) return 'La fecha inicial debe ser anterior o igual a la final.';
  if (diasEntre(c.desde, c.hasta) + 1 > MAX_DIAS) return `El rango máximo es de ${MAX_DIAS} días.`;
  if (c.horaDesde > c.horaHasta) return 'La hora inicial debe ser anterior o igual a la final.';
  return '';
}

// ---------- texts ----------

export const fmt = (n: number): string => n.toLocaleString('es-CO');
export const cap = (t: string): string => (t ? t[0].toUpperCase() + t.slice(1) : t);

export function fCorta(iso: string): string {
  const f = deIso(iso);
  return `${DIA[diaSemana(iso)]} ${f.getDate()} ${MES[f.getMonth()]} ${f.getFullYear()}`;
}

export function fCortaSinAnio(iso: string): string {
  const f = deIso(iso);
  return `${DIA[diaSemana(iso)]} ${f.getDate()} ${MES[f.getMonth()]}`;
}

export function fLarga(iso: string): string {
  const f = deIso(iso);
  return `${DIA_L[diaSemana(iso)]} ${f.getDate()} de ${MES_L[f.getMonth()]} de ${f.getFullYear()}`;
}

export function mesCorto(iso: string): string {
  return MES[deIso(iso).getMonth()];
}

export function txtIngresos(n: number): string {
  return n === 0 ? 'Sin ingresos' : n === 1 ? '1 ingreso' : `${fmt(n)} ingresos`;
}

/** "Sistema · tipo · período" line of the query card (artboard etiquetaRango). */
export function etiquetaRango(c: PanelConsulta, nombreSistema: string | null, hoy: string, horaCorte: string): string {
  const a = deIso(c.desde);
  const b = deIso(c.hasta);
  const fb = `${b.getDate()} de ${MES_L[b.getMonth()]} de ${b.getFullYear()}`;
  let t: string;
  if (c.desde === c.hasta) {
    t = c.hasta === hoy ? `hoy hasta las ${horaCorte}` : `el ${fLarga(c.hasta)}`;
  } else {
    const otroAnio = a.getFullYear() !== b.getFullYear();
    const otroMes = otroAnio || a.getMonth() !== b.getMonth();
    t = `del ${a.getDate()}${otroMes ? ' de ' + MES_L[a.getMonth()] : ''}${otroAnio ? ' de ' + a.getFullYear() : ''} al ${fb}`;
  }
  if (c.horaDesde !== 0 || c.horaHasta !== 23) {
    t += `, de ${dos(c.horaDesde)}:00 a ${dos(c.horaHasta)}:59`;
  }
  const sistema = c.sistema === null ? 'Todos los sistemas' : (nombreSistema ?? `Sistema ${c.sistema}`);
  const tipo = c.tipoUsuario === 'superadmin' ? ' · superadministradores' : c.tipoUsuario === 'normal' ? ' · sin perfil superadmin' : '';
  return `${sistema}${tipo} · ${cap(t)}`;
}

/** Last part of etiquetaRango (the period alone), used by the card subtitles. */
export function periodoDe(etiqueta: string): string {
  return etiqueta.split(' · ').pop() ?? etiqueta;
}

export interface Variacion {
  texto: string;
  clase: 'good' | 'bad' | 'nd' | '';
  flecha: 'up' | 'dn' | null;
}

/**
 * Card variation (S2). `pct` is the server's rounded percent (null without a previous period or when it
 * was 0). `subirEsBueno` colors the arrow: true (logins, users), false (failures), null (audit, neutral).
 */
export function variacion(total: number, anterior: number | null, pct: number | null, subirEsBueno: boolean | null): Variacion {
  if (anterior === null || anterior === undefined) return { texto: 'Sin datos del período anterior', clase: 'nd', flecha: null };
  if (anterior === 0) return { texto: total === 0 ? 'Sin cambio' : 'Antes: 0', clase: 'nd', flecha: null };
  if (pct === null || pct === 0) return { texto: 'Sin cambio', clase: '', flecha: null };
  const sube = pct > 0;
  return {
    texto: `${sube ? '+' : '−'}${Math.abs(pct)} %`,
    clase: subirEsBueno === null ? '' : sube === subirEsBueno ? 'good' : 'bad',
    flecha: sube ? 'up' : 'dn'
  };
}

/** "vs. …" subtitle with the previous figure; '' when there is no previous figure to show. */
export function textoComparacion(
  valorAnterior: number | null,
  periodo: { dias: number; soloHoy: boolean },
  anterior: { desde: string } | null,
  generado: string
): string {
  if (!anterior || !valorAnterior) return '';
  const comp = periodo.soloHoy
    ? `vs. ${fCortaSinAnio(anterior.desde)} hasta las ${horaDe(generado)}`
    : periodo.dias === 1 ? 'vs. el día anterior' : `vs. los ${periodo.dias} días anteriores`;
  return `${comp} (${fmt(valorAnterior)})`;
}

/** "hace 12 min" / "ayer, 17:05" / "lun 16 nov, 09:03" relative to the server time. */
export function hace(fecha: string, ahora: string): string {
  const dia = fecha.slice(0, 10);
  const hoy = ahora.slice(0, 10);
  if (dia === hoy) {
    const min = Math.floor((new Date(ahora).getTime() - new Date(fecha).getTime()) / 60000);
    if (min < 1) return 'hace un momento';
    if (min < 60) return `hace ${min} min`;
    const h = Math.floor(min / 60);
    return `hace ${h} ${h === 1 ? 'hora' : 'horas'}`;
  }
  if (dia === sumarDias(hoy, -1)) return `ayer, ${horaDe(fecha)}`;
  return `${fCortaSinAnio(dia)}, ${horaDe(fecha)}`;
}

/** Password changes never show a value, even if one was stored (PanelController.Evento(AuditoriaFila)). */
export function esValorOculto(fila: { tipo: string; campo: string | null }): boolean {
  return fila.tipo === 'CLAVE_CAMBIADA' || fila.tipo === 'CLAVE_RESTABLECIDA' || (fila.campo ?? '').toLowerCase() === 'contraseña';
}

/**
 * Spanish labels of the access events (backend LogAccesoEventos.Etiqueta, which labels the panel feed's tipoEtiqueta;
 * the access-list rows carry only the code). odd/tasks/conectados.md L11.
 */
const ETIQUETAS_EVENTO_ACCESO: Readonly<Record<string, string>> = {
  LOGIN: 'Ingreso',
  LOGOUT: 'Salida',
  SEGUNDO_FACTOR: 'Código de doble factor',
  SEGUNDO_FACTOR_ACTIVADO: 'Doble factor activado',
  SEGUNDO_FACTOR_DESACTIVADO: 'Doble factor desactivado',
  SEGUNDO_FACTOR_RESTABLECIDO: 'Doble factor restablecido',
  CODIGOS_REGENERADOS: 'Códigos de recuperación regenerados',
  CODIGO_RECUPERACION: 'Código de recuperación usado',
  BLOQUEO_SEGUNDO_FACTOR: 'Bloqueo por códigos fallidos',
  // odd/tasks/politica-clave-parametrizable.md T2 (S4).
  BLOQUEO_CUENTA: 'Cuenta bloqueada por contraseñas fallidas',
  // odd/tasks/politica-clave-parametrizable.md T3 (S6).
  CAMBIO_CLAVE_OBLIGATORIO: 'Cambio obligatorio de contraseña'
};

/** Label of an access event; an unknown code is shown in words ("EVENTO_NUEVO" -> "Evento nuevo"), never raw. */
export function etiquetaEventoAcceso(evento: string | null | undefined): string {
  const codigo = evento ?? '';
  if (Object.prototype.hasOwnProperty.call(ETIQUETAS_EVENTO_ACCESO, codigo)) return ETIQUETAS_EVENTO_ACCESO[codigo];
  const texto = codigo.split(/[_\s]+/).filter(Boolean).join(' ').toLowerCase();
  return texto ? texto.charAt(0).toUpperCase() + texto.slice(1) : 'Evento';
}

// ---------- heatmap (S3) ----------

export interface CeldaMapa {
  indice: number;
  fecha: string;
  /** Week column 0..52. */
  semana: number;
  /** Weekday row, Monday = 0. */
  dia: number;
  ingresos: number;
  nivel: number;
  /** Before the 12-month retention: no data. */
  fuera: boolean;
  /** After today (rest of the current week). */
  futuro: boolean;
  hoy: boolean;
}

export interface MapaCalor {
  celdas: CeldaMapa[];
  meses: Array<{ etiqueta: string; semana: number }>;
  maximo: number;
  total: number;
}

/** Level 0..4: 0 without logins, then quarters of the busiest day. */
export function nivelDe(n: number, maximo: number): number {
  return n <= 0 ? 0 : Math.min(4, 1 + Math.floor((n / Math.max(1, maximo)) * 4));
}

/** "a to b" logins of a legend level, for its tooltip. */
export function rangoNivel(nivel: number, maximo: number): string {
  if (nivel === 0) return '0';
  const mx = Math.max(1, maximo);
  const lo = Math.max(1, Math.ceil(((nivel - 1) * mx) / 4));
  const hi = nivel === 4 ? mx : Math.ceil((nivel * mx) / 4) - 1;
  return lo >= hi ? String(lo) : `${lo} a ${hi}`;
}

/** 53 x 7 cells from the calendar's Monday; days after `fin` are future, days flagged by the API are out of retention. */
export function construirMapa(cal: PanelCalendario): MapaCalor {
  const porFecha = new Map(cal.dias.map((d) => [d.fecha, d]));
  const maximo = cal.maximo ?? Math.max(0, ...cal.dias.map((d) => d.ingresos));
  const celdas: CeldaMapa[] = [];
  for (let i = 0; i < SEMANAS * 7; i++) {
    const fecha = sumarDias(cal.inicio, i);
    const dato = porFecha.get(fecha);
    const futuro = fecha > cal.fin;
    const fuera = !futuro && (dato?.fueraDeRetencion ?? fecha < cal.retencion);
    const ingresos = futuro || fuera ? 0 : dato?.ingresos ?? 0;
    celdas.push({ indice: i, fecha, semana: Math.floor(i / 7), dia: i % 7, ingresos, nivel: nivelDe(ingresos, maximo), fuera, futuro, hoy: fecha === cal.fin });
  }

  const meses: Array<{ etiqueta: string; semana: number; mes: number }> = [];
  for (let s = 0; s < SEMANAS; s++) {
    const mes = deIso(celdas[s * 7].fecha).getMonth();
    if (!meses.length || meses[meses.length - 1].mes !== mes) meses.push({ etiqueta: MES[mes], semana: s, mes });
  }
  if (meses.length > 1 && meses[1].semana - meses[0].semana < 3) meses.shift();

  return { celdas, meses: meses.map(({ etiqueta, semana }) => ({ etiqueta, semana })), maximo, total: cal.total };
}

/** Average logins of that weekday over the calendar (excluding today and days out of retention). */
export function tipicoDe(mapa: MapaCalor, dia: number): number {
  const xs = mapa.celdas.filter((c) => c.dia === dia && !c.fuera && !c.futuro && !c.hoy);
  return xs.length ? Math.round(xs.reduce((t, c) => t + c.ingresos, 0) / xs.length) : 0;
}
