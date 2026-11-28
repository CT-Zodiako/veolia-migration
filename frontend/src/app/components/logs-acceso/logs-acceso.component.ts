import { ChangeDetectorRef, Component, OnDestroy, OnInit } from '@angular/core';
import { Subscription } from 'rxjs';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { LogAccesoFila, LogsAccesoFiltro, LogsAccesoService } from '../../services/logs-acceso.service';
import { descargarArchivo, mensajeDeErrorBlob } from '../../services/descarga-archivo';
import { etiquetaEventoAcceso } from '../superadmin-panel/superadmin-panel.util';

const SIN_FILTROS: LogsAccesoFiltro = { desde: '', hasta: '', usuario: '', resultado: '' };

/**
 * F4 Logs de acceso (docs/requerimientos-seguridad-accesos.md §6 RF-F4-7..9, §8 RF-F6-8;
 * odd/tasks/seguridad.md S1, S3). Superadmin only (route guard + server 403). Read-only: the log is
 * insert-only. Paging and export run on the server so they cover every matching row, not only the
 * page on screen; that is why this screen uses a lazy p-table and the server export instead of
 * app-tabla-avanzada (which pages and exports only the rows it already holds).
 */
@Component({
  selector: 'app-logs-acceso',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules],
  templateUrl: './logs-acceso.component.html',
  styleUrls: ['../shared/superadmin-pantalla.css', './logs-acceso.component.css']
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

  /** Load in flight: a new load cancels it, so only the latest response is applied (T3b, L12). */
  private consulta?: Subscription;

  constructor(
    private logsAccesoService: LogsAccesoService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.buscar();
  }

  ngOnDestroy(): void {
    this.consulta?.unsubscribe();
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

  fechaHora(fila: LogAccesoFila): string {
    return (fila.fecha ?? '').replace('T', ' ');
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
    this.consulta = this.logsAccesoService.consultar(this.aplicado, pagina, this.tamanoPagina).subscribe({
      next: (resultado) => {
        this.cargando = false;
        this.filas = resultado.filas ?? [];
        this.total = resultado.total ?? 0;
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        // Table and paginator agree after a failure: no rows, first page.
        this.cargando = false;
        this.filas = [];
        this.total = 0;
        this.primero = 0;
        this.mostrarError(err, 'No se pudieron cargar los logs de acceso');
      }
    });
  }

  private mostrarError(err: any, porDefecto: string): void {
    this.accesoDenegado = err?.status === 403;
    this.error = (typeof err?.error?.message === 'string' && err.error.message) || porDefecto;
    this.cdr.markForCheck();
  }
}
