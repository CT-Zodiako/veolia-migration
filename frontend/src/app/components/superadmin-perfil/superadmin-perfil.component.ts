import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { DialogModule } from 'primeng/dialog';
import { PaginatorModule, PaginatorState } from 'primeng/paginator';
import { Observable } from 'rxjs';
import { AuthService } from '../../services/auth.service';
import { NotificationService } from '../../services/notification.service';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { SuperAdminPerfilService, UsuarioPerfil } from '../../services/superadmin-perfil.service';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveService, mensajeRechazoClave } from '../../services/politica-clave.service';
import { PasswordStrengthComponent } from '../shared/password-strength.component';
import { EtiquetaSegundoFactor, MOTIVO_SIN_SEGUNDO_FACTOR, etiquetaSegundoFactor } from '../../services/usuarios.service';

// odd/tasks/doble-factor.md T5/T6 (S7): reasons of a disabled "Restablecer doble factor".
const MOTIVO_PROPIA_CUENTA = 'No puede restablecer su propio doble factor: pídaselo a otro superadministrador.';
const MOTIVO_NO_DISPONIBLE = 'Estado del doble factor no disponible';
// odd/tasks/doble-factor-por-usuario.md T4b (S4): same text as the server's 400 for the own account.
const MOTIVO_PROPIO_DOBLE_FACTOR = 'No puede cambiar su propio doble factor: pídaselo a otro superadministrador.';

/** KPI cards: counts of the whole loaded list (the table filters do not apply). */
export interface KpisSuperAdmin {
  total: number;
  activos: number;
  inactivos: number;
  superAdminsActivos: number;
  superAdmins: number;
  dobleFactorExigido: number;
  /** Required and enrolled (segundoFactor ACTIVO). */
  dobleFactorEnrolados: number;
  dobleFactorNoExigido: number;
  /** No `dobleFactor` flag from the server: unknown, never counted as not required. */
  dobleFactorSinDato: number;
}

/** control-bitacora T3 (S2): one profile group of the current page; `total` counts the whole filtered list. */
export interface GrupoPerfil {
  titulo: string;
  icono: string;
  nota: string;
  total: number;
  usuarios: UsuarioPerfil[];
}
/**
 * F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6;
 * odd/tasks/seguridad.md S1, S4): users with their superadmin flag; grant or revoke after a
 * confirmation. Superadmin only (route guard + server 403). The server keeps at least one active
 * superadmin (409 with its message, shown as is) and audits every change.
 * T8b (S1, S4, S6; L57 "Desde Superadministradores"): on the other superadmin accounts, "Restablecer contraseña"
 * (dialog with the active F2 policy hints and strength, client validation, server message) and "Desactivar" /
 * "Reactivar" after a confirmation. The own account keeps Cambiar contraseña; normal accounts stay in Usuarios.
 * odd/tasks/doble-factor.md T5/T6 (S7, S8 artboard 03 section d): "Restablecer doble factor" on the other superadmin
 * accounts with an active or pending second factor (own row: disabled with the reason); the second factor of normal
 * accounts is reset by the admins in Usuarios.
 * odd/tasks/doble-factor-por-usuario.md T4b (S4, S5): the "Doble factor" column of every user says whether the login asks
 * for it ("Exigido" / "No exigido"; "—" when the server did not send it) and its enrolment state; a superadmin turns it on or off for any user but themselves
 * (own row disabled with the reason) after a confirmation; turning it off deletes the enrolment on the server. Only here:
 * the admins' Usuarios screen has no such action.
 * odd/tasks/control-bitacora.md T3 (S2, S3; artboard 02): the table becomes a list grouped by profile (superadmins first),
 * each person with avatar initials, state and second factor with icon + label; same actions and rules, loading / no results
 * ("Limpiar filtros") / load error ("Reintentar") states, ten people per page.
 * odd/tasks/politica-clave-parametrizable.md T2 (S5): people locked by failed passwords show "Bloqueado"; on the other
 * superadmin accounts "Desbloquear" unlocks them after a confirmation (audited).
 */
@Component({
  selector: 'app-superadmin-perfil',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules, DialogModule, PaginatorModule, PasswordStrengthComponent],
  templateUrl: './superadmin-perfil.component.html',
  styleUrls: ['../shared/superadmin-pantalla.css', './superadmin-perfil.component.css']
})
export class SuperAdminPerfilComponent implements OnInit {
  usuarios: UsuarioPerfil[] = [];
  /** The list was loaded at least once: until then (or when it fails) the KPI cards show no counts. */
  listaCargada = false;
  nombreFilter = '';
  correoFilter = '';
  cargando = false;
  procesando = false;
  accesoDenegado = false;
  error = '';
  exito = '';
  /** The last load failed (not 403): before any list arrived, the list shows the error with "Reintentar". */
  errorCarga = false;
  /** First person of the current page (the list pages ten at a time, as the table did). */
  primero = 0;
  readonly filasPorPagina = 10;

  // T8b password reset dialog.
  dialogoClave = false;
  usuarioClave: UsuarioPerfil | null = null;
  nuevaClave = '';
  confirmarClave = '';
  errorClave = '';
  // F2 (RF-F2-6): active policy; the doc defaults stay as a visual hint if it cannot be read. T2b (L9): the dialog only
  // blocks client-side with a policy the server actually sent; otherwise the server's 400 message decides.
  politica: PoliticaClave = POLITICA_CLAVE_POR_DEFECTO;
  politicaCargada = false;

  constructor(
    private perfilService: SuperAdminPerfilService,
    private confirmationService: ConfirmationService,
    private cdr: ChangeDetectorRef,
    private authService: AuthService,
    private notificationService: NotificationService,
    private router: Router,
    private politicaClaveService: PoliticaClaveService
  ) {}

  get filteredUsuarios(): UsuarioPerfil[] {
    const nombre = this.nombreFilter.trim().toLowerCase();
    const correo = this.correoFilter.trim().toLowerCase();
    return this.usuarios.filter((u) =>
      `${u.nombre} ${u.apellido}`.toLowerCase().includes(nombre) && (u.correo ?? '').toLowerCase().includes(correo));
  }

  /** Filtered list, superadmins first (the order of the groups); each group keeps the server order. */
  get ordenados(): UsuarioPerfil[] {
    const f = this.filteredUsuarios;
    return [...f.filter((u) => u.superAdmin), ...f.filter((u) => !u.superAdmin)];
  }

  /** The current page split by profile; empty groups are not shown. */
  get grupos(): GrupoPerfil[] {
    const todos = this.ordenados;
    const pagina = todos.slice(this.primero, this.primero + this.filasPorPagina);
    const grupo = (titulo: string, icono: string, nota: string, superAdmin: boolean): GrupoPerfil => ({
      titulo, icono, nota,
      total: todos.filter((u) => u.superAdmin === superAdmin).length,
      usuarios: pagina.filter((u) => u.superAdmin === superAdmin)
    });
    return [
      grupo('Superadministradores', 'pi pi-shield', ' · siempre debe quedar al menos uno activo', true),
      grupo('Otros usuarios', 'pi pi-users', '', false)
    ].filter((g) => g.usuarios.length);
  }

  get superAdminsFiltrados(): number {
    return this.filteredUsuarios.filter((u) => u.superAdmin).length;
  }

  get hayFiltros(): boolean {
    return !!(this.nombreFilter.trim() || this.correoFilter.trim());
  }

  /** The load failed before any list arrived: the list area shows the error instead of the banner. */
  get errorDeCarga(): boolean {
    return this.errorCarga && !this.listaCargada;
  }

  iniciales(usuario: UsuarioPerfil): string {
    return `${usuario.nombre?.[0] ?? ''}${usuario.apellido?.[0] ?? ''}`.toUpperCase() || '?';
  }

  esPropia(usuario: UsuarioPerfil): boolean {
    return usuario.sisuId === this.authService.sisuIdSesion();
  }

  limpiarFiltros(): void {
    this.nombreFilter = '';
    this.correoFilter = '';
    this.primero = 0;
  }

  cambiarPagina(evento: PaginatorState): void {
    this.primero = evento.first ?? 0;
  }

  reintentar(): void {
    this.error = '';
    this.cargar();
  }

  /** KPI cards over the whole list, so they stay the same while the table is filtered; null until the list loads. */
  get kpis(): KpisSuperAdmin | null {
    if (!this.listaCargada) return null;
    const u = this.usuarios;
    const exigidos = u.filter((x) => x.dobleFactor === true);
    const activos = u.filter((x) => x.activo).length;
    return {
      total: u.length,
      activos,
      inactivos: u.length - activos,
      superAdminsActivos: u.filter((x) => x.superAdmin && x.activo).length,
      superAdmins: u.filter((x) => x.superAdmin).length,
      dobleFactorExigido: exigidos.length,
      dobleFactorEnrolados: exigidos.filter((x) => x.segundoFactor === 'ACTIVO').length,
      dobleFactorNoExigido: u.filter((x) => x.dobleFactor === false).length,
      dobleFactorSinDato: u.filter((x) => typeof x.dobleFactor !== 'boolean').length
    };
  }

  ngOnInit(): void {
    this.cargar();
  }

  otorgar(usuario: UsuarioPerfil): void {
    this.confirmationService.confirm({
      header: 'Otorgar perfil de superadministrador',
      message: `¿Seguro que desea otorgar el perfil de superadministrador a ${this.describir(usuario)}? Podrá consultar los logs de acceso y la auditoría.`,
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
      message: `¿Seguro que desea retirar el perfil de superadministrador a ${this.describir(usuario)}?`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Retirar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.perfilService.retirar(usuario.sisuId), usuario.sisuId === this.authService.sisuIdSesion())
    });
  }

  /** T8b: account actions apply to the other superadmin accounts only. */
  esOtroSuperAdmin(usuario: UsuarioPerfil): boolean {
    return usuario.superAdmin && usuario.sisuId !== this.authService.sisuIdSesion();
  }

  abrirRestablecer(usuario: UsuarioPerfil): void {
    this.usuarioClave = usuario;
    this.nuevaClave = '';
    this.confirmarClave = '';
    this.errorClave = '';
    this.dialogoClave = true;
    if (!this.politicaCargada) {
      this.politicaClaveService.obtenerVigente().subscribe({
        next: (politica) => {
          this.politica = politica;
          this.politicaCargada = true;
          this.cdr.markForCheck();
        },
        error: () => {
          this.politica = POLITICA_CLAVE_POR_DEFECTO;
          this.politicaCargada = false;
          this.cdr.markForCheck();
        }
      });
    }
  }

  cerrarDialogoClave(): void {
    this.dialogoClave = false;
    this.usuarioClave = null;
    this.nuevaClave = '';
    this.confirmarClave = '';
    this.errorClave = '';
  }

  restablecer(): void {
    const usuario = this.usuarioClave;
    if (!usuario) {
      return;
    }

    if (!this.nuevaClave || !this.confirmarClave) {
      this.errorClave = 'Ingrese y confirme la nueva contraseña';
      return;
    }

    if (this.nuevaClave !== this.confirmarClave) {
      this.errorClave = 'La nueva contraseña y su confirmación no coinciden';
      return;
    }

    // F2 (RF-F2-6/8): same rules and message as the server, before sending (only with the loaded policy).
    const rechazo = this.politicaCargada ? mensajeRechazoClave(this.nuevaClave, this.politica) : null;
    if (rechazo) {
      this.errorClave = rechazo;
      return;
    }

    this.procesando = true;
    this.errorClave = '';
    this.error = '';
    this.exito = '';
    this.perfilService.restablecerClave(usuario.sisuId, this.nuevaClave).subscribe({
      next: (respuesta) => {
        this.procesando = false;
        this.cerrarDialogoClave();
        this.exito = respuesta?.message ?? '';
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.procesando = false;
        if (err?.status === 403) {
          this.cerrarDialogoClave();
          this.mostrarError(err, 'No se pudo restablecer la contraseña');
          return;
        }
        this.errorClave = this.mensajeServidor(err) || 'No se pudo restablecer la contraseña';
        this.cdr.markForCheck();
      }
    });
  }

  desactivar(usuario: UsuarioPerfil): void {
    this.confirmationService.confirm({
      header: 'Desactivar superadministrador',
      message: `¿Seguro que desea desactivar la cuenta de ${this.describir(usuario)}? No podrá iniciar sesión hasta que se reactive.`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Desactivar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.perfilService.desactivar(usuario.sisuId), /* propioRetiro */ false, 'No se pudo desactivar la cuenta')
    });
  }

  /**
   * odd/tasks/politica-clave-parametrizable.md T2 (S5): unlock of another superadmin account locked by failed passwords,
   * after a confirmation; normal accounts are unlocked by the admins in Usuarios.
   */
  desbloquear(usuario: UsuarioPerfil): void {
    this.confirmationService.confirm({
      header: 'Desbloquear superadministrador',
      message: `¿Seguro que desea desbloquear la cuenta de ${this.describir(usuario)}? Podrá volver a ingresar con su contraseña actual. `
        + 'La acción queda registrada en la auditoría.',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Desbloquear',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-warn',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.perfilService.desbloquear(usuario.sisuId), /* propioRetiro */ false, 'No se pudo desbloquear la cuenta')
    });
  }

  reactivar(usuario: UsuarioPerfil): void {
    this.confirmationService.confirm({
      header: 'Reactivar superadministrador',
      message: `¿Seguro que desea reactivar la cuenta de ${this.describir(usuario)}? Podrá volver a iniciar sesión.`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Reactivar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-success',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.perfilService.reactivar(usuario.sisuId), /* propioRetiro */ false, 'No se pudo reactivar la cuenta')
    });
  }

  /** Enrolment state of any row; null when the server did not send it. */
  etiquetaSegundoFactor(usuario: UsuarioPerfil): EtiquetaSegundoFactor | null {
    return usuario.segundoFactor ? etiquetaSegundoFactor(usuario.segundoFactor, usuario.segundoFactorActivoDesde) : null;
  }

  /** Why the reset is not offered on a superadmin row (own account, nothing to reset, unknown state); null when it is. */
  motivoSinRestablecer(usuario: UsuarioPerfil): string | null {
    if (usuario.sisuId === this.authService.sisuIdSesion()) return MOTIVO_PROPIA_CUENTA;
    if (!usuario.segundoFactor) return MOTIVO_NO_DISPONIBLE;
    return usuario.segundoFactor === 'SIN_ENROLAR' ? MOTIVO_SIN_SEGUNDO_FACTOR : null;
  }

  etiquetaAccionSegundoFactor(usuario: UsuarioPerfil): string {
    const motivo = this.motivoSinRestablecer(usuario);
    return motivo ? `Restablecer doble factor (no disponible: ${motivo})` : `Restablecer doble factor de ${usuario.nombre} ${usuario.apellido}`;
  }

  restablecerSegundoFactor(usuario: UsuarioPerfil): void {
    if (!usuario.superAdmin || this.motivoSinRestablecer(usuario)) {
      return;
    }

    this.confirmationService.confirm({
      header: 'Restablecer doble factor',
      message: `¿Seguro que desea restablecer el doble factor de la cuenta de superadministrador ${this.describir(usuario)}? `
        + 'Su app autenticadora y sus códigos de recuperación dejarán de servir y deberá activarlo de nuevo en su próximo ingreso. '
        + 'La acción queda registrada en la auditoría.',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Restablecer',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-warn',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.perfilService.restablecerSegundoFactor(usuario.sisuId), /* propioRetiro */ false, 'No se pudo restablecer el doble factor')
    });
  }

  /** doble-factor-por-usuario T4b/T6: "Exigido" / "No exigido", or "—" when the server did not send the flag (unknown). */
  etiquetaDobleFactorExigido(usuario: UsuarioPerfil): string {
    if (typeof usuario.dobleFactor !== 'boolean') return '—';
    return usuario.dobleFactor ? 'Exigido' : 'No exigido';
  }

  /**
   * doble-factor-por-usuario T4b/T6: why the on/off action is not offered (own account, which the server also refuses; unknown
   * flag, fail-closed); null when it is.
   */
  motivoSinCambiarDobleFactor(usuario: UsuarioPerfil): string | null {
    if (usuario.sisuId === this.authService.sisuIdSesion()) return MOTIVO_PROPIO_DOBLE_FACTOR;
    return typeof usuario.dobleFactor === 'boolean' ? null : MOTIVO_NO_DISPONIBLE;
  }

  /** T6 (R2-004): the on/off action name, shared by the tooltip and the aria-label. */
  accionDobleFactor(usuario: UsuarioPerfil): string {
    if (typeof usuario.dobleFactor !== 'boolean') return 'Cambiar doble factor';
    return usuario.dobleFactor ? 'Desactivar doble factor' : 'Activar doble factor';
  }

  etiquetaAccionDobleFactor(usuario: UsuarioPerfil): string {
    const accion = this.accionDobleFactor(usuario);
    const motivo = this.motivoSinCambiarDobleFactor(usuario);
    return motivo ? `${accion} (no disponible: ${motivo})` : `${accion} de ${usuario.nombre} ${usuario.apellido}`;
  }

  /** doble-factor-por-usuario T4b (S4): turns the user's second factor off when it is required, on otherwise. */
  cambiarDobleFactor(usuario: UsuarioPerfil): void {
    if (this.motivoSinCambiarDobleFactor(usuario)) {
      return;
    }

    if (usuario.dobleFactor) {
      this.confirmationService.confirm({
        header: 'Desactivar doble factor',
        message: `¿Seguro que desea desactivar el doble factor de ${this.describir(usuario)}? Ingresará solo con su contraseña. `
          + 'Se borrará su enrolamiento (app autenticadora y códigos de recuperación): si se activa de nuevo, deberá escanear un nuevo código QR. '
          + 'La acción queda registrada en la auditoría.',
        icon: 'pi pi-exclamation-triangle',
        acceptLabel: 'Desactivar',
        rejectLabel: 'Cancelar',
        acceptButtonStyleClass: 'p-button-danger',
        rejectButtonStyleClass: 'p-button-secondary p-button-text',
        accept: () => this.aplicar(this.perfilService.desactivarDobleFactor(usuario.sisuId), /* propioRetiro */ false, 'No se pudo desactivar el doble factor')
      });
      return;
    }

    this.confirmationService.confirm({
      header: 'Activar doble factor',
      message: `¿Seguro que desea activar el doble factor de ${this.describir(usuario)}? En cada ingreso se le pedirá el código de su app `
        + 'autenticadora; si no está enrolado, deberá escanear el código QR en su próximo ingreso. La acción queda registrada en la auditoría.',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Activar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-success',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.perfilService.activarDobleFactor(usuario.sisuId), /* propioRetiro */ false, 'No se pudo activar el doble factor')
    });
  }

  describir(usuario: UsuarioPerfil): string {
    return `${usuario.nombre} ${usuario.apellido} (${usuario.correo})`;
  }

  /** <paramref name="propioRetiro"/>: the superadmin revoked their own profile (T4b, L16). */
  private aplicar(cambio: Observable<{ message: string }>, propioRetiro = false, porDefecto = 'No se pudo cambiar el perfil de superadministrador'): void {
    this.procesando = true;
    this.error = '';
    this.exito = '';
    // Runs from the confirmation dialog's `accept` (a listener of the dialog's view). The app is zoneless (main.ts): announce
    // each state change, here and in the answer, or this view stays stale and throws NG0100 (roles-prevalecen L11).
    this.cdr.markForCheck();
    cambio.subscribe({
      next: (respuesta) => {
        this.procesando = false;
        if (propioRetiro) {
          // The screen is no longer theirs: drop the session flag (menu and guard follow) and leave it
          // with the success message, instead of reloading into an access denial.
          this.authService.quitarSuperAdminDeSesion();
          this.notificationService.success(respuesta?.message ?? '');
          void this.router.navigate(['/']);
          return;
        }
        this.exito = respuesta?.message ?? '';
        this.cargar();
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.procesando = false;
        this.mostrarError(err, porDefecto);
      }
    });
  }

  private cargar(): void {
    this.cargando = true;
    this.perfilService.listar().subscribe({
      next: (usuarios) => {
        this.cargando = false;
        this.usuarios = usuarios ?? [];
        this.listaCargada = true;
        this.errorCarga = false;
        if (this.primero >= this.ordenados.length) this.primero = 0;
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.cargando = false;
        this.errorCarga = true;
        this.mostrarError(err, 'No se pudieron cargar los usuarios');
      }
    });
  }

  private mostrarError(err: any, porDefecto: string): void {
    this.accesoDenegado = err?.status === 403;
    this.error = this.mensajeServidor(err) || porDefecto;
    this.cdr.markForCheck();
  }

  private mensajeServidor(err: any): string {
    return (typeof err?.error?.message === 'string' && err.error.message) || '';
  }
}
