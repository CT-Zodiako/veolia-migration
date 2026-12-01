import { ChangeDetectorRef, Component, HostListener, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ConfirmationService } from 'primeng/api';
import { Observable, concat, forkJoin, of, switchMap, tap, toArray, catchError, EMPTY } from 'rxjs';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { AuthService, MenuCatalogItem } from '../../services/auth.service';
import { Rol, RolDetalle, RolRespuesta, RolesService, mensajeErrorRoles, normalizarNombreRol } from '../../services/roles.service';
import {
  CatalogoMenu,
  CoberturaSistema,
  EstadoGrupo,
  GrupoMenu,
  HojaMenu,
  SistemaMenu,
  alternarGrupo,
  cobertura,
  coincide,
  construirCatalogo,
  diferencias,
  estadoGrupo,
  itemsParaGuardar,
  seleccionDesdeItems
} from './roles-matriz';

/** A listed role with its editable selection: leaves of the catalog plus the ids outside it (kept on save). */
export interface RolVista {
  rol: Rol;
  hojas: Set<number>;
  otros: number[];
  cobertura: CoberturaSistema[];
  busqueda: string;
}

type Vista = 'tarjetas' | 'matriz';
type FiltroEstado = 'todos' | 'activos' | 'inactivos';

const NOMBRE_OBLIGATORIO = 'El nombre del rol es obligatorio';
const NOMBRE_DUPLICADO = 'Ya existe un rol con ese nombre';

function plural(n: number, singular: string, pluralTexto = `${singular}s`): string {
  return `${n} ${n === 1 ? singular : pluralTexto}`;
}

/**
 * F1 Configuración › Roles (docs/requerimientos-seguridad-accesos.md §3 RF-F1-1..6, RF-F1-9, RF-F1-10;
 * odd/tasks/roles.md T4, S1, S3, S5 — artboard design/roles/03-tarjetas-matriz.html). Role cards with their state,
 * assigned users, menu items and coverage per system; a roles × menu-items matrix (several roles at once, saved per
 * role); create/edit in a side panel with the AUGE_MENU tree; deactivate/reactivate/delete rules. Admin only: the
 * API answers 403 to anyone else and the screen shows the denial. The server decides (duplicate names 409, role in
 * use 409, validation 400) and its message is shown as is.
 */
@Component({
  selector: 'app-roles',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules],
  templateUrl: './roles.component.html',
  styleUrls: ['./roles.component.css']
})
export class RolesComponent implements OnInit {
  roles: RolVista[] = [];
  catalogo: CatalogoMenu = construirCatalogo([]);
  cargando = false;
  error = '';
  exito = '';
  accesoDenegado = false;
  procesando = false;

  vista: Vista = 'tarjetas';
  busqueda = '';
  filtroEstado: FiltroEstado = 'todos';

  // Matrix: pending selection per role id; systems expanded.
  matriz = new Map<number, Set<number>>();
  sistemasAbiertos = new Set<number>();
  guardandoMatriz = false;

  // Create / edit side panel.
  formularioAbierto = false;
  formRol: RolVista | null = null;
  formNombre = '';
  formDescripcion = '';
  formHojas = new Set<number>();
  formOtros: number[] = [];
  formTocado = false;
  formError = '';
  formBusqueda = '';
  formSistemasAbiertos = new Set<number>();
  guardandoFormulario = false;

  constructor(
    private rolesService: RolesService,
    private authService: AuthService,
    private confirmationService: ConfirmationService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.cargar();
  }

  // ---------- carga ----------

  cargar(): void {
    this.cargando = true;
    this.error = '';
    this.accesoDenegado = false;
    forkJoin({ roles: this.rolesService.listar(), catalogo: this.authService.getMenuCatalog() }).pipe(
      switchMap(({ roles, catalogo }) => {
        const lista = roles ?? [];
        const detalles$: Observable<RolDetalle[]> = lista.length
          ? forkJoin(lista.map((r) => this.rolesService.obtener(r.id)))
          : of([]);
        return detalles$.pipe(switchMap((detalles) => of({ lista, detalles, catalogo: catalogo ?? [] })));
      })
    ).subscribe({
      next: ({ lista, detalles, catalogo }) => {
        this.aplicarDatos(lista, detalles, catalogo);
        this.cargando = false;
        this.cdr.markForCheck();
      },
      error: (err: unknown) => {
        this.cargando = false;
        this.roles = [];
        this.accesoDenegado = (err as { status?: number })?.status === 403;
        this.error = mensajeErrorRoles(err, 'No se pudieron cargar los roles');
        this.cdr.markForCheck();
      }
    });
  }

  private aplicarDatos(lista: Rol[], detalles: RolDetalle[], catalogoItems: MenuCatalogItem[]): void {
    this.catalogo = construirCatalogo(catalogoItems);
    const itemsPorRol = new Map(detalles.map((d) => [d.id, d.items ?? []]));
    this.roles = lista.map((rol) => this.vistaDe(rol, itemsPorRol.get(rol.id) ?? []));
    if (!this.sistemasAbiertos.size && this.catalogo.sistemas.length) {
      this.sistemasAbiertos.add(this.catalogo.sistemas[0].id);
    }
    this.reiniciarMatriz();
  }

  private vistaDe(rol: Rol, items: number[]): RolVista {
    const { hojas, otros } = seleccionDesdeItems(this.catalogo, items);
    const etiquetas = this.catalogo.sistemas
      .flatMap((s) => s.grupos.flatMap((g) => g.hojas.filter((h) => hojas.has(h.id)).map((h) => h.label)));
    return {
      rol,
      hojas,
      otros,
      cobertura: cobertura(this.catalogo, hojas),
      busqueda: [rol.nombre, rol.descripcion ?? '', ...etiquetas].join(' ')
    };
  }

  // ---------- filtros ----------

  get conteos(): Record<FiltroEstado, number> {
    const activos = this.roles.filter((r) => r.rol.activo).length;
    return { todos: this.roles.length, activos, inactivos: this.roles.length - activos };
  }

  readonly filtrosEstado: Array<{ valor: FiltroEstado; etiqueta: string }> = [
    { valor: 'todos', etiqueta: 'Todos' },
    { valor: 'activos', etiqueta: 'Activos' },
    { valor: 'inactivos', etiqueta: 'Inactivos' }
  ];

  private porEstado(r: RolVista): boolean {
    return this.filtroEstado === 'todos' || (this.filtroEstado === 'activos') === r.rol.activo;
  }

  get rolesVisibles(): RolVista[] {
    return this.roles.filter((r) => this.porEstado(r) && coincide(r.busqueda, this.busqueda));
  }

  get columnasMatriz(): RolVista[] {
    return this.roles.filter((r) => this.porEstado(r));
  }

  limpiarFiltros(): void {
    this.busqueda = '';
    this.filtroEstado = 'todos';
  }

  cambiarVista(vista: Vista): void {
    this.vista = vista;
  }

  usuariosTexto(r: RolVista): string {
    return plural(r.rol.usuariosAsignados, 'usuario');
  }

  itemsTexto(r: RolVista): string {
    return `${r.hojas.size} ${r.hojas.size === 1 ? 'ítem de menú' : 'ítems de menú'}`;
  }

  // ---------- crear / editar ----------

  nuevoRol(): void {
    this.abrirFormulario(null);
  }

  editarRol(r: RolVista): void {
    this.abrirFormulario(r);
  }

  private abrirFormulario(r: RolVista | null): void {
    this.formRol = r;
    this.formNombre = r?.rol.nombre ?? '';
    this.formDescripcion = r?.rol.descripcion ?? '';
    this.formHojas = new Set(r?.hojas ?? []);
    this.formOtros = [...(r?.otros ?? [])];
    this.formTocado = false;
    this.formError = '';
    this.formBusqueda = '';
    this.formSistemasAbiertos = new Set(this.catalogo.sistemas.slice(0, 1).map((s) => s.id));
    this.exito = '';
    this.formularioAbierto = true;
  }

  cerrarFormulario(): void {
    if (this.guardandoFormulario) return;
    this.formularioAbierto = false;
    this.formRol = null;
  }

  @HostListener('document:keydown.escape')
  alPresionarEscape(): void {
    if (this.formularioAbierto && !document.querySelector('.p-confirmdialog')) this.cerrarFormulario();
  }

  /** Client-side mirror of the server rules (RF-F1-1); the server stays the authority (409/400). */
  get errorNombre(): string {
    const nombre = normalizarNombreRol(this.formNombre);
    if (!nombre) return this.formTocado ? NOMBRE_OBLIGATORIO : '';
    const clave = nombre.toLocaleLowerCase('es');
    const duplicado = this.roles.some((r) => r.rol.id !== this.formRol?.rol.id && normalizarNombreRol(r.rol.nombre).toLocaleLowerCase('es') === clave);
    return duplicado ? NOMBRE_DUPLICADO : '';
  }

  get resumenFormulario(): string {
    const n = this.formHojas.size;
    if (!n) return 'Sin ítems: el rol no otorgará acceso';
    const sistemas = this.catalogo.sistemas.filter((s) => s.hojas.some((id) => this.formHojas.has(id))).length;
    return `${plural(n, 'ítem')} en ${plural(sistemas, 'sistema')}`;
  }

  alternarHoja(id: number): void {
    const hojas = new Set(this.formHojas);
    if (hojas.has(id)) hojas.delete(id);
    else hojas.add(id);
    this.formHojas = hojas;
  }

  alternarGrupoFormulario(ids: readonly number[]): void {
    this.formHojas = alternarGrupo(this.formHojas, ids);
  }

  estadoFormulario(ids: readonly number[]): EstadoGrupo {
    return estadoGrupo(this.formHojas, ids);
  }

  conteoFormulario(ids: readonly number[]): string {
    return `${ids.filter((id) => this.formHojas.has(id)).length} de ${ids.length}`;
  }

  alternarSistemaFormulario(id: number): void {
    if (this.formSistemasAbiertos.has(id)) this.formSistemasAbiertos.delete(id);
    else this.formSistemasAbiertos.add(id);
  }

  sistemaFormularioAbierto(s: SistemaMenu): boolean {
    return this.formBusqueda.trim() ? this.gruposFiltrados(s, this.formBusqueda).length > 0 : this.formSistemasAbiertos.has(s.id);
  }

  gruposFiltrados(s: SistemaMenu, busqueda: string): Array<{ grupo: GrupoMenu; hojas: HojaMenu[] }> {
    return s.grupos
      .map((grupo) => ({ grupo, hojas: coincide(grupo.label, busqueda) ? grupo.hojas : grupo.hojas.filter((h) => coincide(h.label, busqueda)) }))
      .filter((x) => x.hojas.length > 0);
  }

  guardarFormulario(): void {
    this.formTocado = true;
    this.formError = '';
    if (this.errorNombre) return;

    const cuerpo = {
      nombre: normalizarNombreRol(this.formNombre),
      descripcion: this.formDescripcion.trim() || null,
      items: itemsParaGuardar(this.catalogo, this.formHojas, this.formOtros)
    };
    const rol = this.formRol;
    const peticion: Observable<RolRespuesta> = rol ? this.rolesService.editar(rol.rol.id, cuerpo) : this.rolesService.crear(cuerpo);
    this.guardandoFormulario = true;
    peticion.subscribe({
      next: (respuesta) => {
        this.guardandoFormulario = false;
        this.formularioAbierto = false;
        this.formRol = null;
        this.exito = respuesta?.message || (rol ? 'Rol actualizado' : 'Rol creado');
        this.cargar();
        // Zoneless (L11): the API answer is not a listener of this view.
        this.cdr.markForCheck();
      },
      error: (err: unknown) => {
        this.guardandoFormulario = false;
        this.formError = mensajeErrorRoles(err, rol ? 'No se pudo actualizar el rol' : 'No se pudo crear el rol');
        this.cdr.markForCheck();
      }
    });
  }

  // ---------- desactivar / reactivar / eliminar ----------

  desactivar(r: RolVista): void {
    this.confirmationService.confirm({
      header: 'Desactivar rol',
      message: `«${r.rol.nombre}» deja de otorgar acceso a ${this.usuariosTexto(r)} desde su próximo inicio de sesión o consulta de menú. `
        + 'Los permisos directos y los demás roles no cambian. El rol se conserva y se puede reactivar.',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Desactivar rol',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.rolesService.desactivar(r.rol.id))
    });
  }

  reactivar(r: RolVista): void {
    this.confirmationService.confirm({
      header: 'Reactivar rol',
      message: `«${r.rol.nombre}» vuelve a otorgar acceso a ${this.usuariosTexto(r)} desde su próximo inicio de sesión o consulta de menú.`,
      icon: 'pi pi-info-circle',
      acceptLabel: 'Reactivar rol',
      rejectLabel: 'Cancelar',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.rolesService.reactivar(r.rol.id))
    });
  }

  /** RF-F1-5: a role with users is never deleted; the dialog explains it and offers to deactivate it. */
  eliminar(r: RolVista): void {
    if (r.rol.usuariosAsignados > 0) {
      this.confirmationService.confirm({
        header: 'No se puede eliminar el rol',
        message: `«${r.rol.nombre}» está asignado a ${this.usuariosTexto(r)}. Un rol con usuarios no se elimina: `
          + (r.rol.activo
            ? 'desactívelo para que deje de otorgar acceso; se conserva y se puede reactivar.'
            : 'ya está desactivado y no otorga acceso.'),
        icon: 'pi pi-lock',
        acceptLabel: r.rol.activo ? 'Desactivar rol' : 'Entendido',
        rejectLabel: 'Cancelar',
        rejectVisible: r.rol.activo,
        acceptButtonStyleClass: r.rol.activo ? 'p-button-danger' : undefined,
        rejectButtonStyleClass: 'p-button-secondary p-button-text',
        accept: () => {
          if (r.rol.activo) this.aplicar(this.rolesService.desactivar(r.rol.id));
        }
      });
      return;
    }
    this.confirmationService.confirm({
      header: 'Eliminar rol',
      message: `¿Seguro que desea eliminar «${r.rol.nombre}»? No tiene usuarios asignados.`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Eliminar',
      rejectLabel: 'Cancelar',
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-text',
      accept: () => this.aplicar(this.rolesService.eliminar(r.rol.id))
    });
  }

  /**
   * Runs from the confirmation dialog's `accept` (a listener of the dialog's view, not of this one) and from the API
   * answer. The app is zoneless (main.ts), so each state change is announced with markForCheck; otherwise this view
   * stays stale and the dev-mode check throws NG0100 (odd/tasks/roles-prevalecen.md L11).
   */
  private aplicar(cambio: Observable<RolRespuesta>): void {
    this.procesando = true;
    this.error = '';
    this.exito = '';
    this.cdr.markForCheck();
    cambio.subscribe({
      next: (respuesta) => {
        this.procesando = false;
        this.exito = respuesta?.message ?? '';
        this.cargar();
        this.cdr.markForCheck();
      },
      error: (err: unknown) => {
        this.procesando = false;
        this.error = mensajeErrorRoles(err, 'No se pudo aplicar el cambio al rol');
        this.cdr.markForCheck();
      }
    });
  }

  // ---------- matriz roles × ítems ----------

  private reiniciarMatriz(): void {
    this.matriz = new Map(this.roles.map((r) => [r.rol.id, new Set(r.hojas)]));
  }

  private seleccionMatriz(rolId: number): Set<number> {
    return this.matriz.get(rolId) ?? new Set<number>();
  }

  celdaMarcada(rolId: number, hojaId: number): boolean {
    return this.seleccionMatriz(rolId).has(hojaId);
  }

  celdaCambiada(r: RolVista, hojaId: number): boolean {
    return this.seleccionMatriz(r.rol.id).has(hojaId) !== r.hojas.has(hojaId);
  }

  alternarCelda(rolId: number, hojaId: number): void {
    const sel = new Set(this.seleccionMatriz(rolId));
    if (sel.has(hojaId)) sel.delete(hojaId);
    else sel.add(hojaId);
    this.matriz.set(rolId, sel);
  }

  alternarGrupoMatriz(rolId: number, grupo: GrupoMenu): void {
    this.matriz.set(rolId, alternarGrupo(this.seleccionMatriz(rolId), grupo.ids));
  }

  estadoGrupoMatriz(rolId: number, grupo: GrupoMenu): EstadoGrupo {
    return estadoGrupo(this.seleccionMatriz(rolId), grupo.ids);
  }

  conteoMatriz(rolId: number, ids: readonly number[]): number {
    const sel = this.seleccionMatriz(rolId);
    return ids.filter((id) => sel.has(id)).length;
  }

  tamanoMatriz(rolId: number): number {
    return this.seleccionMatriz(rolId).size;
  }

  alternarSistemaMatriz(id: number): void {
    if (this.sistemasAbiertos.has(id)) this.sistemasAbiertos.delete(id);
    else this.sistemasAbiertos.add(id);
  }

  sistemaMatrizAbierto(s: SistemaMenu): boolean {
    return !!this.busqueda.trim() || this.sistemasAbiertos.has(s.id);
  }

  cambiosDe(r: RolVista): number {
    return diferencias(r.hojas, this.seleccionMatriz(r.rol.id));
  }

  get rolesConCambios(): RolVista[] {
    return this.roles.filter((r) => this.cambiosDe(r) > 0);
  }

  get textoCambiosMatriz(): string {
    const roles = this.rolesConCambios;
    if (!roles.length) return 'Sin cambios';
    const n = roles.reduce((total, r) => total + this.cambiosDe(r), 0);
    return `${plural(n, 'cambio sin guardar', 'cambios sin guardar')} en ${roles.map((r) => `«${r.rol.nombre}»`).join(', ')}`;
  }

  descartarMatriz(): void {
    this.reiniciarMatriz();
  }

  guardarRolMatriz(r: RolVista): void {
    this.error = '';
    this.exito = '';
    this.guardandoMatriz = true;
    this.guardarRol$(r).subscribe({
      next: (mensaje) => {
        this.guardandoMatriz = false;
        this.exito = mensaje;
        this.cdr.markForCheck();
      },
      error: () => {
        this.guardandoMatriz = false;
        this.cdr.markForCheck();
      }
    });
  }

  /** Saves every changed role, one PUT per role, in order; a failed role keeps its pending changes. */
  guardarMatriz(): void {
    const pendientes = this.rolesConCambios;
    if (!pendientes.length) return;
    this.error = '';
    this.exito = '';
    this.guardandoMatriz = true;
    concat(...pendientes.map((r) => this.guardarRol$(r).pipe(catchError(() => EMPTY)))).pipe(toArray()).subscribe((guardados) => {
      this.guardandoMatriz = false;
      if (guardados.length) {
        this.exito = `Matriz guardada: ${plural(guardados.length, 'rol actualizado', 'roles actualizados')}`;
      }
      this.cdr.markForCheck();
    });
  }

  private guardarRol$(r: RolVista): Observable<string> {
    const seleccion = new Set(this.seleccionMatriz(r.rol.id));
    const cuerpo = { nombre: r.rol.nombre, descripcion: r.rol.descripcion, items: itemsParaGuardar(this.catalogo, seleccion, r.otros) };
    return this.rolesService.editar(r.rol.id, cuerpo).pipe(
      tap({
        next: () => {
          r.hojas = seleccion;
          r.cobertura = cobertura(this.catalogo, seleccion);
          r.rol = { ...r.rol, cantidadItems: cuerpo.items.length };
        },
        error: (err: unknown) => {
          const mensaje = `«${r.rol.nombre}»: ${mensajeErrorRoles(err, 'No se pudo guardar el rol')}`;
          this.error = this.error ? `${this.error} ${mensaje}` : mensaje;
        }
      }),
      switchMap((respuesta) => of(respuesta?.message || `Rol «${r.rol.nombre}» actualizado`))
    );
  }
}
