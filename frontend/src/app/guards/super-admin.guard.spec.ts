import { TestBed } from '@angular/core/testing';
import { Router, UrlTree, provideRouter } from '@angular/router';
import { SuperAdminGuard } from './super-admin.guard';
import { AuthService } from '../services/auth.service';

// F6 (RF-F6-8, odd/tasks/seguridad.md S1): the superadmin screens open only for a session flagged
// esSuperAdmin. Not a menu: AUGE_MENU never grants it. The server still checks every endpoint.

function setup(esSuperAdmin: boolean) {
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: AuthService, useValue: { isSuperAdmin: vi.fn(() => esSuperAdmin) } }]
  });
  return TestBed.inject(SuperAdminGuard);
}

describe('SuperAdminGuard', () => {
  it('lets a superadmin in', () => {
    expect(setup(true).canActivate()).toBe(true);
  });

  it('sends anyone else (including an admin) to Inicio', () => {
    const result = setup(false).canActivate();

    expect(result).toBeInstanceOf(UrlTree);
    expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toBe('/');
  });
});
