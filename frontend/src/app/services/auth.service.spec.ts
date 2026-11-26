import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { AuthState } from '../state';
import { AuthService } from './auth.service';

// F6 Perfil Superadmin (odd/tasks/seguridad.md T1, S1): the login response carries the additive
// usuario.esSuperAdmin flag so later screens can show superadmin-only menus. It only drives the UI;
// the server checks the flag on every superadmin endpoint.
describe('AuthService superadmin flag', () => {
  const loginUrl = `${environment.apiBaseUrl}/api/v1/auth/login`;

  function setup() {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()]
    });
    return {
      service: TestBed.inject(AuthService),
      backend: TestBed.inject(HttpTestingController),
      state: TestBed.inject(AuthState)
    };
  }

  afterEach(() => localStorage.clear());

  function login(usuario: object) {
    const ctx = setup();
    ctx.service.login({ correo: 'ana@veolia.com', pass: 'x', idSistema: 1 }).subscribe();
    ctx.backend.expectOne(loginUrl).flush({
      status: 200,
      message: 'OK',
      usuario,
      auth_token: 'token',
      sistema: { SIST_ID: 1, SIST_NOMBRE: 'VEO-Regulator' }
    });
    return ctx;
  }

  it('reports a superadmin when the login response says so', () => {
    const { service } = login({ SISU_ID: 9, SISU_CORREO: 'ana@veolia.com', esSoporte: false, esSuperAdmin: true });

    expect(service.isSuperAdmin()).toBe(true);
  });

  it('keeps the existing usuario fields in the session', () => {
    const { state } = login({ SISU_ID: 9, SISU_NOMBRE: 'Ana', SISU_CORREO: 'ana@veolia.com', esSoporte: true, esSuperAdmin: false });

    expect(state.user()).toEqual({ SISU_ID: 9, SISU_NOMBRE: 'Ana', SISU_CORREO: 'ana@veolia.com', esSoporte: true, esSuperAdmin: false });
  });

  it('is not superadmin when the flag is false or missing (sessions from before F6)', () => {
    expect(login({ SISU_ID: 9, esSuperAdmin: false }).service.isSuperAdmin()).toBe(false);
    TestBed.resetTestingModule();
    expect(login({ SISU_ID: 9 }).service.isSuperAdmin()).toBe(false);
  });

  // T4b (L16): after revoking their own profile the session drops the flag (state and storage) and tells
  // the layout, so the superadmin menu disappears and SuperAdminGuard redirects.
  it('drops the superadmin flag from the session and notifies the change', () => {
    const { service, state } = login({ SISU_ID: 9, SISU_CORREO: 'ana@veolia.com', esSuperAdmin: true });
    const avisos: unknown[] = [];
    service.perfilSesionCambiado$.subscribe((v) => avisos.push(v));

    service.quitarSuperAdminDeSesion();

    expect(service.isSuperAdmin()).toBe(false);
    expect((state.user() as { esSuperAdmin?: boolean }).esSuperAdmin).toBe(false);
    expect(JSON.parse(localStorage.getItem('usuario')!)).toEqual({ SISU_ID: 9, SISU_CORREO: 'ana@veolia.com', esSuperAdmin: false });
    expect(service.sisuIdSesion()).toBe(9);
    expect(avisos).toHaveLength(1);
  });

  it('reads the flag from the stored session after a reload', () => {
    localStorage.setItem('usuario', JSON.stringify({ SISU_ID: 9, esSuperAdmin: true }));
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });

    expect(TestBed.inject(AuthService).isSuperAdmin()).toBe(true);
  });

  it('is not superadmin without a session or with a corrupt stored session', () => {
    expect(setup().service.isSuperAdmin()).toBe(false);
    TestBed.resetTestingModule();
    localStorage.setItem('usuario', '{not json');
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });

    expect(TestBed.inject(AuthService).isSuperAdmin()).toBe(false);
  });
});
