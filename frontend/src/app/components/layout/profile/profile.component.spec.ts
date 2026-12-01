import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ProfileComponent } from './profile.component';
import { AuthService } from '../../../services/auth.service';
import { AuthState } from '../../../state/auth.state';

// Legacy: front-tarificador/src/components/layout/AppProfile.vue; service/AuthService.js:25-37 (getLogout);
// back-tarificador/src/modules/auth/controller.js:99 (usuario = SISU_NOMBRES + " " + SISU_APELLIDOS).

function setup(logout = vi.fn(() => of({}))) {
  localStorage.setItem('jwtOken', 'tok');
  localStorage.setItem('usuario', JSON.stringify({ SISU_ID: 9, SISU_NOMBRE: 'Ana', SISU_APELLIDO: 'Pérez', SISU_CORREO: 'ana@veolia.com' }));
  const authService = { logout };
  const router = { navigate: vi.fn() };
  TestBed.configureTestingModule({
    imports: [ProfileComponent],
    providers: [
      // The app is zoneless (main.ts): render the profile menu the same way.
      provideZonelessChangeDetection(),
      { provide: AuthService, useValue: authService },
      { provide: Router, useValue: router }
    ]
  });
  TestBed.inject(AuthState).hydrate();
  const fixture = TestBed.createComponent(ProfileComponent);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, authService, router, el: fixture.nativeElement as HTMLElement };
}

describe('ProfileComponent (legacy components/layout/AppProfile.vue)', () => {
  afterEach(() => localStorage.clear());

  // Legacy AppProfile.vue:6-9 + controller.js:99: the profile shows the user's full name.
  it('shows the full name of the logged user', () => {
    const { fixture, component, el } = setup();
    component.toggleDropdown();
    fixture.detectChanges();
    expect(el.querySelector('.dropdown-header .name')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Ana Pérez');
  });

  // Legacy AppProfile.vue:56-60 + AuthService.js:27-32: logout posts with the token, clears storage and goes to /login.
  it('logs out with the token, clears the session and goes to /login', () => {
    const { component, authService, router } = setup();
    component.logout();
    expect(authService.logout).toHaveBeenCalledWith('tok');
    expect(localStorage.getItem('jwtOken')).toBeNull();
    expect(localStorage.getItem('usuario')).toBeNull();
    expect(router.navigate).toHaveBeenCalledWith(['/login']);
    expect(TestBed.inject(AuthState).user()).toBeNull();
  });

  // Shell redesign S3: the top-bar user pill shows the initial and the name.
  it('shows the user initial and name in the top-bar pill', () => {
    const { el } = setup();
    expect(el.querySelector('.profile-avatar')?.textContent?.trim()).toBe('A');
    expect(el.querySelector('.profile-name')?.textContent?.trim()).toBe('Ana');
  });

  // Legacy AuthService.js:34-35 swallows logout errors and AppProfile.vue:60 still goes to /login.
  it('still ends the session when the logout request fails', () => {
    const { component, router } = setup(vi.fn(() => throwError(() => ({ status: 500 }))));
    component.logout();
    expect(localStorage.getItem('jwtOken')).toBeNull();
    expect(router.navigate).toHaveBeenCalledWith(['/login']);
  });

  // Legacy AppProfile.vue:64-66 opens the change-password screen (legacy path /cambiarclave; new route /cambiar-clave).
  it('opens the change-password screen and closes the menu', () => {
    const { component, router } = setup();
    component.toggleDropdown();
    component.goToChangePass();
    expect(router.navigate).toHaveBeenCalledWith(['/cambiar-clave']);
    expect(component.showDropdown()).toBe(false);
  });

  // User: "arregla esto cuando doy clic en otor lado no se cierra": the user menu closes on a click anywhere
  // outside it and on Escape, but not on a click inside its own panel.
  async function abrirMenu() {
    const r = setup();
    r.fixture.autoDetectChanges();
    const trigger = r.el.querySelector('.profile-button') as HTMLButtonElement;
    trigger.click();
    await r.fixture.whenStable();
    expect(r.el.querySelector('.profile-dropdown')).not.toBeNull();
    return { ...r, trigger };
  }

  it('closes the user menu on a click anywhere outside it', async () => {
    const { fixture, el } = await abrirMenu();
    document.body.click();
    await fixture.whenStable();
    expect(el.querySelector('.profile-dropdown')).toBeNull();
  });

  it('keeps the user menu open on a click inside it', async () => {
    const { fixture, el } = await abrirMenu();
    (el.querySelector('.dropdown-header') as HTMLElement).click();
    await fixture.whenStable();
    expect(el.querySelector('.profile-dropdown')).not.toBeNull();
  });

  it('closes the user menu on Escape and returns focus to its button', async () => {
    const { fixture, el, trigger } = await abrirMenu();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await fixture.whenStable();
    expect(el.querySelector('.profile-dropdown')).toBeNull();
    expect(document.activeElement).toBe(trigger);
  });

  // Legacy AppProfile.vue:17,23: menu labels "Cambiar Clave" and "Salir".
  it('profile menu labels are "Cambiar Clave" / "Salir" like legacy AppProfile.vue:17,23', () => {
    const { fixture, component, el } = setup();
    component.toggleDropdown();
    fixture.detectChanges();
    const labels = Array.from(el.querySelectorAll('.profile-dropdown button')).map(b => b.textContent?.trim());
    expect(labels).toEqual(['Cambiar Clave', 'Salir']);
  });
});
