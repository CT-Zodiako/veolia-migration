import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveService, mensajeRechazoClave } from './politica-clave.service';
import { ModuloSeguridadComponent } from '../components/seguridad/modulo-seguridad.component';

// Independent verifier probes for odd/tasks/seguridad.md S2. Same expectations as the backend
// PoliticaClaveVerifierProbeTests (RF-F2-6/8 parity). Fake values only: runs of "a" plus "1" and "#".
// Dropped as duplicates of existing tests: "compliant value gives null under defaults"
// (politica-clave.service.spec.ts "length: 9 characters rejected, 10 accepted"), "screen saves ..." and
// "screen shows only the denial on 403" (modulo-seguridad.component.spec.ts).
// T2b (L9 R2): the empty-length case now expects the backend's missing-field message.
const PREFIJO = 'La contraseña no cumple la política de seguridad: ';
const pol = (longitudMinima: number, exigirNumeros: boolean, exigirEspecial: boolean): PoliticaClave =>
  ({ longitudMinima, exigirNumeros, exigirEspecial, longitudMinimaPiso: 10, longitudMinimaTecho: 72 });

describe('F2 verifier probes', () => {
  it.each([
    [10, true, true, 'aaaaaaaaa', 'debe tener al menos 10 caracteres; debe incluir al menos un número; debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número).'],
    [10, true, true, 'aaaaaaaaa#', 'debe incluir al menos un número.'],
    [10, true, true, 'aaaaaaaaa1', 'debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número).'],
    [15, false, false, 'aaaaaaaaaaaaaa', 'debe tener al menos 15 caracteres.'],
    [10, false, true, 'aaaaaaaaaé٣', 'debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número).']
  ])('message parity min=%i num=%s esp=%s', (min, num, esp, clave, reglas) => {
    expect(mensajeRechazoClave(clave, pol(min as number, num as boolean, esp as boolean))).toBe(PREFIJO + reglas);
  });

  it.each([['٣', false], ['é', false], ['½', true], ['_', true], [' ', true], ['😀', true]])('D3 parity %s', (c, especial) => {
    expect(mensajeRechazoClave('a'.repeat(10) + c, pol(10, false, true)) === null).toBe(especial);
  });

  function screen(obtenerAdmin: () => unknown = () => of({ ...POLITICA_CLAVE_POR_DEFECTO })) {
    const svc = { obtenerAdmin: vi.fn(obtenerAdmin), guardar: vi.fn(() => of({ message: 'Política de contraseñas actualizada', politica: pol(12, false, true) })) };
    TestBed.configureTestingModule({ imports: [ModuloSeguridadComponent], providers: [{ provide: PoliticaClaveService, useValue: svc }] });
    const fixture = TestBed.createComponent(ModuloSeguridadComponent);
    fixture.detectChanges();
    return { fixture, c: fixture.componentInstance, svc };
  }

  it.each([[8, 'La longitud mínima no puede ser menor a 10 caracteres'], [9, 'La longitud mínima no puede ser menor a 10 caracteres'], [null, 'Debe indicar longitudMinima, exigirNumeros y exigirEspecial'], [73, 'La longitud mínima no puede ser mayor a 72 caracteres'], [10.5, 'La longitud mínima debe ser un número entero']])(
    'screen blocks longitudMinima=%s without calling the API', (v, msg) => {
      const { c, svc } = screen();
      c.longitudMinima = v as number | null;
      c.guardar();
      expect(svc.guardar).not.toHaveBeenCalled();
      expect(c.error).toBe(msg);
    });
});
