import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Subject, of } from 'rxjs';
import { MessageService } from 'primeng/api';
import { routes } from '../app.routes';
import { AuthService } from '../services/auth.service';
import { SuperAdminExclusivoGuard } from './super-admin-exclusivo.guard';

// odd/tasks/seguridad.md T8, S6 (user, verbatim): "los super admin solo ven tod la parte suepr admin no peuden ve
// nada mas dle sitema"; "Menú + API: perfil exclusivo de verdad". A superadmin typing any other URL of the
// authenticated shell lands on /panel; everyone else navigates as before. The API denies those endpoints too (403).

async function navegar(url: string, esSuperAdmin: boolean): Promise<string> {
  localStorage.clear();
  localStorage.setItem('jwtOken', 'tok');
  TestBed.configureTestingModule({
    providers: [
      provideRouter(routes),
      MessageService,
      {
        provide: AuthService,
        useValue: { isSuperAdmin: vi.fn(() => esSuperAdmin), perfilSesionCambiado$: new Subject<void>(), getUserMenu: vi.fn(() => of([])) }
      }
    ]
  });
  const router = TestBed.inject(Router);
  await router.navigateByUrl(url);
  return router.url;
}

describe('SuperAdminExclusivoGuard (T8, S6)', () => {
  afterEach(() => localStorage.clear());

  it('guards every child of the authenticated shell', () => {
    const shell = routes.find((r) => r.path === '' && r.children)!;
    expect(shell.canActivateChild).toContain(SuperAdminExclusivoGuard);
  });

  it.each([
    '/',
    '/usuarios',
    '/roles',
    '/suministros/reversion',
    '/suministros/cargue-mensual',
    '/cft',
    '/ruta-que-no-existe'
  ])('sends a superadmin typing %s to /panel', async (url) => {
    expect(await navegar(url, true)).toBe('/panel');
  });

  // T9 (S2, S6): /seguridad (Módulo de Seguridad) is part of the superadmin section.
  // RT-5: the Centro de documentación (static content, no API call) shows a superadmin only their own help.
  // odd/tasks/apikeys.md T4 (S1): Llaves de API (/llaves-api) is part of the superadmin section.
  it.each(['/panel', '/logs-acceso', '/auditoria', '/superadministradores', '/seguridad', '/llaves-api', '/cambiar-clave', '/documentacion'])(
    'lets a superadmin open %s (superadmin section, own password change and their help)',
    async (url) => {
      expect(await navegar(url, true)).toBe(url);
    }
  );

  it.each(['/', '/usuarios', '/roles', '/suministros/reversion', '/cambiar-clave', '/documentacion'])(
    'leaves a non-superadmin on %s',
    async (url) => {
      expect(await navegar(url, false)).toBe(url);
    }
  );

  // Pinned (F6, S1): the superadmin section stays closed to everyone else (SuperAdminGuard sends them to Inicio).
  // T9: admins included, the Módulo de Seguridad too.
  it.each(['/panel', '/logs-acceso', '/auditoria', '/superadministradores', '/seguridad', '/llaves-api'])(
    'keeps %s closed to a non-superadmin',
    async (url) => {
      expect(await navegar(url, false)).toBe('/');
    }
  );

  it('still sends a visitor without a session to /login', async () => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideRouter(routes), MessageService, { provide: AuthService, useValue: { isSuperAdmin: vi.fn(() => true) } }]
    });
    const router = TestBed.inject(Router);
    await router.navigateByUrl('/usuarios');
    // AuthGuard redirects with router.navigate (a second navigation): let it settle.
    await new Promise((resolve) => setTimeout(resolve));
    expect(router.url).toBe('/login');
  });
});
