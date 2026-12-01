import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Observable, Subscription } from 'rxjs';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import {
  FuenteActividad,
  OrdenUsuarios,
  PanelActividad,
  PanelCalendario,
  PanelConsulta,
  PanelCuentaFallida,
  PanelDia,
  PanelEvento,
  PanelListaAccesosFiltro,
  PanelListaCambiosFiltro,
  PanelMotivos,
  PanelResumen,
  PanelSistema,
  PanelSistemas,
  PanelUsuario,
  PanelUsuarios,
  SIN_FILTROS_ACCESOS,
  SuperadminPanelService,
  TipoUsuarioPanel
} from '../../services/superadmin-panel.service';
import { LogAccesoFila, LogsAccesoPagina } from '../../services/logs-acceso.service';
import { AuditoriaFila, AuditoriaPagina, AuditoriaService } from '../../services/auditoria.service';
import { descargarArchivo, mensajeDeErrorBlob } from '../../services/descarga-archivo';
import { PanelMapaCalorComponent } from './panel-mapa-calor.component';
import { PanelConectadosComponent } from './panel-conectados.component';
import {
  DIA_L,
  RANGOS_RAPIDOS,
  RangoRapido,
  Variacion,
  aIso,
  cap,
  construirMapa,
  diaSemana,
  dos,
  esValorOculto,
  etiquetaEventoAcceso,
  etiquetaRango,
  fCorta,
  fCortaSinAnio,
  fLarga,
  fmt,
  hace,
  horaDe,
  periodoDe,
  rangoRapido,
  rangoRapidoDe,
  retencionDe,
  textoComparacion,
  tipicoDe,
  txtIngresos,
  validarConsulta,
  variacion
} from './superadmin-panel.util';

export type PanelTab = 'uso' | 'sistemas' | 'usuarios' | 'accesos' | 'cambios';

const LIMITE_ACTIVIDAD = 8;
const LIMITE_USUARIOS = 6;
const ESPERA_TEXTO_MS = 350;
/** "Actividad reciente" refreshes every 30 s while the page is visible, like "Conectados ahora" (SONDEO_MS). */
const SONDEO_ACTIVIDAD_MS = 30_000;

/**
 * Superadmin usage dashboard "Panel" (odd/tasks/superadmin-panel.md T3, S1-S3, S5), from artboard
 * design/superadmin-panel/03-tablero-referencia.html: query card (dates, hours, system, user type, quick
 * ranges; applied on change, no Consultar button), 4 cards, recent activity, and tabs Uso por día (53-week
 * heatmap, hours of the chosen day, failure reasons) / Sistemas / Usuarios / Lista de accesos / Cambios
 * auditados. Superadmin only (route guard + server 403). Read-only; password values are never shown.
 * "Actividad reciente" (with the totals of its buttons) refreshes alone every 30 s while the page is visible, keeping
 * the query and the chosen source; its relative times count from the server clock of the summary.
 */
@Component({
  selector: 'app-superadmin-panel',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, ...CommonPrimeNgModules, PanelMapaCalorComponent, PanelConectadosComponent],
  templateUrl: './superadmin-panel.component.html',
  styleUrls: ['./superadmin-panel.component.css']
})
export class SuperadminPanelComponent implements OnInit, OnDestroy {
  private readonly servicio = inject(SuperadminPanelService);
  private readonly auditoriaService = inject(AuditoriaService);

  readonly rangosRapidos = RANGOS_RAPIDOS;
  readonly tamanoPagina = 10;
  readonly limiteActividad = LIMITE_ACTIVIDAD;
  readonly horasInicio = Array.from({ length: 24 }, (_, h) => ({ label: `${dos(h)}:00`, value: h }));
  readonly horasFin = Array.from({ length: 24 }, (_, h) => ({ label: `${dos(h)}:59`, value: h }));
  readonly tiposUsuario: Array<{ label: string; value: TipoUsuarioPanel }> = [
    { label: 'Todos', value: 'todos' },
    { label: 'Superadministradores', value: 'superadmin' },
    { label: 'Sin perfil superadmin', value: 'normal' }
  ];
  readonly eventosLista = [{ label: 'Todos', value: '' }, { label: 'Ingreso', value: 'LOGIN' }, { label: 'Salida', value: 'LOGOUT' }];
  readonly resultadosLista = [{ label: 'Todos', value: '' }, { label: 'Exitoso', value: 'EXITOSO' }, { label: 'Fallido', value: 'FALLIDO' }];
  readonly fuentes: Array<{ clave: FuenteActividad; etiqueta: string }> = [
    { clave: 'todo', etiqueta: 'Todo' },
    { clave: 'accesos', etiqueta: 'Accesos' },
    { clave: 'cambios', etiqueta: 'Cambios' }
  ];
  readonly ordenes: Array<{ clave: OrdenUsuarios; etiqueta: string }> = [
    { clave: 'ingresos', etiqueta: 'Ingresos' },
    { clave: 'fallidos', etiqueta: 'Intentos fallidos' }
  ];

  /** Client "today"; the server's `generado` is the reference for times once a summary arrives. */
  readonly hoy = aIso(new Date());
  readonly retencion = signal(retencionDe(this.hoy));

  readonly consulta = signal<PanelConsulta>({ ...rangoRapido('7d', this.hoy), horaDesde: 0, horaHasta: 23, sistema: null, tipoUsuario: 'todos' });
  /** Dates and hours being edited: applied only when valid. */
  borrador = { desde: this.consulta().desde, hasta: this.consulta().hasta, horaDesde: 0, horaHasta: 23 };
  readonly errorFiltro = signal('');
  readonly rango = computed<RangoRapido | ''>(() => rangoRapidoDe(this.consulta().desde, this.consulta().hasta, this.hoy));

  readonly resumen = signal<PanelResumen | null>(null);
  readonly actividad = signal<PanelActividad | null>(null);
  readonly fuente = signal<FuenteActividad>('todo');
  readonly calendario = signal<PanelCalendario | null>(null);
  readonly mapa = computed(() => {
    const cal = this.calendario();
    return cal ? construirMapa(cal) : null;
  });
  readonly diaSel = signal(this.hoy);
  readonly dia = signal<PanelDia | null>(null);
  readonly motivos = signal<PanelMotivos | null>(null);
  readonly sistemas = signal<PanelSistemas | null>(null);
  readonly usuarios = signal<PanelUsuarios | null>(null);
  readonly orden = signal<OrdenUsuarios>('ingresos');
  readonly ultimosEventos = signal<PanelActividad | null>(null);
  readonly tab = signal<PanelTab>('uso');

  filtroAccesos: PanelListaAccesosFiltro = { ...SIN_FILTROS_ACCESOS };
  readonly chipUsuario = signal<string | null>(null);
  readonly chipDia = signal<string | null>(null);
  readonly accesos = signal<LogsAccesoPagina | null>(null);
  readonly cargandoAccesos = signal(false);
  primeroAccesos = 0;
  readonly exportando = signal(false);
  readonly avisoLista = signal('');

  filtroCambios: PanelListaCambiosFiltro = { tipo: '', actor: '', objetivo: '' };
  readonly cambios = signal<AuditoriaPagina | null>(null);
  readonly cargandoCambios = signal(false);
  primeroCambios = 0;
  readonly tiposAuditoria = signal<Array<{ label: string; value: string }>>([{ label: 'Todos', value: '' }]);

  /** Client clock for the relative times; it ticks with each activity refresh. */
  private readonly ahora = signal(Date.now());
  /** Server clock (`resumen.generado`) minus client clock when the summary arrived. */
  private readonly desfase = signal(0);

  readonly cargando = signal(false);
  readonly errorCarga = signal(false);
  readonly accesoDenegado = signal('');

  readonly nombresSistema = computed(() => new Map((this.sistemas()?.sistemas ?? []).filter((s) => s.idSistema !== null).map((s) => [s.idSistema as number, s.nombre])));
  /** Every active system (the sistemas endpoint lists them all); 0 stands for "Todos los sistemas". */
  readonly sistemasOpciones = computed(() => [
    { label: 'Todos los sistemas', value: 0 },
    ...[...this.nombresSistema()].map(([value, label]) => ({ label, value }))
  ]);
  readonly horaCorte = computed(() => {
    const r = this.resumen();
    return r ? horaDe(r.generado) : this.ahoraLocal().slice(11, 16);
  });
  readonly etiqueta = computed(() => {
    const c = this.consulta();
    return etiquetaRango(c, c.sistema === null ? null : this.nombresSistema().get(c.sistema) ?? null, this.hoy, this.horaCorte());
  });
  readonly periodoTexto = computed(() => periodoDe(this.etiqueta()));
  readonly filtrosActivos = computed(() => {
    const c = this.consulta();
    return c.sistema !== null || c.tipoUsuario !== 'todos' || c.horaDesde !== 0 || c.horaHasta !== 23;
  });
  readonly filtraSistemaOTipo = computed(() => this.consulta().sistema !== null || this.consulta().tipoUsuario !== 'todos');
  readonly degradado = computed(() =>
    [this.resumen(), this.actividad(), this.calendario(), this.dia(), this.motivos(), this.sistemas(), this.usuarios()].some((r) => r?.degradado === true)
  );

  private readonly subs = new Map<string, Subscription>();
  private claveCalendario = '';
  /** Key of the query each tab was last loaded with, so revisiting a tab does not reload it. */
  private cargadoTab: Partial<Record<PanelTab, string>> = {};
  private esperas = new Map<string, ReturnType<typeof setTimeout>>();
  private tiposCargados = false;
  private sondeo: ReturnType<typeof setInterval> | null = null;

  private readonly alCambiarVisibilidad = (): void => {
    if (this.visible()) {
      this.refrescarActividad();
      this.programarSondeo();
    } else {
      this.pausarSondeo();
    }
  };

  ngOnInit(): void {
    this.aplicar();
    document.addEventListener('visibilitychange', this.alCambiarVisibilidad);
    if (this.visible()) {
      this.programarSondeo();
    }
  }

  ngOnDestroy(): void {
    document.removeEventListener('visibilitychange', this.alCambiarVisibilidad);
    this.pausarSondeo();
    this.subs.forEach((s) => s.unsubscribe());
    this.esperas.forEach((t) => clearTimeout(t));
  }

  // ---------- query ----------

  elegirRango(clave: RangoRapido): void {
    const r = rangoRapido(clave, this.hoy);
    const c = this.consulta();
    this.borrador = { ...r, horaDesde: c.horaDesde, horaHasta: c.horaHasta };
    this.errorFiltro.set('');
    this.consulta.set({ ...c, ...r });
    this.aplicar();
  }

  cambiarFechas(): void {
    const mensaje = validarConsulta(this.borrador, this.hoy, this.retencion());
    this.errorFiltro.set(mensaje);
    if (mensaje) return;
    this.consulta.update((c) => ({ ...c, ...this.borrador }));
    this.aplicar();
  }

  cambiarSistema(sistema: number | null): void {
    this.consulta.update((c) => ({ ...c, sistema: sistema ? sistema : null }));
    this.aplicar();
  }

  cambiarTipo(tipoUsuario: TipoUsuarioPanel): void {
    this.consulta.update((c) => ({ ...c, tipoUsuario }));
    this.aplicar();
  }

  quitarFiltros(): void {
    this.consulta.update((c) => ({ ...c, sistema: null, tipoUsuario: 'todos', horaDesde: 0, horaHasta: 23 }));
    this.borrador = { ...this.borrador, horaDesde: 0, horaHasta: 23 };
    this.errorFiltro.set('');
    this.aplicar();
  }

  reintentar(): void {
    this.claveCalendario = '';
    this.aplicar();
  }

  /** Reloads everything the query drives; the heatmap and day only when system or user type change. */
  private aplicar(): void {
    const c = this.consulta();
    this.errorCarga.set(false);
    this.cargando.set(true);
    this.cargar('resumen', this.servicio.resumen(c), (r) => {
      const t = Date.now();
      const servidor = new Date(r.generado).getTime();
      this.desfase.set(Number.isFinite(servidor) ? servidor - t : 0);
      this.ahora.set(t);
      this.resumen.set(r);
      if (r.retencion) this.retencion.set(r.retencion);
      this.cargando.set(false);
    }, () => this.cargando.set(false));
    this.cargarActividad();
    this.cargar('motivos', this.servicio.motivos(c), (r) => this.motivos.set(r));
    this.cargar('sistemas', this.servicio.sistemas(c), (r) => this.sistemas.set(r));

    const clave = `${c.sistema}|${c.tipoUsuario}`;
    if (clave !== this.claveCalendario) {
      this.claveCalendario = clave;
      this.cargar('calendario', this.servicio.calendario(c.sistema, c.tipoUsuario), (r) => this.calendario.set(r));
      this.cargarDia();
    }

    this.cargadoTab = {};
    this.primeroAccesos = 0;
    this.primeroCambios = 0;
    this.cargarTab();
  }

  // ---------- recent activity ----------

  cambiarFuente(fuente: FuenteActividad): void {
    this.fuente.set(fuente);
    this.cargarActividad();
  }

  /** `automatico` (30 s refresh): its errors skip the global toast; the banner with Reintentar still shows them. */
  private cargarActividad(automatico = false): void {
    this.cargar('actividad', this.servicio.actividad(this.consulta(), this.fuente(), LIMITE_ACTIVIDAD, automatico), (r) => this.actividad.set(r));
  }

  /** Automatic refresh with the current query and source; skipped while the previous request is pending. */
  private refrescarActividad(): void {
    this.ahora.set(Date.now());
    if (this.subs.get('actividad')?.closed === false) return;
    this.cargarActividad(true);
  }

  private programarSondeo(): void {
    this.pausarSondeo();
    this.sondeo = setInterval(() => this.refrescarActividad(), SONDEO_ACTIVIDAD_MS);
  }

  private pausarSondeo(): void {
    if (this.sondeo !== null) clearInterval(this.sondeo);
    this.sondeo = null;
  }

  private visible(): boolean {
    return document.visibilityState !== 'hidden';
  }

  // ---------- tabs ----------

  irATab(tab: PanelTab | string | number | undefined): void {
    const destino = (['uso', 'sistemas', 'usuarios', 'accesos', 'cambios'] as PanelTab[]).find((t) => t === tab) ?? 'uso';
    this.tab.set(destino);
    this.cargarTab();
  }

  private cargarTab(): void {
    const tab = this.tab();
    const c = this.consulta();
    const clave = JSON.stringify(c);
    if (this.cargadoTab[tab] === clave) return;
    this.cargadoTab[tab] = clave;
    switch (tab) {
      case 'sistemas':
        this.cargar('ultimos', this.servicio.actividad(c, 'accesos', LIMITE_ACTIVIDAD), (r) => this.ultimosEventos.set(r));
        break;
      case 'usuarios':
        this.cargarUsuarios();
        break;
      case 'accesos':
        this.cargarAccesos();
        break;
      case 'cambios':
        this.cargarTiposAuditoria();
        this.cargarCambios();
        break;
    }
  }

  // ---------- Uso por día ----------

  elegirDia(fecha: string): void {
    this.diaSel.set(fecha);
    this.cargarDia();
  }

  private cargarDia(): void {
    const c = this.consulta();
    this.cargar('dia', this.servicio.dia(this.diaSel(), c.sistema, c.tipoUsuario), (r) => this.dia.set(r));
  }

  /** Events of the chosen day inside the queried hours (what the list will show). */
  eventosDelDia(): number {
    const d = this.dia();
    const c = this.consulta();
    return d ? d.horas.filter((h) => h.hora >= c.horaDesde && h.hora <= c.horaHasta).reduce((t, h) => t + h.eventos, 0) : 0;
  }

  verDia(): void {
    this.filtroAccesos = { ...this.filtroAccesos, dia: this.diaSel(), sisuId: null, usuario: '' };
    this.chipDia.set(this.diaSel());
    this.chipUsuario.set(null);
    this.abrirLista();
  }

  infoDia(): string {
    const m = this.mapa();
    const fecha = this.diaSel();
    const celda = m?.celdas.find((x) => x.fecha === fecha);
    if (!m || !celda) return '';
    const hoy = fecha === this.hoy ? ` hasta las ${this.horaCorte()}` : '';
    return `${cap(fCorta(fecha))}: ${txtIngresos(celda.ingresos).toLowerCase()}${hoy} · un ${DIA_L[diaSemana(fecha)]} típico: ${tipicoDe(m, celda.dia)}`;
  }

  tituloHoras(): string {
    return `Ingresos por hora · ${fLarga(this.diaSel())}`;
  }

  barrasHoras(): Array<{ alto: number; cero: boolean; fuera: boolean; titulo: string }> {
    const horas = this.dia()?.horas ?? [];
    const mx = Math.max(0, ...horas.map((h) => h.ingresos));
    const c = this.consulta();
    return Array.from({ length: 24 }, (_, h) => {
      const v = horas.find((x) => x.hora === h)?.ingresos ?? 0;
      return { alto: v ? Math.max(4, (v / mx) * 100) : 3, cero: !v, fuera: h < c.horaDesde || h > c.horaHasta, titulo: `${dos(h)}:00 · ${txtIngresos(v)}` };
    });
  }

  picoHoras(): string {
    const horas = this.dia()?.horas ?? [];
    let pico: { hora: number; ingresos: number } | null = null;
    for (const h of horas) if (h.ingresos > (pico?.ingresos ?? 0)) pico = h;
    const base = pico ? `Pico ${dos(pico.hora)}:00 · ${txtIngresos(pico.ingresos)}` : 'Sin ingresos';
    return base + (this.consulta().horaDesde !== 0 || this.consulta().horaHasta !== 23 ? ' · atenuadas: fuera del horario consultado' : '');
  }

  etiquetaHorasAria(): string {
    const p = this.picoHoras();
    return p.startsWith('Pico') ? `Ingresos por hora: ${p.toLowerCase()}` : 'Ingresos por hora: sin ingresos';
  }

  textoRangoMapa(): string {
    const cal = this.calendario();
    return cal ? `${fCorta(cal.retencion > cal.inicio ? cal.retencion : cal.inicio)} – ${fCorta(cal.fin)} · cambia con Sistema y Tipo de usuario, no con las fechas` : '';
  }

  maxMotivo(): number {
    return Math.max(1, ...(this.motivos()?.motivos ?? []).map((m) => m.cantidad));
  }

  franja(): string {
    const f = this.motivos()?.franjaPico;
    return f ? `${dos(f.hora)}:00 – ${dos(f.hora)}:59` : '—';
  }

  // ---------- Sistemas ----------

  elegirSistemaTabla(s: PanelSistema): void {
    if (s.idSistema === null) return;
    this.cambiarSistema(this.consulta().sistema === s.idSistema ? null : s.idSistema);
  }

  maxSistema(): number {
    return Math.max(1, ...(this.sistemas()?.sistemas ?? []).map((s) => s.ingresos));
  }

  chispa(s: PanelSistema): number[] {
    const mx = Math.max(1, ...s.ingresosPorHora);
    return s.ingresosPorHora.map((v) => (v ? Math.max(8, (v / mx) * 100) : 3));
  }

  // ---------- Usuarios ----------

  cambiarOrden(orden: OrdenUsuarios): void {
    this.orden.set(orden);
    this.cargarUsuarios();
  }

  private cargarUsuarios(): void {
    this.cargar('usuarios', this.servicio.usuarios(this.consulta(), this.orden(), LIMITE_USUARIOS), (r) => this.usuarios.set(r));
  }

  maxRanking(): number {
    const o = this.orden();
    return Math.max(1, ...(this.usuarios()?.ranking ?? []).map((u) => u[o]));
  }

  verUsuario(u: PanelUsuario | PanelCuentaFallida): void {
    const correo = u.correo ?? '';
    this.filtroAccesos = { ...this.filtroAccesos, dia: null, sisuId: u.sisuId ?? null, usuario: u.sisuId === null ? correo : '' };
    this.chipDia.set(null);
    this.chipUsuario.set(correo || `Usuario ${u.sisuId}`);
    this.abrirLista();
  }

  // ---------- Lista de accesos ----------

  private abrirLista(): void {
    this.primeroAccesos = 0;
    this.tab.set('accesos');
    this.cargadoTab['accesos'] = JSON.stringify(this.consulta());
    this.cargarAccesos();
  }

  quitarChip(chip: 'dia' | 'usuario'): void {
    if (chip === 'dia') {
      this.filtroAccesos = { ...this.filtroAccesos, dia: null };
      this.chipDia.set(null);
    } else {
      this.filtroAccesos = { ...this.filtroAccesos, sisuId: null, usuario: '' };
      this.chipUsuario.set(null);
    }
    this.recargarAccesos();
  }

  quitarFiltrosLista(): void {
    this.filtroAccesos = { ...SIN_FILTROS_ACCESOS };
    this.chipDia.set(null);
    this.chipUsuario.set(null);
    if (this.filtrosActivos()) {
      this.quitarFiltros();
    } else {
      this.recargarAccesos();
    }
  }

  filtrarAccesosTexto(): void {
    this.esperar('accesos', () => this.recargarAccesos());
  }

  recargarAccesos(): void {
    this.primeroAccesos = 0;
    this.cargarAccesos();
  }

  /** p-table lazy paging and column sort. */
  cambiarPaginaAccesos(event: { first?: number | null; rows?: number | null; sortField?: string | string[] | null; sortOrder?: number | null }): void {
    const campo = typeof event.sortField === 'string' ? event.sortField : '';
    const orden = (['fecha', 'sistema', 'usuario', 'resultado'] as const).find((c) => c === campo) ?? '';
    const direccion = orden ? (event.sortOrder === 1 ? 'asc' : 'desc') : '';
    if (orden !== this.filtroAccesos.orden || direccion !== this.filtroAccesos.direccion) {
      this.filtroAccesos = { ...this.filtroAccesos, orden, direccion };
    }
    this.primeroAccesos = event.first ?? 0;
    this.cargarAccesos();
  }

  private cargarAccesos(): void {
    this.cargandoAccesos.set(true);
    const pagina = Math.floor(this.primeroAccesos / this.tamanoPagina) + 1;
    this.cargar('accesos', this.servicio.accesos(this.consulta(), { ...this.filtroAccesos }, pagina, this.tamanoPagina), (r) => {
      this.accesos.set(r);
      this.cargandoAccesos.set(false);
    }, () => {
      this.accesos.set({ filas: [], total: 0, pagina: 1, tamanoPagina: this.tamanoPagina });
      this.primeroAccesos = 0;
      this.cargandoAccesos.set(false);
    });
  }

  exportarCsv(): void {
    if (this.exportando()) return;
    this.exportando.set(true);
    this.avisoLista.set('');
    const c = this.consulta();
    const desde = this.filtroAccesos.dia ?? c.desde;
    const hasta = this.filtroAccesos.dia ?? c.hasta;
    this.servicio.exportarAccesos(c, { ...this.filtroAccesos }).subscribe({
      next: ({ archivo, truncado }) => {
        this.exportando.set(false);
        descargarArchivo(archivo, `accesos_${desde}_${hasta}.csv`);
        if (truncado) {
          this.avisoLista.set('La exportación se limitó al máximo de registros permitido. Acote el filtro para exportar el resto.');
        }
      },
      error: (err: unknown) => {
        void mensajeDeErrorBlob(err).then((mensaje) => {
          this.exportando.set(false);
          this.avisoLista.set(mensaje ?? 'No se pudo generar el CSV.');
        });
      }
    });
  }

  chipDiaTexto(): string {
    const d = this.chipDia();
    return d ? `Día: ${fCorta(d)} (reemplaza las fechas)` : '';
  }

  nombreSistema(id: number | null): string {
    return id === null ? '—' : this.nombresSistema().get(id) ?? `Sistema ${id}`;
  }

  fechaCorta(fechaHora: string): string {
    return `${fCortaSinAnio(fechaHora)}, ${horaDe(fechaHora)}`;
  }

  rangoPagina(primero: number, total: number): string {
    return total ? `${primero + 1}–${Math.min(total, primero + this.tamanoPagina)} de ${fmt(total)}` : '';
  }

  // ---------- Cambios auditados ----------

  filtrarCambiosTexto(): void {
    this.esperar('cambios', () => this.recargarCambios());
  }

  recargarCambios(): void {
    this.primeroCambios = 0;
    this.cargarCambios();
  }

  cambiarPaginaCambios(event: { first?: number | null }): void {
    this.primeroCambios = event.first ?? 0;
    this.cargarCambios();
  }

  private cargarCambios(): void {
    this.cargandoCambios.set(true);
    const pagina = Math.floor(this.primeroCambios / this.tamanoPagina) + 1;
    this.cargar('cambios', this.servicio.cambios(this.consulta(), { ...this.filtroCambios }, pagina, this.tamanoPagina), (r) => {
      this.cambios.set(r);
      this.cargandoCambios.set(false);
    }, () => {
      this.cambios.set({ filas: [], total: 0, pagina: 1, tamanoPagina: this.tamanoPagina });
      this.primeroCambios = 0;
      this.cargandoCambios.set(false);
    });
  }

  private cargarTiposAuditoria(): void {
    if (this.tiposCargados) return;
    this.tiposCargados = true;
    this.auditoriaService.tipos().subscribe({
      next: (tipos) => this.tiposAuditoria.set([{ label: 'Todos', value: '' }, ...tipos.map((t) => ({ label: t.etiqueta, value: t.codigo }))]),
      error: () => (this.tiposCargados = false)
    });
  }

  ocultaValor(fila: AuditoriaFila): boolean {
    return esValorOculto(fila);
  }

  // ---------- cards and rows ----------

  variacionDe(total: number, anterior: number | null, pct: number | null, subirEsBueno: boolean | null): Variacion {
    return variacion(total, anterior, pct, subirEsBueno);
  }

  comparacion(anterior: number | null): string {
    const r = this.resumen();
    return r ? textoComparacion(anterior, r.periodo, r.anterior, r.generado) : '';
  }

  porcentajeHabilitados(): number {
    const u = this.resumen()?.usuariosActivos;
    return u && u.habilitados ? Math.min(100, (u.total / u.habilitados) * 100) : 0;
  }

  fmt(n: number | null | undefined): string {
    return fmt(n ?? 0);
  }

  hace(fecha: string): string {
    return hace(fecha, this.horaLocal(new Date(this.ahora() + this.desfase())));
  }

  tituloFecha(fecha: string): string {
    return `${fCorta(fecha)}, ${horaDe(fecha)}`;
  }

  eventoOculto(e: PanelEvento): boolean {
    return e.valorOculto || esValorOculto({ tipo: e.tipo, campo: e.campo });
  }

  etiquetaEventoLista(f: LogAccesoFila): string {
    return etiquetaEventoAcceso(f.evento);
  }

  nFallidos(n: number): string {
    return n === 1 ? '1 fallido' : `${fmt(n)} fallidos`;
  }

  txtIngresos(n: number): string {
    return txtIngresos(n).toLowerCase();
  }

  inicial(correo: string | null): string {
    return (correo ?? '?').charAt(0).toUpperCase();
  }

  // ---------- loading ----------

  private cargar<T>(clave: string, fuente: Observable<T>, ok: (r: T) => void, fallo?: () => void): void {
    this.subs.get(clave)?.unsubscribe();
    this.subs.set(clave, fuente.subscribe({
      next: ok,
      error: (err: { status?: number; error?: { message?: unknown } }) => {
        fallo?.();
        this.manejarError(err);
      }
    }));
  }

  private manejarError(err: { status?: number; error?: { message?: unknown } }): void {
    const mensaje = typeof err?.error?.message === 'string' && err.error.message ? err.error.message : '';
    if (err?.status === 403) {
      this.accesoDenegado.set(mensaje || 'Solo un superadministrador puede ver el panel.');
    } else if (err?.status === 400 && mensaje) {
      this.errorFiltro.set(mensaje);
    } else {
      this.errorCarga.set(true);
    }
  }

  private esperar(clave: string, accion: () => void): void {
    clearTimeout(this.esperas.get(clave));
    this.esperas.set(clave, setTimeout(accion, ESPERA_TEXTO_MS));
  }

  private ahoraLocal(): string {
    return this.horaLocal(new Date());
  }

  private horaLocal(d: Date): string {
    return `${aIso(d)}T${dos(d.getHours())}:${dos(d.getMinutes())}:${dos(d.getSeconds())}`;
  }
}
