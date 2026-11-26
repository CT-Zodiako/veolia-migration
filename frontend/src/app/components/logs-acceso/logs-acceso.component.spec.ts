import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { LogsAccesoComponent } from './logs-acceso.component';
import { LogAccesoFila, LogsAccesoService } from '../../services/logs-acceso.service';

// F4 Logs de acceso screen (docs/requerimientos-seguridad-accesos.md §6 RF-F4-7..9, §8 RF-F6-8;
// odd/tasks/seguridad.md S1, S3). Superadmin only: the route guard hides it and the server answers
// 403 to anyone else, which the screen shows instead of the table.

const FILAS: LogAccesoFila[] = [
  {
    id: 2, fecha: '2026-11-20T09:30:05', evento: 'LOGIN', resultado: 'FALLIDO', motivo: 'CLAVE_INCORRECTA',
    motivoEtiqueta: 'Contraseña incorrecta', sisuId: 202, correo: 'ana@veolia.com', superAdmin: false, idSistema: 1,
    ip: '10.0.0.7', userAgent: 'Firefox'
  },
  {
    id: 1, fecha: '2026-11-20T09:00:00', evento: 'LOGIN', resultado: 'EXITOSO', motivo: null, motivoEtiqueta: null,
    sisuId: 303, correo: 'root@veolia.com', superAdmin: true, idSistema: 1, ip: '10.0.0.8', userAgent: 'Chrome'
  }
];

const SIN_FILTROS = { desde: '', hasta: '', usuario: '', resultado: '' };

function setup(servicio: Partial<Record<keyof LogsAccesoService, unknown>> = {}) {
  const logs = {
    consultar: vi.fn(() => of({ filas: FILAS, total: 25, pagina: 1, tamanoPagina: 10 })),
    exportar: vi.fn(() => of({ archivo: new Blob(['x']), truncado: false })),
    ...servicio
  };
  TestBed.configureTestingModule({
    imports: [LogsAccesoComponent],
    providers: [{ provide: LogsAccesoService, useValue: logs }]
  });
  const fixture = TestBed.createComponent(LogsAccesoComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const texts = (selector: string) => Array.from(el.querySelectorAll(selector)).map((n) => n.textContent?.replace(/\s+/g, ' ').trim());
  return { fixture, component: fixture.componentInstance, logs, el, texts };
}

describe('LogsAccesoComponent', () => {
  it('loads the first page without filters and shows the rows', () => {
    const { logs, el, texts } = setup();

    expect(logs.consultar).toHaveBeenCalledTimes(1);
    expect(logs.consultar).toHaveBeenCalledWith(SIN_FILTROS, 1, 10);
    const filas = texts('tbody tr');
    expect(filas).toHaveLength(2);
    expect(filas[0]).toContain('2026-11-20 09:30:05');
    expect(filas[0]).toContain('ana@veolia.com');
    expect(filas[0]).toContain('Fallido');
    expect(filas[0]).toContain('Contraseña incorrecta');
    expect(filas[0]).toContain('10.0.0.7');
    expect(filas[1]).toContain('Exitoso');
    expect(texts('.badge-superadmin')).toEqual(['Superadmin']);
    // The top bar already shows "Logs de Acceso": the screen does not repeat it.
    expect(el.textContent).not.toContain('Logs de Acceso');
  });

  // RF-F4-7: date range, user and result, back to page 1.
  it('searches with the filters from page 1', () => {
    const { component, logs } = setup();
    component.primero = 20;
    component.filtro = { desde: '2026-11-01', hasta: '2026-11-20', usuario: 'ana', resultado: 'FALLIDO' };

    component.buscar();

    expect(logs.consultar).toHaveBeenLastCalledWith({ desde: '2026-11-01', hasta: '2026-11-20', usuario: 'ana', resultado: 'FALLIDO' }, 1, 10);
    expect(component.primero).toBe(0);
  });

  it('pages on the server with the filters of the last search', () => {
    const { component, logs } = setup();
    component.filtro = { ...SIN_FILTROS, usuario: 'ana' };
    component.buscar();
    component.filtro = { ...SIN_FILTROS, usuario: 'otro (sin buscar)' };

    component.cambiarPagina({ first: 20, rows: 10 });

    expect(logs.consultar).toHaveBeenLastCalledWith({ ...SIN_FILTROS, usuario: 'ana' }, 3, 10);
    expect(component.primero).toBe(20);
  });

  it('blocks a range whose start is after its end, without calling the server', () => {
    const { component, fixture, logs, texts } = setup();
    component.filtro = { ...SIN_FILTROS, desde: '2026-11-21', hasta: '2026-11-20' };

    component.buscar();
    fixture.detectChanges();

    expect(logs.consultar).toHaveBeenCalledTimes(1);
    expect(texts('.error-message')).toEqual(['La fecha desde no puede ser posterior a la fecha hasta']);
  });

  it('clears the filters and searches again', () => {
    const { component, logs } = setup();
    component.filtro = { desde: '2026-11-01', hasta: '', usuario: 'x', resultado: 'EXITOSO' };

    component.limpiar();

    expect(component.filtro).toEqual(SIN_FILTROS);
    expect(logs.consultar).toHaveBeenLastCalledWith(SIN_FILTROS, 1, 10);
  });

  // RF-F4-9: an admin who reaches the screen gets the server denial, never the table.
  it('shows the access denial and no table when the server answers 403', () => {
    const { fixture, component, el, texts } = setup({
      consultar: vi.fn(() => throwError(() => ({ status: 403, error: { message: 'Acceso denegado: esta opción es exclusiva del superadministrador' } })))
    });
    fixture.detectChanges();

    expect(component.accesoDenegado).toBe(true);
    expect(el.querySelector('p-table')).toBeNull();
    expect(texts('.error-message')).toEqual(['Acceso denegado: esta opción es exclusiva del superadministrador']);
  });

  it('shows a load error without hiding the filters', () => {
    const { fixture, el, texts } = setup({ consultar: vi.fn(() => throwError(() => ({ status: 500 }))) });
    fixture.detectChanges();

    expect(texts('.error-message')).toEqual(['No se pudieron cargar los logs de acceso']);
    expect(el.querySelector('#logs-usuario')).not.toBeNull();
  });

  // RF-F4-8: export the filtered rows of the last search (all of them, not just the page).
  it('exports the last searched filters and downloads logs-acceso.csv', () => {
    const crear = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:logs');
    const revocar = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const { component, logs } = setup();
    component.filtro = { ...SIN_FILTROS, resultado: 'FALLIDO' };
    component.buscar();
    component.filtro = { ...SIN_FILTROS, resultado: 'EXITOSO' };

    component.exportar();

    expect(logs.exportar).toHaveBeenCalledWith({ ...SIN_FILTROS, resultado: 'FALLIDO' });
    expect(click).toHaveBeenCalledTimes(1);
    expect((click.mock.contexts[0] as HTMLAnchorElement).download).toBe('logs-acceso.csv');
    expect(component.aviso).toBe('');
    crear.mockRestore();
    revocar.mockRestore();
    click.mockRestore();
  });

  it('warns when the export was capped', () => {
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:logs');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const { component } = setup({ exportar: vi.fn(() => of({ archivo: new Blob(['x']), truncado: true })) });

    component.exportar();

    expect(component.aviso).toBe('Se exportaron los primeros 10.000 registros. Acote el filtro para exportar el resto.');
    vi.restoreAllMocks();
  });
});
