import { MenuCatalogItem } from '../../services/auth.service';
import { construirCatalogo, menuEfectivo, tieneRolActivo } from './roles-matriz';

// Verifier probes, odd/tasks/roles-prevalecen.md S3/S4 as rewritten by L14: client rule = server rule (an ACTIVE role
// prevails in every system; the API `sistemas` decides nothing).
const CATALOGO: MenuCatalogItem[] = [
  { id: 200, label: 'Configuración', parentId: null, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 201, label: 'APS', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 204, label: 'Usuarios', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 800, label: 'Sui', parentId: null, sistemaId: 3, sistemaNombre: 'SUI 853' },
  { id: 801, label: 'Formatos', parentId: 800, sistemaId: 3, sistemaNombre: 'SUI 853' }
];

describe('roles-prevalecen verifier probes', () => {
  it('an active role whose API `sistemas` is empty (only inactive menus) still prevails: the directs are not effective', () => {
    const catalogo = construirCatalogo(CATALOGO);
    const roles = [{ id: 1, nombre: 'Vacío', activo: true, items: [999], sistemas: [] as number[] }];
    expect(tieneRolActivo(roles)).toBe(true);
    expect(menuEfectivo(catalogo, roles, [204, 801], null).total).toBe(0);
  });

  it('several active roles are united; a direct 204 outside them is not effective (S6), nor a direct of another system', () => {
    const catalogo = construirCatalogo(CATALOGO);
    const roles = [
      { id: 1, nombre: 'A', activo: true, items: [200, 201], sistemas: [1] },
      { id: 2, nombre: 'B', activo: true, items: [], sistemas: [] as number[] }
    ];
    const filas = menuEfectivo(catalogo, roles, [204, 801], null).sistemas.flatMap((s) => s.grupos.flatMap((g) => g.filas.map((f) => [f.id, f.origen])));
    expect(filas).toEqual([[201, 'Rol']]);
  });
});
