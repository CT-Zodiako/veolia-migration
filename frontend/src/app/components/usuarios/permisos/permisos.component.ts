import { Component, ChangeDetectorRef, EventEmitter, Input, OnChanges, Output, SimpleChanges } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { CommonModule } from '@angular/common';
import { ConfirmationService } from 'primeng/api';
import { Observable, forkJoin } from 'rxjs';
import { CommonPrimeNgModules } from '../../../shared/primeng-imports';
import { AuthService, MenuCatalogItem } from '../../../services/auth.service';
import { Rol, RolDeUsuario, RolRespuesta, RolesService, mensajeErrorRoles } from '../../../services/roles.service';
import {
  CatalogoMenu,
  FilaEfectiva,
  MenuEfectivo,
  OrigenItem,
  construirCatalogo,
  describirOrigen,
  etiquetaOrigen,
  menuEfectivo,
  origenItem,
  seleccionDesdeItems,
  tieneRolActivo
} from '../../roles/roles-matriz';

interface PermisoMenuNode {
  id: number;
  label: string;
  children: PermisoMenuNode[];
}

interface SistemaPermisos {
  sistemaId: number;
  sistemaNombre: string;
  items: PermisoMenuNode[];
}

// One card of the grid: a top-level menu with children, or "General" holding the top-level options without children.
interface GrupoPermisos {
  key: string;
  label: string;
  opciones: PermisoMenuNode[];
}

interface UsuarioItem {
  id: number;
  nombre: string;
  correo: string;
  iniciales: string;
  busqueda: string;
}

/** Origin badge of a menu item: who grants it (active roles and/or the direct permission). */
interface OrigenOpcion {
  origen: OrigenItem;
  etiqueta: string;
  titulo: string;
}

const EFECTIVO_VACIO: MenuEfectivo = { sistemas: [], total: 0, ocultos: { cantidad: 0, sistemas: [] } };

function plural(n: number, singular: string, pluralTexto = `${singular}s`): string {
  return `${n} ${n === 1 ? singular : pluralTexto}`;
}

function normalizar(texto: string): string {
  return texto.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
}

@Component({
  selector: 'app-permisos',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules],
  templateUrl: './permisos.component.html',
  styleUrls: ['./permisos.component.css']
})
export class PermisosComponent implements OnChanges {
  /** User selected in the Gestión de Usuarios screen (any tab); this tab selects it too. */
  @Input() usuarioId: number | null = null;
  @Output() usuarioIdChange = new EventEmitter<number>();
  /** False while the tab is hidden: the shared user is applied (and loaded) only once the tab is opened. */
  @Input() activa = true;
  usuarios: any[] = [];
  selectedUsuarioId: number | null = null;
  sistemasPermisos: SistemaPermisos[] = [];
  loading = false;
  saving = false;
  error = '';
  success = '';
  busqueda = '';
  sistemaActivoId: number | null = null;

  // T4b (odd/tasks/roles.md L20): roles of the selected user, assigned and removed here through the roles API.
  // roles-prevalecen.md T2/T3 (S3-S5, S4 as rewritten by L14): while the user has an active role the switches of every
  // system show the role options, locked, and nothing is saved; without one they are the individual (direct)
  // permissions, saved by uptUserMenu.
  /** The user's roles after an assignment or removal, so the Usuarios table refreshes its chips. */
  @Output() rolesCambiados = new EventEmitter<{ sisuId: number; roles: RolDeUsuario[] }>();
  rolesUsuario: RolDeUsuario[] = [];
  roles: Rol[] = [];
  rolSeleccionado: number | null = null;
  rolesCargando = false;
  /** False until the user's roles were read: on a load error no "Sin roles" nor selector is shown. */
  rolesCargados = false;
  rolesProcesando = false;
  rolesError = '';
  rolesExito = '';
  efectivo: MenuEfectivo = EFECTIVO_VACIO;

  private catalog: MenuCatalogItem[] = [];
  private nodosPorId = new Map<number, PermisoMenuNode>();
  private selectedIds = new Set<number>();
  private loadedIds = new Set<number>();
  private gruposPorSistema = new Map<number, GrupoPermisos[]>();
  private catalogoRoles: CatalogoMenu = construirCatalogo([]);
  private sistemasAsignados: Set<number> | null = null;
  /** Leaf id -> names of the active roles of the user that grant it. */
  private rolesPorItem = new Map<number, string[]>();
  /** S4/S5: the user has an active role, so the role prevails in every system and no switch is editable. */
  rolManda = false;

  constructor(
    private authService: AuthService,
    private readonly cdr: ChangeDetectorRef,
    private rolesService: RolesService,
    private confirmationService: ConfirmationService
  ) {
    this.loadUsuarios();
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['usuarioId'] || changes['activa']) this.aplicarUsuarioCompartido();
  }

  loadUsuarios(): void {
    this.authService.getAllUsers().subscribe({
      next: (usuarios: any[]) => {
        this.usuarios = usuarios;
        this.aplicarUsuarioCompartido();
        this.cdr.detectChanges();
      },
      error: (err: any) => {
        this.error = err.error?.message || 'Error al cargar usuarios';
        this.cdr.detectChanges();
      }
    });
  }

  cargarPermisos(): void {
    if (!this.selectedUsuarioId) return;

    const correo = this.usuarios.find(u => u.SISU_ID === this.selectedUsuarioId)?.SISU_CORREO;
    if (!correo) {
      this.error = 'No se encontró el correo del usuario seleccionado';
      return;
    }

    this.loading = true;
    this.error = '';
    this.success = '';
    this.sistemasPermisos = [];
    this.gruposPorSistema.clear();
    this.sistemaActivoId = null;
    this.cargarRoles(this.selectedUsuarioId);

    forkJoin({
      permittedIds: this.authService.getMenuUserOptions(this.selectedUsuarioId),
      catalog: this.authService.getMenuCatalog(),
      sistemasUsuario: this.authService.getSistemasPorUsuario(correo)
    }).subscribe({
      next: ({ permittedIds, catalog, sistemasUsuario }) => {
        this.catalog = catalog || [];
        this.selectedIds = new Set(permittedIds || []);
        const sistemasAsignados = new Set((sistemasUsuario?.asignados || []).map(s => s.SIST_ID));
        this.sistemasPermisos = this.buildSistemasPermisos(this.catalog)
          .filter(sistema => sistemasAsignados.has(sistema.sistemaId));
        this.loadedIds = new Set(this.selectedIds);
        this.sistemaActivoId = this.sistemasPermisos[0]?.sistemaId ?? null;
        this.catalogoRoles = construirCatalogo(this.catalog);
        this.sistemasAsignados = sistemasAsignados;
        this.recalcularRoles();
        this.loading = false;
        this.cdr.detectChanges();
      },
      error: (err: any) => {
        this.error = err.error?.message || 'Error al cargar los permisos del usuario';
        this.loading = false;
        this.cdr.detectChanges();
      }
    });
  }

  get usuarioOptions(): { label: string; value: number }[] {
    return this.usuarios.map(u => ({
      label: `${u.SISU_NOMBRE} ${u.SISU_APELLIDO} (${u.SISU_CORREO})`,
      value: u.SISU_ID
    }));
  }

  get usuarioSeleccionadoNombre(): string {
    const u = this.usuarios.find(u => u.SISU_ID === this.selectedUsuarioId);
    return u ? `${u.SISU_NOMBRE} ${u.SISU_APELLIDO}` : '';
  }

  get usuarioSeleccionado(): UsuarioItem | undefined {
    return this.usuariosLista.find(u => u.id === this.selectedUsuarioId);
  }

  get usuariosLista(): UsuarioItem[] {
    return this.usuarios.map(u => {
      const nombre = `${u.SISU_NOMBRE ?? ''} ${u.SISU_APELLIDO ?? ''}`.trim();
      const correo = u.SISU_CORREO ?? '';
      const iniciales = nombre.split(/\s+/).filter(Boolean).slice(0, 2).map(p => p[0]).join('').toUpperCase();
      return { id: u.SISU_ID, nombre, correo, iniciales, busqueda: normalizar(`${nombre} (${correo})`) };
    });
  }

  get usuariosFiltrados(): UsuarioItem[] {
    const term = normalizar(this.busqueda.trim());
    return term ? this.usuariosLista.filter(u => u.busqueda.includes(term)) : this.usuariosLista;
  }

  seleccionarUsuario(id: number): void {
    if (this.selectedUsuarioId === id && (this.loading || this.sistemasPermisos.length > 0)) return;
    this.selectedUsuarioId = id;
    this.usuarioIdChange.emit(id);
    this.cargarPermisos();
  }

  /** Selects the user chosen in another tab and filters the list to it so it stays in view. */
  private aplicarUsuarioCompartido(): void {
    if (!this.activa) return;
    const usuario = this.usuariosLista.find(u => u.id === this.usuarioId);
    if (!usuario || usuario.id === this.selectedUsuarioId) return;
    this.busqueda = usuario.correo || usuario.nombre;
    this.seleccionarUsuario(usuario.id);
  }

  get sistemaActivo(): SistemaPermisos | undefined {
    return this.sistemasPermisos.find(s => s.sistemaId === this.sistemaActivoId) ?? this.sistemasPermisos[0];
  }

  seleccionarSistema(sistemaId: number): void {
    this.sistemaActivoId = sistemaId;
  }

  gruposDe(sistema: SistemaPermisos): GrupoPermisos[] {
    let grupos = this.gruposPorSistema.get(sistema.sistemaId);
    if (!grupos) {
      grupos = sistema.items
        .filter(item => item.children.length > 0)
        .map(item => ({ key: `menu-${item.id}`, label: item.label, opciones: item.children }));
      const generales = sistema.items.filter(item => item.children.length === 0);
      if (generales.length > 0) {
        grupos.push({ key: 'general', label: 'General', opciones: generales });
      }
      this.gruposPorSistema.set(sistema.sistemaId, grupos);
    }
    return grupos;
  }

  isGrupoSeleccionado(grupo: GrupoPermisos): boolean {
    const total = this.contarTotal(grupo.opciones);
    return total > 0 && this.contarSeleccionados(grupo.opciones) === total;
  }

  isGrupoParcial(grupo: GrupoPermisos): boolean {
    const seleccionados = this.contarSeleccionados(grupo.opciones);
    return seleccionados > 0 && seleccionados < this.contarTotal(grupo.opciones);
  }

  toggleGrupo(grupo: GrupoPermisos): void {
    this.toggleNodos(grupo.opciones);
  }

  // A row with children is "on" when all its leaves are; toggling it sets the whole subtree.
  isOpcionSeleccionada(nodo: PermisoMenuNode): boolean {
    return nodo.children.length === 0 ? this.marcado(nodo.id) : this.isGrupoSeleccionado({ key: '', label: '', opciones: nodo.children });
  }

  toggleOpcion(nodo: PermisoMenuNode): void {
    if (nodo.children.length === 0) {
      this.toggleMenuItem(nodo.id);
    } else {
      this.toggleNodos(nodo.children);
    }
  }

  get cambiosPendientes(): number {
    return this.sistemasEditables
      .flatMap(sistema => this.collectAllLeafIds(sistema.items))
      .filter(id => this.selectedIds.has(id) !== this.loadedIds.has(id)).length;
  }

  get cambiosTexto(): string {
    const n = this.cambiosPendientes;
    if (n === 0) return 'Sin cambios';
    return n === 1 ? '1 cambio sin guardar' : `${n} cambios sin guardar`;
  }

  descartar(): void {
    this.selectedIds = new Set(this.loadedIds);
  }

  contarSeleccionados(items: PermisoMenuNode[]): number {
    return this.collectAllLeafIds(items).filter(id => this.marcado(id)).length;
  }

  contarTotal(items: PermisoMenuNode[]): number {
    return this.collectAllLeafIds(items).length;
  }

  marcarTodos(sistema: SistemaPermisos, marcar: boolean): void {
    const ids = this.collectAllLeafIds(sistema.items);
    for (const id of ids) {
      if (marcar) {
        this.selectedIds.add(id);
      } else {
        this.selectedIds.delete(id);
      }
    }
  }

  isPartiallySelected(menuId: number): boolean {
    const ids = this.collectDescendantIds(menuId);
    if (ids.length === 0) return false;
    const seleccionados = ids.filter(id => this.marcado(id)).length;
    return seleccionados > 0 && seleccionados < ids.length;
  }

  toggleMenuItem(menuId: number): void {
    const ids = this.collectDescendantIds(menuId);
    if (ids.length === 0) {
      ids.push(menuId);
    }

    const allSelected = ids.every(id => this.selectedIds.has(id));
    if (allSelected) {
      for (const id of ids) {
        this.selectedIds.delete(id);
      }
    } else {
      for (const id of ids) {
        this.selectedIds.add(id);
      }
    }
  }

  isSelected(menuId: number): boolean {
    const ids = this.collectDescendantIds(menuId);
    if (ids.length === 0) {
      return this.marcado(menuId);
    }
    return ids.every(id => this.marcado(id));
  }

  /** S5: nothing is saved while the user has an active role (the API refuses every system then). */
  guardar(): void {
    const sistemas = this.sistemasEditables;
    if (!this.selectedUsuarioId || sistemas.length === 0) return;

    this.saving = true;
    this.error = '';
    this.success = '';

    const llamadas = sistemas.map(sistema =>
      this.authService.uptUserMenu(this.selectedUsuarioId!, this.collectIdsParaGuardar(sistema.items), sistema.sistemaId));

    forkJoin(llamadas).subscribe({
      next: () => {
        // Legacy AuthService.js:306.
        this.success = 'Opciones Asignadas Correctamente';
        this.loadedIds = new Set(this.selectedIds);
        this.recalcularRoles();
        this.saving = false;
        this.cdr.detectChanges();
      },
      error: (err: any) => {
        this.error = err.error?.message || 'Error al guardar los permisos';
        this.saving = false;
        // S5: 409 = the user has an active role (e.g. assigned meanwhile by another admin): read it again.
        if (err?.status === 409) this.recargarRolesUsuario(this.selectedUsuarioId!);
        this.cdr.detectChanges();
      }
    });
  }

  /** Active roles the user does not hold yet (an inactive role cannot be assigned: the server answers 400). */
  get rolesAsignables(): Rol[] {
    const asignados = new Set(this.rolesUsuario.map(r => r.id));
    return this.roles.filter(r => r.activo && !asignados.has(r.id));
  }

  get rolesCantidadTexto(): string {
    return `${plural(this.rolesUsuario.length, 'asignado')} · puede tener varios`;
  }

  get efectivoTexto(): string {
    return plural(this.efectivo.total, 'ítem efectivo', 'ítems efectivos');
  }

  get ocultosTexto(): string {
    const { cantidad, sistemas } = this.efectivo.ocultos;
    const nombres = sistemas.join(', ');
    const cola = sistemas.length === 1 ? 'sistema que no tiene asignado' : 'sistemas que no tiene asignados';
    return cantidad === 1
      ? `1 ítem de sus roles no se muestra: es de ${nombres}, ${cola}.`
      : `${cantidad} ítems de sus roles no se muestran: son de ${nombres}, ${cola}.`;
  }

  itemsRolTexto(rol: RolDeUsuario): string {
    return rol.activo ? plural(seleccionDesdeItems(this.catalogoRoles, rol.items).hojas.size, 'ítem') : 'Inactivo · no otorga acceso';
  }

  /**
   * Origin of a leaf (S3): with an active role, its active roles only; without one, the individual switch as it is
   * now. Null when nothing grants it.
   */
  origenDe(nodo: PermisoMenuNode): OrigenOpcion | null {
    if (nodo.children.length > 0) return null;
    const roles = this.rolesPorItem.get(nodo.id) ?? [];
    const origen = origenItem(this.rolManda && roles.length > 0, !this.rolManda && this.selectedIds.has(nodo.id));
    return origen ? { origen, etiqueta: etiquetaOrigen(origen, roles), titulo: describirOrigen(origen, roles) } : null;
  }

  cargarRoles(sisuId: number): void {
    this.rolesUsuario = [];
    this.roles = [];
    this.rolSeleccionado = null;
    this.rolesError = '';
    this.rolesExito = '';
    this.rolesCargando = true;
    this.rolesCargados = false;
    this.recalcularRoles();
    forkJoin({ rolesUsuario: this.rolesService.rolesDeUsuario(sisuId), roles: this.rolesService.listar() }).subscribe({
      next: ({ rolesUsuario, roles }) => {
        if (sisuId !== this.selectedUsuarioId) return;
        this.rolesUsuario = rolesUsuario ?? [];
        this.roles = roles ?? [];
        this.rolesCargando = false;
        this.rolesCargados = true;
        this.recalcularRoles();
        this.cdr.detectChanges();
      },
      error: (err: unknown) => {
        if (sisuId !== this.selectedUsuarioId) return;
        this.rolesCargando = false;
        this.rolesError = mensajeErrorRoles(err, 'No se pudieron cargar los roles del usuario');
        this.cdr.detectChanges();
      }
    });
  }

  /** roles-prevalecen S2/S4: the server turns off every individual permission outside the user's roles, in all systems. */
  asignarRol(): void {
    const sisuId = this.selectedUsuarioId;
    const rolId = this.rolSeleccionado;
    if (!sisuId || rolId === null) return;
    const nombre = this.roles.find(r => r.id === rolId)?.nombre ?? '';
    const usuario = this.usuarioSeleccionadoNombre;
    this.confirmationService.confirm({
      header: 'Asignar rol',
      message: `¿Seguro que desea asignar el rol «${nombre}» a ${usuario}? Con un rol activo manda el rol en todos los sistemas: `
        + `se desactivarán todos los permisos individuales de ${usuario} que no sean opciones de sus roles, en todos los sistemas, `
        + 'y no vuelven aunque después se le retire el rol.',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Asignar rol',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicarCambioRol(sisuId, this.rolesService.asignar(sisuId, rolId), 'No se pudo asignar el rol')
    });
  }

  /**
   * roles-prevalecen S2/S3: removing a role does not restore the individual permissions turned off when it was
   * assigned; the dialog says so and counts the effective items the user loses without it.
   */
  retirarRol(rol: RolDeUsuario): void {
    const sisuId = this.selectedUsuarioId;
    if (!sisuId) return;
    const despues = new Set(this.filasEfectivas(this.menuEfectivoDe(this.rolesUsuario.filter(r => r.id !== rol.id))).map(f => f.id));
    const exclusivos = this.filasEfectivas(this.efectivo).filter(f => !despues.has(f.id)).length;
    const perdida = exclusivos
      ? ` Dejará de ver ${plural(exclusivos, 'ítem')} que solo le daba este rol desde su próximo inicio de sesión o consulta de menú.`
      : ' Ningún ítem depende solo de este rol.';
    this.confirmationService.confirm({
      header: 'Retirar rol',
      message: `¿Seguro que desea retirar el rol «${rol.nombre}» a ${this.usuarioSeleccionadoNombre}?${perdida} `
        + 'Retirar el rol no devuelve los permisos individuales que se desactivaron al asignarlo.',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Retirar rol',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicarCambioRol(sisuId, this.rolesService.retirar(sisuId, rol.id), 'No se pudo retirar el rol')
    });
  }

  /**
   * Runs from the confirmation dialog's `accept` (a listener of the dialog's view, not of this one) and from the API
   * answer. The app is zoneless (main.ts, Angular 21 default), so each state change here is announced with
   * markForCheck; otherwise this view stays stale and the dev-mode check throws NG0100 (bug report 2026-11-30).
   */
  private aplicarCambioRol(sisuId: number, cambio: Observable<RolRespuesta>, porDefecto: string): void {
    this.rolesProcesando = true;
    this.rolesError = '';
    this.rolesExito = '';
    this.cdr.markForCheck();
    cambio.subscribe({
      next: respuesta => {
        this.rolesProcesando = false;
        this.rolesExito = respuesta?.message ?? '';
        this.rolSeleccionado = null;
        this.cdr.markForCheck();
        this.recargarRolesUsuario(sisuId);
      },
      error: (err: unknown) => {
        this.rolesProcesando = false;
        this.rolesError = mensajeErrorRoles(err, porDefecto);
        this.cdr.detectChanges();
      }
    });
  }

  /**
   * After an assignment or removal: the user's roles and individual permissions again (the server may have turned
   * some off, roles-prevalecen S2; unsaved switch changes are dropped), the effective view, and the Usuarios chips.
   */
  private recargarRolesUsuario(sisuId: number): void {
    forkJoin({
      roles: this.rolesService.rolesDeUsuario(sisuId),
      permitidos: this.authService.getMenuUserOptions(sisuId)
    }).subscribe({
      next: ({ roles, permitidos }) => {
        if (sisuId !== this.selectedUsuarioId) return;
        this.rolesUsuario = roles ?? [];
        this.loadedIds = new Set(permitidos ?? []);
        this.selectedIds = new Set(this.loadedIds);
        this.recalcularRoles();
        this.rolesCambiados.emit({ sisuId, roles: this.rolesUsuario });
        this.cdr.detectChanges();
      },
      error: (err: unknown) => {
        this.rolesError = mensajeErrorRoles(err, 'No se pudieron recargar los roles del usuario');
        this.cdr.detectChanges();
      }
    });
  }

  private recalcularRoles(): void {
    this.rolManda = tieneRolActivo(this.rolesUsuario);
    const porRol = menuEfectivo(this.catalogoRoles, this.rolesUsuario, [], null);
    this.rolesPorItem = new Map(this.filasEfectivas(porRol).map(f => [
      f.id,
      this.rolesUsuario.filter(r => f.rolesActivos.includes(r.id)).map(r => r.nombre)
    ]));
    this.efectivo = this.menuEfectivoDe(this.rolesUsuario);
  }

  /**
   * roles-prevalecen S3/S4: what the server grants right now with these roles: with an active role, only the active
   * roles' options (in every system); without one, the SAVED individual permissions.
   */
  private menuEfectivoDe(roles: readonly RolDeUsuario[]): MenuEfectivo {
    return menuEfectivo(this.catalogoRoles, roles, [...this.loadedIds], this.sistemasAsignados);
  }

  private filasEfectivas(efectivo: MenuEfectivo): FilaEfectiva[] {
    return efectivo.sistemas.flatMap(s => s.grupos.flatMap(g => g.filas));
  }

  /** A switch is on: the role options while a role prevails (S3/S4), else the individual permission. */
  private marcado(id: number): boolean {
    return this.rolManda ? this.rolesPorItem.has(id) : this.selectedIds.has(id);
  }

  /** The assigned systems whose individual permissions can be edited and saved (S5): none while a role prevails. */
  private get sistemasEditables(): SistemaPermisos[] {
    return this.rolManda ? [] : this.sistemasPermisos;
  }

  private toggleNodos(nodos: PermisoMenuNode[]): void {
    const hojas = this.collectAllLeafIds(nodos);
    const todos: number[] = [];
    this.collectIds(nodos, todos);
    const marcar = !hojas.every(id => this.selectedIds.has(id));
    for (const id of todos) {
      if (marcar) {
        this.selectedIds.add(id);
      } else {
        this.selectedIds.delete(id);
      }
    }
  }

  private collectDescendantIds(menuId: number): number[] {
    const item = this.nodosPorId.get(menuId);
    if (!item || item.children.length === 0) {
      return [];
    }
    const ids: number[] = [];
    this.collectIds(item.children, ids);
    return ids;
  }

  private collectIds(items: PermisoMenuNode[], ids: number[]): void {
    for (const item of items) {
      ids.push(item.id);
      if (item.children.length > 0) {
        this.collectIds(item.children, ids);
      }
    }
  }

  // Legacy MenuxUsuario.vue:52 (treeselect ALL_WITH_INDETERMINATE): checked leaves plus every checked or
  // partially checked parent; MenuService.js:663 needs the parent MENU_ID to show the group.
  private collectIdsParaGuardar(items: PermisoMenuNode[]): number[] {
    const ids: number[] = [];
    const walk = (nodos: PermisoMenuNode[]): void => {
      for (const nodo of nodos) {
        if (nodo.children.length === 0) {
          if (this.selectedIds.has(nodo.id)) ids.push(nodo.id);
          continue;
        }
        const antes = ids.length;
        walk(nodo.children);
        if (ids.length > antes) ids.push(nodo.id);
      }
    };
    walk(items);
    return ids;
  }

  private collectAllLeafIds(items: PermisoMenuNode[]): number[] {
    const ids: number[] = [];
    const walk = (nodos: PermisoMenuNode[]): void => {
      for (const nodo of nodos) {
        if (nodo.children.length === 0) {
          ids.push(nodo.id);
        } else {
          walk(nodo.children);
        }
      }
    };
    walk(items);
    return ids;
  }

  private buildSistemasPermisos(catalog: MenuCatalogItem[]): SistemaPermisos[] {
    this.nodosPorId = new Map(catalog.map(item => [item.id, { id: item.id, label: item.label, children: [] }]));

    const grupos = new Map<number, SistemaPermisos>();

    for (const item of catalog) {
      const nodo = this.nodosPorId.get(item.id)!;
      const padre = item.parentId != null ? this.nodosPorId.get(item.parentId) : undefined;

      if (padre) {
        padre.children.push(nodo);
        continue;
      }

      if (!grupos.has(item.sistemaId)) {
        grupos.set(item.sistemaId, {
          sistemaId: item.sistemaId,
          sistemaNombre: item.sistemaNombre || 'Sin sistema',
          items: []
        });
      }
      grupos.get(item.sistemaId)!.items.push(nodo);
    }

    return Array.from(grupos.values()).sort((a, b) => a.sistemaNombre.localeCompare(b.sistemaNombre));
  }
}
