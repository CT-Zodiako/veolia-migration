import { MenuCatalogItem } from '../../services/auth.service';
import {
  alternarGrupo,
  construirCatalogo,
  cobertura,
  coincide,
  describirOrigen,
  diferencias,
  estadoGrupo,
  etiquetaOrigen,
  itemsParaGuardar,
  menuEfectivo,
  origenItem,
  seleccionDesdeItems,
  tieneRolActivo
} from './roles-matriz';

// odd/tasks/roles.md T4 (S1 RF-F1-3/8, S5): the AUGE_MENU catalog (getMenuCatalog, same as the Permisos tab)
// grouped by system; tri-state groups; per-system coverage; role items saved as leaves + their parents
// (the sidebar needs the parent MENU_ID to show a group, like the Permisos tab saves them).

const CATALOGO: MenuCatalogItem[] = [
  { id: 100, label: 'Inicio', parentId: null, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 200, label: 'Configuración', parentId: null, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 201, label: 'APS', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 202, label: 'Empresas', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 204, label: 'Usuarios', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 500, label: 'Informes Comerciales', parentId: null, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 501, label: 'Detallado Tarifas', parentId: 500, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 800, label: 'Sui', parentId: null, sistemaId: 3, sistemaNombre: 'SUI 853' },
  { id: 801, label: 'Formatos y Formularios', parentId: 800, sistemaId: 3, sistemaNombre: 'SUI 853' },
  { id: 802, label: 'Cargue Complementario', parentId: 800, sistemaId: 3, sistemaNombre: 'SUI 853' }
];

describe('roles-matriz', () => {
  it('groups the catalog by system: parents with their leaves, top-level leaves under "General"', () => {
    const catalogo = construirCatalogo(CATALOGO);

    expect(catalogo.sistemas.map((s) => [s.id, s.nombre, s.hojas])).toEqual([
      [1, 'VEO-REGULATOR', [201, 202, 204, 501, 100]],
      [3, 'SUI 853', [801, 802]]
    ]);
    expect(catalogo.sistemas[0].grupos.map((g) => [g.label, g.hojas.map((h) => h.label)])).toEqual([
      ['Configuración', ['APS', 'Empresas', 'Usuarios']],
      ['Informes Comerciales', ['Detallado Tarifas']],
      ['General', ['Inicio']]
    ]);
  });

  it('tells the tri-state of a group and toggles it: partial or none selects all, all clears it', () => {
    const grupo = [201, 202, 204];
    expect(estadoGrupo(new Set(), grupo)).toBe('ninguno');
    expect(estadoGrupo(new Set([201]), grupo)).toBe('parcial');
    expect(estadoGrupo(new Set([201, 202, 204, 999]), grupo)).toBe('todos');
    expect(estadoGrupo(new Set([1]), [])).toBe('ninguno');

    expect([...alternarGrupo(new Set([201, 801]), grupo)].sort()).toEqual([201, 202, 204, 801]);
    expect([...alternarGrupo(new Set([201, 202, 204, 801]), grupo)]).toEqual([801]);
  });

  it('measures the coverage of a selection per system', () => {
    const catalogo = construirCatalogo(CATALOGO);
    expect(cobertura(catalogo, new Set([201, 202, 801]))).toEqual([
      { sistemaId: 1, nombre: 'VEO-REGULATOR', marcados: 2, total: 5, porcentaje: 40 },
      { sistemaId: 3, nombre: 'SUI 853', marcados: 1, total: 2, porcentaje: 50 }
    ]);
  });

  it('reads role items as leaves, keeps ids outside the catalog, and saves leaves plus their parents', () => {
    const catalogo = construirCatalogo(CATALOGO);
    const { hojas, otros } = seleccionDesdeItems(catalogo, [200, 201, 100, 9999]);

    expect([...hojas].sort((a, b) => a - b)).toEqual([100, 201]);
    expect(otros).toEqual([9999]);
    expect(itemsParaGuardar(catalogo, new Set([201, 802, 100]), otros)).toEqual([100, 200, 201, 800, 802, 9999]);
    expect(itemsParaGuardar(catalogo, new Set(), [])).toEqual([]);
  });

  it('counts the pending changes between two selections', () => {
    expect(diferencias(new Set([1, 2, 3]), new Set([2, 3, 4, 5]))).toBe(3);
    expect(diferencias(new Set([1]), new Set([1]))).toBe(0);
  });

  it('matches search text without accents or case', () => {
    expect(coincide('Configuración', 'CONFIGURACION')).toBe(true);
    expect(coincide('Empresas', '  ')).toBe(true);
    expect(coincide('Empresas', 'aps')).toBe(false);
  });

  it('labels the origin of an effective item: Rol, Directo or Ambos', () => {
    expect(origenItem(true, false)).toBe('Rol');
    expect(origenItem(false, true)).toBe('Directo');
    expect(origenItem(true, true)).toBe('Ambos');
    expect(origenItem(false, false)).toBeNull();
  });

  // T4b (Usuarios › Permisos): the badge next to each item names the granting role(s); the tooltip explains it.
  it('names the granting roles in the origin badge and its tooltip', () => {
    expect(etiquetaOrigen('Rol', ['Analista'])).toBe('Rol Analista');
    expect(etiquetaOrigen('Rol', ['Analista', 'Consulta'])).toBe('Roles Analista, Consulta');
    expect(etiquetaOrigen('Directo', [])).toBe('Directo');
    expect(etiquetaOrigen('Ambos', ['Analista'])).toBe('Ambos');

    expect(describirOrigen('Directo', [])).toBe('Permiso directo del usuario');
    expect(describirOrigen('Rol', ['Analista'])).toBe('Otorgado por el rol: Analista');
    expect(describirOrigen('Rol', ['Analista', 'Consulta'])).toBe('Otorgado por los roles: Analista, Consulta');
    expect(describirOrigen('Ambos', ['Analista'])).toBe('Otorgado por Analista y también como permiso directo');
  });

  // odd/tasks/roles-prevalecen.md S3/S4 as rewritten by L14 (supersedes the RF-F1-8 union and the per-system rule): a
  // user with an active role gets only the active roles' options, in every system; the direct permissions add nothing
  // anywhere, also in a system where the roles have no options (nothing there).
  it('builds the effective menu of a user with an active role from the active roles only, in every system', () => {
    const catalogo = construirCatalogo(CATALOGO);
    const roles = [
      { id: 1, nombre: 'Analista', activo: true, items: [200, 201] },
      { id: 2, nombre: 'Histórico', activo: false, items: [500, 501] }
    ];
    // Direct permissions come with their parents (Permisos tab); only leaves are shown.
    const efectivo = menuEfectivo(catalogo, roles, [200, 202, 204, 100, 500, 501, 800, 801], null);

    const filas = efectivo.sistemas.flatMap((s) => s.grupos.flatMap((g) => g.filas.map((f) => [g.label, f.label, f.origen, f.rolesActivos, f.directo])));
    expect(filas).toEqual([['Configuración', 'APS', 'Rol', [1], false]]);
    expect(efectivo.total).toBe(1);
    expect(efectivo.ocultos).toEqual({ cantidad: 0, sistemas: [] });
  });

  it('hides the active roles\' items of systems the user does not have assigned', () => {
    const catalogo = construirCatalogo(CATALOGO);
    const roles = [{ id: 1, nombre: 'Analista', activo: true, items: [200, 201, 800, 801] }];
    const efectivo = menuEfectivo(catalogo, roles, [202, 801], new Set([1]));

    expect(efectivo.sistemas.flatMap((s) => s.grupos.flatMap((g) => g.filas.map((f) => [f.label, f.origen])))).toEqual([['APS', 'Rol']]);
    expect(efectivo.ocultos).toEqual({ cantidad: 1, sistemas: ['SUI 853'] });
  });

  // L14: the API `sistemas` no longer decides anything; only whether an active role exists.
  it('tells whether the user has an active role, whatever its options or `sistemas`', () => {
    expect(tieneRolActivo([{ id: 3, nombre: 'Sin opciones', activo: true, items: [] }])).toBe(true);
    expect(tieneRolActivo([{ id: 1, nombre: 'Inactivo', activo: false, items: [200] }])).toBe(false);
    expect(tieneRolActivo([])).toBe(false);
  });

  // S3: an inactive role is no role: without an active one the direct permissions apply, everywhere.
  it('uses the direct permissions when every role is inactive, marking no role item', () => {
    const catalogo = construirCatalogo(CATALOGO);
    const roles = [{ id: 2, nombre: 'Histórico', activo: false, items: [501, 801] }];
    const efectivo = menuEfectivo(catalogo, roles, [501, 801], null);

    const filas = efectivo.sistemas.flatMap((s) => s.grupos.flatMap((g) => g.filas.map((f) => [f.label, f.origen, f.roles, f.rolesActivos])));
    expect(filas).toEqual([
      ['Detallado Tarifas', 'Directo', [2], []],
      ['Formatos y Formularios', 'Directo', [2], []]
    ]);
  });

  it('counts nothing from an inactive role next to an active one, and shows every system when the assignment is unknown', () => {
    const catalogo = construirCatalogo(CATALOGO);
    const roles = [{ id: 2, nombre: 'Histórico', activo: false, items: [501] }, { id: 3, nombre: 'SUI', activo: true, items: [801] }];
    const efectivo = menuEfectivo(catalogo, roles, [501], null);

    const filas = efectivo.sistemas.flatMap((s) => s.grupos.flatMap((g) => g.filas.map((f) => [f.label, f.origen, f.roles, f.rolesActivos])));
    expect(filas).toEqual([['Formatos y Formularios', 'Rol', [3], [3]]]);
    expect(efectivo.ocultos).toEqual({ cantidad: 0, sistemas: [] });
  });
});
