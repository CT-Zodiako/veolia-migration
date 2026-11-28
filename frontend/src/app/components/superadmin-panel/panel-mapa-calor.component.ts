import {
  AfterViewInit,
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  ElementRef,
  EventEmitter,
  HostListener,
  Input,
  OnChanges,
  Output,
  SimpleChanges,
  inject
} from '@angular/core';
import { CeldaMapa, DIA, MapaCalor, fCorta, fLarga, rangoNivel, txtIngresos } from './superadmin-panel.util';

/**
 * Yearly usage heatmap of the superadmin panel (odd/tasks/superadmin-panel.md S3; artboard 03 "Ingresos por
 * día"): 53 week columns x 7 weekday rows (Monday first), month labels, tooltip, legend Menos…Más. A cell is a
 * button: click or arrow keys (left/right = week, up/down = day) choose a day; days before the 12-month
 * retention and after today are hidden and skipped. Colors come from the --hm-0..4 variables of the panel
 * (light and dark scales). When the year does not fit, the grid scrolls horizontally and keeps the selected
 * day (today by default) in view: on first render, on window resize and whenever the selection changes.
 */
@Component({
  selector: 'app-panel-mapa-calor',
  standalone: true,
  templateUrl: './panel-mapa-calor.component.html',
  styleUrls: ['./panel-mapa-calor.component.css'],
  changeDetection: ChangeDetectionStrategy.OnPush
})
export class PanelMapaCalorComponent implements AfterViewInit, OnChanges {
  private readonly host = inject(ElementRef<HTMLElement>);
  private readonly cdr = inject(ChangeDetectorRef);

  @Input({ required: true }) mapa!: MapaCalor;
  /** Selected day AAAA-MM-DD. */
  @Input() seleccion: string | null = null;
  /** HH:mm of the last load, for "hoy hasta las …". */
  @Input() horaCorte = '';
  @Input() ayudaId = '';
  @Output() elegir = new EventEmitter<string>();

  readonly dias = DIA;
  readonly niveles = [0, 1, 2, 3, 4];

  /** Cell under the pointer or keyboard focus: the tooltip shows only for it. */
  hover: CeldaMapa | null = null;
  tipLeft = 0;
  tipTop = 0;
  tipFlecha = 0;

  /** Weekday label to highlight: the hovered cell, else the selected day. */
  ngAfterViewInit(): void {
    this.mostrarSeleccion();
  }

  ngOnChanges(cambios: SimpleChanges): void {
    // The first change is handled after the view exists (ngAfterViewInit).
    if ((cambios['seleccion'] && !cambios['seleccion'].firstChange) || (cambios['mapa'] && !cambios['mapa'].firstChange)) {
      this.mostrarSeleccion();
    }
  }

  @HostListener('window:resize')
  alRedimensionar(): void {
    this.mostrarSeleccion();
  }

  /** Centers the selected cell in the scrollable wrapper (artboard 03); no-op when the whole year fits. */
  mostrarSeleccion(): void {
    const wrap = this.host.nativeElement.querySelector('.hm-wrap') as HTMLElement | null;
    const celda = this.seleccion ? this.boton(this.seleccion) : null;
    if (!wrap || !celda || wrap.scrollWidth <= wrap.clientWidth) return;
    const maximo = wrap.scrollWidth - wrap.clientWidth;
    wrap.scrollLeft = Math.min(maximo, Math.max(0, celda.offsetLeft - wrap.clientWidth / 2));
  }

  get activa(): CeldaMapa | null {
    return this.hover ?? this.mapa.celdas.find((c) => c.fecha === this.seleccion) ?? null;
  }

  oculta(c: CeldaMapa): boolean {
    return c.fuera || c.futuro;
  }

  etiqueta(c: CeldaMapa): string {
    return `${txtIngresos(c.ingresos)}, ${fLarga(c.fecha)}${c.hoy && this.horaCorte ? `, hoy hasta las ${this.horaCorte}` : ''}`;
  }

  tooltip(c: CeldaMapa): string {
    return `${txtIngresos(c.ingresos)} · ${fCorta(c.fecha)}${c.hoy && this.horaCorte ? ` (hasta ${this.horaCorte})` : ''}`;
  }

  tituloNivel(nivel: number): string {
    return `${rangoNivel(nivel, this.mapa.maximo)} ingresos por día`;
  }

  click(c: CeldaMapa): void {
    if (!this.oculta(c)) {
      this.elegir.emit(c.fecha);
    }
  }

  tecla(event: KeyboardEvent, c: CeldaMapa): void {
    const paso = ({ ArrowLeft: -7, ArrowRight: 7, ArrowUp: -1, ArrowDown: 1 } as Record<string, number>)[event.key];
    if (paso === undefined) return;
    event.preventDefault();
    const destino = this.mapa.celdas[c.indice + paso];
    if (!destino || this.oculta(destino)) return;
    this.elegir.emit(destino.fecha);
    const boton = this.boton(destino.fecha);
    boton?.focus({ preventScroll: true });
    if (boton) this.mostrar(destino, boton);
  }

  entrar(c: CeldaMapa, event: Event): void {
    if (!this.oculta(c)) this.mostrar(c, event.target as HTMLElement);
  }

  salir(): void {
    if (!this.host.nativeElement.contains(document.activeElement)) this.hover = null;
  }

  // The tooltip text renders first, then it is measured and placed on the next frame.
  private mostrar(c: CeldaMapa, boton: HTMLElement): void {
    this.hover = c;
    requestAnimationFrame(() => {
      if (this.hover !== c) return;
      this.posicionar(boton);
      this.cdr.markForCheck();
    });
  }

  // Tooltip above the cell, kept inside the scrollable wrapper; the arrow points at the cell center.
  private posicionar(boton: HTMLElement): void {
    const wrap = this.host.nativeElement.querySelector('.hm-wrap') as HTMLElement | null;
    const tip = this.host.nativeElement.querySelector('.hm-tip') as HTMLElement | null;
    if (!wrap) return;
    const rw = wrap.getBoundingClientRect();
    const rc = boton.getBoundingClientRect();
    const ancho = tip?.offsetWidth ?? 0;
    const alto = tip?.offsetHeight ?? 0;
    const cx = rc.left - rw.left + wrap.scrollLeft + rc.width / 2;
    this.tipLeft = Math.max(0, Math.min(cx - ancho / 2, wrap.scrollWidth - ancho));
    this.tipTop = rc.top - rw.top - alto - 8;
    this.tipFlecha = cx - this.tipLeft;
  }

  private boton(fecha: string): HTMLButtonElement | null {
    return this.host.nativeElement.querySelector(`.hm-cell[data-fecha="${fecha}"]`);
  }
}
