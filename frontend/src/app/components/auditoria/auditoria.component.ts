import { ChangeDetectorRef, Component, OnDestroy, OnInit } from '@angular/core';
import { Subscription } from 'rxjs';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { PaginatorModule } from 'primeng/paginator';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { AuditoriaFila, AuditoriaFiltro, AuditoriaResumen, AuditoriaService } from '../../services/auditoria.service';
import { AuthService } from '../../services/auth.service';
import { descargarArchivo, mensajeDeErrorBlob } from '../../services/descarga-archivo';
import { fmt } from '../superadmin-panel/superadmin-panel.util';
import { BitacoraDiaComponent, BitacoraEventoComponent } from '../shared/bitacora/bitacora.component';
import { agruparPorDia, ahoraLocal } from '../shared/bitacora/bitacora.util';
import { CambioBitacora, cambioBitacora } from '../shared/bitacora/bitacora-frases';

const SIN_FILTROS: AuditoriaFiltro = { desde: '', hasta: '', usuario: '', tipo: '' };

interface DiaAuditoria {
  titulo: string;
  resumen: string;
  destacado: string;
  cambios: CambioBitacora<AuditoriaFila>[];
}

/**
 * F5 Auditoría (docs/requerimientos-seguridad-accesos.md §7 RF-F5-8, RF-F5-10, RF-F5-11, §8 RF-F6-8;
 * odd/tasks/seguridad.md S4). Superadmin only (route guard + server 403). Read-only: the audit is
 * insert-only, so there is no edit or delete action. Same structure as the access logs screen: server
 * paging and server export, so both cover every matching row and not only the page on screen. The page is
 * shown as a day-grouped log of sentences with the difference visible (odd/tasks/control-bitacora.md T2, S2, S3),
 * built by ../shared/bitacora/bitacora-frases.
 */
@Component({
  selector: 'app-auditoria',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules, PaginatorModule, BitacoraDiaComponent, BitacoraEventoComponent],
  templateUrl: './auditoria.component.html',
  styleUrls: ['../shared/superadmin-pantalla.css', '../shared/bitacora/bitacora-pantalla.css', '../shared/bitacora/bitacora-filas.css', './auditoria.component.css']
})
export class AuditoriaComponent implements OnInit, OnDestroy {
  readonly tamanoPagina = 10;
  tipos: { label: string; value: string }[] = [{ label: 'Todos', value: '' }];

  /** Filters being edited on screen. */
  filtro: AuditoriaFiltro = { ...SIN_FILTROS };
  /** Filters of the last search: paging and export use these, not unsearched edits. */
  private aplicado: AuditoriaFiltro = { ...SIN_FILTROS };

  filas: AuditoriaFila[] = [];
  total = 0;
  primero = 0;
  cargando = false;
  exportando = false;
  accesoDenegado = false;
  error = '';
  aviso = '';
  /** Message of the failed list load, shown inside the log with "Reintentar"; '' when the list loaded. */
  errorCarga = '';
  /** The current page grouped by day. */
  dias: DiaAuditoria[] = [];
  /** System names by id (allSistemas, loaded once per screen); empty until it answers or if it fails. */
  private sistemas: ReadonlyMap<number, string> = new Map();

  /** KPI cards: summary of every row the last searched filters match (not just the page). */
  resumen: AuditoriaResumen | null = null;
  cargandoResumen = false;
  errorResumen = '';

  private consulta?: Subscription;
  private consultaResumen?: Subscription;

  constructor(
    private auditoriaService: AuditoriaService,
    private authService: AuthService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.auditoriaService.tipos().subscribe({
      next: (tipos) => {
        this.tipos = [{ label: 'Todos', value: '' }, ...tipos.map((t) => ({ label: t.etiqueta, value: t.codigo }))];
        this.cdr.markForCheck();
      },
      // Without the list the screen still works: the type filter only offers "Todos".
      error: () => undefined
    });
    this.authService.getAllSistemas().subscribe({
      next: (sistemas) => {
        this.sistemas = new Map(sistemas.map((s) => [s.SIST_ID, s.SIST_NOMBRE]));
        this.agrupar();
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

  /** Paginator page change (onPageChange). */
  cambiarPagina(event: { first?: number | null; rows?: number | null }): void {
    this.error = '';
    const filas = event.rows || this.tamanoPagina;
    this.primero = event.first ?? 0;
    this.cargar(Math.floor(this.primero / filas) + 1);
  }

  /** Reloads the failed page with the last searched filters. */
  reintentar(): void {
    this.error = '';
    this.cargar(Math.floor(this.primero / this.tamanoPagina) + 1);
  }

  exportar(): void {
    if (this.exportando) {
      return;
    }

    this.exportando = true;
    this.error = '';
    this.aviso = '';
    this.auditoriaService.exportar(this.aplicado).subscribe({
      next: ({ archivo, truncado }) => {
        this.exportando = false;
        descargarArchivo(archivo, 'auditoria.csv');
        if (truncado) {
          this.aviso = 'La exportación se limitó al máximo de registros permitido. Acote el filtro para exportar el resto.';
        }
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        void mensajeDeErrorBlob(err).then((mensaje) => {
          this.exportando = false;
          this.mostrarError({ status: err?.status, error: { message: mensaje } }, 'No se pudo exportar la auditoría');
        });
      }
    });
  }

  fmt(n: number | null | undefined): string {
    return fmt(n ?? 0);
  }

  /** Most frequent change type(s): every type tied at the top count, with its share of the total. */
  get masFrecuentes(): { cantidad: number; etiquetas: string; porcentaje: number } | null {
    const tipos = this.resumen?.tipos ?? [];
    if (!this.resumen?.total || !tipos.length) {
      return null;
    }

    const cantidad = tipos[0].cantidad;
    return {
      cantidad,
      etiquetas: tipos.filter((t) => t.cantidad === cantidad).map((t) => t.etiqueta).join(', '),
      porcentaje: Math.round((cantidad * 100) / this.resumen.total)
    };
  }

  /** Applied filters as chips ("Desde 01/11/2026", "Realizado por: ana", "Tipo: Rol creado"). */
  get chips(): { clave: keyof AuditoriaFiltro; nombre: string; texto: string }[] {
    const a = this.aplicado;
    const chips: { clave: keyof AuditoriaFiltro; nombre: string; texto: string }[] = [];
    if (a.desde) chips.push({ clave: 'desde', nombre: 'Desde', texto: `Desde ${fechaCorta(a.desde)}` });
    if (a.hasta) chips.push({ clave: 'hasta', nombre: 'Hasta', texto: `Hasta ${fechaCorta(a.hasta)}` });
    if (a.usuario.trim()) chips.push({ clave: 'usuario', nombre: 'Realizado por', texto: `Realizado por: ${a.usuario.trim()}` });
    if (a.tipo) {
      const etiqueta = this.tipos.find((t) => t.value === a.tipo)?.label ?? a.tipo;
      chips.push({ clave: 'tipo', nombre: 'Tipo', texto: `Tipo: ${etiqueta}` });
    }
    return chips;
  }

  /** Removes one applied filter and searches again with the rest (unsearched edits are dropped). */
  quitarFiltro(clave: keyof AuditoriaFiltro): void {
    this.filtro = { ...this.aplicado, [clave]: '' };
    this.buscar();
  }

  /** "1–10 de 642 · más recientes primero" / "0 resultados". */
  get conteo(): string {
    return this.total
      ? `${this.primero + 1}–${Math.min(this.total, this.primero + this.tamanoPagina)} de ${fmt(this.total)} · más recientes primero`
      : '0 resultados';
  }

  private cargar(pagina: number): void {
    this.consulta?.unsubscribe();
    this.cargando = true;
    this.errorCarga = '';
    this.consulta = this.auditoriaService.consultar(this.aplicado, pagina, this.tamanoPagina).subscribe({
      next: (resultado) => {
        this.cargando = false;
        this.filas = resultado.filas ?? [];
        this.total = resultado.total ?? 0;
        this.agrupar();
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.cargando = false;
        this.filas = [];
        this.total = 0;
        this.primero = 0;
        this.agrupar();
        this.mostrarError(err, 'No se pudo cargar la auditoría');
        this.errorCarga = this.error;
      }
    });
  }

  private cargarResumen(): void {
    this.consultaResumen?.unsubscribe();
    this.cargandoResumen = true;
    this.errorResumen = '';
    this.consultaResumen = this.auditoriaService.resumen(this.aplicado).subscribe({
      next: (resumen) => {
        this.cargandoResumen = false;
        this.resumen = resumen;
        this.cdr.markForCheck();
      },
      // The list keeps working; a 403 is already shown by the list query.
      error: () => {
        this.cargandoResumen = false;
        this.resumen = null;
        this.errorResumen = 'No se pudieron calcular los indicadores del filtro';
        this.cdr.markForCheck();
      }
    });
  }

  private agrupar(): void {
    const ahora = ahoraLocal();
    this.dias = agruparPorDia(this.filas, ahora.slice(0, 10)).map((dia) => {
      const cambios = dia.filas.map((fila) => cambioBitacora(fila, ahora, this.sistemas));
      const seguridad = cambios.filter((c) => c.seguridad).length;
      return {
        titulo: dia.titulo,
        resumen: `${cambios.length} ${cambios.length === 1 ? 'cambio' : 'cambios'} en esta página`,
        destacado: seguridad ? `${seguridad} de seguridad` : '',
        cambios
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
