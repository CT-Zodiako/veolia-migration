import { ChangeDetectorRef, Component, OnDestroy, OnInit } from '@angular/core';
import { Subscription } from 'rxjs';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { LogAccesoFila, LogsAccesoFiltro, LogsAccesoResumen, LogsAccesoService } from '../../services/logs-acceso.service';
import { descargarArchivo, mensajeDeErrorBlob } from '../../services/descarga-archivo';
import { etiquetaEventoAcceso, fmt } from '../superadmin-panel/superadmin-panel.util';
import { PaginatorModule } from 'primeng/paginator';
import { BitacoraDiaComponent, BitacoraEventoComponent } from '../shared/bitacora/bitacora.component';
import { agruparPorDia, agruparRafagas, ahoraLocal, nombreSistema, relativoHoy, textoRafaga } from '../shared/bitacora/bitacora.util';
import { AuthService, ID_SISTEMA_SUPERADMIN } from '../../services/auth.service';

const SIN_FILTROS: LogsAccesoFiltro = { desde: '', hasta: '', usuario: '', resultado: '' };

/** KPI cards above the table, in display order (fields of LogsAccesoResumen). */
const KPIS: { campo: keyof LogsAccesoResumen; etiqueta: string; icono: string; peligro?: boolean; ayuda?: string }[] = [
  { campo: 'total', etiqueta: 'Total eventos', icono: 'pi-list' },
  { campo: 'ingresosExitosos', etiqueta: 'Ingresos exitosos', icono: 'pi-sign-in' },
  { campo: 'fallidos', etiqueta: 'Intentos fallidos', icono: 'pi-exclamation-triangle', peligro: true, ayuda: 'Incluye códigos de doble factor y bloqueos' },
  { campo: 'bloqueos', etiqueta: 'Bloqueos de doble factor', icono: 'pi-lock', peligro: true },
  { campo: 'usuarios', etiqueta: 'Usuarios distintos', icono: 'pi-users' },
  { campo: 'ips', etiqueta: 'IPs distintas', icono: 'pi-globe' }
];

/** Sentence verb per event and result (artboard 02-bitacora-por-dia VERBO); other events use their label. */
const VERBOS: Readonly<Record<string, Readonly<Record<string, string>>>> = {
  LOGIN: { EXITOSO: 'inició sesión', FALLIDO: 'no pudo iniciar sesión' },
  LOGOUT: { EXITOSO: 'cerró sesión' },
  SEGUNDO_FACTOR: { EXITOSO: 'validó su código de doble factor', FALLIDO: 'ingresó un código de doble factor no válido' },
  BLOQUEO_SEGUNDO_FACTOR: { FALLIDO: 'quedó bloqueado por códigos fallidos' },
  CODIGO_RECUPERACION: { EXITOSO: 'entró con un código de recuperación' }
};

/** PrimeIcons per event type (artboard EVI); unknown events get a neutral icon, always next to their label. */
const ICONOS: Readonly<Record<string, string>> = {
  LOGIN: 'pi-sign-in',
  LOGOUT: 'pi-sign-out',
  SEGUNDO_FACTOR: 'pi-mobile',
  SEGUNDO_FACTOR_ACTIVADO: 'pi-mobile',
  SEGUNDO_FACTOR_DESACTIVADO: 'pi-mobile',
  SEGUNDO_FACTOR_RESTABLECIDO: 'pi-mobile',
  BLOQUEO_SEGUNDO_FACTOR: 'pi-lock',
  CODIGO_RECUPERACION: 'pi-key',
  CODIGOS_REGENERADOS: 'pi-key'
};

/** A day of the current page: its header counts and its lines (a burst of failed attempts is one line). */
interface DiaLogs {
  titulo: string;
  resumen: string;
  destacado: string;
  grupos: LogAccesoFila[][];
}

/** Consecutive failed attempts of one account with the same event and reason form a burst. */
const claveRafaga = (fila: LogAccesoFila): string | null =>
  fila.resultado === 'FALLIDO' && fila.correo ? [fila.correo, fila.evento, fila.resultado, fila.motivo].join('|') : null;

/**
 * F4 Logs de acceso (docs/requerimientos-seguridad-accesos.md §6 RF-F4-7..9, §8 RF-F6-8;
 * odd/tasks/seguridad.md S1, S3). Superadmin only (route guard + server 403). Read-only: the log is
 * insert-only. Paging and export run on the server so they cover every matching row, not only the
 * page on screen; that is why this screen uses a lazy p-table and the server export instead of
 * app-tabla-avanzada (which pages and exports only the rows it already holds). The page is shown as a
 * day-grouped log (odd/tasks/control-bitacora.md T1, S2, S3) with the shared bitácora blocks.
 */
@Component({
  selector: 'app-logs-acceso',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules, PaginatorModule, BitacoraDiaComponent, BitacoraEventoComponent],
  templateUrl: './logs-acceso.component.html',
  styleUrls: ['../shared/superadmin-pantalla.css', '../shared/bitacora/bitacora-pantalla.css', './logs-acceso.component.css']
})
export class LogsAccesoComponent implements OnInit, OnDestroy {
  readonly tamanoPagina = 10;
  readonly resultados = [
    { label: 'Todos', value: '' },
    { label: 'Exitoso', value: 'EXITOSO' },
    { label: 'Fallido', value: 'FALLIDO' }
  ];

  /** Filters being edited on screen. */
  filtro: LogsAccesoFiltro = { ...SIN_FILTROS };
  /** Filters of the last search: paging and export use these, not unsearched edits. */
  private aplicado: LogsAccesoFiltro = { ...SIN_FILTROS };

  filas: LogAccesoFila[] = [];
  total = 0;
  /** Index of the first row of the current page (p-table [first]). */
  primero = 0;
  cargando = false;
  exportando = false;
  accesoDenegado = false;
  error = '';
  aviso = '';
  /** Message of the failed list load, shown inside the log with "Reintentar"; '' when the list loaded. */
  errorCarga = '';
  /** The current page grouped by day. */
  dias: DiaLogs[] = [];
  /** Bursts whose attempts are expanded, by the id of their newest row. */
  readonly abiertos = new Set<number>();
  /** Browser time of the last load, for "hace X". */
  private ahora = '';
  /** System names by id (allSistemas, loaded once per screen); empty until it answers or if it fails. */
  private sistemas: ReadonlyMap<number, string> = new Map();

  readonly kpis = KPIS;
  /** KPIs of the last searched filters (whole filtered set); null until the server answers. */
  resumen: LogsAccesoResumen | null = null;
  cargandoResumen = false;
  errorResumen = false;

  /** Load in flight: a new load cancels it, so only the latest response is applied (T3b, L12). */
  private consulta?: Subscription;
  /** KPI load in flight, cancelled by a new search like the list load. */
  private consultaResumen?: Subscription;

  constructor(
    private logsAccesoService: LogsAccesoService,
    private authService: AuthService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.authService.getAllSistemas().subscribe({
      next: (sistemas) => {
        this.sistemas = new Map(sistemas.map((s) => [s.SIST_ID, s.SIST_NOMBRE]));
        this.cdr.markForCheck();
      },
      // Without the names the log still works: systems read "Sistema N".
      error: () => undefined
    });
    this.buscar();
  }

  ngOnDestroy(): void {
    this.consulta?.unsubscribe();
    this.consultaResumen?.unsubscribe();
  }

  buscar(): void {
    this.error = '';
    this.aviso = '';
    if (this.filtro.desde && this.filtro.hasta && this.filtro.desde > this.filtro.hasta) {
      this.error = 'La fecha desde no puede ser posterior a la fecha hasta';
      return;
    }

    this.aplicado = { ...this.filtro };
    this.primero = 0;
    this.cargar(1);
    this.cargarResumen();
  }

  limpiar(): void {
    this.filtro = { ...SIN_FILTROS };
    this.buscar();
  }

  /** p-table lazy paging (onLazyLoad). */
  cambiarPagina(event: { first?: number | null; rows?: number | null }): void {
    this.error = '';
    const filas = event.rows || this.tamanoPagina;
    this.primero = event.first ?? 0;
    this.cargar(Math.floor(this.primero / filas) + 1);
  }

  exportar(): void {
    if (this.exportando) {
      return;
    }

    this.exportando = true;
    this.error = '';
    this.aviso = '';
    this.logsAccesoService.exportar(this.aplicado).subscribe({
      next: ({ archivo, truncado }) => {
        this.exportando = false;
        descargarArchivo(archivo, 'logs-acceso.csv');
        if (truncado) {
          // The cap lives on the server (LogAccesoController.MaxFilasExportacion): not repeated here.
          this.aviso = 'La exportación se limitó al máximo de registros permitido. Acote el filtro para exportar el resto.';
        }
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        // responseType 'blob': the server's JSON message arrives as a Blob body (T3b, L12).
        void mensajeDeErrorBlob(err).then((mensaje) => {
          this.exportando = false;
          this.mostrarError({ status: err?.status, error: { message: mensaje } }, 'No se pudieron exportar los logs de acceso');
        });
      }
    });
  }

  valorKpi(campo: keyof LogsAccesoResumen): string {
    return this.resumen ? fmt(this.resumen[campo] ?? 0) : '—';
  }

  /** Reloads the failed page with the last searched filters. */
  reintentar(): void {
    this.error = '';
    this.cargar(Math.floor(this.primero / this.tamanoPagina) + 1);
  }

  /** Applied filters as chips ("Desde 01/11/2026", "Usuario: ana"…). */
  get chips(): { clave: keyof LogsAccesoFiltro; nombre: string; texto: string }[] {
    const a = this.aplicado;
    const chips: { clave: keyof LogsAccesoFiltro; nombre: string; texto: string }[] = [];
    if (a.desde) chips.push({ clave: 'desde', nombre: 'Desde', texto: `Desde ${fechaCorta(a.desde)}` });
    if (a.hasta) chips.push({ clave: 'hasta', nombre: 'Hasta', texto: `Hasta ${fechaCorta(a.hasta)}` });
    if (a.usuario.trim()) chips.push({ clave: 'usuario', nombre: 'Usuario', texto: `Usuario: ${a.usuario.trim()}` });
    if (a.resultado) chips.push({ clave: 'resultado', nombre: 'Resultado', texto: `Resultado: ${this.etiquetaResultado(a.resultado)}` });
    return chips;
  }

  /** Removes one applied filter and searches again with the rest (unsearched edits are dropped). */
  quitarFiltro(clave: keyof LogsAccesoFiltro): void {
    this.filtro = { ...this.aplicado, [clave]: '' };
    this.buscar();
  }

  /** "1–10 de 1.284 · más recientes primero" / "0 resultados". */
  get conteo(): string {
    return this.total
      ? `${this.primero + 1}–${Math.min(this.total, this.primero + this.tamanoPagina)} de ${fmt(this.total)} · más recientes primero`
      : '0 resultados';
  }

  alternarIntentos(id: number): void {
    if (this.abiertos.has(id)) {
      this.abiertos.delete(id);
    } else {
      this.abiertos.add(id);
    }
  }

  quien(fila: LogAccesoFila): string {
    return fila.correo || 'Cuenta sin identificar';
  }

  verbo(fila: LogAccesoFila): string {
    return VERBOS[fila.evento]?.[fila.resultado] ?? `registró «${this.etiquetaEvento(fila.evento)}»`;
  }

  icono(evento: string): string {
    return ICONOS[evento] ?? 'pi-info-circle';
  }

  /**
   * The list returns only the system id; its name comes from allSistemas ("en VEO-REGULATOR", "en Sistema 9" if
   * unknown). The log stores no system for the Control mode (LoginController: login with -1 and logout in that
   * mode), and every other successful login or logout has one, so those rows are "en Control". Other rows without
   * system (e.g. a rejected password before choosing one) are "sin sistema".
   */
  sistema(fila: LogAccesoFila): string {
    const id = fila.idSistema;
    const sesion = fila.resultado === 'EXITOSO' && (fila.evento === 'LOGIN' || fila.evento === 'LOGOUT');
    if (id === ID_SISTEMA_SUPERADMIN || ((id === null || id === undefined) && sesion)) {
      return 'en Control';
    }
    return id === null || id === undefined ? 'sin sistema' : `en ${nombreSistema(id, this.sistemas)}`;
  }

  relativo(fila: LogAccesoFila): string {
    return relativoHoy(fila.fecha, this.ahora);
  }

  rafaga(grupo: LogAccesoFila[]): string {
    return textoRafaga(grupo);
  }

  hora(fila: LogAccesoFila): string {
    return fila.fecha.slice(11, 19);
  }

  etiquetaResultado(resultado: string): string {
    return this.resultados.find((opcion) => opcion.value && opcion.value === resultado)?.label ?? resultado;
  }

  etiquetaEvento(evento: string): string {
    // This screen keeps its own wording for LOGIN / LOGOUT; every other event uses the shared labels.
    return evento === 'LOGIN' ? 'Inicio de sesión' : evento === 'LOGOUT' ? 'Cierre de sesión' : etiquetaEventoAcceso(evento);
  }

  private cargar(pagina: number): void {
    // Cancels the previous request (and its HTTP call): only the latest load is applied.
    this.consulta?.unsubscribe();
    this.cargando = true;
    this.errorCarga = '';
    this.consulta = this.logsAccesoService.consultar(this.aplicado, pagina, this.tamanoPagina).subscribe({
      next: (resultado) => {
        this.cargando = false;
        this.filas = resultado.filas ?? [];
        this.total = resultado.total ?? 0;
        this.agrupar();
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        // Log and paginator agree after a failure: no rows, first page.
        this.cargando = false;
        this.filas = [];
        this.total = 0;
        this.primero = 0;
        this.agrupar();
        this.mostrarError(err, 'No se pudieron cargar los logs de acceso');
        this.errorCarga = this.error;
      }
    });
  }

  /** Only on a new search (filters change), not on paging: the KPIs cover every matching row. */
  private cargarResumen(): void {
    this.consultaResumen?.unsubscribe();
    this.cargandoResumen = true;
    this.errorResumen = false;
    this.consultaResumen = this.logsAccesoService.resumir(this.aplicado).subscribe({
      next: (resumen) => {
        this.cargandoResumen = false;
        this.resumen = resumen;
        this.cdr.markForCheck();
      },
      error: () => {
        // A 403 is already shown by the list load; here the cards just show no values.
        this.cargandoResumen = false;
        this.resumen = null;
        this.errorResumen = true;
        this.cdr.markForCheck();
      }
    });
  }

  private agrupar(): void {
    this.ahora = ahoraLocal();
    this.abiertos.clear();
    this.dias = agruparPorDia(this.filas, this.ahora.slice(0, 10)).map((dia) => {
      const fallidos = dia.filas.filter((f) => f.resultado === 'FALLIDO').length;
      return {
        titulo: dia.titulo,
        resumen: `${dia.filas.length} ${dia.filas.length === 1 ? 'evento' : 'eventos'} en esta página`,
        destacado: fallidos ? `${fallidos} ${fallidos === 1 ? 'fallido' : 'fallidos'}` : '',
        grupos: agruparRafagas(dia.filas, claveRafaga)
      };
    });
  }

  private mostrarError(err: any, porDefecto: string): void {
    this.accesoDenegado = err?.status === 403;
    this.error = (typeof err?.error?.message === 'string' && err.error.message) || porDefecto;
    this.cdr.markForCheck();
  }
}

/** AAAA-MM-DD -> DD/MM/AAAA. */
const fechaCorta = (iso: string): string => iso.split('-').reverse().join('/');
