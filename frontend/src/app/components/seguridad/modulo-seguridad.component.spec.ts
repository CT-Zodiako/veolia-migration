import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { ModuloSeguridadComponent } from './modulo-seguridad.component';
import { PoliticaClave, PoliticaClaveService } from '../../services/politica-clave.service';

// F2 "Módulo de Seguridad" (docs/requerimientos-seguridad-accesos.md §4 RF-F2-1..4, odd/tasks/seguridad.md S2).
// Superadmin-only since T9 (S2, S6): the server answers 403 to everyone else and the screen shows the denial
// instead of the form.

const POLITICA: PoliticaClave = { longitudMinima: 12, exigirNumeros: true, exigirEspecial: false, longitudMinimaPiso: 10, longitudMinimaTecho: 72 };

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

describe('ModuloSeguridadComponent', () => {
  it('loads the active policy into the form', () => {
    const { component, politicaClave, el } = setup();

    expect(politicaClave.obtenerAdmin).toHaveBeenCalledTimes(1);
    expect(component.longitudMinima).toBe(12);
    expect(component.exigirNumeros).toBe(true);
    expect(component.exigirEspecial).toBe(false);
    expect(el.querySelector('form')).not.toBeNull();
    expect(el.querySelector('label[for="seg-numeros"]')?.textContent?.trim()).toBe('Exigir al menos un número');
    expect(el.querySelector('label[for="seg-especial"]')?.textContent?.trim()).toBe('Exigir al menos un carácter especial');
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

  // Criterio: "Dado un administrador, cuando intenta fijar la longitud mínima en 8, entonces el sistema lo impide."
  it.each([8, 9, 0])('blocks a minimum length of %s before sending', (longitud) => {
    const { component, fixture, politicaClave, el } = setup();
    component.longitudMinima = longitud;

    component.guardar();
    fixture.detectChanges();

    expect(politicaClave.guardar).not.toHaveBeenCalled();
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('La longitud mínima no puede ser menor a 10 caracteres');
  });

  it('blocks a minimum length above 72 before sending', () => {
    const { component, politicaClave } = setup();
    component.longitudMinima = 73;

    component.guardar();

    expect(politicaClave.guardar).not.toHaveBeenCalled();
    expect(component.error).toBe('La longitud mínima no puede ser mayor a 72 caracteres');
  });

  // T2b (L9 R2): an empty or non-numeric length gets the same message as the backend's missing field.
  it.each([null, Number.NaN, undefined])('blocks an empty or non-numeric minimum length (%s) with the backend message', (valor) => {
    const { component, politicaClave } = setup();
    component.longitudMinima = valor as number | null;

    component.guardar();

    expect(politicaClave.guardar).not.toHaveBeenCalled();
    expect(component.error).toBe('Debe indicar longitudMinima, exigirNumeros y exigirEspecial');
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
    expect(politicaClave.guardar).toHaveBeenCalledWith({ longitudMinima: 12, exigirNumeros: true, exigirEspecial: false });
  });

  it('saves the three parameters and shows the server confirmation', () => {
    const { component, fixture, politicaClave, el } = setup();
    component.longitudMinima = 10;
    component.exigirNumeros = false;
    component.exigirEspecial = true;

    component.guardar();
    fixture.detectChanges();

    expect(politicaClave.guardar).toHaveBeenCalledWith({ longitudMinima: 10, exigirNumeros: false, exigirEspecial: true });
    expect(el.querySelector('.success-message')?.textContent?.trim()).toBe('Política de contraseñas actualizada');
    expect(component.error).toBe('');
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
