import { TestBed } from '@angular/core/testing';
import { Router, UrlTree, provideRouter } from '@angular/router';
import { SuperAdminGuard } from './super-admin.guard';
import { AuthService } from '../services/auth.service';

// F6 (RF-F6-8, odd/tasks/seguridad.md S1): the superadmin screens are not a menu: AUGE_MENU never grants them.
// odd/tasks/superadmin-multisistema.md T4 (S4): they open only in superadmin mode (the "Superadministrador"
// option); a superadmin working in a normal system is sent to Inicio like anyone else. The server checks too.

function setup(sesion: { esSuperAdmin: boolean; modoSuperAdmin: boolean }) {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      {
        provide: AuthService,
        useValue: { isSuperAdmin: vi.fn(() => sesion.esSuperAdmin), isModoSuperAdmin: vi.fn(() => sesion.modoSuperAdmin) }
      }
    ]
  });
  return TestBed.inject(SuperAdminGuard);
}

function aInicio(result: boolean | UrlTree) {
  expect(result).toBeInstanceOf(UrlTree);
  expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toBe('/');
}

describe('SuperAdminGuard', () => {
  it('lets a session in superadmin mode in', () => {
    expect(setup({ esSuperAdmin: true, modoSuperAdmin: true }).canActivate()).toBe(true);
  });

  it('sends a superadmin working in a normal system to Inicio', () => {
    aInicio(setup({ esSuperAdmin: true, modoSuperAdmin: false }).canActivate());
  });

  it('sends anyone else (including an admin) to Inicio', () => {
    aInicio(setup({ esSuperAdmin: false, modoSuperAdmin: false }).canActivate());
  });
});
