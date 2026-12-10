import { of } from 'rxjs';
import { ModuloSeguridadComponent } from '../components/seguridad/modulo-seguridad.component';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, mensajeRechazoClave, requisitosClave } from './politica-clave.service';

const pol = (l: number, n: number, e: number): PoliticaClave => ({ ...POLITICA_CLAVE_POR_DEFECTO, longitudMinima: l, minimoNumeros: n, minimoEspeciales: e });

describe('T1 independent probes: frontend mirrors server', () => {
  it('defaults are 15/3/3/3 (S1-S4)', () => {
    expect([POLITICA_CLAVE_POR_DEFECTO.longitudMinima, POLITICA_CLAVE_POR_DEFECTO.minimoNumeros, POLITICA_CLAVE_POR_DEFECTO.minimoEspeciales, POLITICA_CLAVE_POR_DEFECTO.intentosBloqueo]).toEqual([15, 3, 3, 3]);
  });

  it('same messages as PoliticaClaveValidator (singular/plural, order)', () => {
    expect(mensajeRechazoClave('abcdefghijklmno', pol(10, 1, 2))).toBe(
      'La contraseña no cumple la política de seguridad: debe incluir al menos 1 número; debe incluir al menos 2 caracteres especiales (cualquier carácter que no sea letra ni número).');
    expect(mensajeRechazoClave('', pol(15, 3, 1))).toBe(
      'La contraseña no cumple la política de seguridad: debe tener al menos 15 caracteres; debe incluir al menos 3 números; debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).');
    expect(mensajeRechazoClave('abcdefghij', pol(10, 0, 0))).toBeNull();
  });

  it('counts like .NET Rune.IsDigit / non-letter-non-digit (per code point)', () => {
    expect(mensajeRechazoClave('ñÉßabcdefghijkl', pol(10, 0, 1))).toContain('1 carácter especial');
    expect(mensajeRechazoClave('abc def_ghi-jk!', pol(10, 0, 4))).toBeNull();
    expect(mensajeRechazoClave('abc def_ghi-jk!', pol(10, 0, 5))).not.toBeNull();
    expect(mensajeRechazoClave('١٢٣abcdefghijkl', pol(10, 3, 0))).toBeNull();
    // T1b: per code point, like the server's Rune enumeration: two emoji are 2 specials, not 4.
    expect(mensajeRechazoClave('😀😀abcdefghijk', pol(10, 0, 2))).toBeNull();
    expect(mensajeRechazoClave('😀😀abcdefghijk', pol(10, 0, 3))).not.toBeNull();
  });

  it('checklist states counts; 0 = not listed', () => {
    expect(requisitosClave('', pol(12, 2, 0)).map((r) => r.texto)).toEqual(['Al menos 12 caracteres', 'Al menos 2 números']);
    expect(requisitosClave('', pol(12, 0, 1)).map((r) => r.texto)).toEqual(['Al menos 12 caracteres', 'Al menos 1 carácter especial (no letra ni número)']);
  });
});

describe('T1 independent probes: Módulo de Seguridad screen messages = server (S7)', () => {
  function build() {
    const guardar = vi.fn(() => of({ message: 'Política de contraseñas actualizada', politica: POLITICA_CLAVE_POR_DEFECTO }));
    const service: any = { obtenerAdmin: () => of(POLITICA_CLAVE_POR_DEFECTO), guardar };
    const c = new ModuloSeguridadComponent(service, { markForCheck() {} } as any);
    c.cargar();
    return { c, guardar };
  }
  const cases: [number | null, number | null, number | null, number | null, string][] = [
    [9, 3, 3, 3, 'La longitud mínima no puede ser menor a 10 caracteres'],
    [73, 3, 3, 3, 'La longitud mínima no puede ser mayor a 72 caracteres'],
    [15, -1, 3, 3, 'El mínimo de números no puede ser negativo'],
    [15, 3, -1, 3, 'El mínimo de caracteres especiales no puede ser negativo'],
    [10, 6, 5, 3, 'La suma del mínimo de números (6) y de caracteres especiales (5) no puede ser mayor a la longitud mínima (10)'],
    [15, 3, 3, 0, 'Los intentos fallidos antes del bloqueo deben estar entre 1 y 10'],
    [15, 3, 3, 11, 'Los intentos fallidos antes del bloqueo deben estar entre 1 y 10'],
    [9, -1, 3, 0, 'La longitud mínima no puede ser menor a 10 caracteres'],
    [15, null, 3, 3, 'Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo']
  ];
  for (const [l, n, e, a, msg] of cases) {
    it(`rejects ${l}/${n}/${e}/${a} without calling the server`, () => {
      const { c, guardar } = build();
      Object.assign(c, { longitudMinima: l, minimoNumeros: n, minimoEspeciales: e, intentosBloqueo: a });
      c.guardar();
      expect(c.error).toBe(msg);
      expect(guardar).not.toHaveBeenCalled();
    });
  }
  for (const v of [[10, 0, 0, 1], [72, 72, 0, 10], [10, 5, 5, 3], [72, 0, 0, 10]]) {
    it(`accepts ${v.join('/')}`, () => {
      const { c, guardar } = build();
      Object.assign(c, { longitudMinima: v[0], minimoNumeros: v[1], minimoEspeciales: v[2], intentosBloqueo: v[3] });
      c.guardar();
      expect(c.error).toBe('');
      expect(guardar).toHaveBeenCalledWith({ longitudMinima: v[0], minimoNumeros: v[1], minimoEspeciales: v[2], intentosBloqueo: v[3] });
    });
  }
});
