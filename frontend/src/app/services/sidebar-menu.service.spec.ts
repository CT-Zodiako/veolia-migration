import { Route } from '@angular/router';
import { routes } from '../app.routes';
import { SidebarMenuService } from './sidebar-menu.service';
import { SuperAdminGuard } from '../guards/super-admin.guard';

// Leaf menu options from the legacy AUGE_MENU table (doc migracion/modules/auth/AUGE_MENU_202604272009.md)
// that have a migrated screen. Each one must resolve to a sidebar path that the router serves.
const MIGRATED_LEGACY_MENU_IDS = [
  100, 201, 202, 203, 204, 301, 302, 303, 304, 307, 308, 309, 311, 401, 501, 502, 503, 504,
  601, 602, 603, 604, 605, 606, 701, 702, 801, 802, 803, 804, 805, 901, 902, 903, 904, 905,
  1001, 2001, 2002, 2003, 3001, 3002, 3003, 3004,
  5001, 5002, 5003, 5004, 6001, 6002,
  7001, 7002, 7003, 7004, 7005, 7006, 7010, 7011, 8001, 8002, 8008, 8009, 8010, 9001,
  10001, 20001, 30001, 30002, 30003, 30004, 30005, 30006, 30007, 40001
];

function collectRoutePaths(routeList: Route[], prefix = ''): Set<string> {
  const paths = new Set<string>();
  for (const route of routeList) {
    const full = [prefix, route.path ?? ''].filter(Boolean).join('/');
    paths.add('/' + full);
    if (route.children) {
      collectRoutePaths(route.children, full).forEach((p) => paths.add(p));
    }
  }
  return paths;
}

describe('SidebarMenuService', () => {
  const service = new SidebarMenuService();

  it('resolves every migrated legacy menu option to a registered route', () => {
    const routePaths = collectRoutePaths(routes);
    const unresolved: string[] = [];

    for (const menuId of MIGRATED_LEGACY_MENU_IDS) {
      const [item] = service.getFlatPermittedItems(
        [{ id: menuId, label: `menu-${menuId}` }],
        new Set([menuId])
      );
      if (!item) {
        unresolved.push(`${menuId}: no sidebar item`);
      } else if (!routePaths.has(item.path)) {
        unresolved.push(`${menuId}: ${item.path} has no route`);
      }
    }

    expect(unresolved).toEqual([]);
  });

  // odd/tasks/seguridad.md T9 (S2, S6; user: "lo de modulo de seguridad paso a lo de superusuarios a ese menu"):
  // the Módulo de Seguridad moved to the static Superadministrador group, so the legacy AUGE_MENU 205 under
  // 200 "Configuración" no longer shows anything, even for a user who still holds it.
  it('no longer shows menu 205 (Módulo de Seguridad) under Configuración', () => {
    const tree = [{ id: 200, label: 'Configuración', children: [{ id: 204, label: 'Usuarios' }, { id: 205, label: 'Módulo de Seguridad' }] }];

    const groups = service.buildMenuGroups(tree, new Set([200, 204, 205]));

    expect(groups.map((g) => g.label)).toEqual(['Configuración']);
    expect(groups[0].children).toEqual([{ label: 'Usuarios', path: '/usuarios', icon: 'users' }]);
    expect(service.getFlatPermittedItems([{ id: 205, label: 'Módulo de Seguridad' }], new Set([205]))).toEqual([]);
  });

  // F1 (odd/tasks/roles.md T2b/T4, S5): AUGE_MENU 206 "Roles" under 200 "Configuración", next to 204 "Usuarios"
  // (Database/SeguridadAccesos T2b script), opens the /roles screen; only holders of 206 see it.
  it('maps menu 206 to the Roles route under Configuración', () => {
    const tree = [{ id: 200, label: 'Configuración', children: [{ id: 204, label: 'Usuarios' }, { id: 206, label: 'Roles' }] }];

    const groups = service.buildMenuGroups(tree, new Set([200, 204, 206]));

    expect(groups.map((g) => g.label)).toEqual(['Configuración']);
    expect(groups[0].children).toEqual([
      { label: 'Usuarios', path: '/usuarios', icon: 'users' },
      { label: 'Roles', path: '/roles', icon: 'users' }
    ]);
    expect(collectRoutePaths(routes).has('/roles')).toBe(true);
    expect(service.buildMenuGroups(tree, new Set([200, 204]))[0].children.map((c) => c.path)).toEqual(['/usuarios']);
  });

  it('only shows options the user is permitted to see', () => {
    const tree = [
      {
        id: 5000,
        label: 'Reliquidaciones',
        children: [
          { id: 5001, label: 'Crear' },
          { id: 5002, label: 'Cargue' }
        ]
      }
    ];

    const groups = service.buildMenuGroups(tree, new Set([5001]));

    expect(groups).toHaveLength(1);
    expect(groups[0].children.map((child) => child.path)).toEqual(['/reliquidacion/crear']);
  });

  it('does not duplicate CFT for the legacy-dead CFTz option (keyword fallback regression)', () => {
    const tree = [
      {
        id: 7000,
        label: 'CFT',
        children: [
          { id: 7011, label: 'CFT' },
          { id: 7009, label: 'CFTz' }
        ]
      }
    ];

    const items = service.getFlatPermittedItems(tree, new Set([7011, 7009]));

    expect(items.map((item) => item.path)).toEqual(['/cft']);
  });

  it('labels the SUI853 Drive loads as load screens like legacy (Cargue ...)', () => {
    const items = service.getFlatPermittedItems(
      [{ id: 30004, label: 'a' }, { id: 30005, label: 'b' }, { id: 30007, label: 'c' }],
      new Set([30004, 30005, 30007])
    );

    expect(items.map((item) => [item.label, item.path])).toEqual([
      ['Cargue Residuos', '/cargueResiduos'],
      ['Cargue Facturación', '/informesGenerados'],
      ['Cargue Facturación Mes', '/informesGeneradosMes']
    ]);
  });

  // Shell redesign (odd/tasks/dashboard-gerencial-shell.md S3): DB groups are presented under fixed sections.
  describe('groupIntoSections', () => {
    const group = (label: string) => ({ id: 0, label, icon: 'folder', expanded: false, children: [] });
    const view = (groups: ReturnType<typeof group>[]) =>
      service.groupIntoSections(groups).map((s) => [s.label, s.groups.map((g) => g.label)]);

    it('puts Inicio alone on top and the known groups under their section, matching labels without case or accents', () => {
      const groups = [
        'CONFIGURACION', 'Informes proyecciones', 'Sui', 'Reversiones', 'Inicio', 'Informes Gerenciales',
        'Proyecciones', 'Cargue de Informacion', 'Procesos', 'Informes Comerciales', 'PGIRS', 'Suministros'
      ].map(group);

      expect(view(groups)).toEqual([
        [null, ['Inicio']],
        ['OPERACIÓN', ['Reversiones', 'Cargue de Informacion', 'Procesos', 'Suministros']],
        ['INFORMES', ['Sui', 'Informes Gerenciales', 'Informes Comerciales', 'PGIRS']],
        ['PLANEACIÓN', ['Informes proyecciones', 'Proyecciones']],
        ['SISTEMA', ['CONFIGURACION']]
      ]);
    });

    it('accepts the mockup label "Informes Gerencia" and accented "Configuración"', () => {
      expect(view([group('Informes Gerencia'), group('Configuración')])).toEqual([
        ['INFORMES', ['Informes Gerencia']],
        ['SISTEMA', ['Configuración']]
      ]);
    });

    it('sends unmapped groups to a final unlabeled block in their original order and skips empty sections', () => {
      const groups = ['Tarificador', 'Procesos', 'CFT', 'General'].map(group);

      expect(view(groups)).toEqual([
        ['OPERACIÓN', ['Procesos']],
        [null, ['Tarificador', 'CFT', 'General']]
      ]);
    });

    it('keeps the same group objects so expanding a group is reflected in its section', () => {
      const groups = [group('Procesos')];
      expect(service.groupIntoSections(groups)[0].groups[0]).toBe(groups[0]);
    });

    it('returns no sections for no groups', () => {
      expect(service.groupIntoSections([])).toEqual([]);
    });
  });

  // Legacy MenuService.js:320-336: 2002 "Informe PGIRS" opens InformePgirs.vue, 2003 "Resumen variables PGIRS"
  // opens ResumenPgirs.vue; the new screens show the same data, only the labels were crossed.
  it('labels the PGIRS options like legacy', () => {
    const items = service.getFlatPermittedItems(
      [{ id: 2001, label: 'a' }, { id: 2002, label: 'b' }, { id: 2003, label: 'c' }],
      new Set([2001, 2002, 2003])
    );

    expect(items.map((item) => [item.label, item.path])).toEqual([
      ['Variables PGIRS', '/pgirs/variables'],
      ['Informe PGIRS', '/pgirs/resumen'],
      ['Resumen variables PGIRS', '/pgirs/informe-variables']
    ]);
  });
});

// F6 (RF-F6-1, RF-F6-8; odd/tasks/seguridad.md S1): superadmin entries come from the session flag,
// never from AUGE_MENU, and point to routes guarded by SuperAdminGuard.
describe('SidebarMenuService superadmin group', () => {
  const service = new SidebarMenuService();

  it('gives a superadmin the "Superadministrador" group with Logs de Acceso', () => {
    expect(service.gruposSuperAdmin(true)).toEqual([
      {
        id: -600,
        label: 'Superadministrador',
        icon: 'shield',
        expanded: false,
        children: [
          // superadmin-panel S1: "Panel" is the first entry, the landing page of the section.
          { label: 'Panel', path: '/panel', icon: 'shield' },
          { label: 'Logs de Acceso', path: '/logs-acceso', icon: 'shield' },
          { label: 'Auditoría', path: '/auditoria', icon: 'shield' },
          { label: 'Superadministradores', path: '/superadministradores', icon: 'shield' },
          // T9 (S2, S6): the password policy screen moved here from Configuración.
          { label: 'Módulo de Seguridad', path: '/seguridad', icon: 'shield' },
          // odd/tasks/apikeys.md T4 (S1): API keys of APItarifasOCI.
          { label: 'Llaves de API', path: '/llaves-api', icon: 'shield' }
        ]
      }
    ]);
  });

  it('gives nothing to anyone else', () => {
    expect(service.gruposSuperAdmin(false)).toEqual([]);
  });

  it('no AUGE_MENU id resolves to a superadmin path', () => {
    const items = service.getFlatPermittedItems(
      Array.from({ length: 50 }, (_, i) => ({ id: 600 + i, label: 'Logs de Acceso superadministrador' })),
      new Set(Array.from({ length: 50 }, (_, i) => 600 + i))
    );
    expect(items.map((i) => i.path)).not.toContain('/logs-acceso');
  });

  // T9: /seguridad is a superadmin path now; no AUGE_MENU id (205 included) resolves to it.
  it('no AUGE_MENU id resolves to /seguridad', () => {
    const ids = [...Array.from({ length: 50 }, (_, i) => 180 + i), 205, 206];
    const items = service.getFlatPermittedItems(ids.map((id) => ({ id, label: 'Módulo de Seguridad' })), new Set(ids));
    expect(items.map((i) => i.path)).not.toContain('/seguridad');
  });

  it('is shown under SISTEMA with a shield icon', () => {
    const [seccion] = service.groupIntoSections(service.gruposSuperAdmin(true));
    expect(seccion.label).toBe('SISTEMA');
    expect(service.lineIcon('Superadministrador')).toBe('pi-shield');
  });

  // odd/tasks/seguridad.md T8, S6 by mode (superadmin-multisistema S4, "cada uno separado"): superadmin mode shows
  // only its own group, even if the menu API returned AUGE_MENU groups. Any session in a normal system (a superadmin
  // included) keeps its AUGE_MENU groups and no superadmin group.
  describe('gruposVisibles (T8, S6; superadmin-multisistema S4)', () => {
    const NORMALES = [
      { id: 100, label: 'Inicio', icon: 'home', expanded: false, children: [{ label: 'Inicio', path: '/', icon: 'home' }] },
      { id: 200, label: 'Configuración', icon: 'settings', expanded: false, children: [{ label: 'Usuarios', path: '/usuarios', icon: 'people' }] }
    ];

    it('gives superadmin mode only the Superadministrador group, dropping any AUGE_MENU group', () => {
      expect(service.gruposVisibles(NORMALES, true)).toEqual(service.gruposSuperAdmin(true));
    });

    it('gives a normal system (superadmin or not) its AUGE_MENU groups unchanged and no superadmin group', () => {
      const grupos = service.gruposVisibles(NORMALES, false);
      expect(grupos).toEqual(NORMALES);
      expect(grupos[0]).toBe(NORMALES[0]);
    });
  });

  it('every superadmin path is a route protected by SuperAdminGuard', () => {
    const layoutChildren = routes.find((r) => r.path === '' && r.children)!.children!;
    for (const item of service.gruposSuperAdmin(true).flatMap((g) => g.children)) {
      const route = layoutChildren.find((r) => '/' + r.path === item.path);
      expect(route?.canActivate).toEqual([SuperAdminGuard]);
    }
  });
});
