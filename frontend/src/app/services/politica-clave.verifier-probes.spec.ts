import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveService, mensajeRechazoClave } from './politica-clave.service';
import { ModuloSeguridadComponent } from '../components/seguridad/modulo-seguridad.component';

// Independent verifier probes for odd/tasks/seguridad.md S2, adapted to the counts of
// odd/tasks/politica-clave-parametrizable.md S1-S3, S7. Same expectations as the backend
// PoliticaClaveVerifierProbeTests (RF-F2-6/8 parity). Fake values only: runs of "a" plus digits and "#".
// Dropped as duplicates of existing tests: "compliant value gives null under defaults"
// (politica-clave.service.spec.ts "length: 14 characters rejected, 15 accepted"), "screen saves ..." and
// "screen shows only the denial on 403" (modulo-seguridad.component.spec.ts).
// T2b (L9 R2): the empty-length case expects the backend's missing-field message.
const PREFIJO = 'La contraseña no cumple la política de seguridad: ';
const pol = (longitudMinima: number, minimoNumeros: number, minimoEspeciales: number): PoliticaClave =>
  ({ ...POLITICA_CLAVE_POR_DEFECTO, longitudMinima, minimoNumeros, minimoEspeciales });

describe('F2 verifier probes', () => {
  it.each([
    [10, 1, 1, 'aaaaaaaaa', 'debe tener al menos 10 caracteres; debe incluir al menos 1 número; debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).'],
    [10, 1, 1, 'aaaaaaaaa#', 'debe incluir al menos 1 número.'],
    [10, 1, 1, 'aaaaaaaaa1', 'debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).'],
    [15, 0, 0, 'aaaaaaaaaaaaaa', 'debe tener al menos 15 caracteres.'],
    [10, 0, 1, 'aaaaaaaaaé٣', 'debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).'],
    [15, 3, 3, 'Abcdefghij12!!', 'debe tener al menos 15 caracteres; debe incluir al menos 3 números; debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número).']
  ])('message parity min=%i num=%i esp=%i', (min, num, esp, clave, reglas) => {
    expect(mensajeRechazoClave(clave as string, pol(min as number, num as number, esp as number))).toBe(PREFIJO + reglas);
  });

  it.each([['٣', false], ['é', false], ['½', true], ['_', true], [' ', true], ['😀', true]])('D3 parity %s', (c, especial) => {
    expect(mensajeRechazoClave('a'.repeat(10) + c, pol(10, 0, 1)) === null).toBe(especial);
  });

  // T1b: one emoji (surrogate pair) is one special code point, like the backend P3b probe.
  it('emoji counts as one special', () => {
    expect(mensajeRechazoClave('a'.repeat(10) + '😀', pol(10, 0, 2))).not.toBeNull();
    expect(mensajeRechazoClave('a'.repeat(10) + '😀😀', pol(10, 0, 2))).toBeNull();
  });

  function screen(obtenerAdmin: () => unknown = () => of({ ...POLITICA_CLAVE_POR_DEFECTO })) {
    const svc = { obtenerAdmin: vi.fn(obtenerAdmin), guardar: vi.fn(() => of({ message: 'Política de contraseñas actualizada', politica: pol(12, 0, 2) })) };
    TestBed.configureTestingModule({ imports: [ModuloSeguridadComponent], providers: [{ provide: PoliticaClaveService, useValue: svc }] });
    const fixture = TestBed.createComponent(ModuloSeguridadComponent);
    fixture.detectChanges();
    return { fixture, c: fixture.componentInstance, svc };
  }

  it.each([[8, 'La longitud mínima no puede ser menor a 10 caracteres'], [9, 'La longitud mínima no puede ser menor a 10 caracteres'], [null, 'Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo'], [73, 'La longitud mínima no puede ser mayor a 72 caracteres'], [10.5, 'La longitud mínima debe ser un número entero']])(
    'screen blocks longitudMinima=%s without calling the API', (v, msg) => {
      const { c, svc } = screen();
      c.longitudMinima = v as number | null;
      c.guardar();
      expect(svc.guardar).not.toHaveBeenCalled();
      expect(c.error).toBe(msg);
    });
});
