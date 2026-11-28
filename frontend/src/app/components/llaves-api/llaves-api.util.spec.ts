import { LlaveApi } from '../../services/llaves-api.service';
import {
  agruparPorCliente,
  bytesUtf8,
  diasHasta,
  etiquetaEstado,
  etiquetaUltimoUso,
  etiquetaVencimiento,
  porVencer,
  vencimientoPara
} from './llaves-api.util';

// odd/tasks/apikeys.md T4 (S3, S7, S8, S9): cards per client of the chosen artboard 02. The API returns a flat list of
// keys; the screen groups them by `cliente` and puts first the clients that need attention.

const HOY = new Date(2026, 10, 27, 10, 30);

function llave(p: Partial<LlaveApi> & Pick<LlaveApi, 'id' | 'cliente'>): LlaveApi {
  return {
    descripcion: null,
    prefijo: `ato_Pref${p.id}xxx`.slice(0, 12),
    fechaCreacion: '2026-01-10T09:00:00',
    creadoPor: 'admin@veolia.com',
    vence: null,
    revocada: false,
    fechaRevocacion: null,
    revocadaPor: null,
    motivoRevocacion: null,
    ultimoUso: null,
    estado: 'ACTIVA',
    ...p
  };
}

describe('llaves-api.util', () => {
  describe('vencimientoPara (S3: Sin vencimiento / 90 días / 1 año / Fecha)', () => {
    it.each([
      ['nunca', '', null],
      ['90', '', '2027-02-25'],
      ['365', '', '2027-11-27'],
      ['fecha', '2027-03-15', '2027-03-15'],
      ['fecha', '', null]
    ] as const)('%s → %s', (opcion, fecha, esperado) => {
      expect(vencimientoPara(opcion, fecha, HOY)).toBe(esperado);
    });
  });

  // L13 A4: the server limits are UTF-8 bytes; an accented letter counts as 2.
  it('measures text in UTF-8 bytes', () => {
    expect(bytesUtf8('Tunja')).toBe(5);
    expect(bytesUtf8('Alcaldía')).toBe(9);
    expect(bytesUtf8('')).toBe(0);
  });

  it('counts calendar days to a date, without the time', () => {
    expect(diasHasta('2026-11-27T23:59:00', HOY)).toBe(0);
    expect(diasHasta('2026-11-28', HOY)).toBe(1);
    expect(diasHasta('2026-12-27T00:00:00', HOY)).toBe(30);
    expect(diasHasta('2026-11-20T08:00:00', HOY)).toBe(-7);
  });

  it('flags an active key that expires within 30 days, never an expired or revoked one', () => {
    expect(porVencer(llave({ id: 1, cliente: 'A', vence: '2026-12-27' }), HOY)).toBe(true);
    expect(porVencer(llave({ id: 1, cliente: 'A', vence: '2026-12-28' }), HOY)).toBe(false);
    expect(porVencer(llave({ id: 1, cliente: 'A', vence: null }), HOY)).toBe(false);
    expect(porVencer(llave({ id: 1, cliente: 'A', vence: '2026-12-01', estado: 'REVOCADA', revocada: true }), HOY)).toBe(false);
    expect(porVencer(llave({ id: 1, cliente: 'A', vence: '2026-11-01', estado: 'VENCIDA' }), HOY)).toBe(false);
  });

  it.each([
    ['ACTIVA', 'Activa', 'st-activa'],
    ['VENCIDA', 'Vencida', 'st-vencida'],
    ['REVOCADA', 'Revocada', 'st-revocada']
  ] as const)('labels the state %s as "%s"', (estado, texto, clase) => {
    expect(etiquetaEstado(estado)).toEqual(expect.objectContaining({ texto, clase }));
  });

  it('shows "Sin uso todavía" for a key never used, and today/yesterday with the time (S8)', () => {
    expect(etiquetaUltimoUso(null, HOY)).toBe('Sin uso todavía');
    expect(etiquetaUltimoUso('2026-11-27T09:41:00', HOY)).toBe('Hoy, 09:41');
    expect(etiquetaUltimoUso('2026-11-26T22:10:00', HOY)).toBe('Ayer, 22:10');
    expect(etiquetaUltimoUso('2026-10-30T16:22:00', HOY)).toBe('30/10/2026');
  });

  it('describes the expiry: none, a date, or the date it expired', () => {
    expect(etiquetaVencimiento(llave({ id: 1, cliente: 'A' }))).toBe('Sin vencimiento');
    expect(etiquetaVencimiento(llave({ id: 1, cliente: 'A', vence: '2027-11-24T00:00:00' }))).toBe('24/11/2027');
    expect(etiquetaVencimiento(llave({ id: 1, cliente: 'A', vence: '2026-10-31', estado: 'VENCIDA' }))).toBe('Venció el 31/10/2026');
  });

  describe('agruparPorCliente', () => {
    const LLAVES: LlaveApi[] = [
      // Stable client: one active key without expiry.
      llave({ id: 1, cliente: 'Portal web', fechaCreacion: '2026-03-12T10:18:00', ultimoUso: '2026-11-27T09:41:00' }),
      // Expiring within 30 days.
      llave({ id: 2, cliente: 'App móvil', fechaCreacion: '2025-12-09T17:35:00', vence: '2026-12-09' }),
      llave({ id: 7, cliente: 'App móvil', fechaCreacion: '2024-12-10T10:00:00', estado: 'REVOCADA', revocada: true,
        fechaRevocacion: '2025-12-09T17:40:00', revocadaPor: 'otro@veolia.com', motivoRevocacion: 'Renovación anual' }),
      // Rotation pending: two active keys of the same client.
      llave({ id: 3, cliente: 'ERP SAP', fechaCreacion: '2026-11-24T15:02:00', vence: '2027-11-24' }),
      llave({ id: 9, cliente: 'ERP SAP', fechaCreacion: '2025-12-20T09:00:00', vence: '2026-12-20' }),
      // Expired, no active key.
      llave({ id: 4, cliente: 'Consultora Andina', fechaCreacion: '2026-08-02T09:12:00', vence: '2026-10-31', estado: 'VENCIDA' }),
      // Revoked only.
      llave({ id: 6, cliente: 'Interventoría', fechaCreacion: '2025-07-01T08:30:00', estado: 'REVOCADA', revocada: true,
        fechaRevocacion: '2026-06-30T08:15:00' })
    ];

    it('makes one card per client and puts first the ones that need attention', () => {
      const grupos = agruparPorCliente(LLAVES, HOY);
      expect(grupos.map((g) => g.nombre)).toEqual(['ERP SAP', 'App móvil', 'Consultora Andina', 'Portal web', 'Interventoría']);
      expect(grupos.map((g) => g.atencion)).toEqual(['cambio', 'por-vencer', 'vencida', null, null]);
    });

    it('groups case- and space-insensitively and keeps the newest name and description', () => {
      const grupos = agruparPorCliente([
        llave({ id: 1, cliente: 'portal web ', fechaCreacion: '2025-01-01T00:00:00', descripcion: 'vieja' }),
        llave({ id: 2, cliente: 'Portal Web', fechaCreacion: '2026-01-01T00:00:00', descripcion: 'nueva', estado: 'REVOCADA', revocada: true })
      ], HOY);
      expect(grupos).toHaveLength(1);
      expect(grupos[0].nombre).toBe('Portal Web');
      expect(grupos[0].descripcion).toBe('nueva');
      expect(grupos[0].llaves.map((k) => k.id)).toEqual([2, 1]);
    });

    it('shows a rotation in progress: the newest active key is the new one, the older active ones are to revoke', () => {
      const erp = agruparPorCliente(LLAVES, HOY).find((g) => g.nombre === 'ERP SAP')!;
      expect(erp.cambio?.nueva.id).toBe(3);
      expect(erp.cambio?.anteriores.map((k) => k.id)).toEqual([9]);
      expect(erp.vigente).toBeNull();
      expect(erp.historial).toEqual([]);
    });

    it('takes the active key as current and the rest as history', () => {
      const app = agruparPorCliente(LLAVES, HOY).find((g) => g.nombre === 'App móvil')!;
      expect(app.vigente?.id).toBe(2);
      expect(app.cambio).toBeNull();
      expect(app.historial.map((k) => k.id)).toEqual([7]);
    });

    it('shows an expired key as current when no key is active, and nothing current when all are revoked', () => {
      const grupos = agruparPorCliente(LLAVES, HOY);
      expect(grupos.find((g) => g.nombre === 'Consultora Andina')!.vigente?.id).toBe(4);
      const interventoria = grupos.find((g) => g.nombre === 'Interventoría')!;
      expect(interventoria.vigente).toBeNull();
      expect(interventoria.historial.map((k) => k.id)).toEqual([6]);
    });

    it('returns no groups for no keys', () => {
      expect(agruparPorCliente([], HOY)).toEqual([]);
    });
  });
});
