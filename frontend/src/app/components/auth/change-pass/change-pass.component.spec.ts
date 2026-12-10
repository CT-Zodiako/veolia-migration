import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ChangePassComponent } from './change-pass.component';
import { AuthService } from '../../../services/auth.service';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveService } from '../../../services/politica-clave.service';

// Legacy: front-tarificador/src/views/Auth/ChangePass.vue, service/AuthService.js:115-145,
// back-tarificador/src/modules/auth/{routes.js:96-106,controller.js:157-214}.
// F2 (odd/tasks/seguridad.md S2, RF-F2-6/7): the form mirrors the server password policy before sending.
// odd/tasks/politica-clave-parametrizable.md S8: the checks and messages state the counts (defaults 15, 3, 3).
// Fake test values only: runs of "a" plus digits and specials.

const NUEVA = 'a'.repeat(9) + '123#$%';
const OTRA = 'a'.repeat(9) + '456#$%';
const PREFIJO = 'La contraseña no cumple la política de seguridad: ';

function setup(
  changePass = vi.fn(() => of({ status: 200, msg: 'Clave actualizada correctamente!' })),
  obtenerVigente: () => unknown = () => of({ ...POLITICA_CLAVE_POR_DEFECTO })
) {
  const authService = { changePass };
  const politicaClave = { obtenerVigente: vi.fn(obtenerVigente) };
  const router = { navigate: vi.fn() };
  TestBed.configureTestingModule({
    imports: [ChangePassComponent],
    providers: [
      { provide: AuthService, useValue: authService },
      { provide: PoliticaClaveService, useValue: politicaClave },
      { provide: Router, useValue: router }
    ]
  });
  const fixture = TestBed.createComponent(ChangePassComponent);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, authService, politicaClave, router, el: fixture.nativeElement as HTMLElement };
}

describe('ChangePassComponent (legacy views/Auth/ChangePass.vue)', () => {
  afterEach(() => {
    vi.useRealTimers();
    localStorage.clear();
  });

  // Legacy ChangePass.vue:82-86 trims the three fields; AuthService.js:117-121 posts { oldPass, newPass, confirmPass } to auth/setChangePass.
  it('trims the fields and posts oldPass/newPass/confirmPass', () => {
    const { component, authService } = setup();
    component.oldPass = ' vieja ';
    component.newPass = ` ${NUEVA} `;
    component.confirmPass = `${NUEVA} `;
    component.changePassword();
    expect(authService.changePass).toHaveBeenCalledWith('vieja', NUEVA, NUEVA);
  });

  // Legacy ChangePass.vue:93-98: mismatch message, no request.
  it('rejects a mismatched confirmation with the legacy message and sends nothing', () => {
    const { fixture, component, authService, el } = setup();
    component.oldPass = 'vieja';
    component.newPass = NUEVA;
    component.confirmPass = OTRA;
    component.changePassword();
    fixture.detectChanges();
    const msg = 'El campo de "Nueva Clave" y "Confirmar Nueva Clave" no son iguales';
    expect(component.error).toBe(msg);
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(msg);
    expect(authService.changePass).not.toHaveBeenCalled();
  });

  // Legacy ChangePass.vue:87-91: blank (after trim) fields -> no request.
  it('sends nothing when a field is blank after trimming', () => {
    const { component, authService } = setup();
    component.oldPass = 'vieja';
    component.newPass = '   ';
    component.confirmPass = '';
    component.changePassword();
    expect(authService.changePass).not.toHaveBeenCalled();
    expect(component.error).not.toBe('');
  });

  // Legacy ChangePass.vue:90: toast "Todos los campos son obligatorios".
  it('blank fields show "Todos los campos son obligatorios" like legacy ChangePass.vue:90', () => {
    const { component } = setup();
    component.changePassword();
    expect(component.error).toBe('Todos los campos son obligatorios');
  });

  // Legacy controller.js:192 answers HTTP 403 { msg: "Clave Actual Erronea!" }; AuthService.js:137 intends "Clave Actual Erronea".
  // (Legacy actually toasted `${err.response.data}` = "[object Object]" because axios throws on 403 — AuthService.js:143.)
  it('shows "Clave Actual Erronea" on 403', () => {
    const { component } = setup(vi.fn(() => throwError(() => ({ status: 403, error: { status: 403, msg: 'Clave Actual Erronea!' } }))));
    component.oldPass = 'mala';
    component.newPass = NUEVA;
    component.confirmPass = NUEVA;
    component.changePassword();
    expect(component.error).toContain('Clave Actual Erronea');
    expect(component.success).toBe('');
  });

  // Legacy ChangePass.vue:103-104 clears localStorage (session ends) after status 200.
  it('ends the session after a successful change', () => {
    vi.useFakeTimers();
    localStorage.setItem('jwtOken', 'tok');
    const { component, router } = setup();
    component.oldPass = 'vieja';
    component.newPass = NUEVA;
    component.confirmPass = NUEVA;
    component.changePassword();
    vi.runAllTimers();
    expect(localStorage.getItem('jwtOken')).toBeNull();
    expect(router.navigate).toHaveBeenCalledWith(['/login']);
    expect(component.error).toBe('');
  });

  // Legacy AuthService.js:134: success toast "Clave cambiada".
  it('success shows "Clave cambiada" like legacy AuthService.js:134', () => {
    const { component } = setup();
    component.oldPass = 'vieja';
    component.newPass = NUEVA;
    component.confirmPass = NUEVA;
    component.changePassword();
    expect(component.success).toBe('Clave cambiada');
  });

  // RF-F2-6: the active policy is read from the server; a non-compliant password is never sent and the
  // message names every unmet rule exactly like the server.
  it('reads the active policy and blocks a non-compliant new password with the server message', () => {
    const { fixture, component, authService, politicaClave, el } = setup();
    expect(politicaClave.obtenerVigente).toHaveBeenCalledTimes(1);
    component.oldPass = 'vieja';
    component.newPass = 'Abcdefghij12!!';
    component.confirmPass = 'Abcdefghij12!!';

    component.changePassword();
    fixture.detectChanges();

    const msg = `${PREFIJO}debe tener al menos 15 caracteres; debe incluir al menos 3 números; debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número).`;
    expect(authService.changePass).not.toHaveBeenCalled();
    expect(component.error).toBe(msg);
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe(msg);
  });

  it('applies the policy configured by the superadmin (12 characters, no number, 2 specials)', () => {
    const politica: PoliticaClave = { ...POLITICA_CLAVE_POR_DEFECTO, longitudMinima: 12, minimoNumeros: 0, minimoEspeciales: 2 };
    const { component, authService } = setup(undefined, () => of(politica));
    component.oldPass = 'vieja';
    component.newPass = 'a'.repeat(11);
    component.confirmPass = 'a'.repeat(11);

    component.changePassword();
    expect(authService.changePass).not.toHaveBeenCalled();
    expect(component.error).toBe(
      `${PREFIJO}debe tener al menos 12 caracteres; debe incluir al menos 2 caracteres especiales (cualquier carácter que no sea letra ni número).`
    );

    component.newPass = 'a'.repeat(10) + '##';
    component.confirmPass = 'a'.repeat(10) + '##';
    component.changePassword();
    expect(authService.changePass).toHaveBeenCalledWith('vieja', 'a'.repeat(10) + '##', 'a'.repeat(10) + '##');
  });

  // T2b (L9 R4-002/R3-003): if the policy cannot be read the form does not guess with strict defaults:
  // it sends, the server decides and its 400 message is shown; the checklist keeps the defaults as a hint.
  it('does not block client-side when the policy cannot be read; shows the server decision', () => {
    const msg = `${PREFIJO}debe incluir al menos 3 números; debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número).`;
    const { fixture, component, authService, el } = setup(
      vi.fn(() => throwError(() => ({ status: 400, error: { status: 400, response: msg, msg } }))),
      () => throwError(() => ({ status: 500 }))
    );
    component.oldPass = 'vieja';
    component.newPass = 'a'.repeat(15);
    component.confirmPass = 'a'.repeat(15);
    fixture.detectChanges();

    expect(el.querySelectorAll('.clave-requisitos li')).toHaveLength(3);

    component.changePassword();

    expect(authService.changePass).toHaveBeenCalledWith('vieja', 'a'.repeat(15), 'a'.repeat(15));
    expect(component.error).toBe(msg);
  });

  // RF-F2-7: live strength indicator and requirement checklist while typing.
  it('shows the strength indicator and which requirements are still missing', () => {
    const { fixture, component, el } = setup();
    component.newPass = 'a'.repeat(13) + '12';
    fixture.detectChanges();

    const requisitos = Array.from(el.querySelectorAll('.clave-requisitos li')).map((li) => [
      li.textContent?.trim(),
      li.classList.contains('cumple')
    ]);
    expect(requisitos).toEqual([
      ['Al menos 15 caracteres', true],
      ['Al menos 3 números', false],
      ['Al menos 3 caracteres especiales (no letra ni número)', false]
    ]);
    expect(el.querySelector('.fortaleza-etiqueta')?.textContent?.trim()).toBe('Fortaleza: Débil');
  });

  // The server stays authoritative: its 400 policy message is shown and the current password is kept.
  it('shows the server policy rejection (400) and keeps the current password field', () => {
    const msg = `${PREFIJO}debe incluir al menos 3 números.`;
    const { component } = setup(vi.fn(() => throwError(() => ({ status: 400, error: { status: 400, response: msg, msg } }))));
    component.oldPass = 'vieja';
    component.newPass = NUEVA;
    component.confirmPass = NUEVA;

    component.changePassword();

    expect(component.error).toBe(msg);
    expect(component.oldPass).toBe('vieja');
  });
});
