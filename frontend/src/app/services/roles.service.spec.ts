import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { EXPECTED_ERROR_STATUSES, KEEP_ERROR_BODY } from '../interceptors/http-context.tokens';
import { RolesService, mensajeErrorRoles, normalizarNombreRol } from './roles.service';

// odd/tasks/roles.md T4 (S1, S3, S5). Contract: backend/Veolia.Api/Modules/Auth/Roles/RolesController.cs
// (api/v1/auth/roles, admin only, checked on the server). The token is added by authTokenInterceptor.

const BASE = `${environment.apiBaseUrl}/api/v1/auth/roles`;

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { service: TestBed.inject(RolesService), http: TestBed.inject(HttpTestingController) };
}

describe('RolesService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('lists the roles and reads one role with its items, keeping the error body', () => {
    const { service, http } = setup();
    let nombres: string[] = [];
    let items: number[] = [];
    service.listar().subscribe((roles) => (nombres = roles.map((r) => r.nombre)));
    service.obtener(7).subscribe((rol) => (items = rol.items));

    const lista = http.expectOne(BASE);
    expect(lista.request.method).toBe('GET');
    expect(lista.request.context.get(KEEP_ERROR_BODY)).toBe(true);
    lista.flush([{ id: 7, nombre: 'Analista tarifas', descripcion: null, estado: 1, activo: true, usuariosAsignados: 2, cantidadItems: 3 }]);

    const detalle = http.expectOne(`${BASE}/7`);
    expect(detalle.request.method).toBe('GET');
    detalle.flush({ id: 7, nombre: 'Analista tarifas', activo: true, usuariosAsignados: 2, cantidadItems: 3, items: [200, 201, 204] });

    expect(nombres).toEqual(['Analista tarifas']);
    expect(items).toEqual([200, 201, 204]);
  });

  it('creates and edits a role with the trimmed, collapsed name, its description and items', () => {
    const { service, http } = setup();
    service.crear({ nombre: '  Analista   SUI ', descripcion: '  Consulta  ', items: [800, 801] }).subscribe();
    service.editar(3, { nombre: 'Consulta', descripcion: '', items: [] }).subscribe();

    const crear = http.expectOne((r) => r.method === 'POST' && r.url === BASE);
    expect(crear.request.body).toEqual({ nombre: 'Analista SUI', descripcion: 'Consulta', items: [800, 801] });
    expect(crear.request.context.get(KEEP_ERROR_BODY)).toBe(true);
    expect(crear.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    crear.flush({ id: 9, message: 'Rol creado' }, { status: 201, statusText: 'Created' });

    const editar = http.expectOne(`${BASE}/3`);
    expect(editar.request.method).toBe('PUT');
    expect(editar.request.body).toEqual({ nombre: 'Consulta', descripcion: null, items: [] });
    editar.flush({ message: 'Rol actualizado' });
  });

  it('deactivates, reactivates and deletes a role', () => {
    const { service, http } = setup();
    service.desactivar(4).subscribe();
    service.reactivar(4).subscribe();
    service.eliminar(4).subscribe();

    const desactivar = http.expectOne(`${BASE}/4/desactivar`);
    expect(desactivar.request.method).toBe('POST');
    desactivar.flush({ message: 'Rol desactivado' });
    const reactivar = http.expectOne(`${BASE}/4/reactivar`);
    expect(reactivar.request.method).toBe('POST');
    reactivar.flush({ message: 'Rol reactivado' });
    const eliminar = http.expectOne((r) => r.method === 'DELETE' && r.url === `${BASE}/4`);
    expect(eliminar.request.context.get(EXPECTED_ERROR_STATUSES)).toEqual([400, 404, 409]);
    eliminar.flush({ message: 'Rol eliminado' });
  });

  it('reads the roles of a user and assigns or removes one by rolId', () => {
    const { service, http } = setup();
    let roles: string[] = [];
    let sistemas: Array<number[] | undefined> = [];
    service.rolesDeUsuario(15).subscribe((r) => {
      roles = r.map((x) => x.nombre);
      sistemas = r.map((x) => x.sistemas);
    });
    service.asignar(15, 3).subscribe();
    service.retirar(15, 3).subscribe();

    const lista = http.expectOne(`${BASE}/usuarios/15`);
    expect(lista.request.method).toBe('GET');
    // roles-prevalecen S3/S4: `sistemas` = MENU_SISTEMA of the role's active options; an older API omits it.
    lista.flush([
      { id: 3, nombre: 'Consulta SUI', descripcion: null, estado: 1, activo: true, items: [800, 801], sistemas: [3] },
      { id: 4, nombre: 'Antiguo', descripcion: null, estado: 1, activo: true, items: [200] }
    ]);
    const asignar = http.expectOne(`${BASE}/usuarios/15/asignar`);
    expect(asignar.request.method).toBe('POST');
    expect(asignar.request.body).toEqual({ rolId: 3 });
    asignar.flush({ message: 'Rol asignado al usuario' });
    const retirar = http.expectOne(`${BASE}/usuarios/15/retirar`);
    expect(retirar.request.body).toEqual({ rolId: 3 });
    retirar.flush({ message: 'Rol retirado del usuario' });

    expect(roles).toEqual(['Consulta SUI', 'Antiguo']);
    expect(sistemas).toEqual([[3], undefined]);
  });

  // T3b (L16): the chips of the Usuarios "Roles" column come from one request for every user.
  it('reads the roles of every user in one request (GET roles/usuarios), keeping the error body', () => {
    const { service, http } = setup();
    let leidos: Array<[number, string[]]> = [];
    service.rolesPorUsuario().subscribe((u) => (leidos = u.map((x) => [x.sisuId, x.roles.map((r) => `${r.id}:${r.nombre}:${r.activo}`)])));

    const lista = http.expectOne(`${BASE}/usuarios`);
    expect(lista.request.method).toBe('GET');
    expect(lista.request.context.get(KEEP_ERROR_BODY)).toBe(true);
    lista.flush([{ sisuId: 15, roles: [{ id: 3, nombre: 'Consulta SUI', activo: true }, { id: 9, nombre: 'Histórico', activo: false }] }]);

    expect(leidos).toEqual([[15, ['3:Consulta SUI:true', '9:Histórico:false']]]);
  });

  it('passes the server message of a rejection (409 duplicate) to the subscriber', () => {
    const { service, http } = setup();
    let mensaje = '';
    service.crear({ nombre: 'Consulta', descripcion: null, items: [] }).subscribe({
      error: (err) => (mensaje = mensajeErrorRoles(err, 'No se pudo crear el rol'))
    });

    http.expectOne(BASE).flush({ message: 'Ya existe un rol con ese nombre' }, { status: 409, statusText: 'Conflict' });

    expect(mensaje).toBe('Ya existe un rol con ese nombre');
  });
});

describe('roles helpers', () => {
  it('normalizes a role name like the server: trimmed, inner blanks collapsed', () => {
    expect(normalizarNombreRol('  Analistas   SUI ')).toBe('Analistas SUI');
    expect(normalizarNombreRol('   ')).toBe('');
  });

  it('takes the server message of an error body, or the fallback', () => {
    expect(mensajeErrorRoles({ status: 400, error: { message: 'El nombre del rol es obligatorio' } }, 'x')).toBe('El nombre del rol es obligatorio');
    expect(mensajeErrorRoles({ status: 0 }, 'No se pudieron cargar los roles')).toBe('No se pudieron cargar los roles');
    expect(mensajeErrorRoles(new Error('Mensaje del interceptor'), 'x')).toBe('Mensaje del interceptor');
  });
});
