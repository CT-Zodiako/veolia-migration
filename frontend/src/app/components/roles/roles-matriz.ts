import { MenuCatalogItem } from '../../services/auth.service';

/**
 * Pure helpers of the roles screen and the Usuarios "Roles y accesos" panel (odd/tasks/roles.md T4; S1 RF-F1-3/8,
 * S5 artboard design/roles/03-tarjetas-matriz.html). The AUGE_MENU catalog (getMenuCatalog, the same one the
 * Permisos tab reads) is grouped by system: every top-level item with children is a group of its leaves, and the
 * top-level items without children go to "General" (same grouping as the Permisos tab). Selections hold leaves;
 * a role is saved with its leaves plus their parents, because the sidebar only shows a group whose parent MENU_ID
 * the user holds (the Permisos tab saves direct permissions the same way).
 */

export interface HojaMenu {
  id: number;
  label: string;
}

export interface GrupoMenu {
  key: string;
  /** Parent MENU_ID; null for "General". */
  id: number | null;
  label: string;
  hojas: HojaMenu[];
  ids: number[];
}

export interface SistemaMenu {
  id: number;
  nombre: string;
  grupos: GrupoMenu[];
  /** Every leaf id of the system, in group order. */
  hojas: number[];
}

export interface CatalogoMenu {
  sistemas: SistemaMenu[];
  /** Leaf id -> its system. */
  sistemaDeHoja: Map<number, SistemaMenu>;
  /** Every catalog id -> its parent id (null at the top). */
  padres: Map<number, number | null>;
  /** Every catalog id (parents included) -> its system (MENU_SISTEMA). */
  sistemaDe: Map<number, number>;
}

export type EstadoGrupo = 'todos' | 'parcial' | 'ninguno';
export type OrigenItem = 'Rol' | 'Directo' | 'Ambos';

export interface CoberturaSistema {
  sistemaId: number;
  nombre: string;
  marcados: number;
  total: number;
  porcentaje: number;
}

/** Minimal role shape for the effective menu: the API role of a user or a listed role with its items. */
export interface RolConItems {
  id: number;
  nombre: string;
  activo: boolean;
  items: number[];
  /** Systems of the role's active options as the API computes them (roles-prevalecen S3/S4); absent from an older API. */
  sistemas?: readonly number[];
}

export interface FilaEfectiva {
  id: number;
  label: string;
  /** Roles (of the given ones) that contain the item, active or not. */
  roles: number[];
  /** Active roles that grant the item. */
  rolesActivos: number[];
  directo: boolean;
  origen: OrigenItem;
}

export interface MenuEfectivo {
  sistemas: Array<{ id: number; nombre: string; grupos: Array<{ key: string; label: string; filas: FilaEfectiva[] }> }>;
  total: number;
  /** Items granted by active roles in systems the user does not have assigned (not shown). */
  ocultos: { cantidad: number; sistemas: string[] };
}

export function normalizarTexto(texto: string): string {
  return texto.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().trim();
}

export function coincide(texto: string, busqueda: string): boolean {
  const q = normalizarTexto(busqueda);
  return !q || normalizarTexto(texto).includes(q);
}

export function construirCatalogo(items: MenuCatalogItem[]): CatalogoMenu {
  const lista = items ?? [];
  const padres = new Map<number, number | null>(lista.map((i) => [i.id, i.parentId ?? null]));
  const sistemaDe = new Map<number, number>(lista.map((i) => [i.id, i.sistemaId]));
  const hijos = new Map<number, MenuCatalogItem[]>();
  for (const item of lista) {
    if (item.parentId != null && padres.has(item.parentId)) {
      const actuales = hijos.get(item.parentId) ?? [];
      actuales.push(item);
      hijos.set(item.parentId, actuales);
    }
  }

  // Descendant leaves of a node; deeper levels keep their path in the label ("Sub › Hoja").
  const hojasDe = (nodo: MenuCatalogItem, prefijo: string): HojaMenu[] =>
    (hijos.get(nodo.id) ?? []).flatMap((hijo) => {
      const label = prefijo ? `${prefijo} › ${hijo.label}` : hijo.label;
      return hijos.has(hijo.id) ? hojasDe(hijo, label) : [{ id: hijo.id, label }];
    });

  const porSistema = new Map<number, SistemaMenu & { generales: HojaMenu[] }>();
  for (const item of lista) {
    if (item.parentId != null && padres.has(item.parentId)) continue;
    let sistema = porSistema.get(item.sistemaId);
    if (!sistema) {
      sistema = { id: item.sistemaId, nombre: item.sistemaNombre || 'Sin sistema', grupos: [], hojas: [], generales: [] };
      porSistema.set(item.sistemaId, sistema);
    }
    if (hijos.has(item.id)) {
      const hojas = hojasDe(item, '');
      sistema.grupos.push({ key: `g${item.id}`, id: item.id, label: item.label, hojas, ids: hojas.map((h) => h.id) });
    } else {
      sistema.generales.push({ id: item.id, label: item.label });
    }
  }

  const sistemaDeHoja = new Map<number, SistemaMenu>();
  const sistemas = [...porSistema.values()]
    .sort((a, b) => a.id - b.id)
    .map(({ generales, ...sistema }) => {
      if (generales.length) {
        sistema.grupos.push({ key: `general-${sistema.id}`, id: null, label: 'General', hojas: generales, ids: generales.map((h) => h.id) });
      }
      sistema.hojas = sistema.grupos.flatMap((g) => g.ids);
      sistema.hojas.forEach((id) => sistemaDeHoja.set(id, sistema));
      return sistema;
    });

  return { sistemas, sistemaDeHoja, padres, sistemaDe };
}

export function estadoGrupo(seleccion: ReadonlySet<number>, ids: readonly number[]): EstadoGrupo {
  const marcados = ids.filter((id) => seleccion.has(id)).length;
  if (!ids.length || marcados === 0) return 'ninguno';
  return marcados === ids.length ? 'todos' : 'parcial';
}

/** A partial or empty group gets every leaf; a full group is cleared. Returns a new set. */
export function alternarGrupo(seleccion: ReadonlySet<number>, ids: readonly number[]): Set<number> {
  const resultado = new Set(seleccion);
  const marcar = estadoGrupo(seleccion, ids) !== 'todos';
  ids.forEach((id) => (marcar ? resultado.add(id) : resultado.delete(id)));
  return resultado;
}

export function cobertura(catalogo: CatalogoMenu, seleccion: ReadonlySet<number>): CoberturaSistema[] {
  return catalogo.sistemas.map((s) => {
    const marcados = s.hojas.filter((id) => seleccion.has(id)).length;
    const total = s.hojas.length;
    return { sistemaId: s.id, nombre: s.nombre, marcados, total, porcentaje: total ? Math.round((100 * marcados) / total) : 0 };
  });
}

/** Role items from the API: the leaves to edit, and the ids outside the catalog (kept as they are on save). */
export function seleccionDesdeItems(catalogo: CatalogoMenu, items: readonly number[]): { hojas: Set<number>; otros: number[] } {
  const hojas = new Set<number>();
  const otros: number[] = [];
  for (const id of items ?? []) {
    if (catalogo.sistemaDeHoja.has(id)) hojas.add(id);
    else if (!catalogo.padres.has(id)) otros.push(id);
  }
  return { hojas, otros };
}

/** Selected leaves plus every ancestor of them, plus the ids outside the catalog; sorted and distinct. */
export function itemsParaGuardar(catalogo: CatalogoMenu, hojas: ReadonlySet<number>, otros: readonly number[]): number[] {
  const ids = new Set<number>(otros);
  for (const hoja of hojas) {
    let actual: number | null | undefined = hoja;
    while (actual != null && !ids.has(actual)) {
      ids.add(actual);
      actual = catalogo.padres.get(actual);
    }
  }
  return [...ids].sort((a, b) => a - b);
}

export function diferencias(a: ReadonlySet<number>, b: ReadonlySet<number>): number {
  let n = 0;
  a.forEach((id) => { if (!b.has(id)) n++; });
  b.forEach((id) => { if (!a.has(id)) n++; });
  return n;
}

export function origenItem(porRol: boolean, directo: boolean): OrigenItem | null {
  if (porRol && directo) return 'Ambos';
  if (porRol) return 'Rol';
  return directo ? 'Directo' : null;
}

/** Badge text of an item origin: "Rol Analista" / "Roles Analista, Consulta", else the origin itself. */
export function etiquetaOrigen(origen: OrigenItem, roles: readonly string[]): string {
  if (origen !== 'Rol') return origen;
  return `${roles.length > 1 ? 'Roles' : 'Rol'} ${roles.join(', ')}`;
}

/** Tooltip of an item origin, naming the active roles that grant it. */
export function describirOrigen(origen: OrigenItem, roles: readonly string[]): string {
  const nombres = roles.join(', ');
  if (origen === 'Directo') return 'Permiso directo del usuario';
  if (origen === 'Rol') return `Otorgado por ${roles.length > 1 ? 'los roles' : 'el rol'}: ${nombres}`;
  return `Otorgado por ${nombres} y también como permiso directo`;
}

/**
 * odd/tasks/roles-prevalecen.md S3/S4: the systems where an ACTIVE role has options, so the role prevails there over
 * the individual permissions. Server rule: roles.some(r => r.activo && r.sistemas.includes(S)), with `sistemas` from
 * the API (MENU_SISTEMA of the role's active options); a role without it (older API) is derived from its items
 * through the catalog (active menus only, parents included).
 */
export function sistemasDondeMandaRol(catalogo: CatalogoMenu, roles: readonly RolConItems[]): Set<number> {
  const sistemas = new Set<number>();
  for (const rol of roles) {
    if (!rol.activo) continue;
    for (const sistema of rol.sistemas ?? rol.items.map((id) => catalogo.sistemaDe.get(id))) {
      if (sistema !== undefined) sistemas.add(sistema);
    }
  }
  return sistemas;
}

/**
 * odd/tasks/roles-prevalecen.md S3 (supersedes the RF-F1-8 union), as the server's MenuEfectivoSql: in a system where
 * an active role prevails (sistemasDondeMandaRol), exactly the union of the active roles' items of that system (the
 * direct permissions add nothing); in any other system, the direct permissions. Only catalog leaves (active menus),
 * each once, in the systems assigned to the user (null = every system).
 */
export function menuEfectivo(
  catalogo: CatalogoMenu,
  roles: readonly RolConItems[],
  directos: readonly number[],
  sistemasAsignados: ReadonlySet<number> | null
): MenuEfectivo {
  const itemsPorRol = roles.map((r) => ({ rol: r, items: new Set(r.items) }));
  const directosSet = new Set(directos ?? []);
  const conRol = sistemasDondeMandaRol(catalogo, roles);
  const ocultos = new Set<number>();
  const sistemasOcultos: string[] = [];
  let total = 0;

  const sistemas = catalogo.sistemas.map((s) => {
    const asignado = !sistemasAsignados || sistemasAsignados.has(s.id);
    const rolManda = conRol.has(s.id);
    const grupos = s.grupos.map((g) => {
      const filas: FilaEfectiva[] = [];
      for (const hoja of g.hojas) {
        const conItem = itemsPorRol.filter((x) => x.items.has(hoja.id));
        const rolesActivos = rolManda ? conItem.filter((x) => x.rol.activo).map((x) => x.rol.id) : [];
        const directo = !rolManda && directosSet.has(hoja.id);
        const origen = origenItem(rolesActivos.length > 0, directo);
        if (!origen) continue;
        if (!asignado) {
          if (rolesActivos.length) {
            ocultos.add(hoja.id);
            if (!sistemasOcultos.includes(s.nombre)) sistemasOcultos.push(s.nombre);
          }
          continue;
        }
        filas.push({ id: hoja.id, label: hoja.label, roles: conItem.map((x) => x.rol.id), rolesActivos, directo, origen });
      }
      total += filas.length;
      return { key: g.key, label: g.label, filas };
    }).filter((g) => g.filas.length > 0);
    return { id: s.id, nombre: s.nombre, grupos };
  }).filter((s) => s.grupos.length > 0);

  return { sistemas, total, ocultos: { cantidad: ocultos.size, sistemas: sistemasOcultos } };
}
