import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { LoginComponent } from './login.component';
import { AuthService } from '../../../services/auth.service';
import { SegundoFactorService } from '../../../services/segundo-factor.service';
import { generarQr, qrSvgPath } from './qr-code';

// Legacy: front-tarificador/src/views/Auth/Login.vue + service/AuthService.js.
// Approved deviation (odd/tasks/login-systems-validation.md): systems are no longer
// fetched on every email keystroke (legacy Login.vue:132-135); they are revealed only
// after POST /auth/validate-credentials succeeds, as a later step of a one-question-per-screen
// flow (design/login-dinamico/02-conversacional.html) instead of a dropdown.
// odd/tasks/doble-factor.md T6 (S1, S3, S5-S8): between the password and the system the user always passes
// the second factor — the 6-digit code (or a recovery code) or, without an active factor, the forced enrolment.

const SISTEMAS = [
  { SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' },
  { SIST_ID: 3, SIST_NOMBRE: 'SUI853' }
];
const PASO_ACTIVO = { token: 'paso-secreto-1', estado: 'ACTIVO', requiereEnrolamiento: false, expiraEnSegundos: 300 };
const PASO_ENROLAR = { token: 'paso-secreto-1', estado: 'SIN_ENROLAR', requiereEnrolamiento: true, expiraEnSegundos: 300 };
const URI = 'otpauth://totp/Veolia:ana@veolia.com?secret=JBSWY3DPEHPK3PXP&issuer=Veolia';
const CLAVE = 'JBSW Y3DP EHPK 3PXP';
const CODIGOS = ['K7QD-M2XP', 'R4TW-9HJC', 'N8VB-3FKS', 'P2ZM-6QRT', 'H5XC-W7DN', 'T9JF-4KBV', 'M3RS-8YGQ', 'W6DP-2VHX', 'C4NK-7TZJ', 'Y8QH-5MCW'];

function httpError(status: number, error: object, headers?: Record<string, string>) {
  return throwError(() => new HttpErrorResponse({ status, error, headers: headers ? new HttpHeaders(headers) : undefined }));
}

function setup(overrides: Record<string, unknown> = {}, sfOverrides: Record<string, unknown> = {}) {
  const authService = {
    getSistemasByCorreo: vi.fn(() => of(SISTEMAS)),
    validateCredentials: vi.fn(() => of({ sistemas: SISTEMAS, segundoFactor: PASO_ACTIVO })),
    login: vi.fn(() => of({ auth_token: 'tok', usuario: { SISU_ID: 9 }, sistema: SISTEMAS[0] })),
    cambiarClaveObligatoria: vi.fn(() => of({ status: 200, message: 'Contraseña actualizada' })),
    ...overrides
  };
  const segundoFactor = {
    estado: vi.fn(),
    verificar: vi.fn(() => of({ segundoFactorToken: 'prueba-codigo', expiraEnSegundos: 300 })),
    recuperacion: vi.fn(() => of({ segundoFactorToken: 'prueba-recuperacion', expiraEnSegundos: 300, codigosRecuperacionRestantes: 9 })),
    iniciarEnrolamiento: vi.fn(() => of({ otpauthUri: URI, claveManual: CLAVE })),
    confirmarEnrolamiento: vi.fn(() => of({ codigosRecuperacion: [...CODIGOS], segundoFactorToken: 'prueba-enrolamiento', expiraEnSegundos: 300 })),
    ...sfOverrides
  };
  const router = { navigate: vi.fn() };
  TestBed.configureTestingModule({
    imports: [LoginComponent],
    providers: [
      { provide: AuthService, useValue: authService },
      { provide: SegundoFactorService, useValue: segundoFactor },
      { provide: Router, useValue: router }
    ]
  });
  const fixture = TestBed.createComponent(LoginComponent);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, authService, segundoFactor, router, el: fixture.nativeElement as HTMLElement };
}

function validated(overrides: Record<string, unknown> = {}, sfOverrides: Record<string, unknown> = {}) {
  const ctx = setup(overrides, sfOverrides);
  ctx.component.email = 'ana@veolia.com';
  ctx.component.password = 'secreta';
  ctx.component.validateCredentials();
  ctx.fixture.detectChanges();
  return ctx;
}

/** Password ok + a valid app code: the system step. */
function enSistemas(overrides: Record<string, unknown> = {}, sfOverrides: Record<string, unknown> = {}) {
  const ctx = validated(overrides, sfOverrides);
  ctx.component.verificarCodigo('123456');
  ctx.fixture.detectChanges();
  return ctx;
}

function enrolando(sfOverrides: Record<string, unknown> = {}, overrides: Record<string, unknown> = {}) {
  return validated({ validateCredentials: vi.fn(() => of({ sistemas: SISTEMAS, segundoFactor: PASO_ENROLAR })), ...overrides }, sfOverrides);
}

function texto(el: HTMLElement, selector: string): string {
  return el.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
}

function otpInputs(el: HTMLElement): HTMLInputElement[] {
  return Array.from(el.querySelectorAll('app-codigo-otp input'));
}

describe('LoginComponent (legacy views/Auth/Login.vue)', () => {
  afterEach(() => {
    localStorage.clear();
    sessionStorage.clear();
    vi.useRealTimers();
  });

  // Deviation login-systems-validation.md: legacy Login.vue:133-134 called getSistemas on each email change.
  it('does not query systems while the email is typed', () => {
    const { component, authService } = setup();
    component.email = 'ana@veolia.com';
    component.onCredentialsChange();
    expect(authService.getSistemasByCorreo).not.toHaveBeenCalled();
    expect(authService.validateCredentials).not.toHaveBeenCalled();
  });

  // Deviation login-systems-validation.md; legacy Dropdown optionLabel SIST_NOMBRE / optionValue SIST_ID (Login.vue:31-33).
  it('validates email+password once and, after the second factor, offers the systems by SIST_NOMBRE', () => {
    const { fixture, component, authService } = enSistemas();
    fixture.detectChanges();
    expect(authService.validateCredentials).toHaveBeenCalledTimes(1);
    expect(authService.validateCredentials).toHaveBeenCalledWith('ana@veolia.com', 'secreta');
    expect(component.sistemas).toEqual(SISTEMAS);
    expect(component.step).toBe(4);
    const labels = Array.from(document.querySelectorAll('.system-options .system-option-name')).map(b => b.textContent?.trim());
    expect(labels).toEqual(['VEO-Regulator', 'SUI853']);
  });

  // Legacy AuthService.js:9-14 posts { correo, pass, idSistema } to auth/login (T6 adds the second-factor proof);
  // Login.vue:104,109 stores jwtOken and goes to "/".
  it('logs in with correo/pass/idSistema and the second-factor proof, stores jwtOken and navigates to "/"', () => {
    const { component, authService, router } = enSistemas();
    component.selectSistema(3);
    expect(authService.login).toHaveBeenCalledWith({ correo: 'ana@veolia.com', pass: 'secreta', idSistema: 3, segundoFactorToken: 'prueba-codigo' });
    expect(localStorage.getItem('jwtOken')).toBe('tok');
    expect(router.navigate).toHaveBeenCalledWith(['/']);
  });

  // odd/tasks/superadmin-multisistema.md T4 (S4): a superadmin sees their normal systems plus the "Control"
  // option (SIST_ID -1, last). Choosing it gives the superadmin-only view on /panel; a normal system lands on "/".
  const OPCION_SUPERADMIN = { SIST_ID: -1, SIST_NOMBRE: 'Control', esModoSuperAdmin: true };
  const SISTEMAS_SUPERADMIN = [...SISTEMAS, OPCION_SUPERADMIN];

  function enSistemasSuperAdmin() {
    return enSistemas({
      validateCredentials: vi.fn(() => of({ sistemas: SISTEMAS_SUPERADMIN, segundoFactor: PASO_ACTIVO })),
      login: vi.fn((req: { idSistema: number }) => of({
        auth_token: 'tok',
        usuario: { SISU_ID: 70, esSuperAdmin: true },
        sistema: SISTEMAS_SUPERADMIN.find(s => s.SIST_ID === req.idSistema)
      }))
    });
  }

  it('offers a superadmin the "Control" option after their systems, marked with a shield', () => {
    const { fixture, el } = enSistemasSuperAdmin();
    fixture.detectChanges();
    const opciones = Array.from(el.querySelectorAll('.system-options .system-option'));
    expect(opciones.map(b => b.querySelector('.system-option-name')?.textContent?.trim())).toEqual(['VEO-Regulator', 'SUI853', 'Control']);
    expect(opciones.map(b => b.classList.contains('system-option-superadmin'))).toEqual([false, false, true]);
    expect(opciones[2].querySelector('.system-option-name .pi-shield')).not.toBeNull();
    expect(opciones[0].querySelector('.pi-shield')).toBeNull();
  });

  it('sends a superadmin who picks the "Control" option to /panel', () => {
    const { component, authService, router } = enSistemasSuperAdmin();
    component.selectSistema(-1);
    expect(authService.login).toHaveBeenCalledWith({ correo: 'ana@veolia.com', pass: 'secreta', idSistema: -1, segundoFactorToken: 'prueba-codigo' });
    expect(JSON.parse(localStorage.getItem('sistema')!)).toEqual(OPCION_SUPERADMIN);
    expect(router.navigate).toHaveBeenCalledTimes(1);
    expect(router.navigate).toHaveBeenCalledWith(['/panel']);
  });

  it('lets a superadmin pick the "Control" option by its number', () => {
    const { component, authService } = enSistemasSuperAdmin();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: '3' }));
    expect(component.idSistema).toBe(-1);
    expect(authService.login).toHaveBeenCalledWith(expect.objectContaining({ idSistema: -1 }));
  });

  it('sends a superadmin who picks a normal system to "/", like any user', () => {
    const { component, router } = enSistemasSuperAdmin();
    component.selectSistema(1);
    expect(router.navigate).toHaveBeenCalledTimes(1);
    expect(router.navigate).toHaveBeenCalledWith(['/']);
  });

  it('keeps sending everyone else to "/" (esSuperAdmin false or missing)', () => {
    const { component, router } = enSistemas({
      login: vi.fn(() => of({ auth_token: 'tok', usuario: { SISU_ID: 9, esSuperAdmin: false }, sistema: SISTEMAS[0] }))
    });
    component.selectSistema(1);
    expect(router.navigate).toHaveBeenCalledWith(['/']);
    expect(router.navigate).not.toHaveBeenCalledWith(['/panel']);
  });

  // Legacy Login.vue:96-98: 401 -> "Usuario o Pass Incorrecto" and the password is cleared.
  it('shows "Usuario o Pass Incorrecto" on 401 from login and clears the password', () => {
    const { fixture, component, el, router } = enSistemas({ login: vi.fn(() => throwError(() => ({ status: 401 }))) });
    component.selectSistema(1);
    fixture.detectChanges();
    expect(component.error).toBe('Usuario o Pass Incorrecto');
    expect(component.password).toBe('');
    expect(component.email).toBe('ana@veolia.com');
    expect(component.step).toBe(2);
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('Usuario o Pass Incorrecto');
    expect(router.navigate).not.toHaveBeenCalled();
    expect(localStorage.getItem('jwtOken')).toBeNull();
  });

  // Legacy Login.vue:99-102: 404 -> "Usuario no existe o inactivo", email and password cleared.
  it('shows "Usuario no existe o inactivo" on 404 and clears email and password', () => {
    const { component, router } = enSistemas({ login: vi.fn(() => throwError(() => ({ status: 404 }))) });
    component.selectSistema(1);
    expect(component.error).toBe('Usuario no existe o inactivo');
    expect(component.email).toBe('');
    expect(component.password).toBe('');
    expect(component.step).toBe(1);
    expect(router.navigate).not.toHaveBeenCalled();
  });

  // Legacy 401 message (Login.vue:97) reused for the approved credential preflight (login-systems-validation.md).
  it('shows "Usuario o Pass Incorrecto" when validate-credentials answers 401 and reveals no systems', () => {
    const { component, segundoFactor } = validated({ validateCredentials: vi.fn(() => throwError(() => ({ status: 401 }))) });
    expect(component.error).toBe('Usuario o Pass Incorrecto');
    expect(component.sistemas).toEqual([]);
    expect(component.step).toBe(2);
    expect(segundoFactor.iniciarEnrolamiento).not.toHaveBeenCalled();
  });

  // odd/tasks/politica-clave-parametrizable.md T2b (S4, L8 "Nunca mostrarlo (siempre genérico)"): a locked account gets the
  // generic 401 and the screen shows the generic text at both steps; even a 401 body carrying another message or a codigo
  // (as the first T2 build sent) never reaches the screen.
  const OTRO_CUERPO = { status: 401, message: 'Su cuenta está bloqueada por intentos fallidos de contraseña.', codigo: 'CUENTA_BLOQUEADA' };

  it('shows only "Usuario o Pass Incorrecto" when validate-credentials answers 401, whatever its body, and reveals no systems', () => {
    const { component, el, fixture, segundoFactor } = validated({ validateCredentials: vi.fn(() => httpError(401, OTRO_CUERPO)) });
    fixture.detectChanges();
    expect(component.error).toBe('Usuario o Pass Incorrecto');
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('Usuario o Pass Incorrecto');
    expect(component.sistemas).toEqual([]);
    expect(component.step).toBe(2);
    expect(segundoFactor.iniciarEnrolamiento).not.toHaveBeenCalled();
  });

  it('shows only "Usuario o Pass Incorrecto" when login answers 401, whatever its body, and clears the password', () => {
    const { fixture, component, el, router } = enSistemas({ login: vi.fn(() => httpError(401, OTRO_CUERPO)) });
    component.selectSistema(1);
    fixture.detectChanges();
    expect(component.error).toBe('Usuario o Pass Incorrecto');
    expect(component.password).toBe('');
    expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('Usuario o Pass Incorrecto');
    expect(router.navigate).not.toHaveBeenCalled();
  });

  // Legacy Login.vue:90 + 111-112: an invalid email shows "El email no es valido" and no request is sent.
  it('invalid email shows "El email no es valido" like legacy Login.vue:112', () => {
    const { component, authService } = setup();
    component.email = 'ana@veolia';
    component.password = 'secreta';
    component.validateCredentials();
    expect(authService.validateCredentials).not.toHaveBeenCalled();
    expect(component.error).toBe('El email no es valido');
  });

  // Legacy Login.vue:114-120: empty fields list "El email es obligatorio" / "El pass es obligatorio".
  it('empty email/password show "El email es obligatorio" and "El pass es obligatorio" like legacy Login.vue:115-120', () => {
    const { component, authService } = setup();
    component.validateCredentials();
    expect(authService.validateCredentials).not.toHaveBeenCalled();
    expect(component.error).toContain('El email es obligatorio');
    expect(component.error).toContain('El pass es obligatorio');
  });

  // Legacy Login.vue:90 validates the email regex before any request.
  it('sends no request for an invalid email', () => {
    const { component, authService } = setup();
    component.email = 'ana@veolia';
    component.password = 'secreta';
    component.validateCredentials();
    expect(authService.validateCredentials).not.toHaveBeenCalled();
    expect(authService.login).not.toHaveBeenCalled();
  });

  // Design 02-conversacional: step 1 asks only for the email, with the legacy email messages.
  it('step 1 checks the email with the legacy messages before asking for the password', () => {
    const { component, authService } = setup();
    expect(component.step).toBe(1);
    component.nextFromEmail();
    expect(component.error).toBe('El email es obligatorio');
    expect(component.step).toBe(1);
    component.email = 'ana@veolia';
    component.nextFromEmail();
    expect(component.error).toBe('El email no es valido');
    expect(component.step).toBe(1);
    component.email = 'ana@veolia.com';
    component.nextFromEmail();
    expect(component.error).toBe('');
    expect(component.step).toBe(2);
    expect(authService.validateCredentials).not.toHaveBeenCalled();
  });

  // Design 02-conversacional: going back from the password keeps the typed email.
  it('backToEmail returns to step 1 keeping the email and dropping the password', () => {
    const { component } = setup();
    component.email = 'ana@veolia.com';
    component.nextFromEmail();
    component.password = 'secreta';
    component.backToEmail();
    expect(component.step).toBe(1);
    expect(component.email).toBe('ana@veolia.com');
    expect(component.password).toBe('');
  });

  // Design 02-conversacional: on the system step the number keys pick the system in the listed order.
  it('pressing a number on the system step logs in with that system', () => {
    const { component, authService } = enSistemas();
    component.onKeydown(new KeyboardEvent('keydown', { key: '2' }));
    expect(authService.login).toHaveBeenCalledWith({ correo: 'ana@veolia.com', pass: 'secreta', idSistema: 3, segundoFactorToken: 'prueba-codigo' });
  });

  it('number keys beyond the listed systems do nothing', () => {
    const { component, authService } = enSistemas();
    component.onKeydown(new KeyboardEvent('keydown', { key: '3' }));
    expect(authService.login).not.toHaveBeenCalled();
  });

  it('number keys do nothing before the system step', () => {
    const { component, authService } = setup();
    component.onKeydown(new KeyboardEvent('keydown', { key: '1' }));
    expect(authService.login).not.toHaveBeenCalled();
  });

  it('number keys do nothing on the code step', () => {
    const { component, authService } = validated();
    component.onKeydown(new KeyboardEvent('keydown', { key: '1' }));
    expect(authService.login).not.toHaveBeenCalled();
  });

  it('number keys with Ctrl, Cmd or Alt do not pick a system', () => {
    const { component, authService } = enSistemas();
    component.onKeydown(new KeyboardEvent('keydown', { key: '1', ctrlKey: true }));
    component.onKeydown(new KeyboardEvent('keydown', { key: '1', metaKey: true }));
    component.onKeydown(new KeyboardEvent('keydown', { key: '1', altKey: true }));
    expect(authService.login).not.toHaveBeenCalled();
  });

  it('number keys do nothing while login is in flight', () => {
    const { component, authService } = enSistemas();
    component.loading = true;
    component.onKeydown(new KeyboardEvent('keydown', { key: '1' }));
    expect(authService.login).not.toHaveBeenCalled();
  });

  it('editing the password after validation drops the systems and returns to step 2', () => {
    const { component } = validated();
    component.onPasswordChange();
    expect(component.sistemas).toEqual([]);
    expect(component.credentialsValidated).toBe(false);
    expect(component.step).toBe(2);
  });

  it('backToEmail from the system step clears the validated state and the proof', () => {
    const { component, authService } = enSistemas();
    component.backToEmail();
    component.selectSistema(1);
    expect(component.step).toBe(1);
    expect(authService.login).not.toHaveBeenCalled();
  });

  // The eye on the password step reveals the password only while the pointer is over it, it is pressed
  // or Space/Enter is held on it — no click toggles it, and it never stays revealed after the interaction.
  describe('password eye (reveal while hovered or held)', () => {
    function enClave(overrides: Record<string, unknown> = {}) {
      const ctx = setup(overrides);
      ctx.component.email = 'ana@veolia.com';
      ctx.component.nextFromEmail();
      ctx.fixture.detectChanges();
      const input = () => ctx.el.querySelector<HTMLInputElement>('#login-password')!;
      const ojo = () => ctx.el.querySelector<HTMLButtonElement>('button.password-reveal')!;
      const disparar = (evento: Event) => {
        ojo().dispatchEvent(evento);
        ctx.fixture.detectChanges();
      };
      return { ...ctx, input, ojo, disparar };
    }
    const puntero = (tipo: string, pointerType = 'mouse') => new PointerEvent(tipo, { pointerType, bubbles: true, cancelable: true });
    const tecla = (tipo: string, key: string) => new KeyboardEvent(tipo, { key, bubbles: true, cancelable: true });

    function esperarOculta(ctx: ReturnType<typeof enClave>) {
      expect(ctx.input().type).toBe('password');
      expect(ctx.ojo().getAttribute('aria-pressed')).toBe('false');
      expect(ctx.ojo().querySelector('i')!.classList.contains('pi-eye')).toBe(true);
      expect(ctx.ojo().querySelector('i')!.classList.contains('pi-eye-slash')).toBe(false);
    }
    function esperarVisible(ctx: ReturnType<typeof enClave>) {
      expect(ctx.input().type).toBe('text');
      expect(ctx.ojo().getAttribute('aria-pressed')).toBe('true');
      expect(ctx.ojo().querySelector('i')!.classList.contains('pi-eye-slash')).toBe(true);
      expect(ctx.ojo().querySelector('i')!.classList.contains('pi-eye')).toBe(false);
    }

    it('renders an accessible, non-submit eye button next to a hidden current-password field', () => {
      const ctx = enClave();
      const ojo = ctx.ojo();
      expect(ojo).not.toBeNull();
      expect(ojo.type).toBe('button');
      expect(ojo.getAttribute('tabindex')).toBe('0');
      expect(ojo.getAttribute('aria-label')).toBe('Mostrar contraseña mientras mantenés el puntero');
      expect(ojo.getAttribute('aria-controls')).toBe('login-password');
      expect(ctx.input().getAttribute('autocomplete')).toBe('current-password');
      esperarOculta(ctx);
    });

    it('shows the password while the mouse is over the eye and hides it when the mouse leaves', () => {
      const ctx = enClave();
      ctx.disparar(puntero('pointerenter'));
      esperarVisible(ctx);
      ctx.disparar(puntero('pointerleave'));
      esperarOculta(ctx);
      expect(ctx.input().getAttribute('autocomplete')).toBe('current-password');
    });

    it('does not toggle on click: a click while hovering keeps it shown and leaving still hides it', () => {
      const ctx = enClave();
      ctx.component.password = 'secreta';
      ctx.disparar(puntero('pointerenter'));
      ctx.disparar(puntero('pointerdown'));
      ctx.disparar(puntero('pointerup'));
      ctx.disparar(new MouseEvent('click', { bubbles: true, cancelable: true }));
      esperarVisible(ctx);
      ctx.disparar(puntero('pointerleave'));
      esperarOculta(ctx);
      expect(ctx.authService.validateCredentials).not.toHaveBeenCalled();
      expect(ctx.component.password).toBe('secreta');
      expect(ctx.component.step).toBe(2);
    });

    it('on touch it shows only while pressed (pointerdown) and hides on pointerup, pointercancel or pointerleave', () => {
      const ctx = enClave();
      ctx.disparar(puntero('pointerenter', 'touch'));
      esperarOculta(ctx);
      ctx.disparar(puntero('pointerdown', 'touch'));
      esperarVisible(ctx);
      ctx.disparar(puntero('pointerup', 'touch'));
      esperarOculta(ctx);
      ctx.disparar(puntero('pointerdown', 'touch'));
      esperarVisible(ctx);
      ctx.disparar(puntero('pointercancel', 'touch'));
      esperarOculta(ctx);
      ctx.disparar(puntero('pointerdown', 'touch'));
      esperarVisible(ctx);
      ctx.disparar(puntero('pointerleave', 'touch'));
      esperarOculta(ctx);
    });

    it('with the keyboard it shows while Space or Enter is held on the eye and hides on keyup or blur', () => {
      const ctx = enClave();
      ctx.component.password = 'secreta';
      ctx.ojo().focus();
      const espacio = tecla('keydown', ' ');
      ctx.disparar(espacio);
      esperarVisible(ctx);
      expect(espacio.defaultPrevented).toBe(true);
      ctx.disparar(tecla('keyup', ' '));
      esperarOculta(ctx);
      const enter = tecla('keydown', 'Enter');
      ctx.disparar(enter);
      esperarVisible(ctx);
      expect(enter.defaultPrevented).toBe(true);
      ctx.disparar(tecla('keyup', 'Enter'));
      esperarOculta(ctx);
      ctx.disparar(tecla('keydown', ' '));
      esperarVisible(ctx);
      ctx.disparar(new FocusEvent('blur'));
      esperarOculta(ctx);
      ctx.disparar(tecla('keydown', 'a'));
      esperarOculta(ctx);
      expect(ctx.authService.validateCredentials).not.toHaveBeenCalled();
      expect(ctx.component.step).toBe(2);
    });

    it('keeps the focus and the caret in the password field while revealing', async () => {
      const ctx = enClave();
      const input = ctx.input();
      ctx.component.password = 'secreta';
      ctx.fixture.detectChanges();
      await ctx.fixture.whenStable();
      expect(input.value).toBe('secreta');
      input.focus();
      input.setSelectionRange(3, 3);
      const mousedown = new MouseEvent('mousedown', { bubbles: true, cancelable: true });
      ctx.disparar(mousedown);
      expect(mousedown.defaultPrevented).toBe(true);
      ctx.disparar(puntero('pointerenter'));
      esperarVisible(ctx);
      expect(document.activeElement).toBe(input);
      expect([input.selectionStart, input.selectionEnd]).toEqual([3, 3]);
      ctx.disparar(puntero('pointerleave'));
      esperarOculta(ctx);
      expect(document.activeElement).toBe(input);
      expect([input.selectionStart, input.selectionEnd]).toEqual([3, 3]);
    });

    it('hides the password when the form is submitted, even with the pointer still over the eye', () => {
      const ctx = enClave({ validateCredentials: vi.fn(() => httpError(401, {})) });
      ctx.component.password = 'secreta';
      ctx.disparar(puntero('pointerenter'));
      esperarVisible(ctx);
      ctx.input().closest('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
      ctx.fixture.detectChanges();
      expect(ctx.authService.validateCredentials).toHaveBeenCalledTimes(1);
      expect(ctx.component.step).toBe(2);
      esperarOculta(ctx);
    });

    it('comes back hidden after leaving the step while it was shown', () => {
      const ctx = enClave();
      ctx.disparar(puntero('pointerdown', 'touch'));
      esperarVisible(ctx);
      ctx.component.backToEmail();
      ctx.fixture.detectChanges();
      expect(ctx.input()).toBeNull();
      ctx.component.nextFromEmail();
      ctx.fixture.detectChanges();
      esperarOculta(ctx);
    });
  });

  describe('second factor — code (estado ACTIVO)', () => {
    it('asks for the app code right after the password, before any system (step 3 of 4)', () => {
      const { component, el } = validated();
      expect(component.pantalla).toBe('codigo');
      expect([component.step, component.totalPasos]).toEqual([3, 4]);
      expect(texto(el, '.login-count')).toBe('Paso 3 de 4');
      expect(el.querySelector('.system-options')).toBeNull();
      expect(texto(el, '.login-step')).toContain('ana@veolia.com');
      expect(otpInputs(el)).toHaveLength(6);
      expect(otpInputs(el)[0].getAttribute('autocomplete')).toBe('one-time-code');
    });

    it('submits by itself when the six digits are pasted, with the pending token', () => {
      const { el, segundoFactor, fixture, component } = validated();
      const ev = new Event('paste', { bubbles: true, cancelable: true });
      Object.defineProperty(ev, 'clipboardData', { value: { getData: () => '123456' } });
      otpInputs(el)[0].dispatchEvent(ev);
      fixture.detectChanges();
      expect(segundoFactor.verificar).toHaveBeenCalledWith('paso-secreto-1', '123456');
      expect(component.pantalla).toBe('sistema');
    });

    it('submits by itself when the sixth digit is typed', () => {
      const { el, segundoFactor } = validated();
      otpInputs(el).forEach((input, i) => {
        input.value = String(i + 1);
        input.dispatchEvent(new Event('input', { bubbles: true }));
      });
      expect(segundoFactor.verificar).toHaveBeenCalledTimes(1);
      expect(segundoFactor.verificar).toHaveBeenCalledWith('paso-secreto-1', '123456');
    });

    it('asks for the six digits before sending an incomplete code', () => {
      const { component, segundoFactor } = validated();
      component.verificarCodigo('123');
      expect(component.error).toBe('Escribí los 6 dígitos del código.');
      expect(segundoFactor.verificar).not.toHaveBeenCalled();
    });

    it('shows the server message with the attempts left on a wrong code and stays on the code step', () => {
      const message = 'El código no es correcto. Le quedan 4 intentos.';
      const { component, fixture, el } = validated({}, {
        verificar: vi.fn(() => httpError(400, { status: 400, message, codigo: 'CODIGO_INVALIDO', intentosRestantes: 4 }))
      });
      component.verificarCodigo('000000');
      fixture.detectChanges();
      expect(component.pantalla).toBe('codigo');
      expect(texto(el, '.error-message')).toBe(message);
      expect(otpInputs(el).every(i => i.getAttribute('aria-invalid') === 'true')).toBe(true);
    });

    it('shows the server message for an already used code', () => {
      const message = 'Ese código ya fue usado. Espere el siguiente código de la app. Le quedan 3 intentos.';
      const { component, fixture, el } = validated({}, {
        verificar: vi.fn(() => httpError(400, { status: 400, message, codigo: 'CODIGO_YA_USADO', intentosRestantes: 3 }))
      });
      component.verificarCodigo('111111');
      fixture.detectChanges();
      expect(texto(el, '.error-message')).toBe(message);
    });

    it('offers no "remember this device" option (S6)', () => {
      const { el } = validated();
      expect(el.textContent?.toLowerCase()).not.toContain('recordar');
      expect(el.querySelector('input[type="checkbox"]')).toBeNull();
    });

    it('shows the illustrated phone with the "Veolia" entry among other accounts', () => {
      const { el } = validated();
      const guia = el.querySelector('.login-guide');
      expect(guia).not.toBeNull();
      expect(guia?.getAttribute('aria-label')).toBe('Ilustración de lo que ves en tu celular');
      const filas = Array.from(el.querySelectorAll('.ph-row .iss')).map(f => f.textContent?.trim());
      expect(filas).toContain('Veolia');
      expect(filas.length).toBeGreaterThan(1);
      expect(el.querySelector('.ph-row.hl .iss')?.textContent?.trim()).toBe('Veolia');
    });

    it('shows no phone on the email and password steps', () => {
      const { el, fixture, component } = setup();
      expect(el.querySelector('.login-guide')).toBeNull();
      component.email = 'ana@veolia.com';
      component.nextFromEmail();
      fixture.detectChanges();
      expect(el.querySelector('.login-guide')).toBeNull();
    });

    it('shows no phone on the system step', () => {
      const { el } = enSistemas();
      expect(el.querySelector('.login-guide')).toBeNull();
    });
  });

  describe('second factor — lockout (S5)', () => {
    const bloqueo = (segundos?: number, headers?: Record<string, string>) => ({
      verificar: vi.fn(() => httpError(429, {
        status: 429, message: 'Demasiados intentos fallidos. Podrá intentar de nuevo en 3 minutos.', codigo: 'BLOQUEADO',
        ...(segundos === undefined ? {} : { segundosRestantes: segundos })
      }, headers))
    });

    it('counts down from segundosRestantes, disables the code and sends nothing while locked', () => {
      vi.useFakeTimers();
      const { component, fixture, el, segundoFactor } = validated({}, bloqueo(125));
      component.verificarCodigo('000000');
      fixture.detectChanges();
      expect(component.bloqueado).toBe(true);
      expect(texto(el, '.lock-t')).toBe('02:05');
      expect(texto(el, '.lock-box')).toContain('Verificación bloqueada');
      expect(otpInputs(el).every(i => i.disabled)).toBe(true);
      expect((el.querySelector('.recovery-link button') as HTMLButtonElement | null)?.disabled).toBe(true);

      component.verificarCodigo('123456');
      component.usarRecuperacion();
      expect(segundoFactor.verificar).toHaveBeenCalledTimes(1);
      expect(component.pantalla).toBe('codigo');

      vi.advanceTimersByTime(1000);
      fixture.detectChanges();
      expect(texto(el, '.lock-t')).toBe('02:04');

      vi.advanceTimersByTime(124000);
      fixture.detectChanges();
      expect(component.bloqueado).toBe(false);
      expect(el.querySelector('.lock-box')).toBeNull();
      expect(otpInputs(el).every(i => !i.disabled)).toBe(true);
      expect(component.error).toBe('Ya podés intentar de nuevo. Escribí el código que muestra la app ahora.');
    });

    it('falls back to Retry-After when the body has no segundosRestantes', () => {
      vi.useFakeTimers();
      const { component, fixture, el } = validated({}, bloqueo(undefined, { 'Retry-After': '60' }));
      component.verificarCodigo('000000');
      fixture.detectChanges();
      expect(texto(el, '.lock-t')).toBe('01:00');
    });

    it('a lockout during a recovery code moves back to the code step showing the countdown', () => {
      vi.useFakeTimers();
      const { component, fixture, el } = validated({}, {
        recuperacion: vi.fn(() => httpError(429, { status: 429, message: 'x', codigo: 'BLOQUEADO', segundosRestantes: 300 }))
      });
      component.usarRecuperacion();
      component.codigoRecuperacion = 'K7QD-M2XP';
      component.enviarRecuperacion();
      fixture.detectChanges();
      expect(component.pantalla).toBe('codigo');
      expect(texto(el, '.lock-t')).toBe('05:00');
    });

    it('stops the countdown when the component is destroyed', () => {
      vi.useFakeTimers();
      const { component, fixture } = validated({}, bloqueo(30));
      component.verificarCodigo('000000');
      expect(component.segundosBloqueo).toBe(30);
      fixture.destroy();
      vi.advanceTimersByTime(5000);
      // A countdown still running would set the remaining seconds again on its next tick.
      expect(component.segundosBloqueo).toBe(0);
      expect(component.error).toBe('');
    });
  });

  describe('second factor — recovery code', () => {
    it('switches to the recovery step and formats the input as XXXX-XXXX', () => {
      const { component, fixture, el } = validated();
      component.usarRecuperacion();
      fixture.detectChanges();
      expect(component.pantalla).toBe('recuperacion');
      expect([component.step, component.totalPasos]).toEqual([3, 4]);
      const input = el.querySelector('#login-recuperacion') as HTMLInputElement;
      input.value = 'k7qd m2xp9';
      input.dispatchEvent(new Event('input'));
      expect(input.value).toBe('K7QD-M2XP');
      expect(component.codigoRecuperacion).toBe('K7QD-M2XP');
    });

    it('asks for the full code before sending', () => {
      const { component, segundoFactor } = validated();
      component.usarRecuperacion();
      component.codigoRecuperacion = 'K7QD-M';
      component.enviarRecuperacion();
      expect(component.error).toBe('Escribí el código completo: 8 caracteres, con formato XXXX-XXXX.');
      expect(segundoFactor.recuperacion).not.toHaveBeenCalled();
    });

    it('enters with a recovery code, says how many are left and logs in with that proof', () => {
      const { component, fixture, el, segundoFactor, authService } = validated();
      component.usarRecuperacion();
      component.codigoRecuperacion = 'K7QD-M2XP';
      component.enviarRecuperacion();
      fixture.detectChanges();
      expect(segundoFactor.recuperacion).toHaveBeenCalledWith('paso-secreto-1', 'K7QD-M2XP');
      expect(component.pantalla).toBe('sistema');
      expect(texto(el, '.login-note')).toContain('Te quedan 9 de 10');
      component.selectSistema(1);
      expect(authService.login).toHaveBeenCalledWith({ correo: 'ana@veolia.com', pass: 'secreta', idSistema: 1, segundoFactorToken: 'prueba-recuperacion' });
    });

    it('shows the server message for an invalid or used recovery code', () => {
      const message = 'Ese código de recuperación ya fue usado. Le quedan 2 intentos.';
      const { component, fixture, el } = validated({}, {
        recuperacion: vi.fn(() => httpError(400, { status: 400, message, codigo: 'CODIGO_YA_USADO', intentosRestantes: 2 }))
      });
      component.usarRecuperacion();
      component.codigoRecuperacion = 'K7QD-M2XP';
      component.enviarRecuperacion();
      fixture.detectChanges();
      expect(component.pantalla).toBe('recuperacion');
      expect(texto(el, '.error-message')).toBe(message);
    });

    it('illustrates the saved list with the used code crossed out', () => {
      const { component, fixture, el } = validated();
      component.usarRecuperacion();
      fixture.detectChanges();
      const items = Array.from(el.querySelectorAll('.ph-paper li'));
      expect(items).toHaveLength(10);
      expect(items[0].classList.contains('usado')).toBe(true);
      expect(items.slice(1).some(i => i.classList.contains('usado'))).toBe(false);
    });

    it('goes back to the app code', () => {
      const { component } = validated();
      component.usarRecuperacion();
      component.volverAlCodigo();
      expect(component.pantalla).toBe('codigo');
    });
  });

  describe('second factor — expired step', () => {
    const vencido = { verificar: vi.fn(() => httpError(401, { status: 401, message: 'La verificación venció. Vuelva a ingresar su contraseña.', codigo: 'PASO_VENCIDO' })) };

    it('a 401 PASO_VENCIDO shows the expired step; re-entering goes to the password with a note', () => {
      const { component, fixture, el, segundoFactor } = validated({}, vencido);
      component.verificarCodigo('123456');
      fixture.detectChanges();
      expect(component.pantalla).toBe('vencido');
      expect(texto(el, '.login-step')).toContain('No se inició ninguna sesión');

      component.reingresarClave();
      fixture.detectChanges();
      expect(component.step).toBe(2);
      expect(component.password).toBe('');
      expect(component.email).toBe('ana@veolia.com');
      expect(texto(el, '.login-note')).toContain('Volvé a ingresar tu contraseña.');

      segundoFactor.verificar.mockClear();
      component.verificarCodigo('123456');
      expect(segundoFactor.verificar).not.toHaveBeenCalled();
    });

    it('validating the password again starts a new step with the new pending token', () => {
      const { component, authService, segundoFactor } = validated({}, vencido);
      component.verificarCodigo('123456');
      component.reingresarClave();
      authService.validateCredentials.mockReturnValue(of({ sistemas: SISTEMAS, segundoFactor: { ...PASO_ACTIVO, token: 'paso-2' } }));
      segundoFactor.verificar.mockReturnValue(of({ segundoFactorToken: 'prueba-2', expiraEnSegundos: 300 }));
      component.password = 'secreta';
      component.validateCredentials();
      expect(component.pantalla).toBe('codigo');
      component.verificarCodigo('654321');
      expect(segundoFactor.verificar).toHaveBeenLastCalledWith('paso-2', '654321');
    });

    it('a login 401 SEGUNDO_FACTOR_REQUERIDO (proof expired) returns to the password with the server message', () => {
      const message = 'Complete la verificación en dos pasos para iniciar sesión.';
      const { component, fixture, el, router } = enSistemas({
        login: vi.fn(() => httpError(401, { status: 401, message, codigo: 'SEGUNDO_FACTOR_REQUERIDO' }))
      });
      component.selectSistema(1);
      fixture.detectChanges();
      expect(component.step).toBe(2);
      expect(component.password).toBe('');
      expect(texto(el, '.error-message')).toBe(message);
      expect(router.navigate).not.toHaveBeenCalled();
    });

    it('refuses to continue when validate-credentials brings no second-factor step', () => {
      const { component, segundoFactor } = validated({ validateCredentials: vi.fn(() => of({ sistemas: SISTEMAS, segundoFactor: null })) });
      expect(component.step).toBe(2);
      expect(component.error).toBe('No se pudo iniciar la verificación en dos pasos. Intentá de nuevo.');
      expect(segundoFactor.iniciarEnrolamiento).not.toHaveBeenCalled();
    });

    it('keeps the legacy "no systems" message before any second-factor step', () => {
      const { component } = validated({ validateCredentials: vi.fn(() => of({ sistemas: [], segundoFactor: PASO_ACTIVO })) });
      expect(component.error).toBe('No tiene sistemas activos asignados');
      expect(component.step).toBe(2);
    });
  });

  // odd/tasks/doble-factor-por-usuario.md T4a (S6): with the second factor off for the user, the password leads
  // straight to the system step; login carries the proof the server minted after checking the password.
  describe('second factor off for this user (doble-factor-por-usuario S6)', () => {
    const SIN_SF = { requerido: false, segundoFactorToken: 'prueba-servidor', expiraEnSegundos: 300 };
    const sinSegundoFactor = (overrides: Record<string, unknown> = {}) =>
      validated({ validateCredentials: vi.fn(() => of({ sistemas: SISTEMAS, segundoFactor: SIN_SF })), ...overrides });

    it('skips the code step and the enrolment and shows the system step (step 3 of 3)', () => {
      const { component, el, segundoFactor } = sinSegundoFactor();
      expect(component.pantalla).toBe('sistema');
      expect(otpInputs(el)).toHaveLength(0);
      expect(el.querySelector('#login-codigo-title, #login-enrol-title')).toBeNull();
      expect(texto(el, '.login-count')).toBe('Paso 3 de 3');
      expect(texto(el, '.step-num')).toBe('3 Destino');
      expect(el.querySelector('.login-note')).toBeNull();
      const labels = Array.from(el.querySelectorAll('.system-options .system-option-name')).map(b => b.textContent?.trim());
      expect(labels).toEqual(['VEO-Regulator', 'SUI853']);
      expect(segundoFactor.verificar).not.toHaveBeenCalled();
      expect(segundoFactor.iniciarEnrolamiento).not.toHaveBeenCalled();
    });

    it('logs in with the server proof', () => {
      const { component, authService, router } = sinSegundoFactor();
      component.selectSistema(3);
      expect(authService.login).toHaveBeenCalledWith({ correo: 'ana@veolia.com', pass: 'secreta', idSistema: 3, segundoFactorToken: 'prueba-servidor' });
      expect(router.navigate).toHaveBeenCalledWith(['/']);
    });

    it('an expired server proof (login 401 SEGUNDO_FACTOR_REQUERIDO) returns to the password with the server message', () => {
      const message = 'Complete la verificación en dos pasos para iniciar sesión.';
      const { component, fixture, el, router } = sinSegundoFactor({
        login: vi.fn(() => httpError(401, { status: 401, message, codigo: 'SEGUNDO_FACTOR_REQUERIDO' }))
      });
      component.selectSistema(1);
      fixture.detectChanges();
      expect(component.step).toBe(2);
      expect(component.password).toBe('');
      expect(texto(el, '.error-message')).toBe(message);
      expect(router.navigate).not.toHaveBeenCalled();
    });

    it('keeps the code step when the second factor is on (requerido: true)', () => {
      const { component, el, authService } = validated({
        validateCredentials: vi.fn(() => of({ sistemas: SISTEMAS, segundoFactor: { requerido: true, ...PASO_ACTIVO } }))
      });
      expect(component.pantalla).toBe('codigo');
      expect(texto(el, '.login-count')).toBe('Paso 3 de 4');
      component.selectSistema(1);
      expect(authService.login).not.toHaveBeenCalled();
    });

    it('editing the password drops the server proof', () => {
      const { component, authService } = sinSegundoFactor();
      component.onPasswordChange();
      component.selectSistema(1);
      expect(component.step).toBe(2);
      expect(authService.login).not.toHaveBeenCalled();
    });
  });

  describe('second factor — forced enrolment (S3)', () => {
    it('starts the enrolment right after the password (step 3 of 5) and suggests neutral authenticator apps', () => {
      const { component, el, segundoFactor } = enrolando();
      expect(component.pantalla).toBe('enrolamiento');
      expect(component.enPaso).toBe(1);
      expect(texto(el, '.login-count')).toBe('Paso 3 de 5');
      expect(segundoFactor.iniciarEnrolamiento).toHaveBeenCalledWith('paso-secreto-1');
      const paso = texto(el, '.login-step');
      expect(paso).toContain('Google Authenticator');
      expect(paso).toContain('Microsoft Authenticator');
      expect(el.querySelector('.login-step img')).toBeNull();
      expect(texto(el, '.login-guide')).toContain('Tienda de apps');
    });

    it('draws the QR from the otpauth URI in the browser and shows the manual key', () => {
      const { component, fixture, el } = enrolando();
      component.enrolSiguiente();
      fixture.detectChanges();
      expect(component.enPaso).toBe(2);
      const svg = el.querySelector('.qr-box svg');
      const matriz = generarQr(URI);
      expect(svg?.getAttribute('viewBox')).toBe(`-4 -4 ${matriz.length + 8} ${matriz.length + 8}`);
      expect(svg?.querySelector('path')?.getAttribute('d')).toBe(qrSvgPath(matriz));
      expect(texto(el, '.manual-key')).toBe(CLAVE);
      expect(el.querySelector('img[src*="otpauth"], img[src*="secret"]')).toBeNull();
      expect(el.querySelector('.login-guide .ph-cam')).not.toBeNull();
    });

    it('copies the manual key without spaces', async () => {
      const writeText = vi.fn(() => Promise.resolve());
      Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
      const { component, fixture, el } = enrolando();
      component.enrolSiguiente();
      await component.copiarClave();
      fixture.detectChanges();
      expect(writeText).toHaveBeenCalledWith('JBSWY3DPEHPK3PXP');
      expect(texto(el, '.copy-status')).toContain('Clave copiada');
    });

    it('activates with the first valid code, then shows the 10 recovery codes once', () => {
      const { component, fixture, el, segundoFactor } = enrolando();
      component.enrolSiguiente();
      component.enrolSiguiente();
      fixture.detectChanges();
      expect(component.enPaso).toBe(3);
      expect(otpInputs(el)).toHaveLength(6);
      component.confirmarEnrolamiento('123456');
      fixture.detectChanges();
      expect(segundoFactor.confirmarEnrolamiento).toHaveBeenCalledWith('paso-secreto-1', '123456');
      expect(component.enPaso).toBe('ok');
      expect(texto(el, '.login-ok')).toContain('Doble factor activado');

      component.verCodigos();
      fixture.detectChanges();
      expect(component.pantalla).toBe('codigos');
      expect(texto(el, '.login-count')).toBe('Paso 4 de 5');
      expect(Array.from(el.querySelectorAll('.codes-list li')).map(li => li.textContent?.trim())).toEqual(CODIGOS);
    });

    it('requires "Ya los guardé" before continuing, then logs in with the enrolment proof', () => {
      const { component, fixture, el, authService } = enrolando();
      component.enrolSiguiente();
      component.enrolSiguiente();
      component.confirmarEnrolamiento('123456');
      component.verCodigos();
      fixture.detectChanges();

      const continuar = el.querySelector('.codes-continue button') as HTMLButtonElement;
      expect(continuar.disabled).toBe(true);
      component.continuarTrasCodigos();
      expect(component.pantalla).toBe('codigos');

      const check = el.querySelector('#codigos-guardados') as HTMLInputElement;
      check.click();
      fixture.detectChanges();
      expect(continuar.disabled).toBe(false);
      continuar.click();
      fixture.detectChanges();

      expect(component.pantalla).toBe('sistema');
      expect(texto(el, '.login-count')).toBe('Paso 5 de 5');
      expect(texto(el, '.login-note')).toContain('Doble factor activo');
      expect(el.querySelector('.codes-list')).toBeNull();
      component.selectSistema(3);
      expect(authService.login).toHaveBeenCalledWith({ correo: 'ana@veolia.com', pass: 'secreta', idSistema: 3, segundoFactorToken: 'prueba-enrolamiento' });
    });

    it('downloads the codes as a .txt file built in the browser', () => {
      const blobs: Blob[] = [];
      const createObjectURL = vi.fn((b: Blob) => { blobs.push(b); return 'blob:codigos'; });
      const revokeObjectURL = vi.fn();
      Object.assign(URL, { createObjectURL, revokeObjectURL });
      const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
      const { component, fixture, el } = enrolando();
      component.enrolSiguiente();
      component.enrolSiguiente();
      component.confirmarEnrolamiento('123456');
      component.verCodigos();
      component.descargarCodigos();
      fixture.detectChanges();

      expect(click).toHaveBeenCalledTimes(1);
      const anchor = click.mock.contexts[0] as HTMLAnchorElement;
      expect(anchor.download).toBe('veolia-codigos-recuperacion.txt');
      expect(blobs[0].type).toContain('text/plain');
      expect(revokeObjectURL).toHaveBeenCalledWith('blob:codigos');
      expect(texto(el, '.codes-status')).toContain('veolia-codigos-recuperacion.txt');
      click.mockRestore();
      return new Promise<string>(resolve => {
        const lector = new FileReader();
        lector.onload = () => resolve(String(lector.result));
        lector.readAsText(blobs[0]);
      }).then(contenido => {
        CODIGOS.forEach(c => expect(contenido).toContain(c));
        expect(contenido).toContain('ana@veolia.com');
      });
    });

    it('copies the 10 codes', async () => {
      const writeText = vi.fn(() => Promise.resolve());
      Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
      const { component } = enrolando();
      component.enrolSiguiente();
      component.enrolSiguiente();
      component.confirmarEnrolamiento('123456');
      component.verCodigos();
      await component.copiarCodigos();
      const copiado = (writeText.mock.calls[0] as unknown as [string])[0];
      CODIGOS.forEach(c => expect(copiado).toContain(c));
    });

    it('shows the server message on a wrong first code and keeps the enrolment step', () => {
      const message = 'El código no es correcto. Le quedan 4 intentos.';
      const { component, fixture, el } = enrolando({
        confirmarEnrolamiento: vi.fn(() => httpError(400, { status: 400, message, codigo: 'CODIGO_INVALIDO', intentosRestantes: 4 }))
      });
      component.enrolSiguiente();
      component.enrolSiguiente();
      component.confirmarEnrolamiento('000000');
      fixture.detectChanges();
      expect(component.enPaso).toBe(3);
      expect(texto(el, '.error-message')).toBe(message);
    });

    it('YA_ACTIVO while starting moves to the code step with the server message', () => {
      const message = 'La verificación en dos pasos ya está activa. Ingrese el código de la app.';
      const { component } = enrolando({ iniciarEnrolamiento: vi.fn(() => httpError(409, { status: 409, message, codigo: 'YA_ACTIVO' })) });
      expect(component.pantalla).toBe('codigo');
      expect(component.error).toBe(message);
      expect(component.totalPasos).toBe(4);
    });

    it('an expired step while enrolling goes to the expired screen', () => {
      const { component } = enrolando({
        confirmarEnrolamiento: vi.fn(() => httpError(401, { status: 401, message: 'x', codigo: 'PASO_VENCIDO' }))
      });
      component.enrolSiguiente();
      component.enrolSiguiente();
      component.confirmarEnrolamiento('123456');
      expect(component.pantalla).toBe('vencido');
      expect(component.claveManual).toBe('');
      expect(component.qrPath).toBe('');
    });

    it('"Salir sin ingresar" drops the enrolment data', () => {
      const { component } = enrolando();
      component.enrolSiguiente();
      component.backToEmail();
      expect(component.step).toBe(1);
      expect(component.claveManual).toBe('');
      expect(component.qrPath).toBe('');
    });
  });

  describe('second factor — secrets stay in memory only (S7)', () => {
    const SECRETOS = ['paso-secreto-1', 'prueba-enrolamiento', 'JBSWY3DPEHPK3PXP', 'otpauth', ...CODIGOS];

    it('never stores nor logs the pending token, proof, URI, key or recovery codes', () => {
      const consola = (['log', 'info', 'debug', 'warn', 'error'] as const).map(m => vi.spyOn(console, m).mockImplementation(() => undefined));
      const { component } = enrolando();
      component.enrolSiguiente();
      component.enrolSiguiente();
      component.confirmarEnrolamiento('123456');
      component.verCodigos();
      component.codigosGuardados = true;
      component.continuarTrasCodigos();
      component.selectSistema(1);

      const guardado = [localStorage, sessionStorage].flatMap(s => Array.from({ length: s.length }, (_, i) => `${s.key(i)}=${s.getItem(s.key(i)!)}`)).join('\n');
      expect(Object.keys(localStorage).sort()).toEqual(['jwtOken', 'sistema', 'usuario']);
      SECRETOS.forEach(s => expect(guardado).not.toContain(s));
      const logs = JSON.stringify(consola.flatMap(c => c.mock.calls));
      SECRETOS.forEach(s => expect(logs).not.toContain(s));
      consola.forEach(c => c.mockRestore());
    });

    it('clears the codes, key, QR and password when leaving the screen', () => {
      const { component, fixture, segundoFactor } = enrolando();
      component.enrolSiguiente();
      component.enrolSiguiente();
      component.confirmarEnrolamiento('123456');
      component.verCodigos();
      fixture.destroy();
      expect(component.codigosRecuperacion).toEqual([]);
      expect(component.claveManual).toBe('');
      expect(component.qrPath).toBe('');
      expect(component.password).toBe('');
      component.verificarCodigo('123456');
      expect(segundoFactor.verificar).not.toHaveBeenCalled();
    });
  });

  // odd/tasks/politica-clave-parametrizable.md T3 (S6, "Forzar cambio en el próximo login"): the password is right but does not
  // comply with the current policy; validate-credentials sends only the change token and the policy. The screen asks for a
  // new password (policy checklist, same checks and messages as Cambiar Contraseña) and then continues the normal flow.
  describe('forced password change (S6)', () => {
    const POLITICA = {
      longitudMinima: 16, minimoNumeros: 2, minimoEspeciales: 1, intentosBloqueo: 3,
      longitudMinimaPiso: 10, longitudMinimaTecho: 72, intentosBloqueoMinimo: 1, intentosBloqueoMaximo: 10
    };
    const CAMBIO = { sistemas: [], segundoFactor: null, cambioClave: { requerido: true, token: 'cambio-secreto-1', expiraEnSegundos: 300, politica: POLITICA } };
    const NUEVA = 'aaaaaaaaaaaaa12#';

    function forzado(overrides: Record<string, unknown> = {}) {
      const validateCredentials = vi.fn()
        .mockReturnValueOnce(of(CAMBIO))
        .mockReturnValue(of({ sistemas: SISTEMAS, segundoFactor: PASO_ACTIVO }));
      return validated({ validateCredentials, ...overrides });
    }

    it('shows the change step with the policy checklist, and no systems nor second factor', () => {
      const { component, el, segundoFactor } = forzado();
      expect(component.pantalla).toBe('cambioClave');
      expect(component.step).toBe(3);
      expect(component.sistemas).toEqual([]);
      expect(component.credentialsValidated).toBe(false);
      expect(texto(el, '#login-cambio-title')).toBe('Tu contraseña ya no cumple la política. Creá una nueva para continuar.');
      expect(Array.from(el.querySelectorAll('.clave-requisitos li')).map(li => li.textContent?.trim()))
        .toEqual(['Al menos 16 caracteres', 'Al menos 2 números', 'Al menos 1 carácter especial (no letra ni número)']);
      expect(segundoFactor.iniciarEnrolamiento).not.toHaveBeenCalled();
    });

    it('checks the fields client-side with the same messages and sends nothing when they fail', () => {
      const { component, authService } = forzado();
      const casos: Array<[string, string, string]> = [
        ['', '', 'Todos los campos son obligatorios'],
        [NUEVA, NUEVA + 'x', 'El campo de "Nueva Clave" y "Confirmar Nueva Clave" no son iguales'],
        ['aaaaaaaaaaaaaa12', 'aaaaaaaaaaaaaa12',
          'La contraseña no cumple la política de seguridad: debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).'],
        ['secreta', 'secreta',
          'La contraseña no cumple la política de seguridad: debe tener al menos 16 caracteres; debe incluir al menos 2 números; '
          + 'debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).']
      ];
      for (const [nueva, confirmar, mensaje] of casos) {
        component.nuevaClave = nueva;
        component.confirmarClave = confirmar;
        component.cambiarClave();
        expect(component.error).toBe(mensaje);
      }
      expect(authService.cambiarClaveObligatoria).not.toHaveBeenCalled();
      expect(component.pantalla).toBe('cambioClave');
    });

    it('refuses the current password again before sending', () => {
      const { component, authService } = forzado();
      component.password = NUEVA;
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();
      expect(component.error).toBe('La nueva contraseña debe ser distinta de la actual.');
      expect(authService.cambiarClaveObligatoria).not.toHaveBeenCalled();
    });

    it('changes it with the token and continues the normal flow with the new password up to the session', () => {
      const { component, authService, router } = forzado();
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();

      expect(authService.cambiarClaveObligatoria).toHaveBeenCalledWith('cambio-secreto-1', NUEVA, NUEVA);
      expect(authService.validateCredentials).toHaveBeenCalledTimes(2);
      expect(authService.validateCredentials).toHaveBeenLastCalledWith('ana@veolia.com', NUEVA);
      expect(component.pantalla).toBe('codigo');
      expect(component.nuevaClave).toBe('');

      component.verificarCodigo('123456');
      component.selectSistema(1);
      expect(authService.login).toHaveBeenCalledWith({ correo: 'ana@veolia.com', pass: NUEVA, idSistema: 1, segundoFactorToken: 'prueba-codigo' });
      expect(router.navigate).toHaveBeenCalledWith(['/']);
    });

    it('shows the server message on a 400 and keeps the step (and the token) for another try', () => {
      const cuerpo = { status: 400, message: 'La nueva contraseña debe ser distinta de la actual.', codigo: 'CLAVE_REPETIDA' };
      const cambiarClaveObligatoria = vi.fn()
        .mockReturnValueOnce(httpError(400, cuerpo))
        .mockReturnValue(of({ status: 200, message: 'Contraseña actualizada' }));
      const { component, fixture, el } = forzado({ cambiarClaveObligatoria });
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();
      fixture.detectChanges();

      expect(component.error).toBe('La nueva contraseña debe ser distinta de la actual.');
      expect(el.querySelector('.error-message')?.textContent?.trim()).toBe('La nueva contraseña debe ser distinta de la actual.');
      expect(component.pantalla).toBe('cambioClave');

      component.nuevaClave = NUEVA + '9';
      component.confirmarClave = NUEVA + '9';
      component.cambiarClave();
      expect(cambiarClaveObligatoria).toHaveBeenLastCalledWith('cambio-secreto-1', NUEVA + '9', NUEVA + '9');
      expect(component.pantalla).toBe('codigo');
    });

    it('goes back to the password step on a 401 (expired change) with a note, and drops the token', () => {
      const cuerpo = { status: 401, message: 'El cambio de contraseña venció. Vuelva a ingresar su contraseña.', codigo: 'CAMBIO_CLAVE_VENCIDO' };
      const { component, authService } = forzado({ cambiarClaveObligatoria: vi.fn(() => httpError(401, cuerpo)) });
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();

      expect(component.pantalla).toBe('clave');
      expect(component.password).toBe('');
      expect(component.notaClave).toBe('El cambio de contraseña venció. Volvé a ingresar tu contraseña actual.');
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();
      expect(authService.cambiarClaveObligatoria).toHaveBeenCalledTimes(1);
    });

    // T3b (L10 item 8): an error that is neither a 400 nor a 401 (server or network) keeps the step, what was typed and the
    // token, so "Cambiar y continuar" retries the same change (the server answers it even if the first one was stored).
    it('keeps the step, the typed passwords and the token after a server or network error, for a retry', () => {
      const cambiarClaveObligatoria = vi.fn()
        .mockReturnValueOnce(throwError(() => new Error('Error del servidor. Código de soporte: abc')))
        .mockReturnValueOnce(httpError(0, {}))
        .mockReturnValue(of({ status: 200, message: 'Contraseña actualizada' }));
      const { component } = forzado({ cambiarClaveObligatoria });
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;

      for (let i = 0; i < 2; i++) {
        component.cambiarClave();
        expect(component.pantalla).toBe('cambioClave');
        expect(component.error).toBe('No se pudo cambiar la contraseña. Intentá de nuevo.');
        expect(component.cambiandoClave).toBe(false);
        expect([component.nuevaClave, component.confirmarClave]).toEqual([NUEVA, NUEVA]);
      }

      component.cambiarClave();
      expect(cambiarClaveObligatoria).toHaveBeenCalledTimes(3);
      expect(cambiarClaveObligatoria.mock.calls.map(c => c[0])).toEqual(['cambio-secreto-1', 'cambio-secreto-1', 'cambio-secreto-1']);
      expect(component.pantalla).toBe('codigo');
    });

    // T3b (L10 item 8): the change token lasts expiraEnSegundos; after that the step goes back to the password without sending.
    it('goes back to the password step without sending once the change expired (expiraEnSegundos)', () => {
      const ahora = vi.spyOn(Date, 'now').mockReturnValue(1_000_000);
      try {
        const { component, authService } = forzado();
        component.nuevaClave = NUEVA;
        component.confirmarClave = NUEVA;
        ahora.mockReturnValue(1_000_000 + 300_000);
        component.cambiarClave();

        expect(authService.cambiarClaveObligatoria).not.toHaveBeenCalled();
        expect(component.pantalla).toBe('clave');
        expect(component.password).toBe('');
        expect(component.notaClave).toBe('El cambio de contraseña venció. Volvé a ingresar tu contraseña actual.');
      } finally {
        ahora.mockRestore();
      }
    });

    // T3b (L10 item 5): the login does not trim the password, so neither does the change: what is typed is what is stored and
    // what the next login must type.
    it('sends the new password exactly as typed (no trimming), and continues with that same value', () => {
      const { component, authService } = forzado();
      component.nuevaClave = ` ${NUEVA} `;
      component.confirmarClave = ` ${NUEVA} `;
      component.cambiarClave();

      expect(authService.cambiarClaveObligatoria).toHaveBeenCalledWith('cambio-secreto-1', ` ${NUEVA} `, ` ${NUEVA} `);
      expect(authService.validateCredentials).toHaveBeenLastCalledWith('ana@veolia.com', ` ${NUEVA} `);
    });

    // ---------- T3b (L10 item 1): second factor on — the code first, then the change ----------

    const CAMBIO_TRAS_CODIGO = { cambioClave: { requerido: true, token: 'cambio-tras-codigo', expiraEnSegundos: 300, politica: POLITICA } };

    it('with the second factor on, the code step comes first and its answer opens the change; then the flow starts again', () => {
      const validateCredentials = vi.fn(() => of({ sistemas: SISTEMAS, segundoFactor: PASO_ACTIVO }));
      const verificar = vi.fn()
        .mockReturnValueOnce(of(CAMBIO_TRAS_CODIGO))
        .mockReturnValue(of({ segundoFactorToken: 'prueba-codigo', expiraEnSegundos: 300 }));
      const { component, authService, router } = validated({ validateCredentials }, { verificar });
      expect(component.pantalla).toBe('codigo');

      component.verificarCodigo('123456');
      expect(component.pantalla).toBe('cambioClave');
      expect(component.sistemas).toEqual([]);
      expect(component.credentialsValidated).toBe(false);
      expect(component.politicaCambio).toEqual(POLITICA);

      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();
      expect(authService.cambiarClaveObligatoria).toHaveBeenCalledWith('cambio-tras-codigo', NUEVA, NUEVA);
      expect(validateCredentials).toHaveBeenLastCalledWith('ana@veolia.com', NUEVA);
      expect(component.pantalla).toBe('codigo');

      component.verificarCodigo('654321');
      component.selectSistema(1);
      expect(authService.login).toHaveBeenCalledWith({ correo: 'ana@veolia.com', pass: NUEVA, idSistema: 1, segundoFactorToken: 'prueba-codigo' });
      expect(router.navigate).toHaveBeenCalledWith(['/']);
    });

    it('first enrolment: the recovery codes are shown first, then the change step', () => {
      const confirmarEnrolamiento = vi.fn(() => of({ codigosRecuperacion: [...CODIGOS], ...CAMBIO_TRAS_CODIGO }));
      const { component } = enrolando({ confirmarEnrolamiento });
      component.confirmarEnrolamiento('123456');
      expect(component.codigosRecuperacion).toEqual(CODIGOS);

      component.verCodigos();
      expect(component.pantalla).toBe('codigos');
      component.codigosGuardados = true;
      component.continuarTrasCodigos();

      expect(component.pantalla).toBe('cambioClave');
      expect(component.codigosRecuperacion).toEqual([]);
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();
    });

    it('a recovery code that answers the change opens the change step', () => {
      const recuperacion = vi.fn(() => of({ ...CAMBIO_TRAS_CODIGO, codigosRecuperacionRestantes: 9 }));
      const { component, authService } = validated({}, { recuperacion });
      component.usarRecuperacion();
      component.codigoRecuperacion = 'K7QD-M2XP';
      component.enviarRecuperacion();

      expect(component.pantalla).toBe('cambioClave');
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();
      expect(authService.cambiarClaveObligatoria).toHaveBeenCalledWith('cambio-tras-codigo', NUEVA, NUEVA);
    });

    // T3c (L11 item 3): the change deadline starts when the second-factor answer arrives, not when the user leaves the
    // recovery-codes screen: after more than 5 minutes there, the change goes back to the password without sending.
    it('first enrolment: more than 5 minutes on the recovery-codes screen expires the change without sending it', () => {
      const ahora = vi.spyOn(Date, 'now').mockReturnValue(2_000_000);
      try {
        const confirmarEnrolamiento = vi.fn(() => of({ codigosRecuperacion: [...CODIGOS], ...CAMBIO_TRAS_CODIGO }));
        const { component, authService } = enrolando({ confirmarEnrolamiento });
        component.confirmarEnrolamiento('123456');
        component.verCodigos();
        ahora.mockReturnValue(2_000_000 + 300_000);
        component.codigosGuardados = true;
        component.continuarTrasCodigos();
        expect(component.pantalla).toBe('cambioClave');
        component.nuevaClave = NUEVA;
        component.confirmarClave = NUEVA;
        component.cambiarClave();

        expect(authService.cambiarClaveObligatoria).not.toHaveBeenCalled();
        expect(component.pantalla).toBe('clave');
        expect(component.password).toBe('');
        expect(component.notaClave).toBe('El cambio de contraseña venció. Volvé a ingresar tu contraseña actual.');
      } finally {
        ahora.mockRestore();
      }
    });

    // Verifier probe (L10 item 8): the change token of a first enrolment expires expiraEnSegundos after the code answered it,
    // not after the recovery codes were saved.
    it('PROBE first enrolment: the change expires counted from the code answer, not from leaving the codes screen', () => {
      const ahora = vi.spyOn(Date, 'now').mockReturnValue(1_000_000);
      try {
        const confirmarEnrolamiento = vi.fn(() => of({ codigosRecuperacion: [...CODIGOS], ...CAMBIO_TRAS_CODIGO }));
        const { component, authService } = enrolando({ confirmarEnrolamiento });
        component.confirmarEnrolamiento('123456');
        component.verCodigos();
        ahora.mockReturnValue(1_000_000 + 301_000);
        component.codigosGuardados = true;
        component.continuarTrasCodigos();
        component.nuevaClave = NUEVA;
        component.confirmarClave = NUEVA;
        component.cambiarClave();
        expect(authService.cambiarClaveObligatoria).not.toHaveBeenCalled();
      } finally {
        ahora.mockRestore();
      }
    });

    // Verifier probe (L10 item 1/8): a code answer with an unusable cambioClave never goes to the systems with no proof.
    it('PROBE an unusable cambioClave in the code answer does not continue to the systems', () => {
      const verificar = vi.fn(() => of({ cambioClave: { requerido: true, token: '', expiraEnSegundos: 300, politica: POLITICA } }));
      const { component, authService } = validated({}, { verificar });
      component.verificarCodigo('123456');
      component.selectSistema?.(1);
      expect(authService.login).not.toHaveBeenCalled();
    });

    it('cancels back to the password step without changing anything', () => {
      const { component, authService } = forzado();
      component.cancelarCambioClave();
      expect(component.pantalla).toBe('clave');
      expect(component.password).toBe('');
      expect(authService.cambiarClaveObligatoria).not.toHaveBeenCalled();
      expect(authService.validateCredentials).toHaveBeenCalledTimes(1);
    });

    it('keeps the change token out of storage and drops it when leaving the screen', () => {
      const { component, fixture, authService } = forzado();
      const guardado = [localStorage, sessionStorage].flatMap(s => Array.from({ length: s.length }, (_, i) => s.getItem(s.key(i)!))).join('\n');
      expect(guardado).not.toContain('cambio-secreto-1');
      fixture.destroy();
      component.nuevaClave = NUEVA;
      component.confirmarClave = NUEVA;
      component.cambiarClave();
      expect(authService.cambiarClaveObligatoria).not.toHaveBeenCalled();
    });
  });
});
