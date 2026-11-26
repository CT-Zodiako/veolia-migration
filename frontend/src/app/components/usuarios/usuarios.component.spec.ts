import { CUSTOM_ELEMENTS_SCHEMA } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { of, throwError } from 'rxjs';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { Table } from 'primeng/table';
import { UsuariosComponent } from './usuarios.component';
import { AuthService, Usuario } from '../../services/auth.service';
import { PermisosComponent } from './permisos/permisos.component';
import { AsignacionSistemaComponent } from './asignacion-sistema/asignacion-sistema.component';
import { ApsxUsuarioComponent } from './apsx-usuario/apsx-usuario.component';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClaveService } from '../../services/politica-clave.service';

const usuarios: Usuario[] = [
  { SISU_ID: 1, SISU_NOMBRE: 'Ana', SISU_APELLIDO: 'Zuluaga', SISU_CORREO: 'ana@veolia.com', SISU_ESTADO: 1 },
  { SISU_ID: 2, SISU_NOMBRE: 'Luis', SISU_APELLIDO: 'Arango', SISU_CORREO: 'luis@otra.com', SISU_ESTADO: 1 },
  { SISU_ID: 3, SISU_NOMBRE: 'Marta', SISU_APELLIDO: 'Méndez', SISU_CORREO: 'marta@veolia.com', SISU_ESTADO: 0 }
];

function render(opts: { registro?: () => unknown; obtenerVigente?: () => unknown } = {}) {
  const auth = {
    getAllUsers: vi.fn(() => of(usuarios.map((u) => ({ ...u })))),
    resetPass: vi.fn(() => of('Nueva123')),
    registro: vi.fn(opts.registro ?? (() => of({ rowsAffected: 1 })))
  };
  const confirmation = { confirm: vi.fn() };
  const politicaClave = { obtenerVigente: vi.fn(opts.obtenerVigente ?? (() => of({ ...POLITICA_CLAVE_POR_DEFECTO }))) };
  TestBed.configureTestingModule({
    imports: [UsuariosComponent],
    providers: [
      { provide: AuthService, useValue: auth },
      { provide: ConfirmationService, useValue: confirmation },
      { provide: PoliticaClaveService, useValue: politicaClave }
    ]
  });
  TestBed.overrideComponent(UsuariosComponent, {
    remove: { imports: [PermisosComponent, AsignacionSistemaComponent, ApsxUsuarioComponent] },
    add: { schemas: [CUSTOM_ELEMENTS_SCHEMA] }
  });
  const fixture = TestBed.createComponent(UsuariosComponent);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, auth, confirmation, politicaClave };
}

function apellidos(fixture: ReturnType<typeof render>['fixture']): string[] {
  const filas = fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>;
  return Array.from(filas).map((tr) => tr.cells[1]?.textContent?.trim() ?? '');
}

// Renders the whole tabbed screen; give it room when the machine is under load.
const RENDER_TIMEOUT = 20000;

describe('UsuariosComponent', () => {
  afterEach(() => vi.restoreAllMocks());

  // Legacy GestionUsuarios.vue:13-97: 15 rows, [15,30,50,100], sorted by surname, filters on surname, name and email.
  it('restores legacy paging, surname sort and the surname/name/email filters', () => {
    const { fixture, component } = render();
    const table = fixture.debugElement.query(By.directive(Table)).componentInstance as Table;
    const sortables = Array.from(fixture.nativeElement.querySelectorAll('th[psortablecolumn]') as NodeListOf<HTMLElement>)
      .map((th) => th.getAttribute('psortablecolumn'));
    const filtros = fixture.nativeElement.querySelectorAll('tr.filter-row input') as NodeListOf<HTMLInputElement>;

    expect(table.rows).toBe(15);
    expect(table.rowsPerPageOptions).toEqual([15, 30, 50, 100]);
    expect(table.sortField).toBe('SISU_APELLIDO');
    expect(sortables).toEqual(['SISU_APELLIDO', 'SISU_NOMBRE', 'SISU_CORREO', 'SISU_ESTADO']);
    expect(filtros).toHaveLength(3);
    expect(apellidos(fixture)).toEqual(['Arango', 'Méndez', 'Zuluaga']);

    component.apellidoFilter = 'u';
    fixture.detectChanges();
    expect(apellidos(fixture)).toEqual(['Zuluaga']);

    component.apellidoFilter = '';
    component.correoFilter = '@veolia';
    fixture.detectChanges();
    expect(apellidos(fixture)).toEqual(['Méndez', 'Zuluaga']);

    component.nombreFilter = 'mar';
    fixture.detectChanges();
    expect(apellidos(fixture)).toEqual(['Méndez']);
  }, RENDER_TIMEOUT);

  // Legacy GestionUsuarios.vue:139-150,202-207: confirm, then a "Reinicio de Clave" dialog with the new password.
  it('resets the password through the confirm dialog and shows the new password in a dialog, not alert()', () => {
    const alertSpy = vi.spyOn(window, 'alert').mockImplementation(() => undefined);
    const confirmSpy = vi.spyOn(window, 'confirm').mockImplementation(() => true);
    const { fixture, component, auth, confirmation } = render();

    component.resetPassword(component.usuarios.find((u) => u.SISU_ID === 1)!);
    expect(confirmation.confirm).toHaveBeenCalledTimes(1);
    expect(auth.resetPass).not.toHaveBeenCalled();

    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    fixture.detectChanges();

    expect(auth.resetPass).toHaveBeenCalledWith(1);
    expect(component.showResetDialog).toBe(true);
    expect(component.nuevaClave).toBe('Nueva123');
    expect(alertSpy).not.toHaveBeenCalled();
    expect(confirmSpy).not.toHaveBeenCalled();
  }, RENDER_TIMEOUT);

  // F2 (odd/tasks/seguridad.md S2, RF-F2-6): the new-user form mirrors the server policy before sending.
  // Fake test values only: runs of "a" plus "1" and "#".
  it('blocks a new user whose password breaks the policy, with the server message', () => {
    const { fixture, component, auth, politicaClave } = render();
    expect(politicaClave.obtenerVigente).toHaveBeenCalledTimes(1);
    component.openNewForm();
    component.nombre = 'Ada';
    component.apellido = 'Lovelace';
    component.correo = 'ada@veolia.com';
    component.password = 'a'.repeat(9);
    component.confirmPassword = 'a'.repeat(9);

    component.saveUsuario();
    fixture.detectChanges();

    const msg = 'La contraseña no cumple la política de seguridad: debe tener al menos 10 caracteres; '
      + 'debe incluir al menos un número; debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número).';
    expect(auth.registro).not.toHaveBeenCalled();
    expect(component.error).toBe(msg);
    expect(fixture.nativeElement.querySelector('.modal-content .error-message')?.textContent?.trim()).toBe(msg);
  }, RENDER_TIMEOUT);

  it('sends a new user whose password complies with the policy', () => {
    const { component, auth } = render();
    component.openNewForm();
    component.nombre = 'Ada';
    component.apellido = 'Lovelace';
    component.correo = 'ada@veolia.com';
    component.password = 'a'.repeat(8) + '1#';
    component.confirmPassword = 'a'.repeat(8) + '1#';

    component.saveUsuario();

    expect(auth.registro).toHaveBeenCalledWith(expect.objectContaining({ correo: 'ada@veolia.com', password: 'a'.repeat(8) + '1#' }));
  }, RENDER_TIMEOUT);

  // RF-F2-7: strength indicator and checklist in the new-user form and in the reset dialog.
  it('shows the strength indicator in the new-user form and for the reset password', () => {
    const { fixture, component, confirmation } = render();
    component.openNewForm();
    component.password = 'a'.repeat(3);
    fixture.detectChanges();

    const formulario = fixture.nativeElement.querySelector('.modal-content') as HTMLElement;
    expect(formulario.querySelectorAll('.clave-requisitos li')).toHaveLength(3);
    expect(formulario.querySelector('.fortaleza-etiqueta')?.textContent?.trim()).toBe('Fortaleza: Débil');

    component.closeForm();
    component.resetPassword(component.usuarios.find((u) => u.SISU_ID === 1)!);
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    fixture.detectChanges();

    expect(component.nuevaClave).toBe('Nueva123');
    expect(document.body.querySelector('.reset-fortaleza .fortaleza-etiqueta')?.textContent?.trim()).toMatch(/^Fortaleza: /);
  }, RENDER_TIMEOUT);

  // T2b (L9 R4-002/R3-003): without the policy the form does not block with guessed defaults; the server
  // decides and its 400 message is shown.
  it('sends the new user when the policy cannot be read and shows the server rejection', () => {
    const msg = 'La contraseña no cumple la política de seguridad: debe tener al menos 10 caracteres.';
    const { component, auth } = render({
      obtenerVigente: () => throwError(() => ({ status: 0 })),
      registro: () => throwError(() => ({ status: 400, error: { message: msg, incumplimientos: ['debe tener al menos 10 caracteres'] } }))
    });
    component.openNewForm();
    component.nombre = 'Ada';
    component.apellido = 'Lovelace';
    component.correo = 'ada@veolia.com';
    component.password = 'a'.repeat(4);
    component.confirmPassword = 'a'.repeat(4);

    component.saveUsuario();

    expect(auth.registro).toHaveBeenCalledWith(expect.objectContaining({ password: 'a'.repeat(4) }));
    expect(component.error).toBe(msg);
  }, RENDER_TIMEOUT);
});
