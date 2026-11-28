import { Component, OnInit, ChangeDetectorRef } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { CommonModule, formatDate } from '@angular/common';
import { ConfirmationService } from 'primeng/api';
import { DialogModule } from 'primeng/dialog';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { AuthService, Usuario } from '../../services/auth.service';
import { PermisosComponent } from './permisos/permisos.component';
import { AsignacionSistemaComponent } from './asignacion-sistema/asignacion-sistema.component';
import { ApsxUsuarioComponent } from './apsx-usuario/apsx-usuario.component';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveService, mensajeRechazoClave } from '../../services/politica-clave.service';
import { PasswordStrengthComponent } from '../shared/password-strength.component';
import { from, map, mergeMap, catchError, of } from 'rxjs';
import { RolDeUsuario, RolesService } from '../../services/roles.service';
import {
  EstadoSegundoFactor, EtiquetaSegundoFactor, MOTIVO_SIN_SEGUNDO_FACTOR, SegundoFactorUsuario, UsuariosService, etiquetaSegundoFactor
} from '../../services/usuarios.service';

// odd/tasks/doble-factor.md T5/T6 (S7): reasons of a disabled "Restablecer doble factor".
const MOTIVO_PROPIA_CUENTA = 'No puede restablecer su propio doble factor: pídaselo a otro administrador.';
const MOTIVO_NO_DISPONIBLE = 'Estado del doble factor no disponible';
// F1 (odd/tasks/roles.md T4): the roles API answers per user only; a few requests at a time.
const ROLES_EN_PARALELO = 4;

@Component({
  selector: 'app-usuarios',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules, DialogModule, PermisosComponent, AsignacionSistemaComponent, ApsxUsuarioComponent, PasswordStrengthComponent],
  templateUrl: './usuarios.component.html',
  styleUrls: ['./usuarios.component.css']
})
export class UsuariosComponent implements OnInit {
  readonly estadoOptions = [
    { label: 'Activo', value: 1 },
    { label: 'Inactivo', value: 0 }
  ];
  usuarios: Usuario[] = [];
  selectedUsuario: Usuario | null = null;
  isEditing = false;
  showForm = false;
  error = '';
  success = '';
  loading = false;

  // Form fields
  nombre = '';
  apellido = '';
  correo = '';
  password = '';
  confirmPassword = '';
  estado = 1;
  nombreFilter = '';
  apellidoFilter = '';
  correoFilter = '';
  readonly pageSize = 15;
  readonly rowsPerPageOptions = [15, 30, 50, 100];
  showResetDialog = false;
  nuevaClave = '';
  // F2 (RF-F2-6): active policy; the doc defaults stay as a visual hint if it cannot be read.
  politica: PoliticaClave = POLITICA_CLAVE_POR_DEFECTO;
  // T2b (L9 R4-002/R3-003): the form only blocks client-side with a policy the server actually sent;
  // without it the request goes out and the server's 400 message is shown (the server is the authority).
  politicaCargada = false;

  // F1 (odd/tasks/roles.md T4, S1 RF-F1-7, S5): read-only roles column; T4b (L20): roles are assigned in the Permisos tab.
  /** Roles per SISU_ID; a user missing from the map is still loading (or unavailable when rolesNoDisponibles). */
  rolesPorUsuario = new Map<number, RolDeUsuario[]>();
  rolesNoDisponibles = false;

  // odd/tasks/doble-factor.md T5/T6 (S7, S8 artboard 03 section d): "Doble factor" column and reset action.
  /** Enrolled users by SISU_ID; null while loading or when the states could not be read. */
  segundoFactorPorUsuario: Map<number, SegundoFactorUsuario> | null = null;
  segundoFactorNoDisponible = false;

  // Legacy GestionUsuarios.vue: "Contiene" filters on apellidos, nombres and correo.
  get filteredUsuarios(): Usuario[] {
    const filtros: Array<[keyof Usuario, string]> = [
      ['SISU_APELLIDO', this.apellidoFilter],
      ['SISU_NOMBRE', this.nombreFilter],
      ['SISU_CORREO', this.correoFilter]
    ];
    const activos = filtros
      .map(([campo, valor]) => [campo, valor.trim().toLowerCase()] as const)
      .filter(([, term]) => term);
    if (!activos.length) return this.usuarios;
    return this.usuarios.filter(u =>
      activos.every(([campo, term]) => String(u[campo] ?? '').toLowerCase().includes(term))
    );
  }

  constructor(
    private authService: AuthService,
    private confirmationService: ConfirmationService,
    private cdr: ChangeDetectorRef,
    private politicaClaveService: PoliticaClaveService,
    private rolesService: RolesService,
    private usuariosService: UsuariosService
  ) {}

  ngOnInit(): void {
    this.loadUsuarios();
    this.politicaClaveService.obtenerVigente().subscribe({
      next: (politica) => {
        this.politica = politica;
        this.politicaCargada = true;
      },
      error: () => {
        this.politica = POLITICA_CLAVE_POR_DEFECTO;
        this.politicaCargada = false;
      }
    });
  }

  loadUsuarios(): void {
    this.loading = true;
    this.authService.getAllUsers().subscribe({
      next: (usuarios: Usuario[]) => {
        this.usuarios = usuarios;
        this.loading = false;
        this.cargarRolesUsuarios();
        this.cargarSegundoFactor();
        this.cdr.detectChanges();
      },
      error: (err: any) => {
        this.error = err.error?.message || 'Error al cargar usuarios';
        this.loading = false;
        this.cdr.detectChanges();
      }
    });
  }

  /**
   * Roles of every listed user for the chips. When no role has users nobody is asked; otherwise one request per
   * user (GET roles/usuarios/{sisuId}), a few at a time. A failure leaves the column as "—" and never blocks the list.
   */
  cargarRolesUsuarios(): void {
    const ids = this.usuarios.map((u) => u.SISU_ID).filter((id): id is number => typeof id === 'number');
    this.rolesNoDisponibles = false;
    this.rolesService.listar().subscribe({
      next: (roles) => {
        if (!(roles ?? []).some((r) => r.usuariosAsignados > 0)) {
          this.rolesPorUsuario = new Map(ids.map((id) => [id, []]));
          this.cdr.detectChanges();
          return;
        }
        this.rolesPorUsuario = new Map();
        from(ids).pipe(
          mergeMap((id) => this.rolesService.rolesDeUsuario(id).pipe(
            map((lista) => [id, lista ?? []] as const),
            catchError(() => of(null))
          ), ROLES_EN_PARALELO)
        ).subscribe((resultado) => {
          if (resultado) {
            this.rolesPorUsuario.set(resultado[0], [...resultado[1]]);
            this.cdr.detectChanges();
          }
        });
      },
      error: () => {
        this.rolesNoDisponibles = true;
        this.cdr.detectChanges();
      }
    });
  }

  /** Second-factor state of every enrolled user; a failure leaves the column as "—" and never blocks the list. */
  cargarSegundoFactor(): void {
    this.usuariosService.estadosSegundoFactor().subscribe({
      next: (estados) => {
        this.segundoFactorPorUsuario = new Map((estados ?? []).map((e) => [e.sisuId, e]));
        this.segundoFactorNoDisponible = false;
        this.cdr.detectChanges();
      },
      error: () => {
        this.segundoFactorPorUsuario = null;
        this.segundoFactorNoDisponible = true;
        this.cdr.detectChanges();
      }
    });
  }

  /** ACTIVO | PENDIENTE | SIN_ENROLAR; null while loading or unavailable. */
  estadoSegundoFactor(usuario: Usuario): EstadoSegundoFactor | null {
    if (!this.segundoFactorPorUsuario || usuario.SISU_ID == null) return null;
    return this.segundoFactorPorUsuario.get(usuario.SISU_ID)?.estado ?? 'SIN_ENROLAR';
  }

  etiquetaSegundoFactor(usuario: Usuario): EtiquetaSegundoFactor | null {
    const estado = this.estadoSegundoFactor(usuario);
    return estado ? etiquetaSegundoFactor(estado, this.segundoFactorPorUsuario?.get(usuario.SISU_ID!)?.activoDesde) : null;
  }

  /** Why the reset is not offered (own account, nothing to reset, unknown state); null when it is. */
  motivoSinRestablecer(usuario: Usuario): string | null {
    if (usuario.SISU_ID != null && usuario.SISU_ID === this.authService.sisuIdSesion()) return MOTIVO_PROPIA_CUENTA;
    const estado = this.estadoSegundoFactor(usuario);
    if (!estado) return MOTIVO_NO_DISPONIBLE;
    return estado === 'SIN_ENROLAR' ? MOTIVO_SIN_SEGUNDO_FACTOR : null;
  }

  etiquetaAccionSegundoFactor(usuario: Usuario): string {
    const motivo = this.motivoSinRestablecer(usuario);
    return motivo
      ? `Restablecer doble factor (no disponible: ${motivo})`
      : `Restablecer doble factor de ${usuario.SISU_NOMBRE} ${usuario.SISU_APELLIDO}`;
  }

  restablecerSegundoFactor(usuario: Usuario): void {
    if (!usuario.SISU_ID || this.motivoSinRestablecer(usuario)) return;
    const sisuId = usuario.SISU_ID;

    this.confirmationService.confirm({
      header: 'Restablecer doble factor',
      message: `¿Seguro que desea restablecer el doble factor de ${usuario.SISU_NOMBRE} ${usuario.SISU_APELLIDO} (${usuario.SISU_CORREO})? `
        + 'Su app autenticadora y sus códigos de recuperación dejarán de servir y deberá activarlo de nuevo en su próximo ingreso. '
        + 'La acción queda registrada en la auditoría.',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Restablecer',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-warn',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.confirmarRestablecerSegundoFactor(sisuId)
    });
  }

  private confirmarRestablecerSegundoFactor(sisuId: number): void {
    this.error = '';
    this.success = '';
    this.usuariosService.restablecerSegundoFactor(sisuId).subscribe({
      next: (respuesta) => {
        this.success = respuesta?.message || 'Doble factor restablecido';
        this.cargarSegundoFactor();
        this.cdr.detectChanges();
      },
      error: (err: any) => {
        this.error = (typeof err?.error?.message === 'string' && err.error.message) || 'No se pudo restablecer el doble factor';
        this.cdr.detectChanges();
      }
    });
  }

  rolesDe(usuario: Usuario): RolDeUsuario[] | undefined {
    return usuario.SISU_ID != null ? this.rolesPorUsuario.get(usuario.SISU_ID) : undefined;
  }

  /** T4b: the Permisos tab assigned or removed a role; refresh that user's chips. */
  alCambiarRoles(sisuId: number | undefined, roles: RolDeUsuario[]): void {
    if (sisuId == null) return;
    this.rolesPorUsuario.set(sisuId, roles);
    this.rolesPorUsuario = new Map(this.rolesPorUsuario);
    this.cdr.detectChanges();
  }

  openNewForm(): void {
    this.selectedUsuario = null;
    this.isEditing = false;
    this.showForm = true;
    this.clearForm();
  }

  editUsuario(usuario: Usuario): void {
    this.selectedUsuario = usuario;
    this.isEditing = true;
    this.showForm = true;

    // Paridad AS-IS: el viejo recarga el usuario por ID antes de editar.
    if (usuario.SISU_ID) {
      this.authService.getUserbyId(usuario.SISU_ID).subscribe({
        next: (resultado: Usuario[]) => {
          const usr = resultado.length > 0 ? resultado[0] : usuario;
          this.populateForm(usr);
        },
        error: () => {
          this.populateForm(usuario);
        }
      });
    } else {
      this.populateForm(usuario);
    }
  }

  private populateForm(usuario: Usuario): void {
    this.nombre = usuario.SISU_NOMBRE || '';
    this.apellido = usuario.SISU_APELLIDO || '';
    this.correo = usuario.SISU_CORREO || '';
    this.estado = usuario.SISU_ESTADO ?? 1;
    this.password = '';
    this.confirmPassword = '';
  }

  closeForm(): void {
    this.showForm = false;
    this.selectedUsuario = null;
    this.clearForm();
  }

  clearForm(): void {
    this.nombre = '';
    this.apellido = '';
    this.correo = '';
    this.password = '';
    this.confirmPassword = '';
    this.estado = 1;
    this.error = '';
    this.success = '';
  }

  saveUsuario(): void {
    if (!this.nombre || !this.apellido || !this.correo) {
      this.error = 'Complete los campos obligatorios';
      return;
    }

    if (!this.isEditing) {
      if (!this.password || !this.confirmPassword) {
        this.error = 'La contraseña y la confirmación son obligatorias';
        return;
      }
      if (this.password !== this.confirmPassword) {
        this.error = 'La clave y la confirmación no son iguales';
        return;
      }
      // F2 (RF-F2-6/8): same rules and message as the server, before sending (only with the loaded policy).
      const rechazo = this.politicaCargada ? mensajeRechazoClave(this.password, this.politica) : null;
      if (rechazo) {
        this.error = rechazo;
        return;
      }
    }

    this.loading = true;
    this.error = '';

    const usuarioData = {
      nombre: this.nombre,
      apellido: this.apellido,
      correo: this.correo,
      password: this.password,
      estado: this.estado
    };

    if (this.isEditing && this.selectedUsuario?.SISU_ID) {
      this.authService.updateUsuario({ ...usuarioData, id: this.selectedUsuario.SISU_ID }).subscribe({
        next: () => {
          this.success = 'Usuario actualizado correctamente';
          this.loadUsuarios();
          this.closeForm();
        },
        error: (err: any) => {
          this.error = err.error?.message || 'Error al actualizar usuario';
          this.loading = false;
        }
      });
    } else {
      if (!this.password) {
        this.error = 'La contraseña es obligatoria para nuevos usuarios';
        this.loading = false;
        return;
      }
      this.authService.registro(usuarioData).subscribe({
        next: () => {
          this.success = 'Usuario creado correctamente';
          this.loadUsuarios();
          this.closeForm();
        },
        error: (err: any) => {
          this.error = err.error?.message || 'Error al crear usuario';
          this.loading = false;
        }
      });
    }
  }

  /** F5 RF-F5-6 / D10: a date the system never recorded is shown as "No disponible". */
  fecha(valor: string | null | undefined): string {
    return valor ? formatDate(valor, 'dd/MM/yyyy HH:mm', 'en-US') : 'No disponible';
  }

  /** An active user has no deactivation date (D11 clears it on reactivation). */
  fechaDesactivacion(usuario: Usuario): string {
    return usuario.SISU_FECHA_DESACTIVACION || usuario.SISU_ESTADO !== 1 ? this.fecha(usuario.SISU_FECHA_DESACTIVACION) : '—';
  }

  /** T4b (L17): a superadmin row the caller may not change (marked by the server); the server refuses it anyway. */
  protegido(usuario: Usuario): boolean {
    return usuario.SISU_PROTEGIDO === 1;
  }

  resetPassword(usuario: Usuario): void {
    if (!usuario.SISU_ID) return;
    
    const sisuId = usuario.SISU_ID;

    this.confirmationService.confirm({
      header: 'Reiniciar contraseña',
      message: `¿Seguro que desea reiniciar la contraseña de ${usuario.SISU_NOMBRE} ${usuario.SISU_APELLIDO}?`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Reiniciar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-warn',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.confirmarResetPassword(sisuId)
    });
  }

  private confirmarResetPassword(sisuId: number): void {
    this.loading = true;
    this.authService.resetPass(sisuId).subscribe({
      next: (newPass: string) => {
        this.nuevaClave = newPass;
        this.showResetDialog = true;
        this.loading = false;
        this.cdr.detectChanges();
      },
      error: (err: any) => {
        this.error = err.error?.message || 'Error al resetear contraseña';
        this.loading = false;
        this.cdr.detectChanges();
      }
    });
  }

  closeResetDialog(): void {
    this.showResetDialog = false;
    this.nuevaClave = '';
  }

  toggleEstado(usuario: Usuario): void {
    if (!usuario.SISU_ID) return;

    const nuevoEstado = usuario.SISU_ESTADO === 1 ? 0 : 1;
    this.authService.updateUsuario({
      id: usuario.SISU_ID,
      nombre: usuario.SISU_NOMBRE,
      apellido: usuario.SISU_APELLIDO,
      correo: usuario.SISU_CORREO,
      estado: nuevoEstado
    }).subscribe({
      next: () => {
        usuario.SISU_ESTADO = nuevoEstado;
        this.cdr.detectChanges();
        // F5: the server updated the last-change/deactivation dates; reload to show them.
        this.loadUsuarios();
      },
      error: (err: any) => {
        this.error = err.error?.message || 'Error al cambiar estado';
        this.cdr.detectChanges();
      }
    });
  }
}
