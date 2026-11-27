import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../environments/environment';
import { KEEP_ERROR_BODY } from '../interceptors/http-context.tokens';
import { PanelConsulta, SIN_FILTROS_ACCESOS, SuperadminPanelService } from './superadmin-panel.service';

// odd/tasks/superadmin-panel.md T3 (S1-S3, S5). Contract: PanelController.cs (api/v1/auth/panel/*) and the
// extended list endpoints LogAccesoController.cs / AuditoriaController.cs. The server checks the superadmin
// flag on every route; the token is added by authTokenInterceptor.

const PANEL = `${environment.apiBaseUrl}/api/v1/auth/panel`;
const LOGS = `${environment.apiBaseUrl}/api/v1/auth/logsAcceso`;
const AUDITORIA = `${environment.apiBaseUrl}/api/v1/auth/auditoria`;

const CONSULTA: PanelConsulta = { desde: '2026-11-20', hasta: '2026-11-26', horaDesde: 0, horaHasta: 23, sistema: null, tipoUsuario: 'todos' };
const FILTRADA: PanelConsulta = { ...CONSULTA, horaDesde: 7, horaHasta: 17, sistema: 3, tipoUsuario: 'superadmin' };

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { service: TestBed.inject(SuperadminPanelService), http: TestBed.inject(HttpTestingController) };
}

function params(req: { request: { params: { keys(): string[]; get(k: string): string | null } } }): Record<string, string | null> {
  return Object.fromEntries(req.request.params.keys().sort().map((k) => [k, req.request.params.get(k)]));
}

describe('SuperadminPanelService', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('asks the period summary with the dates only when hours, system and user type are the defaults', () => {
    const { service, http } = setup();
    let total = -1;
    service.resumen(CONSULTA).subscribe((r) => (total = r.ingresos.total));

    const req = http.expectOne((r) => r.url === `${PANEL}/resumen`);
    expect(req.request.method).toBe('GET');
    expect(params(req)).toEqual({ desde: '2026-11-20', hasta: '2026-11-26' });
    expect(req.request.context.get(KEEP_ERROR_BODY)).toBe(true);
    req.flush({ ingresos: { total: 8 } });
    expect(total).toBe(8);
  });

  it('sends hours, system and user type when they filter', () => {
    const { service, http } = setup();
    service.sistemas(FILTRADA).subscribe();
    service.motivos(FILTRADA).subscribe();
    const esperado = { desde: '2026-11-20', hasta: '2026-11-26', horaDesde: '7', horaHasta: '17', sistema: '3', tipoUsuario: 'superadmin' };
    expect(params(http.expectOne(`${PANEL}/sistemas?desde=2026-11-20&hasta=2026-11-26&horaDesde=7&horaHasta=17&sistema=3&tipoUsuario=superadmin`))).toEqual(esperado);
    expect(params(http.expectOne((r) => r.url === `${PANEL}/motivos`))).toEqual(esperado);
  });

  it('asks the calendar and one day by system and user type, never by dates', () => {
    const { service, http } = setup();
    service.calendario(null, 'todos').subscribe();
    service.calendario(2, 'normal').subscribe();
    service.dia('2026-11-16', 2, 'todos').subscribe();

    const [todos, filtrado] = http.match((r) => r.url === `${PANEL}/calendario`);
    expect(params(todos)).toEqual({});
    expect(params(filtrado)).toEqual({ sistema: '2', tipoUsuario: 'normal' });
    expect(params(http.expectOne((r) => r.url === `${PANEL}/dia`))).toEqual({ fecha: '2026-11-16', sistema: '2' });
  });

  it('asks the user ranking by order and limit, and the recent activity by source and limit', () => {
    const { service, http } = setup();
    service.usuarios(CONSULTA, 'fallidos', 6).subscribe();
    service.actividad(FILTRADA, 'cambios', 8).subscribe();

    expect(params(http.expectOne((r) => r.url === `${PANEL}/usuarios`))).toEqual({ desde: '2026-11-20', hasta: '2026-11-26', orden: 'fallidos', limite: '6' });
    expect(params(http.expectOne((r) => r.url === `${PANEL}/actividad`))).toMatchObject({ fuente: 'cambios', limite: '8', sistema: '3', tipoUsuario: 'superadmin' });
  });

  it('pages the access list with the panel and list filters; a day chip replaces the dates', () => {
    const { service, http } = setup();
    service.accesos(FILTRADA, { ...SIN_FILTROS_ACCESOS, dia: '2026-11-16', usuario: '  ana ', evento: 'LOGIN', resultado: 'FALLIDO', ip: '10.2', sisuId: 44, orden: 'usuario', direccion: 'asc' }, 2, 10).subscribe();

    const req = http.expectOne((r) => r.url === LOGS);
    expect(params(req)).toEqual({
      desde: '2026-11-16', hasta: '2026-11-16', horaDesde: '7', horaHasta: '17', sistema: '3', tipoUsuario: 'superadmin',
      usuario: 'ana', evento: 'LOGIN', resultado: 'FALLIDO', ip: '10.2', sisuId: '44', orden: 'usuario', direccion: 'asc',
      pagina: '2', tamanoPagina: '10'
    });
  });

  it('exports the same access filters through logsAcceso/exportar as a blob, reading the truncation header', () => {
    const { service, http } = setup();
    let resultado: { archivo: Blob; truncado: boolean } | undefined;
    service.exportarAccesos(CONSULTA, { ...SIN_FILTROS_ACCESOS, resultado: 'EXITOSO' }).subscribe((r) => (resultado = r));

    const req = http.expectOne((r) => r.url === `${LOGS}/exportar`);
    expect(req.request.responseType).toBe('blob');
    expect(params(req)).toEqual({ desde: '2026-11-20', hasta: '2026-11-26', resultado: 'EXITOSO' });
    req.flush(new Blob(['x']), { headers: { 'X-Logs-Truncado': 'true' } });
    expect(resultado?.truncado).toBe(true);
  });

  it('pages the audit list by dates, hours, type, actor and target, ignoring system and user type', () => {
    const { service, http } = setup();
    service.cambios(FILTRADA, { tipo: 'CLAVE_CAMBIADA', actor: ' admin ', objetivo: 'ana' }, 1, 10).subscribe();

    expect(params(http.expectOne((r) => r.url === AUDITORIA))).toEqual({
      desde: '2026-11-20', hasta: '2026-11-26', horaDesde: '7', horaHasta: '17',
      tipo: 'CLAVE_CAMBIADA', usuario: 'admin', objetivo: 'ana', pagina: '1', tamanoPagina: '10'
    });
  });
});
