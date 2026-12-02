import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { AuditoriaService } from './auditoria.service';
import { SuperAdminPerfilService } from './superadmin-perfil.service';

// F5 audit (docs/requerimientos-seguridad-accesos.md §7 RF-F5-10, RF-F5-11) and F6 superadmin screen
// (§8 RF-F6-3); odd/tasks/seguridad.md S4. The server checks the superadmin flag on every endpoint.

const AUDITORIA = `${environment.apiBaseUrl}/api/v1/auth/auditoria`;
const SUPERADMIN = `${environment.apiBaseUrl}/api/v1/auth/superadmin`;

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return {
    auditoria: TestBed.inject(AuditoriaService),
    perfil: TestBed.inject(SuperAdminPerfilService),
    http: TestBed.inject(HttpTestingController)
  };
}

describe('AuditoriaService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('queries one page with only the filters that have a value', () => {
    const { auditoria, http } = setup();

    auditoria.consultar({ desde: '', hasta: '2026-11-25', usuario: ' ada ', tipo: 'POLITICA_CLAVE' }, 3, 10).subscribe();

    const req = http.expectOne((r) => r.url === AUDITORIA);
    expect(req.request.method).toBe('GET');
    expect(req.request.params.keys().sort()).toEqual(['hasta', 'pagina', 'tamanoPagina', 'tipo', 'usuario']);
    expect([req.request.params.get('usuario'), req.request.params.get('tipo'), req.request.params.get('pagina')]).toEqual(['ada', 'POLITICA_CLAVE', '3']);
    req.flush({ filas: [], total: 0, pagina: 3, tamanoPagina: 10 });
  });

  // KPI cards: the summary of the whole filtered set, with the same filters as the list (no paging).
  it('reads the summary with only the filters that have a value', () => {
    const { auditoria, http } = setup();
    let resumen: unknown;

    auditoria.resumen({ desde: '2026-11-01', hasta: '', usuario: ' ada ', tipo: '' }).subscribe((r) => (resumen = r));

    const req = http.expectOne((r) => r.url === `${AUDITORIA}/resumen`);
    expect(req.request.method).toBe('GET');
    expect(req.request.params.keys().sort()).toEqual(['desde', 'usuario']);
    expect(req.request.params.get('usuario')).toBe('ada');
    const cuerpo = { total: 3, actores: 1, afectados: 2, tipos: [{ codigo: 'ROL_CREADO', etiqueta: 'Rol creado', cantidad: 3 }] };
    req.flush(cuerpo);
    expect(resumen).toEqual(cuerpo);
  });

  it('exports as a blob, reports truncation and reads the change types', () => {
    const { auditoria, http } = setup();
    let truncado: boolean | undefined;
    let tipos: unknown;

    auditoria.exportar({ desde: '', hasta: '', usuario: '', tipo: 'SUPERADMIN_OTORGADO' }).subscribe((r) => (truncado = r.truncado));
    auditoria.tipos().subscribe((t) => (tipos = t));

    const exportacion = http.expectOne((r) => r.url === `${AUDITORIA}/exportar`);
    expect(exportacion.request.responseType).toBe('blob');
    expect(exportacion.request.params.keys()).toEqual(['tipo']);
    exportacion.flush(new Blob(['x']), { headers: { 'X-Auditoria-Truncado': 'true' } });
    http.expectOne(`${AUDITORIA}/tipos`).flush([{ codigo: 'USUARIO_CREADO', etiqueta: 'Usuario creado' }]);
    expect(truncado).toBe(true);
    expect(tipos).toEqual([{ codigo: 'USUARIO_CREADO', etiqueta: 'Usuario creado' }]);
  });
});

describe('SuperAdminPerfilService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('lists users and grants or revokes the profile by sisuId', () => {
    const { perfil, http } = setup();

    perfil.listar().subscribe();
    perfil.otorgar(44).subscribe();
    perfil.retirar(45).subscribe();

    expect(http.expectOne(`${SUPERADMIN}/usuarios`).request.method).toBe('GET');
    const otorgar = http.expectOne(`${SUPERADMIN}/otorgar`);
    const retirar = http.expectOne(`${SUPERADMIN}/retirar`);
    expect([otorgar.request.method, otorgar.request.body]).toEqual(['POST', { sisuId: 44 }]);
    expect([retirar.request.method, retirar.request.body]).toEqual(['POST', { sisuId: 45 }]);
  });
});
