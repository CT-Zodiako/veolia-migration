import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { ModuloSeguridadComponent } from './modulo-seguridad.component';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveService } from '../../services/politica-clave.service';

// F2 "Módulo de Seguridad" (docs/requerimientos-seguridad-accesos.md §4 RF-F2-1..4, odd/tasks/seguridad.md S2).
// Superadmin-only since T9 (S2, S6): the server answers 403 to everyone else and the screen shows the denial
// instead of the form. odd/tasks/politica-clave-parametrizable.md S1-S4, S7: four numeric fields (minimum length,
// minimum numbers, minimum special characters, failed attempts before lockout) with the server limits and messages.

const POLITICA: PoliticaClave = { ...POLITICA_CLAVE_POR_DEFECTO, longitudMinima: 12, minimoNumeros: 2, minimoEspeciales: 1, intentosBloqueo: 5 };

function setup(servicio: Partial<Record<keyof PoliticaClaveService, unknown>> = {}) {
  const politicaClave = {
    obtenerAdmin: vi.fn(() => of({ ...POLITICA })),
    guardar: vi.fn((p: object) => of({ message: 'Política de contraseñas actualizada', politica: { ...POLITICA, ...p } })),
    ...servicio
  };
  TestBed.configureTestingModule({
    imports: [ModuloSeguridadComponent],
    providers: [{ provide: PoliticaClaveService, useValue: politicaClave }]
  });
  const fixture = TestBed.createComponent(ModuloSeguridadComponent);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, politicaClave, el: fixture.nativeElement as HTMLElement };
}

const texto = (el: HTMLElement, selector: string) => el.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim();

describe('ModuloSeguridadComponent', () => {
  it('loads the active policy into the four numeric fields, with their labels, limits and help text', () => {
    const { component, politicaClave, el } = setup();

    expect(politicaClave.obtenerAdmin).toHaveBeenCalledTimes(1);
    expect(component.longitudMinima).toBe(12);
    expect(component.minimoNumeros).toBe(2);
    expect(component.minimoEspeciales).toBe(1);
    expect(component.intentosBloqueo).toBe(5);
    expect(el.querySelector('form')).not.toBeNull();
    expect(texto(el, 'label[for="seg-longitud"]')).toBe('Longitud mínima');
    expect(texto(el, 'label[for="seg-numeros"]')).toBe('Mínimo de números');
    expect(texto(el, 'label[for="seg-especiales"]')).toBe('Mínimo de caracteres especiales');
    expect(texto(el, 'label[for="seg-intentos"]')).toBe('Intentos fallidos antes del bloqueo');
    for (const id of ['seg-longitud', 'seg-numeros', 'seg-especiales', 'seg-intentos']) {
      expect((el.querySelector(`#${id}`) as HTMLInputElement).type).toBe('number');
    }
    expect((el.querySelector('#seg-longitud') as HTMLInputElement).min).toBe('10');
    expect((el.querySelector('#seg-longitud') as HTMLInputElement).max).toBe('72');
    expect((el.querySelector('#seg-numeros') as HTMLInputElement).min).toBe('0');
    expect((el.querySelector('#seg-especiales') as HTMLInputElement).min).toBe('0');
    expect((el.querySelector('#seg-intentos') as HTMLInputElement).min).toBe('1');
    expect((el.querySelector('#seg-intentos') as HTMLInputElement).max).toBe('10');
    expect(texto(el, '#seg-longitud-ayuda')).toBe('Entre 10 y 72 caracteres. Por defecto 15.');
    expect(texto(el, '#seg-numeros-ayuda')).toBe('0 = no se exige. Por defecto 3.');
    expect(texto(el, '#seg-especiales-ayuda')).toBe('Cualquier carácter que no sea letra ni número. 0 = no se exige. Por defecto 3.');
    expect(texto(el, '#seg-intentos-ayuda')).toBe(
      'Entre 1 y 10. Por defecto 3. Intentos de contraseña fallidos seguidos antes de bloquear la cuenta; solo un administrador la desbloquea.'
    );
    expect(texto(el, '#seg-cantidades-ayuda')).toBe('La suma del mínimo de números y de caracteres especiales no puede superar la longitud mínima.');
    // odd/tasks/politica-clave-parametrizable.md T3 (S6): a non-compliant password is changed at the next login.
    expect(texto(el, '.section-help')).toBe('La longitud y los mínimos de números y de caracteres especiales se aplican a las contraseñas nuevas: '
      + 'registro de usuarios, cambio de contraseña y restablecimiento por el administrador. Quien ingrese con una contraseña que no '
      + 'cumpla la política vigente deberá cambiarla en ese ingreso, antes de entrar al sistema.');
    // The F2 yes/no switches are gone.
    expect(el.querySelector('p-checkbox')).toBeNull();
    // The top bar already shows "Módulo de Seguridad": the screen does not repeat it.
    expect(el.textContent).not.toContain('Módulo de Seguridad');
  });

  // RF-F2-1 + T9: a non-superadmin who reaches /seguridad gets the server denial, never the form.
  it('shows the access denial and no form when the server answers 403', () => {
    const { component, fixture, el } = setup({
      obtenerAdmin: vi.fn(() => throwError(() => ({ status: 403, error: { message: 'Acceso denegado: esta opción es exclusiva del superadministrador' } })))
    });
    fixture.detectChanges();

    expect(component.accesoDenegado).toBe(true);
    expect(el.querySelector('form')).toBeNull();
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('Acceso denegado: esta opción es exclusiva del superadministrador');
  });

  // S7: same limits, order and messages as the server; nothing is sent when a value is out of range.
  it.each([
    [{ longitudMinima: 9 }, 'La longitud mínima no puede ser menor a 10 caracteres'],
    [{ longitudMinima: 0 }, 'La longitud mínima no puede ser menor a 10 caracteres'],
    [{ longitudMinima: 73 }, 'La longitud mínima no puede ser mayor a 72 caracteres'],
    [{ longitudMinima: 10.5 }, 'La longitud mínima debe ser un número entero'],
    [{ minimoNumeros: -1 }, 'El mínimo de números no puede ser negativo'],
    [{ minimoNumeros: 1.5 }, 'El mínimo de números debe ser un número entero'],
    [{ minimoEspeciales: -1 }, 'El mínimo de caracteres especiales no puede ser negativo'],
    [{ minimoEspeciales: 2.5 }, 'El mínimo de caracteres especiales debe ser un número entero'],
    [{ longitudMinima: 10, minimoNumeros: 6, minimoEspeciales: 5 }, 'La suma del mínimo de números (6) y de caracteres especiales (5) no puede ser mayor a la longitud mínima (10)'],
    [{ intentosBloqueo: 0 }, 'Los intentos fallidos antes del bloqueo deben estar entre 1 y 10'],
    [{ intentosBloqueo: 11 }, 'Los intentos fallidos antes del bloqueo deben estar entre 1 y 10'],
    [{ intentosBloqueo: 2.5 }, 'Los intentos fallidos antes del bloqueo deben ser un número entero']
  ])('blocks %o before sending with the server message', (valores, mensaje) => {
    const { component, fixture, politicaClave, el } = setup();
    Object.assign(component, valores);

    component.guardar();
    fixture.detectChanges();

    expect(politicaClave.guardar).not.toHaveBeenCalled();
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(mensaje);
  });

  // T2b (L9 R2): an empty or non-numeric field gets the same message as the backend's missing field.
  it.each([
    ['longitudMinima', null], ['longitudMinima', Number.NaN], ['minimoNumeros', null],
    ['minimoEspeciales', undefined], ['intentosBloqueo', null]
  ])('blocks an empty or non-numeric %s (%s) with the backend message', (campo, valor) => {
    const { component, politicaClave } = setup();
    (component as unknown as Record<string, unknown>)[campo] = valor;

    component.guardar();

    expect(politicaClave.guardar).not.toHaveBeenCalled();
    expect(component.error).toBe('Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo');
  });

  // T2b (L9 R3-001/R4-001): after a non-403 load failure the form never saves values the server did not
  // provide: error state, retry action, Guardar disabled.
  it.each([
    ['500', { status: 500, error: { message: 'Error interno del servidor' } }, 'Error interno del servidor'],
    ['network', { status: 0, error: new ProgressEvent('error') }, 'No se pudo cargar la política de contraseñas']
  ])('after a %s load failure shows the error with a retry action and disables Guardar', (_caso, falla, mensaje) => {
    const { component, fixture, politicaClave, el } = setup({ obtenerAdmin: vi.fn(() => throwError(() => falla)) });
    fixture.detectChanges();

    expect(component.accesoDenegado).toBe(false);
    expect(component.cargaFallida).toBe(true);
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(mensaje);
    expect(el.querySelector('.retry-action button')).not.toBeNull();
    const guardar = el.querySelector('.form-actions button') as HTMLButtonElement | null;
    expect(guardar?.disabled ?? true).toBe(true);

    component.guardar();
    expect(politicaClave.guardar).not.toHaveBeenCalled();
  });

  it('retry reloads the policy and enables Guardar once it arrives', () => {
    const obtenerAdmin = vi.fn()
      .mockReturnValueOnce(throwError(() => ({ status: 500, error: { message: 'Error interno del servidor' } })))
      .mockReturnValueOnce(of({ ...POLITICA }));
    const { component, fixture, politicaClave, el } = setup({ obtenerAdmin });
    fixture.detectChanges();

    (el.querySelector('.retry-action button') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(obtenerAdmin).toHaveBeenCalledTimes(2);
    expect(component.cargaFallida).toBe(false);
    expect(component.error).toBe('');
    expect(component.longitudMinima).toBe(12);
    expect(el.querySelector('.retry-action')).toBeNull();
    expect((el.querySelector('.form-actions button') as HTMLButtonElement).disabled).toBe(false);

    component.guardar();
    expect(politicaClave.guardar).toHaveBeenCalledWith({ longitudMinima: 12, minimoNumeros: 2, minimoEspeciales: 1, intentosBloqueo: 5 });
  });

  // Boundaries the server accepts: length 10 and 72, counts 0 and numbers + specials equal to the length, attempts 1 and 10.
  it.each([
    { longitudMinima: 10, minimoNumeros: 0, minimoEspeciales: 0, intentosBloqueo: 1 },
    { longitudMinima: 72, minimoNumeros: 3, minimoEspeciales: 3, intentosBloqueo: 10 },
    { longitudMinima: 10, minimoNumeros: 5, minimoEspeciales: 5, intentosBloqueo: 3 }
  ])('saves the four parameters %o and shows the server confirmation', (valores) => {
    const { component, fixture, politicaClave, el } = setup();
    Object.assign(component, valores);

    component.guardar();
    fixture.detectChanges();

    expect(politicaClave.guardar).toHaveBeenCalledWith(valores);
    expect(el.querySelector('.success-message')?.textContent?.trim()).toBe('Política de contraseñas actualizada');
    expect(component.error).toBe('');
    expect(component.intentosBloqueo).toBe(valores.intentosBloqueo);
  });

  it('shows the server message when the save is rejected', () => {
    const { component, politicaClave } = setup({
      guardar: vi.fn(() => throwError(() => ({ status: 400, error: { message: 'La longitud mínima no puede ser menor a 10 caracteres' } })))
    });
    component.longitudMinima = 11;

    component.guardar();

    expect(politicaClave.guardar).toHaveBeenCalled();
    expect(component.error).toBe('La longitud mínima no puede ser menor a 10 caracteres');
    expect(component.success).toBe('');
  });
});
