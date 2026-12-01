import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { LogsAccesoService } from './logs-acceso.service';

// F4 Logs de acceso (docs/requerimientos-seguridad-accesos.md §6 RF-F4-7, RF-F4-8; odd/tasks/seguridad.md S3).
// The server checks the superadmin flag on both endpoints; the token is added by authTokenInterceptor.

const URL = `${environment.apiBaseUrl}/api/v1/auth/logsAcceso`;

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { service: TestBed.inject(LogsAccesoService), http: TestBed.inject(HttpTestingController) };
}

describe('LogsAccesoService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('queries one page with only the filters that have a value', () => {
    const { service, http } = setup();
    let total = 0;

    service.consultar({ desde: '2026-11-01', hasta: '', usuario: '  ana ', resultado: 'FALLIDO' }, 2, 10).subscribe((p) => (total = p.total));

    const req = http.expectOne((r) => r.url === URL);
    expect(req.request.method).toBe('GET');
    expect(req.request.params.keys().sort()).toEqual(['desde', 'pagina', 'resultado', 'tamanoPagina', 'usuario']);
    expect(req.request.params.get('desde')).toBe('2026-11-01');
    expect(req.request.params.get('usuario')).toBe('ana');
    expect(req.request.params.get('resultado')).toBe('FALLIDO');
    expect(req.request.params.get('pagina')).toBe('2');
    expect(req.request.params.get('tamanoPagina')).toBe('10');
    req.flush({ filas: [], total: 7, pagina: 2, tamanoPagina: 10 });
    expect(total).toBe(7);
  });

  // KPI cards: the same filters as the list, over the whole filtered set (no paging parameters).
  it('summarizes the filtered set with the same filters as the list', () => {
    const { service, http } = setup();
    let resumen: unknown;

    service.resumir({ desde: '', hasta: '2026-11-20', usuario: ' ana ', resultado: 'FALLIDO' }).subscribe((r) => (resumen = r));

    const req = http.expectOne((r) => r.url === `${URL}/resumen`);
    expect(req.request.method).toBe('GET');
    expect(req.request.params.keys().sort()).toEqual(['hasta', 'resultado', 'usuario']);
    expect(req.request.params.get('usuario')).toBe('ana');
    const cuerpo = { total: 9, ingresosExitosos: 4, fallidos: 3, bloqueos: 1, usuarios: 2, ips: 5 };
    req.flush(cuerpo);
    expect(resumen).toEqual(cuerpo);
  });

  it('exports the filtered rows as a blob and reports truncation from the header', () => {
    const { service, http } = setup();
    let resultado: { archivo: Blob; truncado: boolean } | undefined;

    service.exportar({ desde: '', hasta: '2026-11-20', usuario: '', resultado: '' }).subscribe((r) => (resultado = r));

    const req = http.expectOne((r) => r.url === `${URL}/exportar`);
    expect(req.request.method).toBe('GET');
    expect(req.request.responseType).toBe('blob');
    expect(req.request.params.keys()).toEqual(['hasta']);
    req.flush(new Blob(['x'], { type: 'text/csv' }), { headers: { 'X-Logs-Truncado': 'true' } });
    expect(resultado?.truncado).toBe(true);
    expect(resultado?.archivo.size).toBe(1);
  });
});
