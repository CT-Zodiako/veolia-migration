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

// F2 Contraseñas seguras (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2).
// The frontend mirrors the server rules and messages (PoliticaClaveValidator.cs) as a help (RF-F2-6);
// the server stays authoritative. Fake test values only: runs of "a" plus "1" and "#".

const PREFIJO = 'La contraseña no cumple la política de seguridad: ';
const LONGITUD_10 = 'debe tener al menos 10 caracteres';
const NUMERO = 'debe incluir al menos un número';
const ESPECIAL = 'debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número)';
const a = (n: number) => 'a'.repeat(n);
const DEFECTO = POLITICA_CLAVE_POR_DEFECTO;

describe('política de contraseñas (reglas compartidas con el servidor)', () => {
  it('defaults are the doc defaults: 10 characters, number and special character, floor 10, ceiling 72', () => {
    expect(DEFECTO).toEqual({ longitudMinima: 10, exigirNumeros: true, exigirEspecial: true, longitudMinimaPiso: 10, longitudMinimaTecho: 72 });
  });

  it('length: 9 characters rejected, 10 accepted', () => {
    expect(incumplimientosClave(a(7) + '1#', DEFECTO)).toEqual([LONGITUD_10]);
    expect(incumplimientosClave(a(8) + '1#', DEFECTO)).toEqual([]);
  });

  it('number and special character are required only when their switch is on', () => {
    expect(incumplimientosClave(a(11) + '#', DEFECTO)).toEqual([NUMERO]);
    expect(incumplimientosClave(a(11) + '#', { ...DEFECTO, exigirNumeros: false })).toEqual([]);
    expect(incumplimientosClave(a(11) + '1', DEFECTO)).toEqual([ESPECIAL]);
    expect(incumplimientosClave(a(11) + '1', { ...DEFECTO, exigirEspecial: false })).toEqual([]);
  });

  // D3: anything that is not a letter or digit is special; accented letters and ñ are letters.
  it.each([
    ['#', true], ['_', true], [' ', true], ['€', true], ['¿', true],
    ['ñ', false], ['É', false], ['z', false], ['7', false]
  ])('"%s" counts as special: %s', (caracter, especial) => {
    expect(incumplimientosClave(a(10) + '1' + caracter, DEFECTO).includes(ESPECIAL)).toBe(!especial);
  });

  it('builds the same Spanish message as the server, listing unmet rules in order', () => {
    expect(mensajeRechazoClave(a(3), DEFECTO)).toBe(`${PREFIJO}${LONGITUD_10}; ${NUMERO}; ${ESPECIAL}.`);
    expect(mensajeRechazoClave(a(11) + '1', DEFECTO)).toBe(`${PREFIJO}${ESPECIAL}.`);
    expect(mensajeRechazoClave(a(10) + '1#', DEFECTO)).toBeNull();
    expect(mensajeRechazoClave('', { ...DEFECTO, longitudMinima: 12, exigirNumeros: false, exigirEspecial: false }))
      .toBe(`${PREFIJO}debe tener al menos 12 caracteres.`);
  });

  it('lists the active requirements with their state for the live checklist', () => {
    expect(requisitosClave(a(11) + '1', DEFECTO)).toEqual([
      { texto: 'Al menos 10 caracteres', cumple: true },
      { texto: 'Al menos un número', cumple: true },
      { texto: 'Al menos un carácter especial (no letra ni número)', cumple: false }
    ]);
    expect(requisitosClave('', { ...DEFECTO, exigirNumeros: false, exigirEspecial: false })).toEqual([
      { texto: 'Al menos 10 caracteres', cumple: false }
    ]);
  });

  // RF-F2-7: strength indicator; a password that breaks the policy is always "Débil".
  it('rates strength: Débil when non-compliant, then Aceptable / Buena / Fuerte', () => {
    expect(fortalezaClave(a(3), DEFECTO)).toEqual({ nivel: 0, etiqueta: 'Débil' });
    expect(fortalezaClave(a(8) + '1#', DEFECTO)).toEqual({ nivel: 2, etiqueta: 'Buena' });
    expect(fortalezaClave(a(10), { ...DEFECTO, exigirNumeros: false, exigirEspecial: false })).toEqual({ nivel: 1, etiqueta: 'Aceptable' });
    expect(fortalezaClave('A' + a(12) + '1#', DEFECTO)).toEqual({ nivel: 3, etiqueta: 'Fuerte' });
  });
});

describe('PoliticaClaveService', () => {
  const url = `${environment.apiBaseUrl}/api/v1/auth`;
  const politica: PoliticaClave = { longitudMinima: 12, exigirNumeros: false, exigirEspecial: true, longitudMinimaPiso: 10, longitudMinimaTecho: 72 };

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

  it('guardar sends PUT auth/seguridad/politicaClave with the three parameters', () => {
    let respuesta: unknown;
    TestBed.inject(PoliticaClaveService)
      .guardar({ longitudMinima: 12, exigirNumeros: false, exigirEspecial: true })
      .subscribe((r) => (respuesta = r));

    const req = TestBed.inject(HttpTestingController).expectOne(`${url}/seguridad/politicaClave`);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ longitudMinima: 12, exigirNumeros: false, exigirEspecial: true });
    req.flush({ message: 'Política de contraseñas actualizada', politica });
    expect(respuesta).toEqual({ message: 'Política de contraseñas actualizada', politica });
  });
});
