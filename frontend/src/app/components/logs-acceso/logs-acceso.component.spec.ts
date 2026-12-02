import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { LogsAccesoComponent } from './logs-acceso.component';
import { LogAccesoFila, LogsAccesoPagina, LogsAccesoResumen, LogsAccesoService } from '../../services/logs-acceso.service';
import { AuthService, Sistema } from '../../services/auth.service';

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

const SISTEMAS: Sistema[] = [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-REGULATOR' }, { SIST_ID: 2, SIST_NOMBRE: 'SUI853' }];

function setup(servicio: Partial<Record<keyof LogsAccesoService, unknown>> = {}, getAllSistemas: () => unknown = vi.fn(() => of(SISTEMAS))) {
  const logs = {
    consultar: vi.fn(() => of({ filas: FILAS, total: 25, pagina: 1, tamanoPagina: 10 })),
    exportar: vi.fn(() => of({ archivo: new Blob(['x']), truncado: false })),
    resumir: vi.fn(() => of(RESUMEN)),
    ...servicio
  };
  const auth = { getAllSistemas };
  TestBed.configureTestingModule({
    imports: [LogsAccesoComponent],
    providers: [{ provide: LogsAccesoService, useValue: logs }, { provide: AuthService, useValue: auth }]
  });
  const fixture = TestBed.createComponent(LogsAccesoComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const texts = (selector: string) => Array.from(el.querySelectorAll(selector)).map((n) => n.textContent?.replace(/\s+/g, ' ').trim());
  const click = (selector: string) => {
    (el.querySelector(selector) as HTMLElement).click();
    fixture.detectChanges();
  };
  return { fixture, component: fixture.componentInstance, logs, auth, el, texts, click };
}

const EVENTO = 'li[app-bitacora-evento]';
const pagina = (filas: LogAccesoFila[], total = filas.length) => of({ filas, total, pagina: 1, tamanoPagina: 10 });

describe('LogsAccesoComponent', () => {
  // "hace X" and "Hoy" are measured against the browser clock (the list API sends no server time).
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 10, 20, 9, 34, 0));
  });
  afterEach(() => vi.useRealTimers());

  // control-bitacora S2: the page reads as a log grouped by day, one sentence per event.
  it('loads the first page without filters and shows it as a day-grouped log', () => {
    const { logs, el, texts } = setup();

    expect(logs.consultar).toHaveBeenCalledTimes(1);
    expect(logs.consultar).toHaveBeenCalledWith(SIN_FILTROS, 1, 10);
    expect(el.querySelector('p-table')).toBeNull();
    expect(texts('.bitacora-barra h2')).toEqual(['Bitácora de accesos']);
    expect(texts('.bitacora-barra .count')).toEqual(['1–10 de 25 · más recientes primero']);
    expect(texts('app-bitacora-dia h3')).toEqual(['Hoy · viernes 20 de noviembre 2 eventos en esta página · 1 fallido']);
    expect(texts(`${EVENTO} p.it-s`)).toEqual(['ana@veolia.com no pudo iniciar sesión', 'root@veolia.com Superadmin inició sesión']);

    const [fallido, exitoso] = Array.from(el.querySelectorAll(EVENTO));
    expect(fallido.classList).toContain('bad');
    expect(exitoso.classList).not.toContain('bad');
    expect(fallido.querySelector('.node')?.getAttribute('title')).toBe('Inicio de sesión');
    expect(fallido.querySelector('.node i')?.classList).toContain('pi-sign-in');
    const filas = texts(EVENTO);
    expect(texts(`${EVENTO} time`)).toEqual(['09:30:05 hace 3 min', '09:00:00 hace 34 min']);
    expect(texts(`${EVENTO} .resultado`)).toEqual(['Fallido', 'Exitoso']);
    expect(filas[0]).toContain('Inicio de sesión');
    expect(filas[0]).toContain('Contraseña incorrecta');
    expect(filas[0]).toContain('en VEO-REGULATOR');
    expect(texts(`${EVENTO} .it-r`)).toEqual(['10.0.0.7', '10.0.0.8']);
    // The result is an icon plus its word, never color alone.
    expect(fallido.querySelector('.resultado i')?.classList).toContain('pi-times');
    expect(exitoso.querySelector('.resultado i')?.classList).toContain('pi-check');
    // The browser (user agent) is still recorded but not shown.
    expect(filas[0]).not.toContain('Firefox');
    expect(filas[1]).not.toContain('Chrome');
    expect(texts('.badge-superadmin')).toEqual(['Superadmin']);
    expect(el.querySelector('p-paginator')).not.toBeNull();
    // The top bar already shows "Logs de Acceso": the screen does not repeat it.
    expect(el.textContent).not.toContain('Logs de Acceso');
  });

  it('starts a new group for each day and names a missing account and system', () => {
    const otroDia: LogAccesoFila = { ...FILAS[1], id: 0, fecha: '2026-11-19T18:05:44', correo: null, superAdmin: false, idSistema: null, ip: null };
    const { texts } = setup({ consultar: vi.fn(() => pagina([...FILAS, otroDia])) });

    expect(texts('app-bitacora-dia h3')).toEqual([
      'Hoy · viernes 20 de noviembre 2 eventos en esta página · 1 fallido',
      'Ayer · jueves 19 de noviembre 1 evento en esta página'
    ]);
    const ultimo = texts(EVENTO)[2];
    expect(ultimo).toContain('Cuenta sin identificar inició sesión');
    // A successful login without system is a Control-mode session (see the allSistemas test below).
    expect(ultimo).toContain('en Control');
    expect(texts(`${EVENTO} .it-r`)[2]).toBe('Sin IP');
    // Older days carry no relative time: the day header already says "Ayer".
    expect(texts(`${EVENTO} time`)[2]).toBe('18:05:44');
  });

  // The list API returns only idSistema: the name comes from allSistemas (reachable in Control mode), loaded once.
  // The log stores no system for the Control mode (LoginController: idSistemaLog null for -1, logout in that mode),
  // so a successful login or logout without system is "en Control"; other rows without system are "sin sistema".
  it('names the system of each event from allSistemas, loaded once per screen', () => {
    const fila = (id: number, cambios: Partial<LogAccesoFila>): LogAccesoFila => ({ ...FILAS[1], id, superAdmin: false, ...cambios });
    const filas = [
      fila(6, { idSistema: 2 }),
      fila(5, { idSistema: 9 }),
      fila(4, { idSistema: null }),
      fila(3, { idSistema: null, evento: 'LOGOUT' }),
      fila(2, { idSistema: -1 }),
      fila(1, { idSistema: null, resultado: 'FALLIDO', motivo: 'CLAVE_INCORRECTA', motivoEtiqueta: 'Contraseña incorrecta' })
    ];
    const { component, fixture, auth, texts } = setup({ consultar: vi.fn(() => pagina(filas)) });

    expect(texts(`${EVENTO} p.it-m`).map((m) => m!.replace(/^.*(en |sin )/, '$1'))).toEqual([
      'en SUI853', 'en Sistema 9', 'en Control', 'en Control', 'en Control', 'sin sistema'
    ]);

    component.cambiarPagina({ first: 10, rows: 10 });
    component.buscar();
    fixture.detectChanges();
    expect(auth.getAllSistemas).toHaveBeenCalledTimes(1);
  });

  it('falls back to "Sistema N" when the system names cannot be loaded, and shows them when they arrive later', () => {
    const nombres = new Subject<Sistema[]>();
    const { fixture, texts } = setup({}, vi.fn(() => nombres));

    expect(texts(EVENTO)[0]).toContain('en Sistema 1');

    nombres.next(SISTEMAS);
    fixture.detectChanges();
    expect(texts(EVENTO)[0]).toContain('en VEO-REGULATOR');

    TestBed.resetTestingModule();
    const fallido = setup({}, vi.fn(() => throwError(() => ({ status: 500 }))));
    expect(fallido.texts(EVENTO)[0]).toContain('en Sistema 1');
    expect(fallido.texts('.error-message')).toEqual([]);
  });

  // control-bitacora S2: consecutive failed attempts of one account collapse into "N veces en X s".
  it('collapses a burst of failed attempts into one line that expands to every attempt', () => {
    const intento = (id: number, fecha: string): LogAccesoFila => ({ ...FILAS[0], id, fecha, ip: `10.0.0.${id}` });
    const filas = [intento(13, '2026-11-20T09:33:02'), intento(12, '2026-11-20T09:32:40'), intento(11, '2026-11-20T09:32:21'), FILAS[1]];
    const { el, texts, click } = setup({ consultar: vi.fn(() => pagina(filas)) });

    expect(texts('app-bitacora-dia h3')).toEqual(['Hoy · viernes 20 de noviembre 4 eventos en esta página · 3 fallidos']);
    expect(texts(`${EVENTO} p.it-s`)).toEqual(['ana@veolia.com no pudo iniciar sesión 3 veces en 41 s', 'root@veolia.com Superadmin inició sesión']);
    const boton = el.querySelector(`${EVENTO} button.ver-intentos`) as HTMLButtonElement;
    expect(boton.textContent?.trim()).toBe('Ver los 3 intentos');
    expect(boton.getAttribute('aria-expanded')).toBe('false');
    expect(el.querySelector('.intentos')).toBeNull();

    click(`${EVENTO} button.ver-intentos`);

    expect(boton.getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelector('.intentos')?.id).toBe(boton.getAttribute('aria-controls'));
    expect(texts('.intentos li')).toEqual([
      '09:33:02 Contraseña incorrecta 10.0.0.13',
      '09:32:40 Contraseña incorrecta 10.0.0.12',
      '09:32:21 Contraseña incorrecta 10.0.0.11'
    ]);

    click(`${EVENTO} button.ver-intentos`);
    expect(el.querySelector('.intentos')).toBeNull();
  });

  // control-bitacora S3: loading, no results and error states inside the log card.
  it('shows a loading state while the page loads', () => {
    const { el, texts } = setup({ consultar: vi.fn(() => new Subject<LogsAccesoPagina>()) });

    expect(texts('.estado-cargando[role="status"]')).toEqual(['Cargando logs de acceso…']);
    expect(el.querySelector('.bitacora')?.getAttribute('aria-busy')).toBe('true');
    expect(el.querySelectorAll(EVENTO)).toHaveLength(0);
  });

  it('shows the applied filters as removable chips; removing one searches again without it', () => {
    const { component, fixture, logs, el, texts, click } = setup();
    component.filtro = { desde: '2026-11-01', hasta: '2026-11-20', usuario: 'ana', resultado: 'FALLIDO' };
    component.buscar();
    fixture.detectChanges();
    expect(texts('.bitacora-barra .chip')).toEqual(['Desde 01/11/2026', 'Hasta 20/11/2026', 'Usuario: ana', 'Resultado: Fallido']);
    component.filtro = { ...SIN_FILTROS, usuario: 'otro (sin buscar)' };

    click('.bitacora-barra .chip button[aria-label="Quitar filtro Desde"]');

    expect(logs.consultar).toHaveBeenLastCalledWith({ desde: '', hasta: '2026-11-20', usuario: 'ana', resultado: 'FALLIDO' }, 1, 10);
    expect(component.filtro).toEqual({ desde: '', hasta: '2026-11-20', usuario: 'ana', resultado: 'FALLIDO' });
    expect(texts('.bitacora-barra .chip')).toEqual(['Hasta 20/11/2026', 'Usuario: ana', 'Resultado: Fallido']);
    expect(el.querySelector('.bitacora-barra .chip button')?.getAttribute('aria-label')).toBe('Quitar filtro Hasta');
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
    expect(el.querySelector('.bitacora')).toBeNull();
    expect(el.querySelector('.estado-error')).toBeNull();
    expect(texts('.error-message')).toEqual(['Acceso denegado: esta opción es exclusiva del superadministrador']);
  });

  it('shows a load error inside the log, keeps the filters and retries the same search', () => {
    const consultar = vi.fn()
      .mockReturnValueOnce(throwError(() => ({ status: 500 })))
      .mockReturnValue(pagina(FILAS, 25));
    const { fixture, el, texts, click } = setup({ consultar });
    fixture.detectChanges();

    expect(texts('.estado-error[role="alert"] b')).toEqual(['No se pudieron cargar los logs de acceso']);
    expect(texts('.estado-error')[0]).toContain('El registro es de solo lectura: no se modificó nada. Se conservan sus filtros.');
    // Not repeated above the KPI cards.
    expect(texts('.error-message')).toEqual([]);
    expect(el.querySelector('#logs-usuario')).not.toBeNull();

    click('.estado-error button');

    expect(consultar).toHaveBeenCalledTimes(2);
    expect(consultar).toHaveBeenLastCalledWith(SIN_FILTROS, 1, 10);
    expect(el.querySelector('.estado-error')).toBeNull();
    expect(el.querySelectorAll(EVENTO)).toHaveLength(2);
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
    expect(el.querySelector('.bitacora')).toBeNull();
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

    const filas = texts(EVENTO);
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
      expect(texts(EVENTO)).toHaveLength(2);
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

  it('shows the no-results state with the applied filters and "Limpiar filtros"', () => {
    const { component, fixture, logs, el, texts, click } = setup({ consultar: vi.fn(() => pagina([])) });
    expect(texts('.estado-vacio b')).toEqual(['No hay registros para el filtro seleccionado.']);
    // Without filters there is nothing to clear.
    expect(el.querySelector('.estado-vacio button')).toBeNull();
    expect(texts('.bitacora-barra .count')).toEqual(['0 resultados']);

    component.filtro = { ...SIN_FILTROS, usuario: 'j.perez', resultado: 'EXITOSO' };
    component.buscar();
    fixture.detectChanges();

    expect(texts('.estado-vacio .chip')).toEqual(['Usuario: j.perez', 'Resultado: Exitoso']);
    expect(el.querySelectorAll(EVENTO)).toHaveLength(0);

    click('.estado-vacio .limpiar-filtros button');

    expect(component.filtro).toEqual(SIN_FILTROS);
    expect(logs.consultar).toHaveBeenLastCalledWith(SIN_FILTROS, 1, 10);
  });

  it('labels results from the same options the filter offers', () => {
    const { component } = setup();

    expect(component.resultados.filter((o) => o.value).map((o) => component.etiquetaResultado(o.value))).toEqual(['Exitoso', 'Fallido']);
    expect(component.etiquetaResultado('OTRO')).toBe('OTRO');
  });
});
