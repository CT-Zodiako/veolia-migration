import { generarQr, qrSvgPath } from './qr-code';

// odd/tasks/doble-factor.md T6, S1: the enrolment QR is drawn in the browser from the otpauth URI the API
// returns (no QR library, no image request carrying the secret). These tests pin the ISO/IEC 18004 structure;
// the exact matrix for URI_EJEMPLO was checked once against an independent encoder and a camera decoder.
const URI_EJEMPLO = 'otpauth://totp/Veolia:ana.rojas@veolia.com?secret=JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP&issuer=Veolia';

function finderEn(m: boolean[][], fila: number, col: number): boolean {
  for (let dy = 0; dy < 7; dy++) {
    for (let dx = 0; dx < 7; dx++) {
      const dist = Math.max(Math.abs(dx - 3), Math.abs(dy - 3));
      if (m[fila + dy][col + dx] !== (dist !== 2)) return false;
    }
  }
  return true;
}

// Format information (ISO 18004 §7.9): 15 bits around the top-left finder, BCH protected and masked with 0x5412.
function leerFormato(m: boolean[][]): { nivel: number; mascara: number } {
  let bits = 0;
  const pos: Array<[number, number]> = [[8, 0], [8, 1], [8, 2], [8, 3], [8, 4], [8, 5], [8, 7], [8, 8], [7, 8], [5, 8], [4, 8], [3, 8], [2, 8], [1, 8], [0, 8]];
  pos.forEach(([x, y], i) => { if (m[y][x]) bits |= 1 << i; });
  const datos = (bits ^ 0x5412) >>> 10;
  return { nivel: datos >>> 3, mascara: datos & 7 };
}

function huella(m: boolean[][]): string {
  let h = 0x811c9dc5;
  for (const fila of m) for (const v of fila) { h ^= v ? 1 : 0; h = Math.imul(h, 0x01000193) >>> 0; }
  return h.toString(16);
}

describe('generarQr (dependency-free QR for the otpauth URI)', () => {
  it('builds a square matrix of 4·version+17 modules with the three finder patterns', () => {
    const m = generarQr(URI_EJEMPLO);
    const n = m.length;
    expect(m.every((f: boolean[]) => f.length === n)).toBe(true);
    expect((n - 17) % 4).toBe(0);
    expect(finderEn(m, 0, 0)).toBe(true);
    expect(finderEn(m, 0, n - 7)).toBe(true);
    expect(finderEn(m, n - 7, 0)).toBe(true);
  });

  it('draws the timing patterns between the finders', () => {
    const m = generarQr(URI_EJEMPLO);
    for (let i = 8; i < m.length - 8; i++) {
      expect(m[6][i]).toBe(i % 2 === 0);
      expect(m[i][6]).toBe(i % 2 === 0);
    }
  });

  it('declares error-correction level M in the format information', () => {
    expect(leerFormato(generarQr(URI_EJEMPLO)).nivel).toBe(0);
  });

  it('grows the version with the URI length (long e-mail addresses still fit)', () => {
    const corto = generarQr('otpauth://totp/Veolia:a@b.co?secret=ABCD&issuer=Veolia').length;
    const largo = generarQr(`otpauth://totp/Veolia:${'x'.repeat(120)}@veolia.com?secret=${'A'.repeat(32)}&issuer=Veolia`).length;
    expect(largo).toBeGreaterThan(corto);
  });

  it('is deterministic and matches the matrix verified against an independent encoder', () => {
    const m = generarQr(URI_EJEMPLO);
    expect(m.length).toBe(41);
    expect(huella(m)).toBe(huella(generarQr(URI_EJEMPLO)));
    expect(huella(m)).toBe(HUELLA_VERIFICADA);
  });

  it('encodes UTF-8 bytes (accented e-mail labels)', () => {
    expect(() => generarQr('otpauth://totp/Veolia:andrés@veolia.com?secret=ABCD&issuer=Veolia')).not.toThrow();
  });

  it('rejects data beyond the largest QR version', () => {
    expect(() => generarQr('x'.repeat(5000))).toThrow();
  });
});

describe('qrSvgPath', () => {
  it('emits one unit square per dark module', () => {
    const m = [[true, false], [false, true]];
    expect(qrSvgPath(m)).toBe('M0 0h1v1h-1zM1 1h1v1h-1z');
  });
});

// Checked once (T6): equal to python-qrcode's matrix with the same mask (3) and decoded back to URI_EJEMPLO by OpenCV.
const HUELLA_VERIFICADA = 'c8d1076d';
