/**
 * Dependency-free QR Code encoder (ISO/IEC 18004, model 2) for the second-factor enrolment QR
 * (odd/tasks/doble-factor.md T6, S1). The otpauth URI carries the TOTP secret, so it is drawn in the browser
 * instead of being sent to an image service. Byte mode (UTF-8), error-correction level M, versions 1–40,
 * automatic mask by the standard penalty rules. Algorithm after Project Nayuki's reference implementation (MIT).
 */

// Error-correction level M: codewords per block and number of blocks, indexed by version (index 0 unused).
const ECC_POR_BLOQUE = [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28];
const BLOQUES = [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49];
const FORMATO_NIVEL_M = 0;

/** Module matrix (true = dark), row by row, without the quiet zone. */
export function generarQr(texto: string): boolean[][] {
  const datos = Array.from(new TextEncoder().encode(texto));
  let version = 1;
  for (; ; version++) {
    if (version > 40) throw new RangeError('El texto es demasiado largo para un código QR.');
    const bitsCuenta = version <= 9 ? 8 : 16;
    if (4 + bitsCuenta + datos.length * 8 <= codewordsDatos(version) * 8) break;
  }

  const bits: number[] = [];
  const agregar = (valor: number, largo: number) => { for (let i = largo - 1; i >= 0; i--) bits.push((valor >>> i) & 1); };
  agregar(0b0100, 4);
  agregar(datos.length, version <= 9 ? 8 : 16);
  datos.forEach(b => agregar(b, 8));
  const capacidad = codewordsDatos(version) * 8;
  agregar(0, Math.min(4, capacidad - bits.length));
  agregar(0, (8 - (bits.length % 8)) % 8);
  for (let relleno = 0xec; bits.length < capacidad; relleno ^= 0xec ^ 0x11) agregar(relleno, 8);

  const codewords: number[] = [];
  for (let i = 0; i < bits.length; i += 8) codewords.push(bits.slice(i, i + 8).reduce((acc, b) => (acc << 1) | b, 0));

  const qr = new Matriz(version);
  qr.dibujarPatrones();
  qr.dibujarCodewords(intercalarConEcc(codewords, version));

  let mejor = 0;
  let menorPenalidad = Infinity;
  for (let mascara = 0; mascara < 8; mascara++) {
    qr.aplicarMascara(mascara);
    qr.dibujarFormato(mascara);
    const penalidad = qr.penalidad();
    if (penalidad < menorPenalidad) {
      mejor = mascara;
      menorPenalidad = penalidad;
    }
    qr.aplicarMascara(mascara);
  }
  qr.aplicarMascara(mejor);
  qr.dibujarFormato(mejor);
  return qr.modulos;
}

/** SVG path data with one unit square per dark module (use with viewBox "-4 -4 n+8 n+8" for the quiet zone). */
export function qrSvgPath(modulos: boolean[][]): string {
  let d = '';
  modulos.forEach((fila, y) => fila.forEach((oscuro, x) => { if (oscuro) d += `M${x} ${y}h1v1h-1z`; }));
  return d;
}

function modulosCrudos(version: number): number {
  let total = (16 * version + 128) * version + 64;
  if (version >= 2) {
    const alineacion = Math.floor(version / 7) + 2;
    total -= (25 * alineacion - 10) * alineacion - 55;
    if (version >= 7) total -= 36;
  }
  return total;
}

function codewordsDatos(version: number): number {
  return Math.floor(modulosCrudos(version) / 8) - ECC_POR_BLOQUE[version] * BLOQUES[version];
}

function intercalarConEcc(datos: number[], version: number): number[] {
  const bloques = BLOQUES[version];
  const largoEcc = ECC_POR_BLOQUE[version];
  const totalCodewords = Math.floor(modulosCrudos(version) / 8);
  const cortos = bloques - (totalCodewords % bloques);
  const largoCorto = Math.floor(totalCodewords / bloques);
  const divisor = divisorRs(largoEcc);

  const partes: number[][] = [];
  for (let i = 0, k = 0; i < bloques; i++) {
    const dat = datos.slice(k, k + largoCorto - largoEcc + (i < cortos ? 0 : 1));
    k += dat.length;
    const ecc = restoRs(dat, divisor);
    if (i < cortos) dat.push(0);
    partes.push(dat.concat(ecc));
  }

  const resultado: number[] = [];
  for (let i = 0; i < partes[0].length; i++) {
    partes.forEach((bloque, j) => {
      if (i !== largoCorto - largoEcc || j >= cortos) resultado.push(bloque[i]);
    });
  }
  return resultado;
}

function multiplicarGf(x: number, y: number): number {
  let z = 0;
  for (let i = 7; i >= 0; i--) {
    z = (z << 1) ^ ((z >>> 7) * 0x11d);
    z ^= ((y >>> i) & 1) * x;
  }
  return z;
}

function divisorRs(grado: number): number[] {
  const resultado = new Array<number>(grado).fill(0);
  resultado[grado - 1] = 1;
  let raiz = 1;
  for (let i = 0; i < grado; i++) {
    for (let j = 0; j < grado; j++) {
      resultado[j] = multiplicarGf(resultado[j], raiz);
      if (j + 1 < grado) resultado[j] ^= resultado[j + 1];
    }
    raiz = multiplicarGf(raiz, 0x02);
  }
  return resultado;
}

function restoRs(datos: number[], divisor: number[]): number[] {
  const resultado = new Array<number>(divisor.length).fill(0);
  for (const b of datos) {
    const factor = b ^ (resultado.shift() as number);
    resultado.push(0);
    divisor.forEach((coef, i) => { resultado[i] ^= multiplicarGf(coef, factor); });
  }
  return resultado;
}

class Matriz {
  readonly tamano: number;
  readonly modulos: boolean[][];
  private readonly funcion: boolean[][];

  constructor(private readonly version: number) {
    this.tamano = version * 4 + 17;
    this.modulos = Array.from({ length: this.tamano }, () => new Array<boolean>(this.tamano).fill(false));
    this.funcion = Array.from({ length: this.tamano }, () => new Array<boolean>(this.tamano).fill(false));
  }

  private fijar(x: number, y: number, oscuro: boolean): void {
    this.modulos[y][x] = oscuro;
    this.funcion[y][x] = true;
  }

  dibujarPatrones(): void {
    const n = this.tamano;
    for (let i = 0; i < n; i++) {
      this.fijar(6, i, i % 2 === 0);
      this.fijar(i, 6, i % 2 === 0);
    }
    this.buscador(3, 3);
    this.buscador(n - 4, 3);
    this.buscador(3, n - 4);

    const pos = this.posicionesAlineacion();
    const ultimo = pos.length - 1;
    pos.forEach((px, i) => pos.forEach((py, j) => {
      if ((i === 0 && j === 0) || (i === 0 && j === ultimo) || (i === ultimo && j === 0)) return;
      for (let dy = -2; dy <= 2; dy++) {
        for (let dx = -2; dx <= 2; dx++) this.fijar(px + dx, py + dy, Math.max(Math.abs(dx), Math.abs(dy)) !== 1);
      }
    }));

    this.dibujarFormato(0);
    if (this.version >= 7) {
      let resto = this.version;
      for (let i = 0; i < 12; i++) resto = (resto << 1) ^ ((resto >>> 11) * 0x1f25);
      const bits = (this.version << 12) | resto;
      for (let i = 0; i < 18; i++) {
        const oscuro = ((bits >>> i) & 1) !== 0;
        const a = n - 11 + (i % 3);
        const b = Math.floor(i / 3);
        this.fijar(a, b, oscuro);
        this.fijar(b, a, oscuro);
      }
    }
  }

  private buscador(cx: number, cy: number): void {
    for (let dy = -4; dy <= 4; dy++) {
      for (let dx = -4; dx <= 4; dx++) {
        const x = cx + dx;
        const y = cy + dy;
        if (x < 0 || x >= this.tamano || y < 0 || y >= this.tamano) continue;
        const dist = Math.max(Math.abs(dx), Math.abs(dy));
        this.fijar(x, y, dist !== 2 && dist !== 4);
      }
    }
  }

  private posicionesAlineacion(): number[] {
    if (this.version === 1) return [];
    const cantidad = Math.floor(this.version / 7) + 2;
    const paso = this.version === 32 ? 26 : Math.ceil((this.version * 4 + 4) / (cantidad * 2 - 2)) * 2;
    const resultado = [6];
    for (let p = this.tamano - 7; resultado.length < cantidad; p -= paso) resultado.splice(1, 0, p);
    return resultado;
  }

  dibujarFormato(mascara: number): void {
    const datos = (FORMATO_NIVEL_M << 3) | mascara;
    let resto = datos;
    for (let i = 0; i < 10; i++) resto = (resto << 1) ^ ((resto >>> 9) * 0x537);
    const bits = ((datos << 10) | resto) ^ 0x5412;
    const bit = (i: number) => ((bits >>> i) & 1) !== 0;
    const n = this.tamano;
    for (let i = 0; i <= 5; i++) this.fijar(8, i, bit(i));
    this.fijar(8, 7, bit(6));
    this.fijar(8, 8, bit(7));
    this.fijar(7, 8, bit(8));
    for (let i = 9; i < 15; i++) this.fijar(14 - i, 8, bit(i));
    for (let i = 0; i < 8; i++) this.fijar(n - 1 - i, 8, bit(i));
    for (let i = 8; i < 15; i++) this.fijar(8, n - 15 + i, bit(i));
    this.fijar(8, n - 8, true);
  }

  dibujarCodewords(datos: number[]): void {
    const n = this.tamano;
    let i = 0;
    for (let derecha = n - 1; derecha >= 1; derecha -= 2) {
      if (derecha === 6) derecha = 5;
      for (let vert = 0; vert < n; vert++) {
        for (let j = 0; j < 2; j++) {
          const x = derecha - j;
          const subiendo = ((derecha + 1) & 2) === 0;
          const y = subiendo ? n - 1 - vert : vert;
          if (!this.funcion[y][x] && i < datos.length * 8) {
            this.modulos[y][x] = ((datos[i >>> 3] >>> (7 - (i & 7))) & 1) !== 0;
            i++;
          }
        }
      }
    }
  }

  /** XOR is its own inverse: applying the same mask twice restores the matrix. */
  aplicarMascara(mascara: number): void {
    for (let y = 0; y < this.tamano; y++) {
      for (let x = 0; x < this.tamano; x++) {
        if (this.funcion[y][x]) continue;
        let invertir: boolean;
        switch (mascara) {
          case 0: invertir = (x + y) % 2 === 0; break;
          case 1: invertir = y % 2 === 0; break;
          case 2: invertir = x % 3 === 0; break;
          case 3: invertir = (x + y) % 3 === 0; break;
          case 4: invertir = (Math.floor(x / 3) + Math.floor(y / 2)) % 2 === 0; break;
          case 5: invertir = ((x * y) % 2) + ((x * y) % 3) === 0; break;
          case 6: invertir = (((x * y) % 2) + ((x * y) % 3)) % 2 === 0; break;
          default: invertir = (((x + y) % 2) + ((x * y) % 3)) % 2 === 0; break;
        }
        if (invertir) this.modulos[y][x] = !this.modulos[y][x];
      }
    }
  }

  /** ISO 18004 §7.8.3 penalty: runs (N1), 2×2 blocks (N2), finder-like patterns (N3), dark balance (N4). */
  penalidad(): number {
    const n = this.tamano;
    const m = this.modulos;
    const leer = (i: number, k: number, horizontal: boolean) => (horizontal ? m[i][k] : m[k][i]);
    const patron = [true, false, true, true, true, false, true, false, false, false, false];
    let total = 0;

    for (const horizontal of [true, false]) {
      for (let i = 0; i < n; i++) {
        let largo = 1;
        for (let k = 1; k <= n; k++) {
          if (k < n && leer(i, k, horizontal) === leer(i, k - 1, horizontal)) {
            largo++;
          } else {
            if (largo >= 5) total += 3 + (largo - 5);
            largo = 1;
          }
        }
        for (let k = 0; k + 11 <= n; k++) {
          let directo = true;
          let inverso = true;
          for (let t = 0; t < 11; t++) {
            const v = leer(i, k + t, horizontal);
            if (v !== patron[t]) directo = false;
            if (v !== patron[10 - t]) inverso = false;
          }
          if (directo) total += 40;
          if (inverso) total += 40;
        }
      }
    }

    for (let y = 0; y < n - 1; y++) {
      for (let x = 0; x < n - 1; x++) {
        const c = m[y][x];
        if (c === m[y][x + 1] && c === m[y + 1][x] && c === m[y + 1][x + 1]) total += 3;
      }
    }

    const oscuros = m.reduce((acc, fila) => acc + fila.filter(Boolean).length, 0);
    const k = Math.ceil(Math.abs(oscuros * 20 - n * n * 10) / (n * n)) - 1;
    return total + Math.max(0, k) * 10;
  }
}
