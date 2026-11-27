import { ChangeDetectorRef, Component, EventEmitter, HostListener, Input, OnChanges, Output } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ConfirmationService } from 'primeng/api';
import { Observable, catchError, forkJoin, of } from 'rxjs';
import { CommonPrimeNgModules } from '../../../shared/primeng-imports';
import { AuthService, Usuario } from '../../../services/auth.service';
import { Rol, RolDeUsuario, RolRespuesta, RolesService, mensajeErrorRoles } from '../../../services/roles.service';
import { CatalogoMenu, FilaEfectiva, MenuEfectivo, construirCatalogo, menuEfectivo, seleccionDesdeItems } from '../../roles/roles-matriz';

function plural(n: number, singular: string, pluralTexto = `${singular}s`): string {
  return `${n} ${n === 1 ? singular : pluralTexto}`;
}

/**
 * "Roles y accesos" side panel of the Usuarios screen (odd/tasks/roles.md T4; S1 RF-F1-7/8, S3 D1, S5 artboard
 * design/roles/03-tarjetas-matriz.html). Shows the roles of a user (assign / remove through the roles API; the
 * server answers 403 for a superadmin target changed by a non-superadmin and its message is shown as is) and the
 * effective menu in columns: one per role, the direct permission and the origin (Rol / Directo / Ambos). Direct
 * permissions are read from the Permisos tab endpoint (getMenuUserOptions) and never written here: they are still
 * edited in the Permisos tab. Removing a role never removes direct permissions (S2).
 */
@Component({
  selector: 'app-roles-usuario-panel',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules],
  templateUrl: './roles-usuario-panel.component.html',
  styleUrls: ['./roles-usuario-panel.component.css']
})
export class RolesUsuarioPanelComponent implements OnChanges {
  @Input({ required: true }) usuario!: Usuario;
  @Output() cerrar = new EventEmitter<void>();
  /** The user's roles after an assignment or removal, so the Usuarios table refreshes its chips. */
  @Output() rolesCambiados = new EventEmitter<RolDeUsuario[]>();

  rolesUsuario: RolDeUsuario[] = [];
  roles: Rol[] = [];
  catalogo: CatalogoMenu = construirCatalogo([]);
  directos: number[] = [];
  sistemasAsignados: Set<number> | null = null;
  sistemasNombres: string[] = [];
  efectivo: MenuEfectivo = { sistemas: [], total: 0, ocultos: { cantidad: 0, sistemas: [] } };

  rolSeleccionado: number | null = null;
  cargando = false;
  procesando = false;
  error = '';
  exito = '';

  constructor(
    private rolesService: RolesService,
    private authService: AuthService,
    private confirmationService: ConfirmationService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnChanges(): void {
    this.exito = '';
    this.cargar();
  }

  @HostListener('document:keydown.escape')
  alPresionarEscape(): void {
    // A confirmation dialog on top handles its own Escape.
    if (document.querySelector('.p-confirmdialog')) return;
    this.cerrar.emit();
  }

  get nombreCompleto(): string {
    return `${this.usuario?.SISU_NOMBRE ?? ''} ${this.usuario?.SISU_APELLIDO ?? ''}`.trim();
  }

  get iniciales(): string {
    return this.nombreCompleto.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]).join('').toUpperCase();
  }

  /** Active roles the user does not hold yet (an inactive role cannot be assigned: the server answers 400). */
  get rolesAsignables(): Rol[] {
    const asignados = new Set(this.rolesUsuario.map((r) => r.id));
    return this.roles.filter((r) => r.activo && !asignados.has(r.id));
  }

  get efectivoTexto(): string {
    return plural(this.efectivo.total, 'ítem efectivo', 'ítems efectivos');
  }

  get ocultosTexto(): string {
    const { cantidad, sistemas } = this.efectivo.ocultos;
    const nombres = sistemas.join(', ');
    return cantidad === 1
      ? `1 ítem de sus roles no se muestra: es de ${nombres}, ${sistemas.length === 1 ? 'sistema que no tiene asignado' : 'sistemas que no tiene asignados'}.`
      : `${cantidad} ítems de sus roles no se muestran: son de ${nombres}, ${sistemas.length === 1 ? 'sistema que no tiene asignado' : 'sistemas que no tiene asignados'}.`;
  }

  itemsTexto(rol: RolDeUsuario): string {
    return rol.activo ? plural(seleccionDesdeItems(this.catalogo, rol.items).hojas.size, 'ítem') : 'Inactivo · no otorga acceso';
  }

  celdaRol(fila: FilaEfectiva, rol: RolDeUsuario): 'si' | 'inactivo' | 'no' {
    if (fila.rolesActivos.includes(rol.id)) return 'si';
    return fila.roles.includes(rol.id) ? 'inactivo' : 'no';
  }

  tituloOrigen(fila: FilaEfectiva): string {
    const nombres = this.rolesUsuario.filter((r) => fila.rolesActivos.includes(r.id)).map((r) => r.nombre).join(', ');
    if (fila.origen === 'Directo') return 'Permiso directo del usuario';
    if (fila.origen === 'Rol') return `Otorgado por ${fila.rolesActivos.length > 1 ? 'los roles' : 'el rol'}: ${nombres}`;
    return `Otorgado por ${nombres} y también como permiso directo`;
  }

  cargar(): void {
    const sisuId = this.usuario?.SISU_ID;
    if (!sisuId) return;
    this.cargando = true;
    this.error = '';
    forkJoin({
      rolesUsuario: this.rolesService.rolesDeUsuario(sisuId),
      roles: this.rolesService.listar(),
      catalogo: this.authService.getMenuCatalog(),
      directos: this.authService.getMenuUserOptions(sisuId),
      // Same source as the Permisos tab; without it every system is shown.
      sistemas: this.usuario.SISU_CORREO
        ? this.authService.getSistemasPorUsuario(this.usuario.SISU_CORREO).pipe(catchError(() => of(null)))
        : of(null)
    }).subscribe({
      next: ({ rolesUsuario, roles, catalogo, directos, sistemas }) => {
        this.rolesUsuario = rolesUsuario ?? [];
        this.roles = roles ?? [];
        this.catalogo = construirCatalogo(catalogo ?? []);
        this.directos = (directos ?? []).map(Number);
        const asignados = sistemas?.asignados ?? null;
        this.sistemasAsignados = asignados ? new Set(asignados.map((s) => s.SIST_ID)) : null;
        this.sistemasNombres = (asignados ?? []).map((s) => s.SIST_NOMBRE);
        this.efectivo = menuEfectivo(this.catalogo, this.rolesUsuario, this.directos, this.sistemasAsignados);
        if (this.rolSeleccionado !== null && !this.rolesAsignables.some((r) => r.id === this.rolSeleccionado)) {
          this.rolSeleccionado = null;
        }
        this.cargando = false;
        this.cdr.markForCheck();
      },
      error: (err: unknown) => {
        this.cargando = false;
        this.error = mensajeErrorRoles(err, 'No se pudieron cargar los roles y accesos del usuario');
        this.cdr.markForCheck();
      }
    });
  }

  asignar(): void {
    const sisuId = this.usuario?.SISU_ID;
    if (!sisuId || this.rolSeleccionado === null) return;
    this.aplicar(this.rolesService.asignar(sisuId, this.rolSeleccionado), 'No se pudo asignar el rol');
  }

  /** S2: removing a role keeps the direct permissions; the dialog says so and counts the items only that role gave. */
  retirar(rol: RolDeUsuario): void {
    const sisuId = this.usuario?.SISU_ID;
    if (!sisuId) return;
    const exclusivos = rol.activo
      ? this.efectivo.sistemas.flatMap((s) => s.grupos.flatMap((g) => g.filas))
        .filter((f) => !f.directo && f.rolesActivos.length === 1 && f.rolesActivos[0] === rol.id).length
      : 0;
    const perdida = exclusivos
      ? ` Dejará de ver ${plural(exclusivos, 'ítem')} que solo le daba este rol desde su próximo inicio de sesión o consulta de menú.`
      : ' Ningún ítem depende solo de este rol.';
    this.confirmationService.confirm({
      header: 'Retirar rol',
      message: `¿Seguro que desea retirar el rol «${rol.nombre}» a ${this.nombreCompleto}?${perdida} Sus permisos directos se mantienen.`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Retirar rol',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.rolesService.retirar(sisuId, rol.id), 'No se pudo retirar el rol')
    });
  }

  private aplicar(cambio: Observable<RolRespuesta>, porDefecto: string): void {
    this.procesando = true;
    this.error = '';
    this.exito = '';
    cambio.subscribe({
      next: (respuesta) => {
        this.procesando = false;
        this.exito = respuesta?.message ?? '';
        this.rolSeleccionado = null;
        this.recargarYAvisar();
      },
      error: (err: unknown) => {
        this.procesando = false;
        this.error = mensajeErrorRoles(err, porDefecto);
        this.cdr.markForCheck();
      }
    });
  }

  private recargarYAvisar(): void {
    const sisuId = this.usuario?.SISU_ID;
    if (!sisuId) return;
    this.rolesService.rolesDeUsuario(sisuId).subscribe({
      next: (roles) => {
        this.rolesUsuario = roles ?? [];
        this.efectivo = menuEfectivo(this.catalogo, this.rolesUsuario, this.directos, this.sistemasAsignados);
        this.rolesCambiados.emit(this.rolesUsuario);
        this.cdr.markForCheck();
      },
      error: (err: unknown) => {
        this.error = mensajeErrorRoles(err, 'No se pudieron recargar los roles del usuario');
        this.cdr.markForCheck();
      }
    });
  }
}
