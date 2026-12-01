import { Component, OnInit, ChangeDetectorRef } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ConfirmationService } from 'primeng/api';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { ApsService, ApsConfigItem, ApsMutationPayload } from '../../services/aps.service';
import { ApsFormComponent } from './aps-form.component';

@Component({
  selector: 'app-aps-config',
  standalone: true,
  imports: [CommonModule, ...CommonPrimeNgModules, ApsFormComponent],
  templateUrl: './aps-config.component.html',
  styleUrls: ['./aps-config.component.css']
})
export class ApsConfigComponent implements OnInit {
  apsItems: ApsConfigItem[] = [];
  loading = false;
  error = '';
  showForm = false;
  selectedAps: ApsConfigItem | null = null;
  nombreFilter = '';
  readonly pageSize = 15;
  readonly rowsPerPageOptions = [15, 30, 50, 100];

  get filteredApsItems(): ApsConfigItem[] {
    const term = this.nombreFilter.trim().toLowerCase();
    if (!term) return this.apsItems;
    return this.apsItems.filter(item => (item.APSA_NOMAPS ?? '').toLowerCase().includes(term));
  }

  get kpiTotal(): number {
    return this.filteredApsItems.length;
  }

  get kpiActivos(): number {
    return this.filteredApsItems.filter(item => item.APSA_ESTADO === 1).length;
  }

  get kpiInactivos(): number {
    return this.filteredApsItems.filter(item => item.APSA_ESTADO !== 1).length;
  }

  get kpiConIat(): number {
    return this.filteredApsItems.filter(item => item.APSA_VIAT === 1).length;
  }

  constructor(
    private readonly apsService: ApsService,
    private readonly confirmationService: ConfirmationService,
    private readonly cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.loadData();
  }

  loadData(): void {
    this.loading = true;
    this.error = '';

    this.apsService.consultaGeneral().subscribe({
      next: data => {
        this.apsItems = data || [];
        this.loading = false;
        this.cdr.detectChanges();
      },
      error: err => {
        this.error = err?.error?.data || 'Error al cargar APS';
        this.loading = false;
        this.cdr.detectChanges();
      }
    });
  }

  openCreate(): void {
    this.selectedAps = null;
    this.showForm = true;
  }

  openEdit(item: ApsConfigItem): void {
    this.loading = true;
    this.apsService.consultaAps(item.APSA_ID).subscribe({
      next: rows => {
        this.selectedAps = rows?.[0] ?? item;
        this.showForm = true;
        this.loading = false;
        this.cdr.detectChanges();
      },
      error: err => {
        this.error = err?.error?.data || 'Error al cargar APS para edición';
        this.loading = false;
        this.cdr.detectChanges();
      }
    });
  }

  eliminar(item: ApsConfigItem): void {
    this.confirmationService.confirm({
      header: 'Eliminar APS',
      message: `¿Seguro que querés eliminar lógicamente la APS "${item.APSA_NOMAPS}"?`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Eliminar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.confirmarEliminar(item)
    });
  }

  private confirmarEliminar(item: ApsConfigItem): void {
    this.loading = true;
    // Runs from the confirmation dialog's `accept`, not a listener of this view: the app is zoneless (main.ts), so announce
    // the change or this view stays stale and throws NG0100 (odd/tasks/roles-prevalecen.md L11).
    this.cdr.markForCheck();
    this.apsService.eliminar(item.APSA_ID).subscribe({
      next: () => {
        this.loadData();
      },
      error: err => {
        this.error = err?.error?.data || 'Error al eliminar APS';
        this.loading = false;
        this.cdr.detectChanges();
      }
    });
  }

  toggleEstado(item: ApsConfigItem): void {
    const nuevoEstado = item.APSA_ESTADO === 1 ? 0 : 1;
    this.apsService.cambiarEstado(item, nuevoEstado).subscribe({
      next: () => {
        item.APSA_ESTADO = nuevoEstado;
        this.cdr.detectChanges();
      },
      error: err => {
        this.error = err?.error?.data || 'Error al cambiar estado';
        this.cdr.detectChanges();
      }
    });
  }

  closeForm(): void {
    this.showForm = false;
    this.selectedAps = null;
  }

  save(payload: ApsMutationPayload): void {
    this.loading = true;

    const request$ = this.selectedAps?.APSA_ID
      ? this.apsService.editar(this.selectedAps.APSA_ID, payload)
      : this.apsService.crear(payload);

    request$.subscribe({
      next: () => {
        this.closeForm();
        this.loadData();
        this.cdr.detectChanges();
      },
      error: err => {
        this.error = err?.error?.data || 'Error al guardar APS';
        this.loading = false;
        this.cdr.detectChanges();
      }
    });
  }
}
