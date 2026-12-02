import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpContext, HttpParams } from '@angular/common/http';
import { Observable, map } from 'rxjs';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES, KEEP_ERROR_BODY } from '../interceptors/http-context.tokens';
import { LogsAccesoExportacion, LogsAccesoPagina } from './logs-acceso.service';
import { AuditoriaPagina } from './auditoria.service';

/**
 * Superadmin panel (odd/tasks/superadmin-panel.md T3, S1-S3, S5). Read-only API of
 * backend/Veolia.Api/Modules/Auth/Panel/PanelController.cs (api/v1/auth/panel/*) plus the access and audit
 * lists with the panel filters (LogAccesoController.cs, AuditoriaController.cs). Every route answers only
 * superadmins (403 otherwise, checked on the server); the token is added by authTokenInterceptor. Requests
 * keep the error body so the screen can show the server message (400 validation, 403 denial).
 */
export type TipoUsuarioPanel = 'todos' | 'superadmin' | 'normal';
export type FuenteActividad = 'todo' | 'accesos' | 'cambios';
export type OrdenUsuarios = 'ingresos' | 'fallidos';

/** Query of the panel: inclusive days AAAA-MM-DD, hours 0-23 (0-23 = whole day), SIST_ID or null. */
export interface PanelConsulta {
  desde: string;
  hasta: string;
  horaDesde: number;
  horaHasta: number;
  sistema: number | null;
  tipoUsuario: TipoUsuarioPanel;
}

/** Extra filters of the "Lista de accesos" tab. `dia` (chip) replaces the query dates. */
export interface PanelListaAccesosFiltro {
  dia: string | null;
  sisuId: number | null;
  usuario: string;
  evento: '' | 'LOGIN' | 'LOGOUT';
  resultado: '' | 'EXITOSO' | 'FALLIDO';
  ip: string;
  orden: '' | 'fecha' | 'sistema' | 'usuario' | 'resultado';
  direccion: '' | 'asc' | 'desc';
}

export const SIN_FILTROS_ACCESOS: PanelListaAccesosFiltro = {
  dia: null, sisuId: null, usuario: '', evento: '', resultado: '', ip: '', orden: '', direccion: ''
};

/** Filters of the "Cambios auditados" tab: change type code, acting user and target (e-mail contains). */
export interface PanelListaCambiosFiltro {
  tipo: string;
  actor: string;
  objetivo: string;
}

export interface PanelPeriodo {
  desde: string;
  hasta: string;
  dias: number;
  horaDesde: number | null;
  horaHasta: number | null;
  sistema: number | null;
  tipoUsuario: string;
  soloHoy: boolean;
}

export interface PanelAnterior {
  /** AAAA-MM-DDTHH:mm:ss */
  desde: string;
  hastaExclusivo: string;
  dias: number;
}

/** Every panel response ends with `degradado`: true when a security script is missing and figures are fallback zeros (T2b). */
interface PanelDegradable {
  degradado?: boolean;
}

export interface PanelResumen extends PanelDegradable {
  periodo: PanelPeriodo;
  anterior: PanelAnterior | null;
  /** AAAA-MM-DDTHH:mm:ss, server "now". */
  generado: string;
  retencion: string;
  ingresos: { total: number; anterior: number | null; variacionPct: number | null; hoy: number; ultimos7Dias: number };
  fallidos: { total: number; anterior: number | null; variacionPct: number | null; motivoPrincipal: { motivo: string | null; etiqueta: string; cantidad: number } | null };
  usuariosActivos: { total: number; anterior: number | null; variacionPct: number | null; habilitados: number };
  cambiosAuditados: { total: number; anterior: number | null; variacionPct: number | null; tipoPrincipal: { tipo: string; etiqueta: string; cantidad: number } | null };
}

export interface PanelCalendarioDia {
  fecha: string;
  ingresos: number;
  fueraDeRetencion: boolean;
}

export interface PanelCalendario extends PanelDegradable {
  inicio: string;
  fin: string;
  retencion: string;
  semanas: number;
  sistema: number | null;
  tipoUsuario: string;
  total: number;
  maximo: number;
  dias: PanelCalendarioDia[];
}

export interface PanelHora {
  hora: number;
  ingresos: number;
  fallidos: number;
  salidas: number;
  eventos: number;
}

export interface PanelDia extends PanelDegradable {
  fecha: string;
  sistema: number | null;
  tipoUsuario: string;
  esHoy: boolean;
  generado: string;
  ingresos: number;
  fallidos: number;
  salidas: number;
  eventos: number;
  horas: PanelHora[];
}

export interface PanelSistema {
  idSistema: number | null;
  nombre: string;
  ingresos: number;
  participacionPct: number;
  ingresosAnterior: number | null;
  variacionPct: number | null;
  usuariosUnicos: number;
  fallidos: number;
  ingresosPorHora: number[];
}

export interface PanelSistemas extends PanelDegradable {
  periodo: PanelPeriodo;
  anterior: PanelAnterior | null;
  totalIngresos: number;
  sistemas: PanelSistema[];
}

export interface PanelUsuario {
  sisuId: number;
  correo: string | null;
  superAdmin: boolean;
  ingresos: number;
  fallidos: number;
  ultimoIngreso: string | null;
}

export interface PanelCuentaFallida {
  sisuId: number | null;
  correo: string | null;
  existe: boolean;
  superAdmin: boolean;
  fallidos: number;
  ultimoFallo: string;
  ultimoMotivo: string | null;
  ultimoMotivoEtiqueta: string | null;
  ultimaIp: string | null;
}

export interface PanelUsuarios extends PanelDegradable {
  periodo: PanelPeriodo;
  orden: string;
  limite: number;
  ranking: PanelUsuario[];
  cuentasConFallidos: PanelCuentaFallida[];
}

export interface PanelMotivo {
  motivo: string | null;
  etiqueta: string;
  cantidad: number;
  porcentaje: number;
}

export interface PanelMotivos extends PanelDegradable {
  periodo: PanelPeriodo;
  total: number;
  motivos: PanelMotivo[];
  fallidosPorHora: number[];
  franjaPico: { hora: number; cantidad: number } | null;
  cuentasConTresOMas: number;
  minimoFallidosCuenta?: number;
}

export interface PanelEvento {
  fuente: 'acceso' | 'cambio';
  id: number;
  fecha: string;
  tipo: string;
  tipoEtiqueta: string;
  resultado: string | null;
  motivo: string | null;
  motivoEtiqueta: string | null;
  correo: string | null;
  superAdmin: boolean;
  actorCorreo: string | null;
  objetivoCorreo: string | null;
  idSistema: number | null;
  sistemaNombre: string | null;
  ip: string | null;
  campo: string | null;
  valorAnterior: string | null;
  valorNuevo: string | null;
  /** Password changes never carry values. */
  valorOculto: boolean;
}

export interface PanelActividad extends PanelDegradable {
  periodo: PanelPeriodo;
  limite: number;
  fuente: string;
  totalAccesos: number;
  totalCambios: number;
  eventos: PanelEvento[];
}

/** odd/tasks/conectados.md S4/S7: ACTIVO = used Veolia within the window; INACTIVO = page open, no use for longer. */
export type EstadoConectado = 'ACTIVO' | 'INACTIVO';

/** One connected user (several tabs/devices merge into one entry). Timestamps ISO 8601 UTC. */
export interface ConectadoUsuario {
  sisuId: number;
  correo: string;
  nombre: string;
  /** Current system of the session. */
  sistema: string;
  /** First heartbeat of the current presence. */
  desde: string;
  ultimaSenal: string;
  /** Last heartbeat with activity (or the first heartbeat). */
  ultimaActividad: string;
  estado: EstadoConectado;
  esSuperAdmin: boolean;
}

/** GET api/v1/auth/panel/conectados (odd/tasks/conectados.md S7): presence kept in the API memory, "now", never by period. */
export interface PanelConectados {
  ventanaMinutos: number;
  /** Server time of the reading, ISO 8601 UTC. */
  generadoEn: string;
  total: number;
  activos: number;
  inactivos: number;
  porSistema: Array<{ sistema: string; cantidad: number }>;
  /** ACTIVO first, then by ultimaActividad desc. */
  usuarios: ConectadoUsuario[];
}

/**
 * Every failure of the live "Conectados ahora" reading and of the automatic "Actividad reciente" refresh (API down =
 * status 0, any 4xx/5xx) is a state the screen shows itself (card "Sin conexión" / panel banner, Reintentar; both
 * polled every 30 s): declared as expected so httpErrorInterceptor never shows the global toast for it. A 401 still
 * ends the session as for any other request.
 */
const ERRORES_SIN_TOAST: number[] = [0, ...Array.from({ length: 200 }, (_, i) => 400 + i)];

@Injectable({ providedIn: 'root' })
export class SuperadminPanelService {
  private readonly http = inject(HttpClient);
  private readonly panel = `${environment.apiBaseUrl}/api/v1/auth/panel`;
  private readonly logs = `${environment.apiBaseUrl}/api/v1/auth/logsAcceso`;
  private readonly auditoria = `${environment.apiBaseUrl}/api/v1/auth/auditoria`;

  resumen(consulta: PanelConsulta): Observable<PanelResumen> {
    return this.get<PanelResumen>(`${this.panel}/resumen`, this.periodo(consulta));
  }

  /** 53-week heatmap: depends on system and user type only, never on the query dates. */
  calendario(sistema: number | null, tipoUsuario: TipoUsuarioPanel): Observable<PanelCalendario> {
    return this.get<PanelCalendario>(`${this.panel}/calendario`, this.sistemaYTipo(new HttpParams(), sistema, tipoUsuario));
  }

  dia(fecha: string, sistema: number | null, tipoUsuario: TipoUsuarioPanel): Observable<PanelDia> {
    return this.get<PanelDia>(`${this.panel}/dia`, this.sistemaYTipo(new HttpParams().set('fecha', fecha), sistema, tipoUsuario));
  }

  sistemas(consulta: PanelConsulta): Observable<PanelSistemas> {
    return this.get<PanelSistemas>(`${this.panel}/sistemas`, this.periodo(consulta));
  }

  usuarios(consulta: PanelConsulta, orden: OrdenUsuarios, limite: number): Observable<PanelUsuarios> {
    return this.get<PanelUsuarios>(`${this.panel}/usuarios`, this.periodo(consulta).set('orden', orden).set('limite', String(limite)));
  }

  motivos(consulta: PanelConsulta): Observable<PanelMotivos> {
    return this.get<PanelMotivos>(`${this.panel}/motivos`, this.periodo(consulta));
  }

  /** `automatico`: the 30 s refresh; its errors never toast (the panel banner shows them). */
  actividad(consulta: PanelConsulta, fuente: FuenteActividad, limite: number, automatico = false): Observable<PanelActividad> {
    const params = this.periodo(consulta).set('limite', String(limite)).set('fuente', fuente);
    const context = automatico ? this.contexto().set(EXPECTED_ERROR_STATUSES, ERRORES_SIN_TOAST) : this.contexto();
    return this.http.get<PanelActividad>(`${this.panel}/actividad`, { params, context });
  }

  /** Access list page (GET logsAcceso) with the panel filters. */
  accesos(consulta: PanelConsulta, filtro: PanelListaAccesosFiltro, pagina: number, tamanoPagina: number): Observable<LogsAccesoPagina> {
    const params = this.filtroAccesos(consulta, filtro).set('pagina', String(pagina)).set('tamanoPagina', String(tamanoPagina));
    return this.get<LogsAccesoPagina>(this.logs, params);
  }

  /** Every filtered access row as CSV (GET logsAcceso/exportar, capped by the server). */
  exportarAccesos(consulta: PanelConsulta, filtro: PanelListaAccesosFiltro): Observable<LogsAccesoExportacion> {
    return this.http
      .get(`${this.logs}/exportar`, { params: this.filtroAccesos(consulta, filtro), responseType: 'blob', observe: 'response', context: this.contexto() })
      .pipe(map((response) => ({
        archivo: response.body ?? new Blob([]),
        truncado: response.headers.get('X-Logs-Truncado') === 'true'
      })));
  }

  /** Audit list page (GET auditoria): dates and hours of the query; audit has no system or user type. */
  cambios(consulta: PanelConsulta, filtro: PanelListaCambiosFiltro, pagina: number, tamanoPagina: number): Observable<AuditoriaPagina> {
    let params = this.horas(this.fechas(consulta.desde, consulta.hasta), consulta);
    params = this.texto(params, 'tipo', filtro.tipo);
    params = this.texto(params, 'usuario', filtro.actor);
    params = this.texto(params, 'objetivo', filtro.objetivo);
    return this.get<AuditoriaPagina>(this.auditoria, params.set('pagina', String(pagina)).set('tamanoPagina', String(tamanoPagina)));
  }

  /** Who is connected right now (odd/tasks/conectados.md T4, S7); independent of the panel query. Errors never toast. */
  conectados(): Observable<PanelConectados> {
    return this.http.get<PanelConectados>(`${this.panel}/conectados`, {
      context: new HttpContext().set(EXPECTED_ERROR_STATUSES, ERRORES_SIN_TOAST)
    });
  }

  private get<T>(url: string, params: HttpParams): Observable<T> {
    return this.http.get<T>(url, { params, context: this.contexto() });
  }

  private contexto(): HttpContext {
    return new HttpContext().set(KEEP_ERROR_BODY, true);
  }

  private periodo(consulta: PanelConsulta): HttpParams {
    const params = this.horas(this.fechas(consulta.desde, consulta.hasta), consulta);
    return this.sistemaYTipo(params, consulta.sistema, consulta.tipoUsuario);
  }

  private filtroAccesos(consulta: PanelConsulta, filtro: PanelListaAccesosFiltro): HttpParams {
    let params = this.fechas(filtro.dia ?? consulta.desde, filtro.dia ?? consulta.hasta);
    params = this.sistemaYTipo(this.horas(params, consulta), consulta.sistema, consulta.tipoUsuario);
    params = this.texto(params, 'usuario', filtro.usuario);
    params = this.texto(params, 'evento', filtro.evento);
    params = this.texto(params, 'resultado', filtro.resultado);
    params = this.texto(params, 'ip', filtro.ip);
    if (filtro.sisuId !== null) {
      params = params.set('sisuId', String(filtro.sisuId));
    }
    params = this.texto(params, 'orden', filtro.orden);
    return this.texto(params, 'direccion', filtro.direccion);
  }

  private fechas(desde: string, hasta: string): HttpParams {
    return new HttpParams().set('desde', desde).set('hasta', hasta);
  }

  /** The whole day (0-23) is no filter: hours are sent only when they narrow it. */
  private horas(params: HttpParams, consulta: PanelConsulta): HttpParams {
    return consulta.horaDesde === 0 && consulta.horaHasta === 23
      ? params
      : params.set('horaDesde', String(consulta.horaDesde)).set('horaHasta', String(consulta.horaHasta));
  }

  private sistemaYTipo(params: HttpParams, sistema: number | null, tipoUsuario: TipoUsuarioPanel): HttpParams {
    let resultado = sistema === null ? params : params.set('sistema', String(sistema));
    if (tipoUsuario !== 'todos') {
      resultado = resultado.set('tipoUsuario', tipoUsuario);
    }
    return resultado;
  }

  private texto(params: HttpParams, clave: string, valor: string): HttpParams {
    const limpio = (valor ?? '').trim();
    return limpio ? params.set(clave, limpio) : params;
  }
}
