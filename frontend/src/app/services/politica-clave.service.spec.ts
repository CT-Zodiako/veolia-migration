import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import {
  POLITICA_CLAVE_POR_DEFECTO,
  PoliticaClave,
  PoliticaClaveService,
  fortalezaClave,
  incumplimientosClave,
  mensajeRechazoClave,
  requisitosClave
} from './politica-clave.service';

// F2 Contraseñas seguras (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2) with the counts of
// odd/tasks/politica-clave-parametrizable.md S1-S3 (defaults 15 characters, 3 numbers, 3 specials; 0 = none required).
// The frontend mirrors the server rules and messages (PoliticaClaveValidator.cs) as a help (RF-F2-6);
// the server stays authoritative. Fake test values only: runs of "a" plus digits and specials.

const PREFIJO = 'La contraseña no cumple la política de seguridad: ';
const DEF_ESPECIAL = '(cualquier carácter que no sea letra ni número)';
const LONGITUD_15 = 'debe tener al menos 15 caracteres';
const NUMEROS_3 = 'debe incluir al menos 3 números';
const ESPECIALES_3 = `debe incluir al menos 3 caracteres especiales ${DEF_ESPECIAL}`;
const a = (n: number) => 'a'.repeat(n);
const DEFECTO = POLITICA_CLAVE_POR_DEFECTO;
const pol = (longitudMinima: number, minimoNumeros: number, minimoEspeciales: number): PoliticaClave =>
  ({ ...DEFECTO, longitudMinima, minimoNumeros, minimoEspeciales });

describe('política de contraseñas (reglas compartidas con el servidor)', () => {
  it('defaults: 15 characters, 3 numbers, 3 specials, 3 attempts; limits 10..72 and 1..10', () => {
    expect(DEFECTO).toEqual({
      longitudMinima: 15,
      minimoNumeros: 3,
      minimoEspeciales: 3,
      intentosBloqueo: 3,
      longitudMinimaPiso: 10,
      longitudMinimaTecho: 72,
      intentosBloqueoMinimo: 1,
      intentosBloqueoMaximo: 10
    });
  });

  it('length: 14 characters rejected, 15 accepted', () => {
    expect(incumplimientosClave(a(8) + '123#$%', DEFECTO)).toEqual([LONGITUD_15]);
    expect(incumplimientosClave(a(9) + '123#$%', DEFECTO)).toEqual([]);
  });

  it('counts numbers and special characters: 2 rejected, 3 accepted', () => {
    expect(incumplimientosClave(a(10) + '12#$%', DEFECTO)).toEqual([NUMEROS_3]);
    expect(incumplimientosClave(a(10) + '123#$', DEFECTO)).toEqual([ESPECIALES_3]);
    expect(incumplimientosClave(a(9) + '123#$%', DEFECTO)).toEqual([]);
  });

  it('uses the singular for 1 and requires none for 0', () => {
    expect(incumplimientosClave(a(10), pol(10, 1, 1))).toEqual([
      'debe incluir al menos 1 número',
      `debe incluir al menos 1 carácter especial ${DEF_ESPECIAL}`
    ]);
    expect(incumplimientosClave(a(12), pol(12, 0, 0))).toEqual([]);
  });

  // D3: anything that is not a letter or digit is special; accented letters and ñ are letters.
  it.each([
    ['#', true], ['_', true], [' ', true], ['€', true], ['¿', true],
    ['ñ', false], ['É', false], ['z', false], ['7', false]
  ])('"%s" counts as special: %s', (caracter, especial) => {
    expect(incumplimientosClave(a(10) + '1' + caracter, pol(10, 1, 1)).length === 0).toBe(especial);
  });

  // T1b: digits and specials are counted per code point, like the server (Rune): an emoji is 1 special, a
  // supplementary digit (U+1D7D8) is 1 digit, and a lone surrogate is 1 special.
  it.each([
    ['😀', 0, 1, true], ['😀', 0, 2, false], ['😀😀', 0, 2, true], ['😀😀', 0, 3, false],
    ['\u{1D7D8}', 1, 0, true], ['\u{1D7D8}', 0, 1, false], ['\u{1D7D8}#', 1, 1, true],
    ['\uD83D', 0, 1, true], ['\uD83D', 0, 2, false]
  ])('counts "%s" per code point (numbers %i, specials %i): complies %s', (sufijo, numeros, especiales, cumple) => {
    expect(incumplimientosClave(a(10) + sufijo, pol(10, numeros as number, especiales as number)).length === 0).toBe(cumple);
  });

  it('builds the same Spanish message as the server, listing unmet rules in order with the counts', () => {
    expect(mensajeRechazoClave('Abcdefghij12!!', DEFECTO)).toBe(`${PREFIJO}${LONGITUD_15}; ${NUMEROS_3}; ${ESPECIALES_3}.`);
    expect(mensajeRechazoClave(a(12) + '123', DEFECTO)).toBe(`${PREFIJO}${ESPECIALES_3}.`);
    expect(mensajeRechazoClave(a(9) + '123#$%', DEFECTO)).toBeNull();
    expect(mensajeRechazoClave('', pol(12, 0, 0))).toBe(`${PREFIJO}debe tener al menos 12 caracteres.`);
  });

  it('lists the active requirements with their counts and state for the live checklist', () => {
    expect(requisitosClave(a(13) + '12', DEFECTO)).toEqual([
      { texto: 'Al menos 15 caracteres', cumple: true },
      { texto: 'Al menos 3 números', cumple: false },
      { texto: 'Al menos 3 caracteres especiales (no letra ni número)', cumple: false }
    ]);
    expect(requisitosClave('1#', pol(10, 1, 1))).toEqual([
      { texto: 'Al menos 10 caracteres', cumple: false },
      { texto: 'Al menos 1 número', cumple: true },
      { texto: 'Al menos 1 carácter especial (no letra ni número)', cumple: true }
    ]);
    expect(requisitosClave('', pol(10, 0, 0))).toEqual([{ texto: 'Al menos 10 caracteres', cumple: false }]);
  });

  // RF-F2-7: strength indicator; a password that breaks the policy is always "Débil".
  it('rates strength: Débil when non-compliant, then Aceptable / Buena / Fuerte', () => {
    expect(fortalezaClave(a(3), DEFECTO)).toEqual({ nivel: 0, etiqueta: 'Débil' });
    expect(fortalezaClave(a(9) + '123#$%', DEFECTO)).toEqual({ nivel: 2, etiqueta: 'Buena' });
    expect(fortalezaClave(a(10), pol(10, 0, 0))).toEqual({ nivel: 1, etiqueta: 'Aceptable' });
    expect(fortalezaClave('A' + a(12) + '123#$%', DEFECTO)).toEqual({ nivel: 3, etiqueta: 'Fuerte' });
  });
});

describe('PoliticaClaveService', () => {
  const url = `${environment.apiBaseUrl}/api/v1/auth`;
  const politica: PoliticaClave = { ...POLITICA_CLAVE_POR_DEFECTO, longitudMinima: 12, minimoNumeros: 0, minimoEspeciales: 2, intentosBloqueo: 5 };

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  });

  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('obtenerVigente reads GET auth/politicaClave', () => {
    let leida: PoliticaClave | undefined;
    TestBed.inject(PoliticaClaveService).obtenerVigente().subscribe((p) => (leida = p));

    const req = TestBed.inject(HttpTestingController).expectOne(`${url}/politicaClave`);
    expect(req.request.method).toBe('GET');
    req.flush(politica);
    expect(leida).toEqual(politica);
  });

  it('obtenerAdmin reads GET auth/seguridad/politicaClave', () => {
    TestBed.inject(PoliticaClaveService).obtenerAdmin().subscribe();

    const req = TestBed.inject(HttpTestingController).expectOne(`${url}/seguridad/politicaClave`);
    expect(req.request.method).toBe('GET');
    req.flush(politica);
  });

  it('guardar sends PUT auth/seguridad/politicaClave with the four parameters', () => {
    let respuesta: unknown;
    const parametros = { longitudMinima: 12, minimoNumeros: 0, minimoEspeciales: 2, intentosBloqueo: 5 };
    TestBed.inject(PoliticaClaveService).guardar(parametros).subscribe((r) => (respuesta = r));

    const req = TestBed.inject(HttpTestingController).expectOne(`${url}/seguridad/politicaClave`);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual(parametros);
    req.flush({ message: 'Política de contraseñas actualizada', politica });
    expect(respuesta).toEqual({ message: 'Política de contraseñas actualizada', politica });
  });
});
