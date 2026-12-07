import { AfterViewInit, Component, ElementRef, HostListener, OnDestroy, OnInit, ChangeDetectorRef } from '@angular/core';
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
import { RolChip, RolesService } from '../../services/roles.service';
import {
  EstadoSegundoFactor, EtiquetaSegundoFactor, MOTIVO_SIN_SEGUNDO_FACTOR, SegundoFactorUsuario, UsuariosService, etiquetaSegundoFactor, fechaCorta
} from '../../services/usuarios.service';

// odd/tasks/doble-factor.md T5/T6 (S7): reasons of a disabled "Restablecer doble factor".
const MOTIVO_PROPIA_CUENTA = 'No puede restablecer su propio doble factor: pídaselo a otro administrador.';
const MOTIVO_NO_DISPONIBLE = 'Estado del doble factor no disponible';

// odd/tasks/seguridad.md T10 (S4): role chips shown before the "+N" overflow chip.
const ROLES_VISIBLES = 2;

/** T10: the merged "Fechas" cell; no lines means nothing was recorded ("No disponible" shown once). */
export interface FechasUsuario {
  principal: string | null;
  secundaria: string | null;
  /** Every date in full (Creación, Último cambio, Desactivación), shown on hover. */
  detalle: string;
}

/** T10: compact "Doble factor" badge; `detalle` keeps the full label on hover. */
export interface EtiquetaCompactaSegundoFactor extends EtiquetaSegundoFactor {
  detalle: string;
}

@Component({
  selector: 'app-usuarios',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules, DialogModule, PermisosComponent, AsignacionSistemaComponent, ApsxUsuarioComponent, PasswordStrengthComponent],
  templateUrl: './usuarios.component.html',
  styleUrls: ['./usuarios.component.css']
})
export class UsuariosComponent implements OnInit, AfterViewInit, OnDestroy {
  readonly rolesVisibles = ROLES_VISIBLES;
  readonly estadoOptions = [
    { label: 'Activo', value: 1 },
    { label: 'Inactivo', value: 0 }
  ];
  usuarios: Usuario[] = [];
  selectedUsuario: Usuario | null = null;
  /** The user selected in this screen, shared by the Usuarios, APS, Sistemas and Permisos tabs. */
  usuarioActualId: number | null = null;
  /** Open tab: the APS, Sistemas and Permisos tabs only load the shared user while they are open. */
  pestanaActiva: string | number | undefined = 'usuarios';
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
  /** True while the edited user is reloaded by ID; the form already shows the row and Guardar waits for it. */
  cargandoUsuario = false;
  /** Values the form was opened with: the reload only replaces the fields still holding them (not yet edited). */
  private valoresFila: Pick<UsuariosComponent, 'nombre' | 'apellido' | 'correo' | 'estado'> | null = null;
  /** Discards the reload of a form that was closed or reopened meanwhile. */
  private cargaUsuario = 0;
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
  rolesPorUsuario = new Map<number, RolChip[]>();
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
    private usuariosService: UsuariosService,
    private host: ElementRef<HTMLElement>
  ) {}

  // ---------- T10: overflow cue of the users table (presentation only) ----------

  private observadorTamano?: ResizeObserver;
  private readonly alDesplazar = (evento: Event) => {
    if ((evento.target as Element | null)?.classList?.contains('p-datatable-table-container')) this.actualizarIndicadorScroll();
  };

  ngAfterViewInit(): void {
    // scroll does not bubble: listen in the capture phase so a re-rendered table container is still covered.
    this.host.nativeElement.addEventListener('scroll', this.alDesplazar, true);
    const tarjeta = this.host.nativeElement.querySelector('.table-container');
    if (tarjeta && typeof ResizeObserver !== 'undefined') {
      this.observadorTamano = new ResizeObserver(() => this.actualizarIndicadorScroll());
      this.observadorTamano.observe(tarjeta);
    }
    this.actualizarIndicadorScroll();
  }

  ngOnDestroy(): void {
    this.host.nativeElement.removeEventListener('scroll', this.alDesplazar, true);
    this.observadorTamano?.disconnect();
  }

  /**
   * Marks the table card with `desborda-derecha` / `desborda-izquierda` while columns are hidden on that side, so the
   * CSS fades that edge. Only touches classes (no change detection): the table fits at normal desktop widths.
   */
  @HostListener('window:resize')
  actualizarIndicadorScroll(): void {
    const tarjeta = this.host.nativeElement.querySelector('.table-container');
    const contenedor = tarjeta?.querySelector('.p-datatable-table-container');
    if (!tarjeta || !contenedor) return;
    const maximo = contenedor.scrollWidth - contenedor.clientWidth;
    tarjeta.classList.toggle('desborda-izquierda', maximo > 1 && contenedor.scrollLeft > 1);
    tarjeta.classList.toggle('desborda-derecha', maximo > 1 && contenedor.scrollLeft < maximo - 1);
  }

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
        this.actualizarIndicadorScroll();
      },
      error: (err: any) => {
        this.error = err.error?.message || 'Error al cargar usuarios';
        this.loading = false;
        this.cdr.detectChanges();
      }
    });
  }

  /**
   * Roles of every listed user for the chips, in one request (T3b: GET roles/usuarios); a listed user missing from
   * the answer holds no role. A failure leaves the column as "—" and never blocks the list.
   */
  cargarRolesUsuarios(): void {
    const ids = this.usuarios.map((u) => u.SISU_ID).filter((id): id is number => typeof id === 'number');
    this.rolesNoDisponibles = false;
    this.rolesPorUsuario = new Map();
    this.rolesService.rolesPorUsuario().subscribe({
      next: (usuarios) => {
        const porId = new Map((usuarios ?? []).map((u) => [u.sisuId, u.roles ?? []] as const));
        this.rolesPorUsuario = new Map(ids.map((id) => [id, [...(porId.get(id) ?? [])]]));
        this.cdr.detectChanges();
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

  /** T10: "Activo · dd/mm" · "Pendiente" · "Sin activar"; the full label ("Activo desde dd/mm/aaaa") stays on hover. */
  etiquetaCompactaSegundoFactor(usuario: Usuario): EtiquetaCompactaSegundoFactor | null {
    const etiqueta = this.etiquetaSegundoFactor(usuario);
    if (!etiqueta) return null;
    if (etiqueta.clase !== 'activo') return { ...etiqueta, detalle: etiqueta.texto };
    const desde = fechaCorta(this.segundoFactorPorUsuario?.get(usuario.SISU_ID!)?.activoDesde);
    return { texto: desde ? `Activo · ${desde.slice(0, 5)}` : 'Activo', clase: 'activo', detalle: etiqueta.texto };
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

  /**
   * confirmarRestablecerSegundoFactor and confirmarResetPassword run from the confirmation dialog's `accept` (a listener
   * of the dialog's view, not of this one). The app is zoneless (main.ts), so their state changes are announced with
   * markForCheck, like every API answer below; otherwise this view stays stale and the dev-mode check throws NG0100
   * (odd/tasks/roles-prevalecen.md L11).
   */
  private confirmarRestablecerSegundoFactor(sisuId: number): void {
    this.error = '';
    this.success = '';
    this.cdr.markForCheck();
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

  rolesDe(usuario: Usuario): RolChip[] | undefined {
    return usuario.SISU_ID != null ? this.rolesPorUsuario.get(usuario.SISU_ID) : undefined;
  }

  /** T10: names of the roles behind the "+N" chip, inactive ones marked. */
  resumenRoles(roles: RolChip[]): string {
    return 'Más roles: ' + roles.map((rol) => (rol.activo ? rol.nombre : `${rol.nombre} (inactivo)`)).join(', ');
  }

  /** T10: the e-mail split before "@" so a long address wraps there instead of widening the table. */
  partesCorreo(correo: string | null | undefined): [string, string] {
    const valor = correo ?? '';
    const arroba = valor.lastIndexOf('@');
    return arroba > 0 ? [valor.slice(0, arroba), valor.slice(arroba)] : [valor, ''];
  }

  /** T4b: the Permisos tab assigned or removed a role; refresh that user's chips. */
  alCambiarRoles(sisuId: number | undefined, roles: RolChip[]): void {
    if (sisuId == null) return;
    this.rolesPorUsuario.set(sisuId, roles);
    this.rolesPorUsuario = new Map(this.rolesPorUsuario);
    this.cdr.detectChanges();
  }

  /** The shared user as a row of the table, so the table highlights it. */
  get usuarioActual(): Usuario | null {
    return this.usuarios.find((u) => u.SISU_ID === this.usuarioActualId) ?? null;
  }

  /** A row clicked or opened to edit becomes the shared user. */
  seleccionarUsuarioActual(usuario: Usuario | Usuario[] | undefined): void {
    // single selection: PrimeNG types the selected row data as one row or an array.
    if (usuario && !Array.isArray(usuario) && usuario.SISU_ID != null) this.usuarioActualId = usuario.SISU_ID;
  }

  openNewForm(): void {
    this.selectedUsuario = null;
    this.isEditing = false;
    this.showForm = true;
    this.clearForm();
  }

  editUsuario(usuario: Usuario): void {
    this.seleccionarUsuarioActual(usuario);
    this.selectedUsuario = usuario;
    this.isEditing = true;
    this.showForm = true;
    // The row is shown at once: a slow reload (flaky DB link) must not leave the form blank.
    this.populateForm(usuario);
    this.valoresFila = this.valoresFormulario(usuario);
    const carga = ++this.cargaUsuario;

    // Paridad AS-IS: el viejo recarga el usuario por ID antes de editar.
    if (!usuario.SISU_ID) return;
    this.cargandoUsuario = true;
    this.authService.getUserbyId(usuario.SISU_ID).subscribe({
      next: (resultado: Usuario[]) => {
        if (carga !== this.cargaUsuario) return;
        if (resultado.length > 0) this.aplicarRecarga(resultado[0]);
        this.cargandoUsuario = false;
        this.cdr.markForCheck();
      },
      error: () => {
        if (carga !== this.cargaUsuario) return;
        this.cargandoUsuario = false;
        this.cdr.markForCheck();
      }
    });
  }

  private valoresFormulario(usuario: Usuario): Pick<UsuariosComponent, 'nombre' | 'apellido' | 'correo' | 'estado'> {
    return {
      nombre: usuario.SISU_NOMBRE || '',
      apellido: usuario.SISU_APELLIDO || '',
      correo: usuario.SISU_CORREO || '',
      estado: usuario.SISU_ESTADO ?? 1
    };
  }

  /** The reloaded user replaces only the fields the admin has not edited while it was loading. */
  private aplicarRecarga(usuario: Usuario): void {
    const fila = this.valoresFila;
    if (!fila) return;
    const recargado = this.valoresFormulario(usuario);
    if (this.nombre === fila.nombre) this.nombre = recargado.nombre;
    if (this.apellido === fila.apellido) this.apellido = recargado.apellido;
    if (this.correo === fila.correo) this.correo = recargado.correo;
    if (this.estado === fila.estado) this.estado = recargado.estado;
  }

  private populateForm(usuario: Usuario): void {
    ({ nombre: this.nombre, apellido: this.apellido, correo: this.correo, estado: this.estado } = this.valoresFormulario(usuario));
    this.password = '';
    this.confirmPassword = '';
  }

  closeForm(): void {
    this.showForm = false;
    this.selectedUsuario = null;
    this.clearForm();
  }

  clearForm(): void {
    this.cargandoUsuario = false;
    this.valoresFila = null;
    this.cargaUsuario++;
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
    // The user is still reloading by ID: saving now could overwrite newer data with the listed row.
    if (this.cargandoUsuario) return;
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
          this.cdr.markForCheck();
        },
        error: (err: any) => {
          this.error = err.error?.message || 'Error al actualizar usuario';
          this.loading = false;
          this.cdr.markForCheck();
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
          this.cdr.markForCheck();
        },
        error: (err: any) => {
          this.error = err.error?.message || 'Error al crear usuario';
          this.loading = false;
          this.cdr.markForCheck();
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

  /**
   * T10 (S4, RF-F5-6, D10): the three dates in one compact cell. Main line: last change (or creation when there is
   * none); second line: deactivation, else creation. Every date, in full, stays available on hover.
   */
  fechasDe(usuario: Usuario): FechasUsuario {
    const dia = (valor: string) => formatDate(valor, 'dd/MM/yyyy', 'en-US');
    const creacion = usuario.SISU_FECHA_CREACION;
    const cambio = usuario.SISU_FECHA_MODIFICACION;
    const desactivacion = usuario.SISU_FECHA_DESACTIVACION;
    const lineas = [
      cambio ? `Modificado ${dia(cambio)}` : creacion ? `Creado ${dia(creacion)}` : null,
      desactivacion ? `Desactivado ${dia(desactivacion)}` : cambio && creacion ? `Creado ${dia(creacion)}` : null
    ].filter((linea): linea is string => !!linea);
    const detalle = [`Creación: ${this.fecha(creacion)}`, `Último cambio: ${this.fecha(cambio)}`];
    if (this.fechaDesactivacion(usuario) !== '—') detalle.push(`Desactivación: ${this.fechaDesactivacion(usuario)}`);
    return { principal: lineas[0] ?? null, secundaria: lineas[1] ?? null, detalle: detalle.join('\n') };
  }

  /** T4b (L17): a superadmin row the caller may not change (marked by the server); the server refuses it anyway. */
  protegido(usuario: Usuario): boolean {
    return usuario.SISU_PROTEGIDO === 1;
  }

  // ---------- odd/tasks/politica-clave-parametrizable.md T2 (S5): accounts locked by failed passwords ----------

  /** Locked by failed passwords (SISU_BLOQUEADO = 1): it stays locked until someone unlocks it by hand. */
  bloqueado(usuario: Usuario): boolean {
    return usuario.SISU_BLOQUEADO === 1;
  }

  /**
   * "Desbloquear" is offered on locked rows the admin may change (a superadmin account is unlocked elsewhere), never on the
   * own account (odd/tasks/politica-clave-parametrizable.md L8: nobody unlocks themselves; the server answers 400).
   */
  puedeDesbloquear(usuario: Usuario): boolean {
    return !!usuario.SISU_ID && this.bloqueado(usuario) && !this.protegido(usuario) && usuario.SISU_ID !== this.authService.sisuIdSesion();
  }

  /** Unlock after a confirmation, only where {@link puedeDesbloquear} offers it. */
  desbloquear(usuario: Usuario): void {
    if (!usuario.SISU_ID || !this.puedeDesbloquear(usuario)) return;
    const sisuId = usuario.SISU_ID;

    this.confirmationService.confirm({
      header: 'Desbloquear cuenta',
      message: `¿Seguro que desea desbloquear la cuenta de ${usuario.SISU_NOMBRE} ${usuario.SISU_APELLIDO} (${usuario.SISU_CORREO})? `
        + 'Podrá volver a ingresar con su contraseña actual y el contador de intentos fallidos vuelve a cero. La acción queda registrada en la auditoría.',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Desbloquear',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-warn',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.confirmarDesbloqueo(sisuId)
    });
  }

  /** Runs from the dialog's `accept`: state changes are announced (zoneless app, see confirmarRestablecerSegundoFactor). */
  private confirmarDesbloqueo(sisuId: number): void {
    this.error = '';
    this.success = '';
    this.cdr.markForCheck();
    this.usuariosService.desbloquear(sisuId).subscribe({
      next: (respuesta) => {
        this.success = respuesta?.message || 'Usuario desbloqueado';
        this.loadUsuarios();
        this.cdr.detectChanges();
      },
      error: (err: any) => {
        this.error = (typeof err?.error?.message === 'string' && err.error.message) || 'No se pudo desbloquear la cuenta';
        this.cdr.detectChanges();
      }
    });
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
    this.cdr.markForCheck();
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
