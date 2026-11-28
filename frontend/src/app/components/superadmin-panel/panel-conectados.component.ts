import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  ElementRef,
  OnDestroy,
  OnInit,
  computed,
  inject,
  signal,
  viewChild
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Subscription } from 'rxjs';
import { ButtonModule } from 'primeng/button';
import { InputTextModule } from 'primeng/inputtext';
import { SelectModule } from 'primeng/select';
import { ConectadoUsuario, PanelConectados, SuperadminPanelService } from '../../services/superadmin-panel.service';
import { AuthState } from '../../state/auth.state';
import {
  FiltroEstado,
  desdeTexto,
  detalleEstados,
  fechaHoraExacta,
  filtrarConectados,
  haceTexto,
  horaLocal,
  iniciales,
  masRecientes,
  porSistemaDe
} from './panel-conectados.util';

/** odd/tasks/conectados.md S7: the card and the list refresh every 30 s while the page is visible. */
const SONDEO_MS = 30_000;
const RELOJ_MS = 1_000;
const AVATARES = 5;

/**
 * "Conectados ahora" of the superadmin Panel (odd/tasks/conectados.md T4, S2/S4/S7; artboard
 * design/conectados/03-tarjeta-panel-lateral.html): a 2-column card in the KPI row (total, activos/inactivos split,
 * bars per system, the 5 most recent avatars, "En vivo") and a non-modal 480 px side panel with the full list
 * (search, estado and system filters). Live presence kept in the API memory: it never depends on the panel query.
 *
 * Polls GET api/v1/auth/panel/conectados every 30 s only while the page is visible (paused when hidden, refreshed
 * as soon as it is visible again, stopped on destroy). Errors never toast (see SuperadminPanelService.conectados):
 * the card shows "Sin conexión" and keeps the last good reading dimmed. Relative times use the server clock
 * (`generadoEn`) plus the time elapsed since the reading, so a skewed client clock does not distort them.
 */
@Component({
  selector: 'app-panel-conectados',
  standalone: true,
  imports: [NgTemplateOutlet, FormsModule, ButtonModule, InputTextModule, SelectModule],
  templateUrl: './panel-conectados.component.html',
  styleUrls: ['./panel-conectados.component.css'],
  changeDetection: ChangeDetectionStrategy.OnPush
})
export class PanelConectadosComponent implements OnInit, OnDestroy {
  private readonly servicio = inject(SuperadminPanelService);
  private readonly authState = inject(AuthState);
  private readonly cdr = inject(ChangeDetectorRef);

  private readonly botonVer = viewChild<ElementRef<HTMLButtonElement>>('botonVer');
  private readonly tituloPanel = viewChild<ElementRef<HTMLElement>>('tituloPanel');
  private readonly campoBusqueda = viewChild<ElementRef<HTMLInputElement>>('campoBusqueda');

  readonly estados: ReadonlyArray<{ clave: FiltroEstado; etiqueta: string }> = [
    { clave: '', etiqueta: 'Todos' },
    { clave: 'ACTIVO', etiqueta: 'Activos' },
    { clave: 'INACTIVO', etiqueta: 'Inactivos' }
  ];

  readonly datos = signal<PanelConectados | null>(null);
  readonly cargando = signal(true);
  readonly error = signal(false);
  readonly abierto = signal(false);
  readonly busqueda = signal('');
  readonly estadoFiltro = signal<FiltroEstado>('');
  readonly sistemaFiltro = signal('');
  /** Polite live-region text: changes of the totals and the loss of connection. */
  readonly anuncio = signal('');
  /** Client clock, ticking every second while the page is visible ("Actualizado hace N s"). */
  readonly ahora = signal(Date.now());
  /** Client time of the last good reading. */
  private readonly ultimaLectura = signal<number | null>(null);
  /** Server clock minus client clock at the last good reading. */
  private readonly desfase = signal(0);

  readonly sistemas = computed(() => porSistemaDe(this.datos()?.usuarios ?? []));
  private readonly colores = computed(() => new Map(this.sistemas().map((s) => [s.sistema, s.color])));
  readonly recientes = computed(() => masRecientes(this.datos()?.usuarios ?? [], AVATARES));
  readonly restoAvatares = computed(() => Math.max(0, (this.datos()?.total ?? 0) - this.recientes().length));
  readonly textoAvatares = computed(() => `Con actividad más reciente: ${this.recientes().map((u) => this.nombreDe(u)).join(', ')}`);
  readonly pctActivos = computed(() => {
    const d = this.datos();
    return d && d.total ? Math.round((d.activos / d.total) * 100) : 0;
  });
  readonly textoVer = computed(() => {
    const total = this.datos()?.total ?? 0;
    return total > 1 ? `Ver los ${total}` : total === 1 ? 'Ver quién' : 'Ver la lista';
  });

  /** Search and system applied; the estado buttons count over this list. */
  private readonly porBusqueda = computed(() => filtrarConectados(this.datos()?.usuarios ?? [], this.busqueda(), this.sistemaFiltro()));
  readonly conteos = computed(() => {
    const lista = this.porBusqueda();
    const activos = lista.filter((u) => u.estado === 'ACTIVO').length;
    return { '': lista.length, ACTIVO: activos, INACTIVO: lista.length - activos } as Record<FiltroEstado, number>;
  });
  private readonly filtrados = computed(() => {
    const estado = this.estadoFiltro();
    return estado ? this.porBusqueda().filter((u) => u.estado === estado) : this.porBusqueda();
  });
  readonly listaActivos = computed(() => this.filtrados().filter((u) => u.estado === 'ACTIVO'));
  readonly listaInactivos = computed(() => this.filtrados().filter((u) => u.estado !== 'ACTIVO'));
  readonly opcionesSistema = computed(() => [
    { label: 'Todos los sistemas', value: '' },
    ...this.sistemas().map((s) => ({ label: `${s.sistema} (${s.cantidad})`, value: s.sistema }))
  ]);
  readonly sinCoincidencias = computed(() => {
    const partes: string[] = [];
    const q = this.busqueda().trim();
    if (q) partes.push(`«${q}»`);
    if (this.sistemaFiltro()) partes.push(`en ${this.sistemaFiltro()}`);
    if (this.estadoFiltro()) partes.push(this.estadoFiltro() === 'ACTIVO' ? 'activos' : 'inactivos');
    return `Nadie coincide${partes.length ? ` con ${partes.join(' · ')}` : ''}`;
  });

  readonly textoActualizado = computed(() => {
    const ultima = this.ultimaLectura();
    if (this.error()) {
      return ultima === null
        ? 'Todavía sin datos · reintentamos cada 30 s'
        : `Última lectura correcta ${haceTexto(this.ahora() - ultima)} (${horaLocal(new Date(ultima).toISOString())}) · reintentamos cada 30 s`;
    }
    return ultima === null ? 'Consultando quién está conectado…' : `Actualizado ${haceTexto(this.ahora() - ultima)}`;
  });
  readonly horaUltimaLectura = computed(() => {
    const ultima = this.ultimaLectura();
    return ultima === null ? '' : horaLocal(new Date(ultima).toISOString());
  });

  /** SISU_ID of the session, for the "Vos" mark (AuthState, or the stored session before it is hydrated). */
  private readonly sisuIdPropio = computed(() => this.authState.user()?.SISU_ID ?? this.sisuIdGuardado());

  private sondeo: ReturnType<typeof setInterval> | null = null;
  private reloj: ReturnType<typeof setInterval> | null = null;
  private pedido: Subscription | null = null;

  private readonly alCambiarVisibilidad = (): void => {
    if (this.visible()) {
      this.reanudar();
    } else {
      this.pausar();
    }
  };

  ngOnInit(): void {
    document.addEventListener('visibilitychange', this.alCambiarVisibilidad);
    if (this.visible()) {
      this.reanudar();
    }
  }

  ngOnDestroy(): void {
    document.removeEventListener('visibilitychange', this.alCambiarVisibilidad);
    this.pausar();
    this.pedido?.unsubscribe();
    this.pedido = null;
  }

  /** "Reintentar" / "Actualizar ahora": reads now and the next automatic reading comes 30 s later. */
  reintentar(): void {
    this.consultar();
    if (this.visible()) {
      this.programar();
    }
  }

  // ---------- side panel ----------

  alternar(): void {
    if (this.abierto()) {
      this.cerrar();
    } else {
      this.abrir();
    }
  }

  abrir(): void {
    this.abierto.set(true);
    this.cdr.detectChanges();
    this.tituloPanel()?.nativeElement.focus();
  }

  /** Esc or the close button: the focus goes back to the card button that opened it. */
  cerrar(): void {
    this.abierto.set(false);
    this.cdr.detectChanges();
    this.botonVer()?.nativeElement.focus();
  }

  buscar(texto: string): void {
    this.busqueda.set(texto);
  }

  filtrarEstado(estado: FiltroEstado): void {
    this.estadoFiltro.set(estado);
  }

  filtrarSistema(sistema: string | null): void {
    this.sistemaFiltro.set(sistema ?? '');
  }

  limpiarFiltros(): void {
    this.busqueda.set('');
    this.estadoFiltro.set('');
    this.sistemaFiltro.set('');
    this.cdr.detectChanges();
    this.campoBusqueda()?.nativeElement.focus();
  }

  // ---------- rows ----------

  nombreDe(u: ConectadoUsuario): string {
    return (u.nombre ?? '').trim() || u.correo;
  }

  iniciales(u: ConectadoUsuario): string {
    return iniciales(u);
  }

  esPropio(u: ConectadoUsuario): boolean {
    return this.sisuIdPropio() !== null && u.sisuId === this.sisuIdPropio();
  }

  colorDe(sistema: string): number {
    return this.colores().get(sistema) ?? 0;
  }

  detalle(activos: number, inactivos: number): string {
    return detalleEstados(activos, inactivos);
  }

  hace(iso: string): string {
    return haceTexto(this.ahora() + this.desfase() - Date.parse(iso));
  }

  exacta(iso: string): string {
    return fechaHoraExacta(iso);
  }

  desde(iso: string): string {
    return desdeTexto(iso, this.ahora() + this.desfase());
  }

  // ---------- polling ----------

  private reanudar(): void {
    this.ahora.set(Date.now());
    this.consultar();
    this.programar();
  }

  private programar(): void {
    this.pausar();
    this.sondeo = setInterval(() => this.consultar(), SONDEO_MS);
    this.reloj = setInterval(() => this.ahora.set(Date.now()), RELOJ_MS);
  }

  private pausar(): void {
    if (this.sondeo !== null) clearInterval(this.sondeo);
    if (this.reloj !== null) clearInterval(this.reloj);
    this.sondeo = null;
    this.reloj = null;
  }

  private consultar(): void {
    this.pedido?.unsubscribe();
    this.pedido = this.servicio.conectados().subscribe({
      next: (r) => this.recibir(r),
      error: () => {
        if (!this.error()) {
          this.anuncio.set('No se pudo actualizar Conectados ahora. Reintentamos cada 30 segundos.');
        }
        this.error.set(true);
        this.cargando.set(false);
      }
    });
  }

  private recibir(r: PanelConectados): void {
    const t = Date.now();
    const previo = this.datos();
    const servidor = Date.parse(r.generadoEn);
    this.desfase.set(Number.isFinite(servidor) ? servidor - t : 0);
    this.ultimaLectura.set(t);
    this.ahora.set(t);
    this.datos.set(r);
    this.error.set(false);
    this.cargando.set(false);
    if (previo && (previo.total !== r.total || previo.activos !== r.activos)) {
      this.anuncio.set(`Conectados ahora: ${r.total}, ${r.activos} ${r.activos === 1 ? 'activo' : 'activos'}.`);
    }
  }

  private visible(): boolean {
    return document.visibilityState !== 'hidden';
  }

  private sisuIdGuardado(): number | null {
    try {
      const guardado = localStorage.getItem('usuario');
      const id = guardado ? (JSON.parse(guardado) as { SISU_ID?: unknown } | null)?.SISU_ID : null;
      return typeof id === 'number' ? id : null;
    } catch {
      return null;
    }
  }
}
