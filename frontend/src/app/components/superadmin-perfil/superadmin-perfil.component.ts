import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ConfirmationService } from 'primeng/api';
import { Observable } from 'rxjs';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { SuperAdminPerfilService, UsuarioPerfil } from '../../services/superadmin-perfil.service';

/**
 * F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6;
 * odd/tasks/seguridad.md S1, S4): users with their superadmin flag; grant or revoke after a
 * confirmation. Superadmin only (route guard + server 403). The server keeps at least one active
 * superadmin (409 with its message, shown as is) and audits every change.
 */
@Component({
  selector: 'app-superadmin-perfil',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules],
  templateUrl: './superadmin-perfil.component.html',
  styleUrls: ['./superadmin-perfil.component.css']
})
export class SuperAdminPerfilComponent implements OnInit {
  usuarios: UsuarioPerfil[] = [];
  nombreFilter = '';
  correoFilter = '';
  cargando = false;
  procesando = false;
  accesoDenegado = false;
  error = '';
  exito = '';

  constructor(
    private perfilService: SuperAdminPerfilService,
    private confirmationService: ConfirmationService,
    private cdr: ChangeDetectorRef
  ) {}

  get filteredUsuarios(): UsuarioPerfil[] {
    const nombre = this.nombreFilter.trim().toLowerCase();
    const correo = this.correoFilter.trim().toLowerCase();
    return this.usuarios.filter((u) =>
      `${u.nombre} ${u.apellido}`.toLowerCase().includes(nombre) && (u.correo ?? '').toLowerCase().includes(correo));
  }

  ngOnInit(): void {
    this.cargar();
  }

  otorgar(usuario: UsuarioPerfil): void {
    this.confirmationService.confirm({
      header: 'Otorgar perfil de superadministrador',
      message: `¿Seguro que querés otorgar el perfil de superadministrador a ${this.describir(usuario)}? Podrá consultar los logs de acceso y la auditoría.`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Otorgar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-warn',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.perfilService.otorgar(usuario.sisuId))
    });
  }

  retirar(usuario: UsuarioPerfil): void {
    this.confirmationService.confirm({
      header: 'Retirar perfil de superadministrador',
      message: `¿Seguro que querés retirar el perfil de superadministrador a ${this.describir(usuario)}?`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Retirar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.perfilService.retirar(usuario.sisuId))
    });
  }

  private describir(usuario: UsuarioPerfil): string {
    return `${usuario.nombre} ${usuario.apellido} (${usuario.correo})`;
  }

  private aplicar(cambio: Observable<{ message: string }>): void {
    this.procesando = true;
    this.error = '';
    this.exito = '';
    cambio.subscribe({
      next: (respuesta) => {
        this.procesando = false;
        this.exito = respuesta?.message ?? '';
        this.cargar();
      },
      error: (err: any) => {
        this.procesando = false;
        this.mostrarError(err, 'No se pudo cambiar el perfil de superadministrador');
      }
    });
  }

  private cargar(): void {
    this.cargando = true;
    this.perfilService.listar().subscribe({
      next: (usuarios) => {
        this.cargando = false;
        this.usuarios = usuarios ?? [];
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.cargando = false;
        this.mostrarError(err, 'No se pudieron cargar los usuarios');
      }
    });
  }

  private mostrarError(err: any, porDefecto: string): void {
    this.accesoDenegado = err?.status === 403;
    this.error = (typeof err?.error?.message === 'string' && err.error.message) || porDefecto;
    this.cdr.markForCheck();
  }
}
