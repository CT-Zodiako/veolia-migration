import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { LogsAccesoComponent } from './logs-acceso.component';
import { LogAccesoFila, LogsAccesoPagina, LogsAccesoResumen, LogsAccesoService } from '../../services/logs-acceso.service';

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

const RESUMEN: LogsAccesoResumen = { total: 1234, ingresosExitosos: 800, fallidos: 25, bloqueos: 2, usuarios: 31, ips: 17 };

function setup(servicio: Partial<Record<keyof LogsAccesoService, unknown>> = {}) {
  const logs = {
    consultar: vi.fn(() => of({ filas: FILAS, total: 25, pagina: 1, tamanoPagina: 10 })),
    exportar: vi.fn(() => of({ archivo: new Blob(['x']), truncado: false })),
    resumir: vi.fn(() => of(RESUMEN)),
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
    // The browser (user agent) is still recorded but not shown.
    expect(texts('thead th')).toEqual(['Fecha-hora', 'Evento', 'Resultado', 'Motivo', 'Usuario / correo', 'IP']);
    expect(filas[0]).not.toContain('Firefox');
    expect(filas[1]).not.toContain('Chrome');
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

    // T3b (L12): the notice does not hardcode the server cap.
    expect(component.aviso).toBe('La exportación se limitó al máximo de registros permitido. Acote el filtro para exportar el resto.');
    expect(component.aviso).not.toMatch(/\d/);
    vi.restoreAllMocks();
  });

  // T3b (L12): a page change clears the previous error.
  it('clears a previous error when the page changes', () => {
    const { component, logs } = setup();
    component.error = 'No se pudieron cargar los logs de acceso';

    component.cambiarPagina({ first: 10, rows: 10 });

    expect(logs.consultar).toHaveBeenLastCalledWith(SIN_FILTROS, 2, 10);
    expect(component.error).toBe('');
  });

  // T3b (L12): after a failed page load the paginator goes back to an empty first page, matching the table.
  it('resets the paginator to an empty first page when a page load fails', () => {
    const consultar = vi.fn()
      .mockReturnValueOnce(of({ filas: FILAS, total: 25, pagina: 1, tamanoPagina: 10 }))
      .mockReturnValueOnce(throwError(() => ({ status: 500 })));
    const { component } = setup({ consultar });

    component.cambiarPagina({ first: 20, rows: 10 });

    expect(component.error).toBe('No se pudieron cargar los logs de acceso');
    expect(component.filas).toEqual([]);
    expect(component.total).toBe(0);
    expect(component.primero).toBe(0);
  });

  // T3b (L12): overlapping loads; only the latest response is applied.
  it('applies only the latest of overlapping loads', () => {
    const respuestas: Subject<LogsAccesoPagina>[] = [];
    const consultar = vi.fn(() => {
      const respuesta = new Subject<LogsAccesoPagina>();
      respuestas.push(respuesta);
      return respuesta.asObservable();
    });
    const { component } = setup({ consultar });

    component.cambiarPagina({ first: 10, rows: 10 });
    component.cambiarPagina({ first: 20, rows: 10 });
    respuestas[2].next({ filas: [FILAS[1]], total: 25, pagina: 3, tamanoPagina: 10 });
    respuestas[2].complete();
    respuestas[1].next({ filas: FILAS, total: 99, pagina: 2, tamanoPagina: 10 });
    respuestas[0].next({ filas: FILAS, total: 98, pagina: 1, tamanoPagina: 10 });

    expect(respuestas[0].observed).toBe(false);
    expect(respuestas[1].observed).toBe(false);
    expect(component.filas).toEqual([FILAS[1]]);
    expect(component.total).toBe(25);
    expect(component.primero).toBe(20);
    expect(component.cargando).toBe(false);
  });

  // T3b (L12): the export error body is a Blob; its JSON message is shown, and 403 hides the table like consultar.
  it('shows the server denial from the Blob body when the export answers 403', async () => {
    const cuerpo = new Blob([JSON.stringify({ message: 'Acceso denegado: esta opción es exclusiva del superadministrador' })], { type: 'application/json' });
    const { component, fixture, el } = setup({ exportar: vi.fn(() => throwError(() => ({ status: 403, error: cuerpo }))) });

    component.exportar();

    await vi.waitFor(() => expect(component.accesoDenegado).toBe(true));
    fixture.detectChanges();
    expect(component.error).toBe('Acceso denegado: esta opción es exclusiva del superadministrador');
    expect(component.exportando).toBe(false);
    expect(el.querySelector('p-table')).toBeNull();
  });

  it('falls back to a generic export error when the Blob body is not JSON', async () => {
    const { component } = setup({ exportar: vi.fn(() => throwError(() => ({ status: 500, error: new Blob(['<html>'], { type: 'text/html' }) }))) });

    component.exportar();

    await vi.waitFor(() => expect(component.error).toBe('No se pudieron exportar los logs de acceso'));
    expect(component.accesoDenegado).toBe(false);
  });

  // conectados L11: second-factor events show a Spanish label; LOGIN / LOGOUT keep this screen's wording.
  it('labels every access event in Spanish, never with the raw code', () => {
    const fila = (id: number, evento: string): LogAccesoFila => ({ ...FILAS[1], id, evento });
    const { texts } = setup({
      consultar: vi.fn(() => of({ filas: [fila(3, 'SEGUNDO_FACTOR_ACTIVADO'), fila(2, 'CODIGO_RECUPERACION'), fila(1, 'EVENTO_NUEVO')], total: 3, pagina: 1, tamanoPagina: 10 }))
    });

    const filas = texts('tbody tr');
    expect(filas[0]).toContain('Doble factor activado');
    expect(filas[1]).toContain('Código de recuperación usado');
    expect(filas[2]).toContain('Evento nuevo');
    expect(filas.join(' ')).not.toMatch(/SEGUNDO_FACTOR_ACTIVADO|CODIGO_RECUPERACION|EVENTO_NUEVO/);
  });

  it('keeps "Inicio de sesión" and "Cierre de sesión" for LOGIN and LOGOUT', () => {
    const { component } = setup();

    expect(component.etiquetaEvento('LOGIN')).toBe('Inicio de sesión');
    expect(component.etiquetaEvento('LOGOUT')).toBe('Cierre de sesión');
    expect(component.etiquetaEvento('BLOQUEO_SEGUNDO_FACTOR')).toBe('Bloqueo por códigos fallidos');
  });

  // KPI cards: what the last searched filters match on the server (the whole filtered set, not the page).
  describe('KPI cards', () => {
    // "label value [foot]" of each card (Angular drops the whitespace between the card's elements).
    const tarjetas = (el: HTMLElement) =>
      Array.from(el.querySelectorAll('.kpi-cards article')).map((card) =>
        ['.kpi-label', '.kpi-value', '.kpi-foot']
          .map((s) => card.querySelector(s)?.textContent?.replace(/\s+/g, ' ').trim())
          .filter(Boolean)
          .join(' '));

    it('shows one card per KPI with the server values', () => {
      const { logs, el, texts } = setup();

      expect(logs.resumir).toHaveBeenCalledTimes(1);
      expect(logs.resumir).toHaveBeenCalledWith(SIN_FILTROS);
      expect(tarjetas(el)).toEqual([
        'Total eventos 1.234',
        'Ingresos exitosos 800',
        'Intentos fallidos 25 Incluye códigos de doble factor y bloqueos',
        'Bloqueos de doble factor 2',
        'Usuarios distintos 31',
        'IPs distintas 17'
      ]);
      expect(texts('.kpi-error')).toEqual([]);
    });

    it('refreshes with the new filters on search and on clear, but not on a page change', () => {
      const resumir = vi.fn().mockReturnValueOnce(of(RESUMEN)).mockReturnValue(of({ ...RESUMEN, total: 7 }));
      const { component, fixture, logs, el } = setup({ resumir });
      const filtro = { desde: '2026-11-01', hasta: '2026-11-20', usuario: 'ana', resultado: 'FALLIDO' };
      component.filtro = { ...filtro };

      component.buscar();
      fixture.detectChanges();

      expect(logs.resumir).toHaveBeenLastCalledWith(filtro);
      expect(tarjetas(el)[0]).toBe('Total eventos 7');

      component.cambiarPagina({ first: 10, rows: 10 });
      expect(logs.resumir).toHaveBeenCalledTimes(2);

      component.limpiar();
      expect(logs.resumir).toHaveBeenCalledTimes(3);
      expect(logs.resumir).toHaveBeenLastCalledWith(SIN_FILTROS);
    });

    it('does not ask for KPIs when the date range is invalid', () => {
      const { component, logs } = setup();
      component.filtro = { ...SIN_FILTROS, desde: '2026-11-21', hasta: '2026-11-20' };

      component.buscar();

      expect(logs.resumir).toHaveBeenCalledTimes(1);
    });

    it('marks the cards as loading until the server answers, and applies only the latest answer', () => {
      const respuestas: Subject<LogsAccesoResumen>[] = [];
      const resumir = vi.fn(() => {
        const respuesta = new Subject<LogsAccesoResumen>();
        respuestas.push(respuesta);
        return respuesta.asObservable();
      });
      const { component, fixture, el } = setup({ resumir });

      expect(el.querySelector('.kpi-cards.cargando')).not.toBeNull();
      expect(el.querySelector('.kpi-cards article')?.getAttribute('aria-busy')).toBe('true');
      expect(tarjetas(el)[0]).toBe('Total eventos —');

      component.buscar();
      respuestas[0].next({ ...RESUMEN, total: 99 });
      respuestas[1].next({ ...RESUMEN, total: 5 });
      fixture.detectChanges();

      expect(respuestas[0].observed).toBe(false);
      expect(el.querySelector('.kpi-cards.cargando')).toBeNull();
      expect(tarjetas(el)[0]).toBe('Total eventos 5');
    });

    it('shows a KPI error without hiding the table or the list error area', () => {
      const { el, texts } = setup({ resumir: vi.fn(() => throwError(() => ({ status: 500 }))) });

      expect(texts('.kpi-error')).toEqual(['No se pudieron cargar los indicadores del filtro.']);
      expect(tarjetas(el)[0]).toBe('Total eventos —');
      expect(el.querySelector('.kpi-cards.cargando')).toBeNull();
      expect(texts('tbody tr')).toHaveLength(2);
      expect(texts('.error-message')).toEqual([]);
    });

    it('clears a previous KPI error when a new search succeeds', () => {
      const resumir = vi.fn()
        .mockReturnValueOnce(throwError(() => ({ status: 500 })))
        .mockReturnValueOnce(of(RESUMEN));
      const { component, fixture, el, texts } = setup({ resumir });

      component.buscar();
      fixture.detectChanges();

      expect(texts('.kpi-error')).toEqual([]);
      expect(tarjetas(el)[1]).toBe('Ingresos exitosos 800');
    });
  });

  it('spans the empty-table message over every column', () => {
    const { el } = setup({ consultar: vi.fn(() => of({ filas: [], total: 0, pagina: 1, tamanoPagina: 10 })) });

    const vacio = el.querySelector('tbody td');
    expect(vacio?.textContent?.trim()).toBe('No hay registros para el filtro seleccionado.');
    expect(vacio?.getAttribute('colspan')).toBe(String(el.querySelectorAll('thead th').length));
  });

  it('labels results from the same options the filter offers', () => {
    const { component } = setup();

    expect(component.resultados.filter((o) => o.value).map((o) => component.etiquetaResultado(o.value))).toEqual(['Exitoso', 'Fallido']);
    expect(component.etiquetaResultado('OTRO')).toBe('OTRO');
  });
});
