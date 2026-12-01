import { ChangeDetectorRef, Component, OnDestroy, OnInit } from '@angular/core';
import { Subscription } from 'rxjs';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { AuditoriaFila, AuditoriaFiltro, AuditoriaResumen, AuditoriaService } from '../../services/auditoria.service';
import { descargarArchivo, mensajeDeErrorBlob } from '../../services/descarga-archivo';
import { fmt } from '../superadmin-panel/superadmin-panel.util';

const SIN_FILTROS: AuditoriaFiltro = { desde: '', hasta: '', usuario: '', tipo: '' };

/**
 * F5 Auditoría (docs/requerimientos-seguridad-accesos.md §7 RF-F5-8, RF-F5-10, RF-F5-11, §8 RF-F6-8;
 * odd/tasks/seguridad.md S4). Superadmin only (route guard + server 403). Read-only: the audit is
 * insert-only, so there is no edit or delete action. Same structure as the access logs screen: server
 * paging and server export, so both cover every matching row and not only the page on screen.
 */
@Component({
  selector: 'app-auditoria',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules],
  templateUrl: './auditoria.component.html',
  styleUrls: ['../shared/superadmin-pantalla.css', './auditoria.component.css']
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

  /** KPI cards: summary of every row the last searched filters match (not just the page). */
  resumen: AuditoriaResumen | null = null;
  cargandoResumen = false;
  errorResumen = '';

  private consulta?: Subscription;
  private consultaResumen?: Subscription;

  constructor(
    private auditoriaService: AuditoriaService,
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

  fechaHora(fila: AuditoriaFila): string {
    return (fila.fecha ?? '').replace('T', ' ');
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

  private cargar(pagina: number): void {
    this.consulta?.unsubscribe();
    this.cargando = true;
    this.consulta = this.auditoriaService.consultar(this.aplicado, pagina, this.tamanoPagina).subscribe({
      next: (resultado) => {
        this.cargando = false;
        this.filas = resultado.filas ?? [];
        this.total = resultado.total ?? 0;
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.cargando = false;
        this.filas = [];
        this.total = 0;
        this.primero = 0;
        this.mostrarError(err, 'No se pudo cargar la auditoría');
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

  private mostrarError(err: any, porDefecto: string): void {
    this.accesoDenegado = err?.status === 403;
    this.error = (typeof err?.error?.message === 'string' && err.error.message) || porDefecto;
    this.cdr.markForCheck();
  }
}
