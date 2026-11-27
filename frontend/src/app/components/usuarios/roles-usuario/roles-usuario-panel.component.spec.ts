import { TestBed } from '@angular/core/testing';
import { Observable, of, throwError } from 'rxjs';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { RolesUsuarioPanelComponent } from './roles-usuario-panel.component';
import { AuthService, MenuCatalogItem, Usuario } from '../../../services/auth.service';
import { Rol, RolDeUsuario, RolesService } from '../../../services/roles.service';

// odd/tasks/roles.md T4 (S1 RF-F1-7/8, S2 "retirar un rol no elimina permisos directos", S5 artboard 03 side panel):
// the roles of a user (assign/remove through the API, server 403 shown as is) and the effective menu in columns
// with the origin of each item: Rol / Directo / Ambos. Direct permissions come from the Permisos tab endpoint
// (getMenuUserOptions) and are never written here.

const CATALOGO: MenuCatalogItem[] = [
  { id: 100, label: 'Inicio', parentId: null, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 200, label: 'Configuración', parentId: null, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 201, label: 'APS', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 202, label: 'Empresas', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 204, label: 'Usuarios', parentId: 200, sistemaId: 1, sistemaNombre: 'VEO-REGULATOR' },
  { id: 800, label: 'Sui', parentId: null, sistemaId: 3, sistemaNombre: 'SUI 853' },
  { id: 801, label: 'Formatos y Formularios', parentId: 800, sistemaId: 3, sistemaNombre: 'SUI 853' }
];

const ANA: Usuario = { SISU_ID: 15, SISU_NOMBRE: 'Ana María', SISU_APELLIDO: 'Ríos', SISU_CORREO: 'ana@veolia.com', SISU_ESTADO: 1 };

const ANALISTA: RolDeUsuario = { id: 1, nombre: 'Analista', descripcion: null, estado: 1, activo: true, items: [200, 201, 202, 800, 801] };
const HISTORICO: RolDeUsuario = { id: 2, nombre: 'Histórico', descripcion: null, estado: 0, activo: false, items: [200, 204] };
const CONSULTA: Rol = { id: 3, nombre: 'Consulta', descripcion: null, estado: 1, activo: true, usuariosAsignados: 0, cantidadItems: 1 };
const INACTIVO: Rol = { id: 4, nombre: 'Viejo', descripcion: null, estado: 0, activo: false, usuariosAsignados: 0, cantidadItems: 1 };

function listado(r: RolDeUsuario): Rol {
  return { id: r.id, nombre: r.nombre, descripcion: r.descripcion, estado: r.estado, activo: r.activo, usuariosAsignados: 1, cantidadItems: r.items.length };
}

function render(opts: { asignar?: () => Observable<unknown>; rolesUsuario?: RolDeUsuario[] } = {}) {
  const rolesUsuario = opts.rolesUsuario ?? [ANALISTA, HISTORICO];
  const roles = {
    rolesDeUsuario: vi.fn(() => of(rolesUsuario.map((r) => ({ ...r })))),
    listar: vi.fn(() => of([...rolesUsuario.map(listado), CONSULTA, INACTIVO])),
    asignar: vi.fn(opts.asignar ?? (() => of({ message: 'Rol asignado al usuario' }))),
    retirar: vi.fn(() => of({ message: 'Rol retirado del usuario' }))
  };
  const auth = {
    getMenuCatalog: vi.fn(() => of(CATALOGO)),
    // Direct permissions come with their parent ids, as the Permisos tab saves them.
    getMenuUserOptions: vi.fn(() => of([100, 200, 202])),
    getSistemasPorUsuario: vi.fn(() => of({ asignados: [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-REGULATOR' }], sinAsignar: [] })),
    uptUserMenu: vi.fn()
  };
  const confirmation = { confirm: vi.fn() };
  TestBed.configureTestingModule({
    imports: [RolesUsuarioPanelComponent],
    providers: [
      { provide: RolesService, useValue: roles },
      { provide: AuthService, useValue: auth },
      { provide: ConfirmationService, useValue: confirmation }
    ]
  });
  const fixture = TestBed.createComponent(RolesUsuarioPanelComponent);
  fixture.componentRef.setInput('usuario', ANA);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const texto = (sel: string) => Array.from(el.querySelectorAll(sel)).map((n) => (n.textContent ?? '').replace(/\s+/g, ' ').trim());
  const cambiados: RolDeUsuario[][] = [];
  fixture.componentInstance.rolesCambiados.subscribe((r: RolDeUsuario[]) => cambiados.push(r));
  return { fixture, component: fixture.componentInstance, roles, auth, confirmation, el, texto, cambiados };
}

describe('RolesUsuarioPanelComponent', () => {
  it('shows the user roles, marking an inactive one as not granting access', () => {
    const { texto, auth, roles } = render();

    expect(roles.rolesDeUsuario).toHaveBeenCalledWith(15);
    expect(auth.getMenuUserOptions).toHaveBeenCalledWith(15);
    expect(auth.getSistemasPorUsuario).toHaveBeenCalledWith('ana@veolia.com');
    expect(texto('#roles-usuario-titulo')).toEqual(['Roles y accesos · Ana María Ríos']);
    expect(texto('.rol-chip b')).toEqual(['Analista', 'Histórico']);
    expect(texto('.rol-chip small')).toEqual(['3 ítems', 'Inactivo · no otorga acceso']);
  });

  it('shows the effective menu in columns with the origin of each item: Rol, Directo or Ambos', () => {
    const { texto, el, auth } = render();

    expect(texto('table.origen thead th')).toEqual(['Ítem de menú', 'Analista', 'Histórico (inactivo)', 'Directo', 'Origen']);
    expect(texto('table.origen tr.grupo td')).toEqual(['VEO-REGULATOR · Configuración', 'VEO-REGULATOR · General']);
    const filas = Array.from(el.querySelectorAll('table.origen tr.item') as NodeListOf<HTMLTableRowElement>)
      .map((tr) => [tr.cells[0].textContent!.trim(), tr.querySelector('.origen-label')!.textContent!.trim()]);
    expect(filas).toEqual([['APS', 'Rol'], ['Empresas', 'Ambos'], ['Inicio', 'Directo']]);
    // Usuarios (204) is only in the inactive role: no access, so no row.
    expect(texto('.efectivo-cnt')).toEqual(['3 ítems efectivos']);
    // 801 comes from an active role, but SUI 853 is not assigned to the user.
    expect(texto('.ocultos')).toEqual(['1 ítem de sus roles no se muestra: es de SUI 853, sistema que no tiene asignado.']);
    expect(auth.uptUserMenu).not.toHaveBeenCalled();
  });

  it('removes a role after a confirmation that states the direct permissions stay', () => {
    const { component, roles, confirmation, cambiados } = render();
    component.retirar(component.rolesUsuario[0]);

    const confirmacion = confirmation.confirm.mock.calls[0][0] as Confirmation;
    expect(confirmacion.header).toBe('Retirar rol');
    expect(confirmacion.message).toBe('¿Seguro que desea retirar el rol «Analista» a Ana María Ríos? Dejará de ver 1 ítem que solo le daba este rol '
      + 'desde su próximo inicio de sesión o consulta de menú. Sus permisos directos se mantienen.');
    expect(roles.retirar).not.toHaveBeenCalled();

    confirmacion.accept!();
    expect(roles.retirar).toHaveBeenCalledWith(15, 1);
    expect(component.exito).toBe('Rol retirado del usuario');
    expect(roles.rolesDeUsuario).toHaveBeenCalledTimes(2);
    expect(cambiados).toHaveLength(1);
  });

  it('offers only the active roles the user does not have, and assigns one', () => {
    const { component, roles, cambiados } = render();

    expect(component.rolesAsignables.map((r) => r.nombre)).toEqual(['Consulta']);
    component.rolSeleccionado = 3;
    component.asignar();

    expect(roles.asignar).toHaveBeenCalledWith(15, 3);
    expect(component.exito).toBe('Rol asignado al usuario');
    expect(cambiados).toHaveLength(1);
  });

  it('shows the server 403 message when the target is a superadmin', () => {
    const msg = 'Solo un superadministrador puede modificar, restablecer la contraseña o cambiar las asignaciones de otro superadministrador.';
    const { component, fixture, texto, cambiados } = render({ asignar: () => throwError(() => ({ status: 403, error: { message: msg } })) });
    component.rolSeleccionado = 3;
    component.asignar();
    fixture.detectChanges();

    expect(texto('.error-message')).toEqual([msg]);
    expect(cambiados).toHaveLength(0);
  });

  it('says the user has no roles and that the direct permissions keep working', () => {
    const { texto, component } = render({ rolesUsuario: [] });
    expect(component.rolesAsignables.map((r) => r.nombre)).toEqual(['Consulta']);
    expect(texto('.sin-roles')).toEqual(['Sin roles asignados. Sus permisos directos siguen funcionando igual.']);
  });
});
