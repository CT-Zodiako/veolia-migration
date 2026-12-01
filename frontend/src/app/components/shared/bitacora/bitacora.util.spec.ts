import { VENTANA_RAFAGA_MS, agruparPorDia, agruparRafagas, nombreSistema, relativoHoy, textoRafaga, tituloDia } from './bitacora.util';

// Shared bitácora helpers (odd/tasks/control-bitacora.md T1, S2; artboard design/control-tablas/02-bitacora-por-dia.html).

interface Fila { id: number; fecha: string; clave: string | null }
const fila = (id: number, fecha: string, clave: string | null = 'ana|LOGIN|FALLIDO|CLAVE'): Fila => ({ id, fecha, clave });
const ids = (grupos: Fila[][]) => grupos.map((g) => g.map((f) => f.id));
const porClave = (f: Fila) => f.clave;

describe('bitacora.util', () => {
  describe('agruparPorDia', () => {
    it('groups rows by their local day, keeping the server order (newest first)', () => {
      const filas = [fila(4, '2026-12-01T09:42:18'), fila(3, '2026-12-01T00:00:00'), fila(2, '2026-11-30T23:59:59'), fila(1, '2026-11-24T08:00:00')];

      const dias = agruparPorDia(filas, '2026-12-01');

      expect(dias.map((d) => d.dia)).toEqual(['2026-12-01', '2026-11-30', '2026-11-24']);
      expect(dias.map((d) => d.filas.map((f) => f.id))).toEqual([[4, 3], [2], [1]]);
      expect(dias.map((d) => d.titulo)).toEqual(['Hoy · martes 1 de diciembre', 'Ayer · lunes 30 de noviembre', 'Martes 24 de noviembre de 2026']);
    });

    it('returns no days for no rows', () => {
      expect(agruparPorDia([], '2026-12-01')).toEqual([]);
    });
  });

  it('titles today, yesterday (across a month) and older days', () => {
    expect(tituloDia('2026-12-01', '2026-12-01')).toBe('Hoy · martes 1 de diciembre');
    expect(tituloDia('2026-11-30', '2026-12-01')).toBe('Ayer · lunes 30 de noviembre');
    expect(tituloDia('2025-12-31', '2026-12-01')).toBe('Miércoles 31 de diciembre de 2025');
  });

  describe('agruparRafagas', () => {
    it('uses a 5-minute window between consecutive attempts', () => {
      expect(VENTANA_RAFAGA_MS).toBe(5 * 60 * 1000);
    });

    it('collapses consecutive rows with the same key into one burst', () => {
      const filas = [fila(3, '2026-12-01T09:38:02'), fila(2, '2026-12-01T09:37:40'), fila(1, '2026-12-01T09:37:21')];

      expect(ids(agruparRafagas(filas, porClave))).toEqual([[3, 2, 1]]);
    });

    it('splits at the window boundary: a gap of exactly the window starts a new line, one second less does not', () => {
      const filas = [fila(3, '2026-12-01T09:10:00'), fila(2, '2026-12-01T09:05:01'), fila(1, '2026-12-01T09:00:01')];

      expect(ids(agruparRafagas(filas, porClave))).toEqual([[3, 2], [1]]);
    });

    it('measures the gap between neighbours, not from the first attempt', () => {
      const filas = [fila(3, '2026-12-01T09:08:00'), fila(2, '2026-12-01T09:04:00'), fila(1, '2026-12-01T09:00:00')];

      expect(ids(agruparRafagas(filas, porClave))).toEqual([[3, 2, 1]]);
    });

    it('takes the window as a parameter', () => {
      const filas = [fila(2, '2026-12-01T09:00:30'), fila(1, '2026-12-01T09:00:00')];

      expect(ids(agruparRafagas(filas, porClave, 30_000))).toEqual([[2], [1]]);
      expect(ids(agruparRafagas(filas, porClave, 30_001))).toEqual([[2, 1]]);
    });

    it('never groups rows with another key, a null key, or that are not consecutive', () => {
      const filas = [
        fila(6, '2026-12-01T09:00:06', 'ana'),
        fila(5, '2026-12-01T09:00:05', 'luis'),
        fila(4, '2026-12-01T09:00:04', 'ana'),
        fila(3, '2026-12-01T09:00:03', null),
        fila(2, '2026-12-01T09:00:02', null),
        fila(1, '2026-12-01T09:00:01', 'ana')
      ];

      expect(ids(agruparRafagas(filas, porClave))).toEqual([[6], [5], [4], [3], [2], [1]]);
    });
  });

  it('describes a burst as "N veces en X s" from the newest to the oldest attempt', () => {
    expect(textoRafaga([fila(3, '2026-12-01T09:38:02'), fila(2, '2026-12-01T09:37:40'), fila(1, '2026-12-01T09:37:21')])).toBe('3 veces en 41 s');
    expect(textoRafaga([fila(2, '2026-12-01T09:38:02'), fila(1, '2026-12-01T09:38:02')])).toBe('2 veces en 0 s');
    expect(textoRafaga([fila(2, '2026-12-01T09:39:07'), fila(1, '2026-12-01T09:38:02')])).toBe('2 veces en 1 min 5 s');
  });

  it('gives a relative time only for today (the day header already names other days)', () => {
    expect(relativoHoy('2026-12-01T09:42:18', '2026-12-01T09:46:00')).toBe('hace 3 min');
    expect(relativoHoy('2026-12-01T07:12:00', '2026-12-01T09:46:00')).toBe('hace 2 horas');
    expect(relativoHoy('2026-11-30T23:59:00', '2026-12-01T09:46:00')).toBe('');
  });

  // The list APIs return only the system id: the name comes from allSistemas; an unknown id keeps its number.
  it('names a system from the loaded names, or "Sistema N" when its name is unknown', () => {
    const nombres = new Map([[1, 'VEO-REGULATOR'], [2, 'SUI853']]);

    expect(nombreSistema(1, nombres)).toBe('VEO-REGULATOR');
    expect(nombreSistema(9, nombres)).toBe('Sistema 9');
    expect(nombreSistema(2, new Map())).toBe('Sistema 2');
  });
});
