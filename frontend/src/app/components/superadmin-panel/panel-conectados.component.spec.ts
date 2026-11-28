import { TestBed } from '@angular/core/testing';
import { Observable, Subject, of, throwError } from 'rxjs';
import { PanelConectadosComponent } from './panel-conectados.component';
import { ConectadoUsuario, PanelConectados, SuperadminPanelService } from '../../services/superadmin-panel.service';
import { AuthState, User } from '../../state/auth.state';

// odd/tasks/conectados.md T4 (S2, S4, S7, S8): "Conectados ahora" card + non-modal side panel from artboard
// design/conectados/03-tarjeta-panel-lateral.html over the S7 contract (GET api/v1/auth/panel/conectados), with
// a stubbed service (the backend is built in parallel). "Now" is 2026-11-28 10:00:00 local time.

const AHORA = new Date(2026, 10, 28, 10, 0, 0);
const S = 1000;
const MIN = 60 * S;
const antes = (ms: number) => new Date(AHORA.getTime() - ms).toISOString();

function usuario(sisuId: number, nombre: string, sistema: string, estado: 'ACTIVO' | 'INACTIVO', actividadMs: number, extra: Partial<ConectadoUsuario> = {}): ConectadoUsuario {
  const local = nombre.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(' ', '.');
  return {
    sisuId,
    correo: `${local}@example.com`,
    nombre,
    sistema,
    desde: antes(actividadMs + 30 * MIN),
    ultimaSenal: antes(Math.min(actividadMs, 50 * S)),
    ultimaActividad: antes(actividadMs),
    estado,
    esSuperAdmin: false,
    ...extra
  };
}

// Ordered as the API answers: ACTIVO first, then by ultimaActividad desc.
const USUARIOS: ConectadoUsuario[] = [
  usuario(1, 'Admin Plataforma', 'VEO-Regulator', 'ACTIVO', 2 * S, { esSuperAdmin: true, desde: antes(47 * MIN) }),
  usuario(2, 'Laura Gómez', 'VEO-Regulator', 'ACTIVO', 40 * S),
  usuario(3, 'Andrés Cárdenas', 'SUI853', 'ACTIVO', 2 * MIN),
  usuario(5, 'Julián Ospina', 'Reliquidaciones', 'ACTIVO', 3 * MIN),
  usuario(7, 'Camilo Vargas', 'VEO-Regulator', 'ACTIVO', 4 * MIN),
  usuario(4, 'Paola Muñoz', 'VEO-Regulator', 'INACTIVO', 12 * MIN),
  usuario(6, 'Diana Rojas', 'SUI853', 'INACTIVO', 20 * MIN)
];

function lectura(usuarios: ConectadoUsuario[] = USUARIOS): PanelConectados {
  const activos = usuarios.filter((u) => u.estado === 'ACTIVO').length;
  const cantidades = new Map<string, number>();
  usuarios.forEach((u) => cantidades.set(u.sistema, (cantidades.get(u.sistema) ?? 0) + 1));
  return {
    ventanaMinutos: 5,
    generadoEn: AHORA.toISOString(),
    total: usuarios.length,
    activos,
    inactivos: usuarios.length - activos,
    porSistema: [...cantidades].map(([sistema, cantidad]) => ({ sistema, cantidad })),
    usuarios
  };
}

let visibilidad: DocumentVisibilityState = 'visible';

function cambiarVisibilidad(estado: DocumentVisibilityState): void {
  visibilidad = estado;
  document.dispatchEvent(new Event('visibilitychange'));
}

/** Each call of conectados() answers with the next item (the last one repeats). */
function setup(respuestas: Array<() => Observable<PanelConectados>> = [() => of(lectura())]) {
  let llamada = 0;
  const servicio = {
    conectados: vi.fn(() => respuestas[Math.min(llamada++, respuestas.length - 1)]())
  };
  TestBed.configureTestingModule({
    imports: [PanelConectadosComponent],
    providers: [{ provide: SuperadminPanelService, useValue: servicio }]
  });
  TestBed.inject(AuthState).setUser({ SISU_ID: 1, SISU_NOMBRE: 'Admin', SISU_APELLIDO: 'Plataforma', SISU_CORREO: 'admin.plataforma@example.com', SISU_ESTADO: 1 } as User);
  const fixture = TestBed.createComponent(PanelConectadosComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const limpio = (n: Element | null | undefined) => n?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  const texto = (selector: string) => limpio(el.querySelector(selector));
  const textos = (selector: string) => Array.from(el.querySelectorAll(selector)).map((n) => limpio(n));
  const boton = (label: string) =>
    Array.from(el.querySelectorAll('button')).find((b) => limpio(b) === label || b.getAttribute('aria-label') === label) as HTMLButtonElement | undefined;
  const refrescar = () => fixture.detectChanges();
  const avanzar = (ms: number) => {
    vi.advanceTimersByTime(ms);
    fixture.detectChanges();
  };
  const abrir = () => {
    boton(textos('.kc-pie button').find((t) => t.startsWith('Ver')) ?? '')!.click();
    fixture.detectChanges();
  };
  const buscar = (valor: string) => {
    const input = el.querySelector('#conectados-buscar') as HTMLInputElement;
    input.value = valor;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  };
  return { fixture, component: fixture.componentInstance, servicio, el, texto, textos, boton, refrescar, avanzar, abrir, buscar };
}

describe('PanelConectadosComponent', () => {
  beforeEach(() => {
    visibilidad = 'visible';
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => visibilidad });
    vi.useFakeTimers();
    vi.setSystemTime(AHORA);
  });

  afterEach(() => {
    vi.useRealTimers();
    delete (document as unknown as Record<string, unknown>)['visibilityState'];
  });

  it('shows the total, the activos/inactivos split, per-system bars and the 5 most recent avatars (S2, S4)', () => {
    const { servicio, texto, textos, boton, avanzar, el } = setup();

    expect(servicio.conectados).toHaveBeenCalledTimes(1);
    expect(texto('.kpi-label')).toBe('Conectados ahora');
    expect(texto('.kc-grid .kpi-value')).toBe('7');
    expect(textos('.kc-grid .leyenda .leg')).toEqual(['5 activos', '2 inactivos']);
    expect((el.querySelector('.split .a') as HTMLElement).style.width).toBe('71%');
    // Per system: name next to its colour, count, and activos/inactivos derived from `usuarios`.
    const sistemas = Array.from(el.querySelectorAll('.por-sis li')).map((li) =>
      ['.sis-nombre', '.sis-det', 'b'].map((s) => li.querySelector(s)?.textContent?.trim())
    );
    expect(sistemas).toEqual([
      ['VEO-Regulator', '3 activos · 1 inactivo', '4'],
      ['SUI853', '1 activo · 1 inactivo', '2'],
      ['Reliquidaciones', '1 activo', '1']
    ]);
    expect((el.querySelector('.por-sis li .pbar span') as HTMLElement).style.width).toBe('100%');
    expect((el.querySelectorAll('.por-sis li .pbar span')[1] as HTMLElement).style.width).toBe('50%');
    expect(el.querySelectorAll('.por-sis li .sdot')).toHaveLength(3);
    expect(textos('.avs .av')).toEqual(['AP', 'LG', 'AC', 'JO', 'CV']);
    expect(texto('.avs .mas')).toBe('y 2 más');
    expect(el.querySelector('.avs')?.getAttribute('aria-label')).toBe(
      'Con actividad más reciente: Admin Plataforma, Laura Gómez, Andrés Cárdenas, Julián Ospina, Camilo Vargas'
    );
    expect(texto('.kc-head .vivo')).toBe('En vivo');
    expect(texto('.kpi-con .nota')).toBe('Ahora mismo, en todos los sistemas: no depende del período ni de los filtros de la consulta.');
    expect(boton('Ver los 7')?.getAttribute('aria-expanded')).toBe('false');
    expect(texto('.kpi-con [data-actualizado]')).toBe('Actualizado recién');

    avanzar(12 * S);
    expect(texto('.kpi-con [data-actualizado]')).toBe('Actualizado hace 12 s');
    expect(servicio.conectados).toHaveBeenCalledTimes(1);
  });

  it('polls every 30 s only while the page is visible, refreshes on visible and stops on destroy (S7)', () => {
    const { servicio, avanzar, fixture } = setup();
    expect(servicio.conectados).toHaveBeenCalledTimes(1);

    avanzar(30 * S);
    expect(servicio.conectados).toHaveBeenCalledTimes(2);

    cambiarVisibilidad('hidden');
    avanzar(5 * MIN);
    expect(servicio.conectados).toHaveBeenCalledTimes(2);

    cambiarVisibilidad('visible');
    expect(servicio.conectados).toHaveBeenCalledTimes(3);
    avanzar(29 * S);
    expect(servicio.conectados).toHaveBeenCalledTimes(3);
    avanzar(1 * S);
    expect(servicio.conectados).toHaveBeenCalledTimes(4);

    fixture.destroy();
    avanzar(5 * MIN);
    cambiarVisibilidad('hidden');
    cambiarVisibilidad('visible');
    expect(servicio.conectados).toHaveBeenCalledTimes(4);
  });

  it('waits for the page to become visible before the first reading', () => {
    visibilidad = 'hidden';
    const { servicio, texto, refrescar } = setup();
    expect(servicio.conectados).not.toHaveBeenCalled();

    cambiarVisibilidad('visible');
    refrescar();
    expect(servicio.conectados).toHaveBeenCalledTimes(1);
    expect(texto('.kc-grid .kpi-value')).toBe('7');
  });

  it('opens a non-modal side panel with the full list, focuses its title and filters by estado with counts', () => {
    const { el, texto, textos, boton, abrir, refrescar } = setup();
    abrir();

    const panel = el.querySelector('aside#conectados-panel') as HTMLElement;
    expect(panel).not.toBeNull();
    expect(panel.getAttribute('aria-modal')).toBeNull();
    expect(document.querySelector('.p-drawer-mask, .p-overlay-mask, .modal-overlay')).toBeNull();
    expect(document.activeElement?.id).toBe('d-title');
    expect(boton('Ver los 7')?.getAttribute('aria-expanded')).toBe('true');
    expect(textos('.d-resumen .leg')).toEqual(['7 conectados', '5 activos', '2 inactivos']);
    expect(textos('.d-fil .seg button')).toEqual(['Todos 7', 'Activos 5', 'Inactivos 2']);
    expect(textos('.d-gh .d-gh-t')).toEqual(['Activos · 5', 'Inactivos · 2']);
    expect(textos('.d-row .nombre')).toEqual([
      'Admin Plataforma', 'Laura Gómez', 'Andrés Cárdenas', 'Julián Ospina', 'Camilo Vargas', 'Paola Muñoz', 'Diana Rojas'
    ]);

    boton('Inactivos 2')!.click();
    refrescar();
    expect(texto('.d-fil .seg [aria-pressed="true"]')).toBe('Inactivos 2');
    expect(textos('.d-row .nombre')).toEqual(['Paola Muñoz', 'Diana Rojas']);

    boton('Activos 5')!.click();
    refrescar();
    expect(textos('.d-row .nombre')).toEqual(['Admin Plataforma', 'Laura Gómez', 'Andrés Cárdenas', 'Julián Ospina', 'Camilo Vargas']);
  });

  it('searches by name or e-mail ignoring accents and filters by system, with counts that follow search and system', () => {
    const { component, textos, buscar, refrescar, boton, texto } = setup();
    component.abrir();
    refrescar();

    buscar('munoz');
    expect(textos('.d-row .nombre')).toEqual(['Paola Muñoz']);
    expect(textos('.d-fil .seg button')).toEqual(['Todos 1', 'Activos 0', 'Inactivos 1']);

    buscar('LAURA.GOMEZ@');
    expect(textos('.d-row .nombre')).toEqual(['Laura Gómez']);

    buscar('');
    component.filtrarSistema('SUI853');
    refrescar();
    expect(textos('.d-row .nombre')).toEqual(['Andrés Cárdenas', 'Diana Rojas']);
    expect(textos('.d-fil .seg button')).toEqual(['Todos 2', 'Activos 1', 'Inactivos 1']);
    expect(component.opcionesSistema().map((o) => o.label)).toEqual([
      'Todos los sistemas',
      'VEO-Regulator (4)',
      'SUI853 (2)',
      'Reliquidaciones (1)'
    ]);

    buscar('nadie-con-este-nombre');
    expect(texto('.d-list .empty b')).toBe('Nadie coincide con «nadie-con-este-nombre» · en SUI853');
    boton('Limpiar búsqueda y filtros')!.click();
    refrescar();
    expect(textos('.d-row .nombre')).toHaveLength(7);
    expect(component.sistemaFiltro()).toBe('');
  });

  it('shows each row with e-mail, system, since, last activity (exact time on hover), estado and Superadmin / Vos marks', () => {
    const { el, component, refrescar } = setup();
    component.abrir();
    refrescar();

    const filas = Array.from(el.querySelectorAll('.d-row')) as HTMLElement[];
    const fila = (nombre: string) => filas.find((f) => f.querySelector('.nombre')?.textContent?.trim() === nombre)!;
    const limpio = (n: Element | null) => n?.textContent?.replace(/\s+/g, ' ').trim() ?? '';

    const yo = fila('Admin Plataforma');
    expect(Array.from(yo.querySelectorAll('.marcas .badge')).map(limpio)).toEqual(['Superadmin', 'Vos']);
    expect(limpio(yo.querySelector('.correo'))).toBe('admin.plataforma@example.com');
    expect(limpio(yo.querySelector('.estado'))).toBe('Activo');
    expect(yo.querySelector('.estado')?.classList).toContain('st-a');
    expect(limpio(yo.querySelector('[data-campo="sistema"]'))).toBe('VEO-Regulator');
    expect(limpio(yo.querySelector('[data-campo="desde"] time'))).toBe('09:13');
    expect(yo.querySelector('[data-campo="desde"] time')?.getAttribute('title')).toBe('28/11/2026 09:13:00');
    expect(limpio(yo.querySelector('[data-campo="desde"] .meta'))).toBe('hace 47 min');
    expect(limpio(yo.querySelector('[data-campo="actividad"]'))).toBe('recién');

    const laura = fila('Laura Gómez');
    expect(laura.querySelectorAll('.marcas .badge')).toHaveLength(0);
    const actividad = laura.querySelector('[data-campo="actividad"] time') as HTMLElement;
    expect(limpio(actividad)).toBe('hace 40 s');
    expect(actividad.getAttribute('title')).toBe('28/11/2026 09:59:20');
    expect(actividad.getAttribute('datetime')).toBe(antes(40 * S));

    const paola = fila('Paola Muñoz');
    expect(limpio(paola.querySelector('.estado'))).toBe('Inactivo');
    expect(paola.querySelector('.estado')?.classList).toContain('st-i');
    expect(limpio(paola.querySelector('[data-campo="actividad"]'))).toBe('hace 12 min');

    expect(el.querySelectorAll('.badge.vos')).toHaveLength(1);
  });

  it('closes with Esc (or the close button) and returns the focus to the card button', () => {
    const { el, boton, abrir, refrescar } = setup();
    abrir();
    expect(document.activeElement?.id).toBe('d-title');

    el.querySelector('#conectados-buscar')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    refrescar();
    expect(el.querySelector('aside#conectados-panel')).toBeNull();
    expect(document.activeElement).toBe(boton('Ver los 7'));
    expect(boton('Ver los 7')?.getAttribute('aria-expanded')).toBe('false');

    abrir();
    boton('Cerrar la lista de conectados')!.click();
    refrescar();
    expect(el.querySelector('aside#conectados-panel')).toBeNull();
    expect(document.activeElement).toBe(boton('Ver los 7'));
  });

  it('shows the empty state, with the note that the list refills about 1 minute after an API restart', () => {
    const { texto, textos, el, abrir } = setup([() => of(lectura([]))]);
    expect(texto('.kc-grid .kpi-value')).toBe('0');
    expect(texto('.kpi-con .kpi-foot')).toBe('Nadie conectado en este momento. Quien abra Veolia aparece acá en menos de 1 minuto.');
    expect(el.querySelectorAll('.avs .av')).toHaveLength(0);
    expect(textos('.kc-pie button')).toEqual(['Ver la lista']);

    abrir();
    expect(texto('.d-list .empty b')).toBe('Nadie conectado en este momento');
    expect(texto('.d-list .empty')).toContain('Si la API se reinició hace poco, la lista se completa sola en alrededor de 1 minuto.');
    expect(el.querySelector('.d-ctrl')).toBeNull();
  });

  it('shows "Sin conexión" with no data when the first reading fails, and retries', () => {
    const { servicio, texto, boton, refrescar, el } = setup([() => throwError(() => ({ status: 0 })), () => of(lectura())]);
    expect(texto('.kc-head .vivo')).toBe('Sin conexión');
    expect(texto('.kc-grid .kpi-value')).toBe('—');
    expect(texto('.kpi-con .kpi-foot')).toBe('No se pudo consultar quién está conectado. Reintentamos cada 30 s.');
    expect(texto('.kpi-con [data-actualizado]')).toBe('Todavía sin datos · reintentamos cada 30 s');
    expect(el.querySelector('.stale')).toBeNull();

    boton('Reintentar')!.click();
    refrescar();
    expect(servicio.conectados).toHaveBeenCalledTimes(2);
    expect(texto('.kc-head .vivo')).toBe('En vivo');
    expect(texto('.kc-grid .kpi-value')).toBe('7');
    expect(boton('Reintentar')).toBeUndefined();
  });

  it('keeps the previous reading dimmed when the API goes down, with "Sin conexión" and Reintentar', () => {
    const { el, texto, avanzar, abrir, boton } = setup([() => of(lectura()), () => throwError(() => ({ status: 503 }))]);
    avanzar(30 * S);

    expect(texto('.kc-head .vivo')).toBe('Sin conexión');
    expect(el.querySelector('.kc-grid.stale')).not.toBeNull();
    expect(texto('.kc-grid .kpi-value')).toBe('7');
    expect(texto('.kpi-con [data-actualizado]')).toBe('Última lectura correcta hace 30 s (10:00) · reintentamos cada 30 s');
    expect(boton('Reintentar')).toBeDefined();

    abrir();
    expect(texto('.drawer .error-banner')).toContain('No se pudo consultar quién está conectado.');
    expect(texto('.drawer .error-banner')).toContain('Te mostramos la última lectura correcta, de las 10:00: puede haber cambiado.');
    expect(el.querySelector('.d-ul.stale')).not.toBeNull();
  });

  it('shows the loading state until the first reading arrives', () => {
    const pendiente = new Subject<PanelConectados>();
    const { texto, textos, el, refrescar } = setup([() => pendiente]);
    expect(texto('.kc-head .vivo')).toBe('Conectando…');
    expect(el.querySelectorAll('.kpi-con .skel').length).toBeGreaterThan(0);
    expect(texto('.kpi-con [data-actualizado]')).toBe('Consultando quién está conectado…');
    expect(textos('.kc-pie button')).toEqual(['Ver la lista']);

    pendiente.next(lectura());
    refrescar();
    expect(texto('.kc-grid .kpi-value')).toBe('7');
  });
});
