import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext, HttpHeaders } from '@angular/common/http';
import { environment } from '../../environments/environment';
import { Observable, Subject, tap, catchError, throwError, map } from 'rxjs';
import { AuthState } from '../state';
import { EXPECTED_ERROR_STATUSES } from '../interceptors/http-context.tokens';
import { PasoSegundoFactor } from './segundo-factor.service';
import { PoliticaClave } from './politica-clave.service';

export interface LoginRequest {
  correo: string;
  pass: string;
  idSistema: number;
  /** odd/tasks/doble-factor.md T4/T6: single-use proof returned by the second-factor step. */
  segundoFactorToken?: string;
}

/**
 * odd/tasks/doble-factor-por-usuario.md T2/T4a (S6): second factor off for the user; the server minted this
 * single-use proof after checking the password, and it goes straight to POST login. Only the token is required and
 * kept: the server enforces its expiry, so the screen never reads the `expiraEnSegundos` the API also sends.
 */
export interface SinSegundoFactor {
  requerido: false;
  segundoFactorToken: string;
}

/**
 * odd/tasks/politica-clave-parametrizable.md T3 (S6): the typed (correct) password does not comply with the current
 * policy, so it must be changed before entering. The single-use change token (server-side, short-lived) and the policy
 * the new password must meet (the login screen has no session to read it). Kept only in the login component's memory.
 * T3b (L10): `expiraEnSegundos` is the token's lifetime (the screen goes back to the password once it is over). With the
 * second factor on, it comes from the second-factor step (after a valid code) instead of validate-credentials.
 */
export interface CambioClaveObligatorio {
  requerido: true;
  token: string;
  expiraEnSegundos: number;
  politica: PoliticaClave;
}

/** The forced change of an API answer, or null when it is missing or cannot be used (no token, policy or lifetime). */
export function leerCambioClave(valor: unknown): CambioClaveObligatorio | null {
  const cambio = valor as Partial<CambioClaveObligatorio> | null | undefined;
  return cambio?.requerido === true && typeof cambio.token === 'string' && cambio.token && cambio.politica
    && typeof cambio.expiraEnSegundos === 'number' && cambio.expiraEnSegundos > 0
    ? { requerido: true, token: cambio.token, expiraEnSegundos: cambio.expiraEnSegundos, politica: cambio.politica }
    : null;
}

/**
 * validate-credentials (T4): the systems plus the pending second-factor step (or the proof when it is off).
 * `segundoFactor` is null when the API sent none or sent one that cannot be used (a step without its token, or
 * `requerido: false` without a proof); the login screen then refuses to continue.
 * politica-clave-parametrizable T3 (S6): `cambioClave` instead, with no systems and no second factor, when the password
 * must be changed first.
 */
export interface ValidacionCredenciales {
  sistemas: Sistema[];
  segundoFactor: (PasoSegundoFactor & { requerido?: true }) | SinSegundoFactor | null;
  cambioClave?: CambioClaveObligatorio;
}

export interface LoginResponse {
  status: number;
  message: string;
  usuario?: any;
  auth_token?: string;
  sistema?: any;
}

export interface Sistema {
  SIST_ID: number;
  SIST_NOMBRE: string;
  /** odd/tasks/superadmin-multisistema.md T1 (S4): only on the "Control" option (active superadmins). */
  esModoSuperAdmin?: boolean;
}

/** odd/tasks/superadmin-multisistema.md T1 (S4): reserved SIST_ID of the "Control" option. */
export const ID_SISTEMA_SUPERADMIN = -1;

/** S4: the "Control" option (as listed by the API or stored as the session system). */
export function esOpcionSuperAdmin(sistema: { SIST_ID?: number; esModoSuperAdmin?: boolean } | null | undefined): boolean {
  return sistema?.esModoSuperAdmin === true || sistema?.SIST_ID === ID_SISTEMA_SUPERADMIN;
}

export interface Usuario {
  SISU_ID?: number;
  SISU_NOMBRE?: string;
  SISU_APELLIDO?: string;
  SISU_CORREO?: string;
  SISU_ESTADO?: number;
  // F5 RF-F5-6 (odd/tasks/seguridad.md T4): AAAA-MM-DDTHH:mm:ss; null when never recorded (users created before F5, D10).
  SISU_FECHA_CREACION?: string | null;
  SISU_FECHA_MODIFICACION?: string | null;
  SISU_FECHA_DESACTIVACION?: string | null;
  // T4b (L17): 1 when the row is a superadmin and the caller is not (only a superadmin may change it).
  SISU_PROTEGIDO?: number;
  // odd/tasks/politica-clave-parametrizable.md T2 (S5): 1 = locked by failed passwords (getAllUsers / getUserbyId).
  SISU_BLOQUEADO?: number;
}

// Usuario de sesión devuelto por /login: los campos de Usuario más las banderas que agrega el servidor.
// esSuperAdmin (F6) solo decide qué menús se muestran; el servidor valida el perfil en cada endpoint.
export interface UsuarioSesion extends Usuario {
  esSoporte?: boolean;
  esSuperAdmin?: boolean;
}

export interface MenuItem {
  MENU_ID: number;
  MENU_NOMBRE: string;
  MENU_PADRE?: number;
  MENU_PATH?: string;
}

export interface MenuPermission {
  MENU_ID: number;
}

export interface ApsItem {
  APSA_ID: number;
  APSA_NOMAPS: string;
}

export interface MenuCatalogItem {
  id: number;
  label: string;
  parentId: number | null;
  sistemaId: number;
  sistemaNombre: string;
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly authState = inject(AuthState);
  private readonly baseUrl = `${environment.apiBaseUrl}/api/v1/auth`;

  // Acceso al estado (para nuevos componentes)
  get state() { return this.authState; }

  // F6: el usuario en sesión es superadministrador. Como esUsuarioSoporte (http-error.interceptor),
  // cae a localStorage cuando AuthState aún no tiene usuario. Sesiones previas a F6 no traen la bandera: false.
  isSuperAdmin(): boolean {
    const usuario = this.authState.user() as UsuarioSesion | null;
    if (usuario) {
      return usuario.esSuperAdmin === true;
    }

    try {
      const usuarioStr = localStorage.getItem('usuario');
      return usuarioStr ? (JSON.parse(usuarioStr) as UsuarioSesion | null)?.esSuperAdmin === true : false;
    } catch {
      return false;
    }
  }

  /**
   * odd/tasks/superadmin-multisistema.md T4 (S4): the session works in the "Control" option, the only
   * mode where the superadmin view is exclusive; in a normal system a superadmin navigates like any user. Read from
   * the session system (AuthState, else the stored one, so it survives a reload). It also needs the superadmin flag,
   * so an own profile revocation (T4b, L16) leaves the mode at once. Only a UI gate: the token carries the mode.
   */
  isModoSuperAdmin(): boolean {
    if (!this.isSuperAdmin()) return false;
    if (this.authState.sistema()) return esOpcionSuperAdmin(this.authState.sistema());

    try {
      const sistemaStr = localStorage.getItem('sistema');
      return sistemaStr ? esOpcionSuperAdmin(JSON.parse(sistemaStr) as Sistema | null) : false;
    } catch {
      return false;
    }
  }

  /** T4b (L16): emits when the session profile changes without a new login (own superadmin revocation). */
  readonly perfilSesionCambiado$ = new Subject<void>();

  /** odd/tasks/conectados.md T3 (S7): emits when logout starts, before its request, so the presence heartbeat stops. */
  readonly sesionCerrada$ = new Subject<void>();

  /** Stored session token (same source as authTokenInterceptor and AuthGuard); null without a session. */
  tokenSesion(): string | null {
    return localStorage.getItem('jwtOken') || null;
  }

  sisuIdSesion(): number | null {
    return this.authState.user()?.SISU_ID ?? null;
  }

  /**
   * T4b (L16): after revoking their own profile the session drops the flag (state and stored usuario), so
   * the superadmin menu disappears (layout listens to perfilSesionCambiado$) and SuperAdminGuard redirects.
   */
  quitarSuperAdminDeSesion(): void {
    const usuario = this.authState.user();
    if (usuario) {
      const actualizado = { ...usuario, esSuperAdmin: false };
      this.authState.setUser(actualizado);
      localStorage.setItem('usuario', JSON.stringify(actualizado));
    }
    this.perfilSesionCambiado$.next();
  }

  constructor() {
    // Hydrate desde localStorage al iniciar
    this.authState.hydrate();
  }

  private getHeaders(): HttpHeaders {
    const token = localStorage.getItem('jwtOken');
    return new HttpHeaders({
      'Content-Type': 'application/json',
      'x-access-token': token || ''
    });
  }

  // F-AUTH-01: Login y sistemas
  getSistemasByCorreo(correo: string): Observable<Sistema[]> {
    return this.http.get<Sistema[]>(`${this.baseUrl}/getSistemasByCorreo?correo=${correo}`);
  }

  validateCredentials(correo: string, pass: string): Observable<ValidacionCredenciales> {
    type Paso = Partial<PasoSegundoFactor> & { requerido?: boolean; segundoFactorToken?: string };
    type Respuesta = Sistema[] | {
      sistemas?: Sistema[]; data?: Sistema[]; segundoFactor?: Paso | null; cambioClave?: Partial<CambioClaveObligatorio> | null;
    };
    return this.http.post<Respuesta>(`${this.baseUrl}/validate-credentials`, { correo, pass }).pipe(
      map(response => {
        if (Array.isArray(response)) return { sistemas: response, segundoFactor: null };
        const cambioClave = leerCambioClave(response?.cambioClave);
        if (cambioClave) {
          return { sistemas: [], segundoFactor: null, cambioClave };
        }
        const sistemas = Array.isArray(response?.sistemas) ? response.sistemas : (Array.isArray(response?.data) ? response.data : []);
        const paso = response?.segundoFactor;
        if (paso?.requerido === false) {
          const segundoFactorToken = paso.segundoFactorToken;
          return { sistemas, segundoFactor: typeof segundoFactorToken === 'string' && segundoFactorToken ? { requerido: false, segundoFactorToken } : null };
        }
        return { sistemas, segundoFactor: paso && typeof paso.token === 'string' && paso.token ? paso as PasoSegundoFactor & { requerido?: true } : null };
      })
    );
  }

  login(request: LoginRequest): Observable<LoginResponse> {
    this.authState.setLoading(true);
    this.authState.setError(null);

    // 401 (wrong password or SEGUNDO_FACTOR_REQUERIDO) and 404 (inactive user) are shown inline by the login
    // screen, which needs the status and body (codigo); the error interceptor must not toast nor replace them.
    const context = new HttpContext().set(EXPECTED_ERROR_STATUSES, [401, 404]);
    return this.http.post<LoginResponse>(`${this.baseUrl}/login`, request, { context }).pipe(
      tap(response => {
        this.authState.setLoading(false);
        if (response.auth_token) {
          this.authState.setToken(response.auth_token);
          this.authState.setUser(response.usuario);
          this.authState.setSistema(response.sistema);
        }
      }),
      catchError(err => {
        this.authState.setLoading(false);
        this.authState.setError(err.error?.message || 'Error de conexión');
        return throwError(() => err);
      })
    );
  }

  // Cambiar de sistema sin cerrar sesión: pide un token nuevo, ya autenticado
  switchSistema(idSistema: number): Observable<LoginResponse> {
    return this.http.post<LoginResponse>(
      `${this.baseUrl}/switchSistema`,
      { idSistema },
      { headers: this.getHeaders() }
    ).pipe(
      tap(response => {
        if (response.auth_token) {
          this.authState.setToken(response.auth_token);
          this.authState.setSistema(response.sistema);
          localStorage.setItem('jwtOken', response.auth_token);
          localStorage.setItem('sistema', JSON.stringify(response.sistema));
        }
      })
    );
  }

  // F-AUTH-02: Logout
  logout(token: string): Observable<any> {
    this.sesionCerrada$.next();
    return this.http.post(`${this.baseUrl}/logout`, {}, {
      headers: new HttpHeaders({
        'Content-Type': 'application/json',
        'x-access-token': token
      })
    }).pipe(
      tap(() => this.authState.clearSession())
    );
  }

  // F-AUTH-03: Menú
  getUserMenu(): Observable<MenuPermission[]> {
    return this.http.post<MenuPermission[]>(`${this.baseUrl}/getUserMenu`, {}, { headers: this.getHeaders() });
  }

  // F-AUTH-04: Cambio de clave
  changePass(oldPass: string, newPass: string, confirmPass: string): Observable<any> {
    return this.http.post(`${this.baseUrl}/setChangePass`, { oldPass, newPass, confirmPass }, { headers: this.getHeaders() });
  }

  /**
   * odd/tasks/politica-clave-parametrizable.md T3 (S6): forced change at login with the change token (no session).
   * 400 (policy, confirmation, same password) and 401 (token expired or spent) are shown by the login screen, which
   * needs their status and body: no toast, no session end.
   */
  cambiarClaveObligatoria(cambioClaveToken: string, newPass: string, confirmPass: string): Observable<{ status: number; message: string }> {
    const context = new HttpContext().set(EXPECTED_ERROR_STATUSES, [400, 401]);
    return this.http.post<{ status: number; message: string }>(`${this.baseUrl}/cambioClaveObligatorio`,
      { cambioClaveToken, newPass, confirmPass }, { context });
  }

  // F-AUTH-05: CRUD Usuarios
  getAllUsers(): Observable<Usuario[]> {
    return this.http.get<Usuario[]>(`${this.baseUrl}/getAllUsers`, { headers: this.getHeaders() });
  }

  registro(usuario: any): Observable<any> {
    return this.http.post(`${this.baseUrl}/registro`, usuario);
  }

  updateUsuario(usuario: any): Observable<any> {
    return this.http.post(`${this.baseUrl}/updateUsuario`, usuario, { headers: this.getHeaders() });
  }

  getUserbyId(id: number): Observable<Usuario[]> {
    return this.http.post<Usuario[]>(`${this.baseUrl}/getUserbyId`, { id }, { headers: this.getHeaders() });
  }

  resetPass(id: number): Observable<string> {
    return this.http.post(`${this.baseUrl}/resetPass`, { id }, { headers: this.getHeaders(), responseType: 'text' });
  }

  // F-AUTH-06: APS
  getApsAsignadas(id: number): Observable<{ asignadas: ApsItem[], sinAsignar: ApsItem[] }> {
    return this.http.post<{ asignadas: ApsItem[], sinAsignar: ApsItem[] }>(`${this.baseUrl}/getApsAsignadas`, { id }, { headers: this.getHeaders() });
  }

  setApsxUsuario(id: number, outAps: number[], inAps: number[]): Observable<any> {
    return this.http.post(`${this.baseUrl}/setApsxUsuario`, { id, outAps, inAps }, { headers: this.getHeaders() });
  }

  // F-AUTH-07: Sistemas
  getSistemasPorUsuario(correo: string): Observable<{ asignados: Sistema[], sinAsignar: Sistema[] }> {
    return this.http.post<{ asignados: Sistema[], sinAsignar: Sistema[] }>(`${this.baseUrl}/getSistemasPorUsuario`, { correo });
  }

  asignarSistema(sisuId: number, asignados: number[], noAsignados: number[]): Observable<any> {
    return this.http.post(`${this.baseUrl}/asignarSistema`, { sisuId, asignados, noAsignados });
  }

  // F-AUTH-08: Menú por usuario
  getAllSistemas(): Observable<Sistema[]> {
    return this.http.get<Sistema[]>(`${this.baseUrl}/allSistemas`);
  }

  getGeneralMenuTree(idSistema: number): Observable<any[]> {
    return this.http.post<any[]>(`${this.baseUrl}/getGeneralMenuTree`, { idSistema }, { headers: this.getHeaders() });
  }

  getMenuByUser(idSistema: number, sisuId: number): Observable<number[]> {
    return this.http.post<number[]>(`${this.baseUrl}/getMenuByUser`, { idSistema, sisuId });
  }

  // roles-prevalecen S5: a 409 (a role of the user prevails in `sistema`) reaches the Permisos screen with its status
  // and server message, without the global toast; other errors keep the global behavior.
  uptUserMenu(id: number, options: number[], sistema: number): Observable<any> {
    const context = new HttpContext().set(EXPECTED_ERROR_STATUSES, [409]);
    return this.http.post(`${this.baseUrl}/uptUserMenu`, { id, options, sistema }, { headers: this.getHeaders(), context });
  }

  getMenuUserOptions(id: number): Observable<number[]> {
    return this.http.post<number[]>(`${this.baseUrl}/getMenuUserOptions`, { id }, { headers: this.getHeaders() });
  }

  getMenuCatalog(): Observable<MenuCatalogItem[]> {
    return this.http.post<MenuCatalogItem[]>(`${this.baseUrl}/getMenuCatalog`, {}, { headers: this.getHeaders() });
  }
}
