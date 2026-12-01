import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES, KEEP_ERROR_BODY } from '../interceptors/http-context.tokens';

/**
 * F1 roles (docs/requerimientos-seguridad-accesos.md §3; odd/tasks/roles.md T4, S1, S3, S5). API of
 * backend/Veolia.Api/Modules/Auth/Roles/RolesController.cs (api/v1/auth/roles): every route answers only
 * user administrators (menu 204, 403 otherwise, checked on the server); the token is added by
 * authTokenInterceptor. Requests keep the error body so the screens show the server message; the expected
 * rejections of a change (400 validation, 404, 409 duplicate name / role in use) skip the global toast because
 * the screen shows them next to the form or the action.
 */

/** A role as listed (RF-F1-9): state and assigned-user count. Item ids are AUGE_MENU.MENU_ID. */
export interface Rol {
  id: number;
  nombre: string;
  descripcion: string | null;
  estado: number;
  activo: boolean;
  usuariosAsignados: number;
  cantidadItems: number;
  fechaCreacion?: string | null;
  fechaModificacion?: string | null;
  fechaDesactivacion?: string | null;
}

export interface RolDetalle extends Rol {
  items: number[];
}

/** A role held by a user (D1: several per user), active or not, with its items. */
export interface RolDeUsuario {
  id: number;
  nombre: string;
  descripcion: string | null;
  estado: number;
  activo: boolean;
  items: number[];
  /**
   * Systems (MENU_SISTEMA) of the role's ACTIVE options, as the API computes them. Informative only: since
   * roles-prevalecen L14 an active role prevails in every system, so the screens do not decide with it. Absent from an
   * older API.
   */
  sistemas?: number[];
}

/** A role as a chip of the Usuarios "Roles" column (T3b): name and state only. */
export interface RolChip {
  id: number;
  nombre: string;
  activo: boolean;
}

/** The roles of one user (GET roles/usuarios); users without roles are not listed. */
export interface UsuarioConRoles {
  sisuId: number;
  roles: RolChip[];
}

/** Body of POST / and PUT /{id}. On an edit, `items` omitted keeps the current set and [] clears it. */
export interface RolGuardar {
  nombre: string;
  descripcion: string | null;
  items?: number[];
}

export interface RolRespuesta {
  message: string;
}

export interface RolCreado extends RolRespuesta {
  id: number;
}

/** Same rule as RolesValidacion.NormalizarNombre: trimmed, inner blanks collapsed. */
export function normalizarNombreRol(nombre: string | null | undefined): string {
  return (nombre ?? '').trim().replace(/\s+/g, ' ');
}

/** The server message of an error body; the interceptor's message when it replaced the error; else the fallback. */
export function mensajeErrorRoles(err: unknown, porDefecto: string): string {
  const e = err as { error?: { message?: unknown }; message?: unknown; status?: unknown } | null;
  const delServidor = e?.error?.message;
  if (typeof delServidor === 'string' && delServidor.trim()) return delServidor;
  if (err instanceof Error && err.message) return err.message;
  return porDefecto;
}

@Injectable({ providedIn: 'root' })
export class RolesService {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiBaseUrl}/api/v1/auth/roles`;

  listar(): Observable<Rol[]> {
    return this.http.get<Rol[]>(this.base, { context: this.lectura() });
  }

  obtener(rolId: number): Observable<RolDetalle> {
    return this.http.get<RolDetalle>(`${this.base}/${rolId}`, { context: this.lectura() });
  }

  crear(rol: RolGuardar): Observable<RolCreado> {
    return this.http.post<RolCreado>(this.base, this.cuerpo(rol), { context: this.cambio() });
  }

  editar(rolId: number, rol: RolGuardar): Observable<RolRespuesta> {
    return this.http.put<RolRespuesta>(`${this.base}/${rolId}`, this.cuerpo(rol), { context: this.cambio() });
  }

  desactivar(rolId: number): Observable<RolRespuesta> {
    return this.http.post<RolRespuesta>(`${this.base}/${rolId}/desactivar`, {}, { context: this.cambio() });
  }

  reactivar(rolId: number): Observable<RolRespuesta> {
    return this.http.post<RolRespuesta>(`${this.base}/${rolId}/reactivar`, {}, { context: this.cambio() });
  }

  /** RF-F1-5: only a role no user holds; otherwise 409 with the message that offers to deactivate it. */
  eliminar(rolId: number): Observable<RolRespuesta> {
    return this.http.delete<RolRespuesta>(`${this.base}/${rolId}`, { context: this.cambio() });
  }

  rolesDeUsuario(sisuId: number): Observable<RolDeUsuario[]> {
    return this.http.get<RolDeUsuario[]>(`${this.base}/usuarios/${sisuId}`, { context: this.lectura() });
  }

  /** T3b (L16): the roles of every user in one request, for the chips column of Usuarios. */
  rolesPorUsuario(): Observable<UsuarioConRoles[]> {
    return this.http.get<UsuarioConRoles[]>(`${this.base}/usuarios`, { context: this.lectura() });
  }

  asignar(sisuId: number, rolId: number): Observable<RolRespuesta> {
    return this.http.post<RolRespuesta>(`${this.base}/usuarios/${sisuId}/asignar`, { rolId }, { context: this.cambio() });
  }

  /** Removes the role only: the individual permissions turned off when it was assigned do not come back (roles-prevalecen.md S2). */
  retirar(sisuId: number, rolId: number): Observable<RolRespuesta> {
    return this.http.post<RolRespuesta>(`${this.base}/usuarios/${sisuId}/retirar`, { rolId }, { context: this.cambio() });
  }

  private cuerpo(rol: RolGuardar): RolGuardar {
    const descripcion = (rol.descripcion ?? '').trim();
    const cuerpo: RolGuardar = { nombre: normalizarNombreRol(rol.nombre), descripcion: descripcion || null };
    if (rol.items !== undefined) {
      cuerpo.items = [...rol.items];
    }
    return cuerpo;
  }

  private lectura(): HttpContext {
    return new HttpContext().set(KEEP_ERROR_BODY, true);
  }

  private cambio(): HttpContext {
    return this.lectura().set(EXPECTED_ERROR_STATUSES, [400, 404, 409]);
  }
}
