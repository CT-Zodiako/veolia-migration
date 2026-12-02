import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { SuperadminPanelComponent } from './superadmin-panel.component';
import { LogAccesoFila } from '../../services/logs-acceso.service';
import {
  PanelActividad,
  PanelCalendario,
  PanelDia,
  PanelMotivos,
  PanelResumen,
  PanelSistemas,
  PanelUsuarios,
  SuperadminPanelService
} from '../../services/superadmin-panel.service';
import { AuditoriaService } from '../../services/auditoria.service';
import { AuthService } from '../../services/auth.service';

// odd/tasks/superadmin-panel.md T3 (S1-S3, S5): Panel page from artboard design/superadmin-panel/03-tablero-referencia.html
// over the PanelController.cs contract, with a stubbed service. "Hoy" is 2026-11-26 (jueves) 10:42.

const PERIODO = { desde: '2026-11-20', hasta: '2026-11-26', dias: 7, horaDesde: null, horaHasta: null, sistema: null, tipoUsuario: 'todos', soloHoy: false };

function resumen(over: Partial<PanelResumen> = {}): PanelResumen {
  return {
    periodo: PERIODO,
    anterior: { desde: '2026-11-13T00:00:00', hastaExclusivo: '2026-11-20T00:00:00', dias: 7 },
    generado: '2026-11-26T10:42:10',
    retencion: '2025-11-26',
    ingresos: { total: 8, anterior: 5, variacionPct: 60, hoy: 2, ultimos7Dias: 8 },
    fallidos: { total: 4, anterior: 4, variacionPct: 0, motivoPrincipal: { motivo: 'CLAVE_INCORRECTA', etiqueta: 'Contraseña incorrecta', cantidad: 3 } },
    usuariosActivos: { total: 3, anterior: 4, variacionPct: -25, habilitados: 10 },
    cambiosAuditados: { total: 2, anterior: null, variacionPct: null, tipoPrincipal: { tipo: 'ASIGNACION_MENUS', etiqueta: 'Asignación de menús', cantidad: 2 } },
    ...over
  };
}

const VACIO: Partial<PanelResumen> = {
  ingresos: { total: 0, anterior: 0, variacionPct: null, hoy: 0, ultimos7Dias: 0 },
  fallidos: { total: 0, anterior: 0, variacionPct: null, motivoPrincipal: null },
  usuariosActivos: { total: 0, anterior: 0, variacionPct: null, habilitados: 4 },
  cambiosAuditados: { total: 0, anterior: 0, variacionPct: null, tipoPrincipal: null }
};

function calendario(): PanelCalendario {
  const dias = [];
  for (let d = new Date(2025, 10, 24); d <= new Date(2026, 10, 26); d.setDate(d.getDate() + 1)) {
    const fecha = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    const fuera = fecha < '2025-11-26';
    dias.push({ fecha, ingresos: fuera ? 0 : fecha === '2026-11-26' ? 2 : fecha === '2026-11-16' ? 12 : 0, fueraDeRetencion: fuera });
  }
  return { inicio: '2025-11-24', fin: '2026-11-26', retencion: '2025-11-26', semanas: 53, sistema: null, tipoUsuario: 'todos', total: 61, maximo: 12, dias };
}

function dia(fecha = '2026-11-26'): PanelDia {
  const horas = Array.from({ length: 24 }, (_, hora) => ({ hora, ingresos: hora === 9 ? 2 : 0, fallidos: hora === 10 ? 1 : 0, salidas: 0, eventos: hora === 9 ? 2 : hora === 10 ? 1 : 0 }));
  return { fecha, sistema: null, tipoUsuario: 'todos', esHoy: fecha === '2026-11-26', generado: '2026-11-26T10:42:10', ingresos: 2, fallidos: 1, salidas: 0, eventos: 3, horas };
}

function actividad(eventos: PanelActividad['eventos'] = EVENTOS): PanelActividad {
  return { periodo: PERIODO, limite: 8, fuente: 'todo', totalAccesos: eventos.length ? 14 : 0, totalCambios: eventos.length ? 2 : 0, eventos };
}

const EVENTO_BASE = {
  resultado: null, motivo: null, motivoEtiqueta: null, correo: null, superAdmin: false, actorCorreo: null, objetivoCorreo: null,
  idSistema: null, sistemaNombre: null, ip: null, campo: null, valorAnterior: null, valorNuevo: null, valorOculto: false
};
const EVENTOS: PanelActividad['eventos'] = [
  { ...EVENTO_BASE, fuente: 'acceso', id: 9, fecha: '2026-11-26T10:31:40', tipo: 'LOGIN', tipoEtiqueta: 'Intento fallido', resultado: 'FALLIDO', motivo: 'CLAVE_INCORRECTA', motivoEtiqueta: 'Contraseña incorrecta', correo: 'ana@example.com', idSistema: 1, sistemaNombre: 'VEO-Regulator', ip: '10.20.1.5' },
  { ...EVENTO_BASE, fuente: 'cambio', id: 4, fecha: '2026-11-26T10:00:00', tipo: 'CLAVE_RESTABLECIDA', tipoEtiqueta: 'Contraseña restablecida por el administrador', actorCorreo: 'admin@example.com', objetivoCorreo: 'ana@example.com', campo: 'Contraseña', valorOculto: true },
  { ...EVENTO_BASE, fuente: 'acceso', id: 8, fecha: '2026-11-25T17:05:00', tipo: 'LOGIN', tipoEtiqueta: 'Ingreso', resultado: 'EXITOSO', correo: 'root@example.com', superAdmin: true, idSistema: 1, sistemaNombre: 'VEO-Regulator', ip: '10.20.1.6' }
];

const MOTIVOS: PanelMotivos = {
  periodo: PERIODO, total: 4,
  motivos: [
    { motivo: 'CLAVE_INCORRECTA', etiqueta: 'Contraseña incorrecta', cantidad: 3, porcentaje: 75 },
    { motivo: 'USUARIO_INEXISTENTE', etiqueta: 'Usuario inexistente', cantidad: 1, porcentaje: 25 }
  ],
  fallidosPorHora: Array.from({ length: 24 }, (_, h) => (h === 10 ? 3 : h === 9 ? 1 : 0)),
  franjaPico: { hora: 10, cantidad: 3 },
  cuentasConTresOMas: 1
};

const SISTEMAS: PanelSistemas = {
  periodo: PERIODO, anterior: null, totalIngresos: 8,
  sistemas: [
    { idSistema: 1, nombre: 'VEO-Regulator', ingresos: 7, participacionPct: 88, ingresosAnterior: null, variacionPct: null, usuariosUnicos: 3, fallidos: 4, ingresosPorHora: Array(24).fill(0) },
    { idSistema: 3, nombre: 'SUI853', ingresos: 1, participacionPct: 13, ingresosAnterior: null, variacionPct: null, usuariosUnicos: 1, fallidos: 0, ingresosPorHora: Array(24).fill(0) }
  ]
};

const USUARIOS: PanelUsuarios = {
  periodo: PERIODO, orden: 'ingresos', limite: 6,
  ranking: [{ sisuId: 44, correo: 'ana@example.com', superAdmin: false, ingresos: 5, fallidos: 3, ultimoIngreso: '2026-11-26T09:10:00' }],
  cuentasConFallidos: [{ sisuId: null, correo: 'nadie@example.com', existe: false, superAdmin: false, fallidos: 2, ultimoFallo: '2026-11-25T08:00:00', ultimoMotivo: 'USUARIO_INEXISTENTE', ultimoMotivoEtiqueta: 'Usuario inexistente', ultimaIp: '10.20.7.31' }]
};

/** allSistemas (every system, active or not): the bitácora tabs name systems with it, like Logs de acceso and Auditoría. */
const TODOS_LOS_SISTEMAS = [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-REGULATOR' }, { SIST_ID: 9, SIST_NOMBRE: 'SISTEMA RETIRADO' }];

const FILA_ACCESO: LogAccesoFila = {
  id: 0, fecha: '', evento: 'LOGIN', resultado: 'EXITOSO', motivo: null, motivoEtiqueta: null, sisuId: 44, correo: 'ana@example.com',
  superAdmin: false, idSistema: 1, ip: '10.20.1.5', userAgent: 'Mozilla/5.0 Firefox/133'
};
const FALLO = { resultado: 'FALLIDO', motivo: 'CLAVE_INCORRECTA', motivoEtiqueta: 'Contraseña incorrecta' };
/** Today: a burst of 3 failed attempts in 41 s and a superadmin login on a retired system; yesterday: a Control logout. */
const ACCESOS = {
  filas: [
    { ...FILA_ACCESO, ...FALLO, id: 13, fecha: '2026-11-26T10:32:21' },
    { ...FILA_ACCESO, ...FALLO, id: 12, fecha: '2026-11-26T10:32:00' },
    { ...FILA_ACCESO, ...FALLO, id: 11, fecha: '2026-11-26T10:31:40' },
    { ...FILA_ACCESO, id: 10, fecha: '2026-11-26T09:10:00', correo: 'root@example.com', superAdmin: true, idSistema: 9, ip: '10.20.1.6' },
    { ...FILA_ACCESO, id: 7, fecha: '2026-11-25T17:05:00', evento: 'LOGOUT', idSistema: null, ip: null }
  ],
  total: 25, pagina: 1, tamanoPagina: 10
};

function setup(over: Partial<Record<keyof SuperadminPanelService, ReturnType<typeof vi.fn>>> = {}) {
  const servicio = {
    resumen: vi.fn(() => of(resumen())),
    calendario: vi.fn(() => of(calendario())),
    dia: vi.fn((fecha: string) => of(dia(fecha))),
    sistemas: vi.fn(() => of(SISTEMAS)),
    usuarios: vi.fn(() => of(USUARIOS)),
    motivos: vi.fn(() => of(MOTIVOS)),
    actividad: vi.fn(() => of(actividad())),
    accesos: vi.fn(() => of({ filas: [], total: 0, pagina: 1, tamanoPagina: 10 })),
    exportarAccesos: vi.fn(() => of({ archivo: new Blob(['x']), truncado: false })),
    conectados: vi.fn(() => of({ ventanaMinutos: 5, generadoEn: '2026-11-26T15:42:30Z', total: 0, activos: 0, inactivos: 0, porSistema: [], usuarios: [] })),
    cambios: vi.fn(() => of({
      filas: [
        { id: 1, fecha: '2026-11-26T10:00:00', tipo: 'CLAVE_RESTABLECIDA', tipoEtiqueta: 'Contraseña restablecida por el administrador', actorSisuId: 1, actorCorreo: 'admin@example.com', objetivoSisuId: 44, objetivoCorreo: 'ana@example.com', campo: 'Contraseña', valorAnterior: 'secreto-viejo', valorNuevo: 'secreto-nuevo' },
        { id: 2, fecha: '2026-11-25T09:00:00', tipo: 'USUARIO_MODIFICADO', tipoEtiqueta: 'Usuario modificado', actorSisuId: 1, actorCorreo: 'admin@example.com', objetivoSisuId: 44, objetivoCorreo: 'ana@example.com', campo: 'Nombre', valorAnterior: 'Ana', valorNuevo: 'Ana María' },
        { id: 3, fecha: '2026-11-24T08:00:00', tipo: 'ASIGNACION_SISTEMAS', tipoEtiqueta: 'Asignación de sistemas', actorSisuId: 1, actorCorreo: 'admin@example.com', objetivoSisuId: 44, objetivoCorreo: 'ana@example.com', campo: 'Sistemas', valorAnterior: '1, 3', valorNuevo: '1, 9' }
      ],
      total: 3, pagina: 1, tamanoPagina: 10
    })),
    ...over
  };
  TestBed.configureTestingModule({
    imports: [SuperadminPanelComponent],
    providers: [
      provideRouter([]),
      { provide: SuperadminPanelService, useValue: servicio },
      { provide: AuditoriaService, useValue: { tipos: vi.fn(() => of([{ codigo: 'CLAVE_CAMBIADA', etiqueta: 'Contraseña cambiada por el usuario' }])) } },
      { provide: AuthService, useValue: { getAllSistemas: vi.fn(() => of(TODOS_LOS_SISTEMAS)) } }
    ]
  });
  const fixture = TestBed.createComponent(SuperadminPanelComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const texto = (selector: string) => el.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  const textos = (selector: string) => Array.from(el.querySelectorAll(selector)).map((n) => n.textContent?.replace(/\s+/g, ' ').trim());
  const boton = (label: string) => Array.from(el.querySelectorAll('button')).find((b) => b.textContent?.replace(/\s+/g, ' ').trim() === label) as HTMLButtonElement | undefined;
  const refrescar = () => fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, servicio, el, texto, textos, boton, refrescar };
}

const SIETE_DIAS = { desde: '2026-11-20', hasta: '2026-11-26', horaDesde: 0, horaHasta: 23, sistema: null, tipoUsuario: 'todos' };

describe('SuperadminPanelComponent', () => {
  // jsdom has no ResizeObserver; the PrimeNG tab list observes its size.
  const originalResizeObserver = globalThis.ResizeObserver;
  beforeAll(() => {
    globalThis.ResizeObserver ??= class {
      observe(): void {}
      unobserve(): void {}
      disconnect(): void {}
    } as unknown as typeof ResizeObserver;
  });
  afterAll(() => {
    globalThis.ResizeObserver = originalResizeObserver;
  });

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 10, 26, 10, 42, 30));
  });
  afterEach(() => vi.useRealTimers());

  it('opens on the last 7 days and renders the four cards (S2)', () => {
    const { servicio, textos, texto } = setup();

    expect(servicio.resumen).toHaveBeenCalledWith(SIETE_DIAS);
    expect(servicio.actividad).toHaveBeenCalledWith(SIETE_DIAS, 'todo', 8, false);
    const tarjetas = textos('.kpi-cards article');
    expect(tarjetas).toHaveLength(4);
    expect(tarjetas[0]).toContain('Ingresos');
    expect(tarjetas[0]).toContain('8');
    expect(tarjetas[0]).toContain('+60 %');
    expect(tarjetas[0]).toContain('vs. los 7 días anteriores (5)');
    expect(tarjetas[0]).toContain('Hoy: 2 (hasta las 10:42)');
    expect(tarjetas[1]).toContain('Intentos fallidos');
    expect(tarjetas[1]).toContain('Sin cambio');
    expect(tarjetas[1]).toContain('Motivo principal: Contraseña incorrecta · 3 de 4');
    expect(tarjetas[2]).toContain('Usuarios activos únicos');
    expect(tarjetas[2]).toContain('−25 %');
    expect(tarjetas[2]).toContain('3 de 10 usuarios habilitados entraron');
    expect(tarjetas[3]).toContain('Cambios auditados');
    expect(tarjetas[3]).toContain('Sin datos del período anterior');
    expect(tarjetas[3]).toContain('Tipo más frecuente: Asignación de menús · 2');
    expect(texto('.rango')).toContain('Todos los sistemas · Del 20 al 26 de noviembre de 2026');
    expect(texto('.rango')).toContain('Datos actualizados hoy a las 10:42');
  });

  // odd/tasks/conectados.md T4 (S2, S8): the live card sits in the KPI row and does not follow the period query.
  it('shows the "Conectados ahora" card in the KPI row without reloading it when the query changes', () => {
    const { servicio, el, component, refrescar } = setup();
    const tarjeta = el.querySelector('.kpi-cards > app-panel-conectados');
    expect(tarjeta?.textContent).toContain('Conectados ahora');
    expect(servicio.conectados).toHaveBeenCalledTimes(1);

    component.cambiarSistema(3);
    component.elegirRango('30d');
    refrescar();
    expect(servicio.conectados).toHaveBeenCalledTimes(1);
    expect(servicio.conectados).toHaveBeenCalledWith();
  });

  it('offers Hoy / Últimos 7 días / Últimos 30 días / Este mes, without Horario laboral or a Consultar button', () => {
    const { textos, el } = setup();
    expect(textos('.rapidos .btn-sec')).toEqual(['Hoy', 'Últimos 7 días', 'Últimos 30 días', 'Este mes']);
    expect(el.textContent).not.toContain('Horario laboral');
    expect(el.textContent).not.toContain('Consultar');
    expect(el.querySelector('.rapidos [aria-pressed="true"]')?.textContent?.trim()).toBe('Últimos 7 días');
  });

  it('applies a quick range on click', () => {
    const { servicio, boton, refrescar, el } = setup();
    boton('Hoy')!.click();
    refrescar();
    expect(servicio.resumen).toHaveBeenLastCalledWith({ ...SIETE_DIAS, desde: '2026-11-26' });
    expect(el.querySelector('.rapidos [aria-pressed="true"]')?.textContent?.trim()).toBe('Hoy');
  });

  it('validates typed dates and hours without querying', () => {
    const { component, servicio, texto, refrescar } = setup();
    const llamadas = servicio.resumen.mock.calls.length;
    component.borrador.desde = '2026-11-27';
    component.borrador.hasta = '2026-11-20';
    component.cambiarFechas();
    refrescar();
    expect(texto('.f-error')).toBe('La fecha inicial debe ser anterior o igual a la final.');
    component.borrador = { desde: '2026-11-20', hasta: '2026-11-26', horaDesde: 18, horaHasta: 6 };
    component.cambiarFechas();
    refrescar();
    expect(texto('.f-error')).toBe('La hora inicial debe ser anterior o igual a la final.');
    expect(servicio.resumen.mock.calls.length).toBe(llamadas);

    component.borrador = { desde: '2026-11-02', hasta: '2026-11-20', horaDesde: 7, horaHasta: 17 };
    component.cambiarFechas();
    refrescar();
    expect(texto('.f-error')).toBe('');
    expect(servicio.resumen).toHaveBeenLastCalledWith({ ...SIETE_DIAS, desde: '2026-11-02', hasta: '2026-11-20', horaDesde: 7, horaHasta: 17 });
  });

  it('draws the 53 x 7 heatmap with month labels, legend and the hours of the selected day (S3)', () => {
    const { el, texto, textos, servicio } = setup();
    expect(servicio.calendario).toHaveBeenCalledWith(null, 'todos');
    expect(el.querySelectorAll('.hm-cell')).toHaveLength(371);
    expect(el.querySelectorAll('.hm-cell.fuera')).toHaveLength(5);
    expect(textos('.hm-mes')[0]).toBe('dic');
    expect(texto('.hm-legend')).toContain('Menos');
    expect(texto('.hm-legend')).toContain('Más');
    expect(texto('.hm-total strong')).toBe('61');
    expect(el.querySelector('.hm-cell[data-fecha="2026-11-16"]')?.getAttribute('aria-label')).toBe('12 ingresos, lunes 16 de noviembre de 2026');
    expect(servicio.dia).toHaveBeenCalledWith('2026-11-26', null, 'todos');
    expect(el.querySelectorAll('.horas i')).toHaveLength(24);
    expect(texto('.horas-head')).toContain('Pico 09:00 · 2 ingresos');
    expect(textos('button')).toContain('Ver los 3 eventos de este día');
    expect(texto('.hist')).toContain('Contraseña incorrecta');
    expect(texto('.minis')).toContain('10:00 – 10:59');
  });

  it('shows the day tooltip only on hover', () => {
    const { el, texto, refrescar } = setup();
    expect(el.querySelector('.hm-tip')).toBeNull();
    el.querySelector('.hm-cell[data-fecha="2026-11-16"]')!.dispatchEvent(new MouseEvent('mouseenter'));
    refrescar();
    expect(texto('.hm-tip')).toBe('12 ingresos · lun 16 nov 2026');
    el.querySelector('.hm')!.dispatchEvent(new MouseEvent('mouseleave'));
    refrescar();
    expect(el.querySelector('.hm-tip')).toBeNull();
  });

  it('selects a day by click and moves with the arrow keys', () => {
    const { el, servicio, refrescar } = setup();
    (el.querySelector('.hm-cell[data-fecha="2026-11-16"]') as HTMLButtonElement).click();
    refrescar();
    expect(servicio.dia).toHaveBeenLastCalledWith('2026-11-16', null, 'todos');
    const sel = el.querySelector('.hm-cell.sel') as HTMLButtonElement;
    expect(sel.dataset['fecha']).toBe('2026-11-16');
    sel.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    refrescar();
    expect(servicio.dia).toHaveBeenLastCalledWith('2026-11-23', null, 'todos');
    (el.querySelector('.hm-cell.sel') as HTMLButtonElement).dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowUp', bubbles: true }));
    refrescar();
    expect(servicio.dia).toHaveBeenLastCalledWith('2026-11-22', null, 'todos');
  });

  it('shows the recent activity with links to the lists, never a password value', () => {
    const { textos, el, component, refrescar, boton } = setup();
    const filas = textos('.act-list li');
    expect(filas).toHaveLength(3);
    expect(filas[0]).toContain('ana@example.com');
    expect(filas[0]).toContain('Intento fallido');
    expect(filas[0]).toContain('hace 10 min');
    expect(filas[1]).toContain('admin@example.com → ana@example.com');
    expect(filas[1]).toContain('Contraseña (el valor no se registra)');
    expect(filas[2]).toContain('ayer, 17:05');
    expect(filas[2]).toContain('Superadmin');
    boton('Ver los 2 cambios')!.click();
    refrescar();
    expect(component.tab()).toBe('cambios');
    expect(el.textContent).not.toContain('secreto');
  });

  // User report: superadmin logins in Control mode showed "Sin sistema". The log stores no system for the Control mode, so a
  // successful login or logout without system reads "Control", like Logs de acceso (sistemaAcceso); other rows keep "Sin sistema".
  it('names the Control mode in the recent activity instead of "Sin sistema"', () => {
    const sinSistema = { ...EVENTO_BASE, fuente: 'acceso' as const, idSistema: null, sistemaNombre: null, correo: 'root@example.com', superAdmin: true };
    const { textos } = setup({
      actividad: vi.fn(() => of(actividad([
        { ...sinSistema, id: 21, fecha: '2026-11-26T10:40:00', tipo: 'LOGIN', tipoEtiqueta: 'Ingreso', resultado: 'EXITOSO' },
        { ...sinSistema, id: 20, fecha: '2026-11-26T10:30:00', tipo: 'LOGOUT', tipoEtiqueta: 'Salida', resultado: 'EXITOSO' },
        { ...sinSistema, id: 19, fecha: '2026-11-26T10:20:00', tipo: 'LOGIN', tipoEtiqueta: 'Intento fallido', resultado: 'FALLIDO', motivo: 'CLAVE_INCORRECTA', motivoEtiqueta: 'Contraseña incorrecta' },
        { ...EVENTOS[0], id: 18 }
      ])))
    });
    const subs = textos('.act-list .act-sub');
    expect(subs[0]).toBe('Ingreso Control');
    expect(subs[1]).toBe('Salida Control');
    expect(subs[2]).toBe('Intento fallido Contraseña incorrecta · Sin sistema');
    expect(subs[3]).toBe('Intento fallido Contraseña incorrecta · VEO-Regulator · IP 10.20.1.5');
  });

  it('lists audited changes hiding password values', () => {
    const { component, refrescar, el, servicio } = setup();
    component.irATab('cambios');
    refrescar();
    expect(servicio.cambios).toHaveBeenCalledWith(SIETE_DIAS, { tipo: '', actor: '', objetivo: '' }, 1, 10);
    expect(el.textContent).toContain('no se registra el valor (las contraseñas nunca se guardan)');
    expect(el.textContent).toContain('Ana María');
    expect(el.textContent).not.toContain('secreto');
  });

  // User report: "que no haga el salto hacia arriba cuando escojo alguna". Root cause: switching a tab destroys the old
  // panel and the new one renders empty while its data loads (or is simply shorter), so the page gets shorter than the
  // scroll position and the browser clamps it upwards. The tab area now always reserves one viewport below the 64 px top
  // bar, and switching never navigates or scrolls by itself.
  it('switches tabs without moving the page: no navigation, scrollTo or scrollIntoView, and the tab area keeps its height', () => {
    const { el, component, refrescar } = setup();
    const router = TestBed.inject(Router);
    const navegar = vi.spyOn(router, 'navigate');
    const navegarUrl = vi.spyOn(router, 'navigateByUrl');
    const scrollTo = vi.spyOn(window, 'scrollTo').mockImplementation(() => undefined);
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      expect(el.querySelector('.panel-tabs [role="tablist"]')).not.toBeNull();
      const tabs = Array.from(el.querySelectorAll<HTMLElement>('.panel-tabs [role="tab"]'));
      expect(tabs.map((t) => t.textContent?.replace(/\s+/g, ' ').trim())).toEqual(['Uso por día', 'Sistemas', 'Usuarios', 'Lista de accesos 14', 'Cambios auditados 2']);
      // Icon + label, like the bitácora screens.
      expect(tabs.every((t) => t.querySelector('i.pi[aria-hidden="true"]'))).toBe(true);
      for (const [i, valor] of (['sistemas', 'usuarios', 'accesos', 'cambios', 'uso'] as const).entries()) {
        const tab = tabs[(i + 1) % 5];
        tab.click();
        refrescar();
        expect(component.tab()).toBe(valor);
        expect(tab.getAttribute('aria-selected')).toBe('true');
      }
      expect(navegar).not.toHaveBeenCalled();
      expect(navegarUrl).not.toHaveBeenCalled();
      expect(scrollTo).not.toHaveBeenCalled();
      expect(scrollIntoView).not.toHaveBeenCalled();
      expect(getComputedStyle(el.querySelector('.panel-tabs')!).minHeight).toBe('calc(100vh - 64px)');
    } finally {
      Element.prototype.scrollIntoView = original;
      scrollTo.mockRestore();
    }
  });

  describe('tabs as a bitácora (control-bitacora)', () => {
    it('shows Lista de accesos grouped by day, with sentences, bursts, system names from allSistemas and the IP', () => {
      const { component, refrescar, el, textos, texto, boton } = setup({ accesos: vi.fn(() => of(ACCESOS)) });
      component.irATab('accesos');
      refrescar();
      const panel = el.querySelector('p-tabpanel[value="accesos"]')!;
      expect(panel.querySelector('p-table')).toBeNull();
      const dias = Array.from(panel.querySelectorAll('app-bitacora-dia h3')).map((h) => h.textContent?.replace(/\s+/g, ' ').trim());
      expect(dias).toEqual(['Hoy · jueves 26 de noviembre 4 eventos en esta página · 3 fallidos', 'Ayer · miércoles 25 de noviembre 1 evento en esta página']);
      expect(textos('p-tabpanel[value="accesos"] [bitacora-frase]')).toEqual([
        'ana@example.com no pudo iniciar sesión 3 veces en 41 s',
        'root@example.com Superadmin inició sesión',
        'ana@example.com cerró sesión'
      ]);
      const metas = textos('p-tabpanel[value="accesos"] .it-m');
      expect(metas[0]).toContain('Ingreso');
      expect(metas[0]).toContain('Fallido');
      expect(metas[0]).toContain('Contraseña incorrecta');
      expect(metas[0]).toContain('en VEO-REGULATOR');
      expect(metas[0]).toContain('Mozilla/5.0 Firefox/133');
      expect(metas[1]).toContain('en SISTEMA RETIRADO');
      expect(metas[2]).toContain('en Control');
      expect(textos('p-tabpanel[value="accesos"] .it-r')).toEqual(['10.20.1.5', '10.20.1.6', 'Sin IP']);
      expect(texto('p-tabpanel[value="accesos"] .it-t small')).toBe('hace 9 min');
      expect(panel.querySelector('li.it.bad .pi-sign-in')).not.toBeNull();

      expect(panel.querySelector('.intentos')).toBeNull();
      boton('Ver los 3 intentos')!.click();
      refrescar();
      expect(textos('p-tabpanel[value="accesos"] .intentos li')).toEqual([
        '10:32:21 Contraseña incorrecta 10.20.1.5',
        '10:32:00 Contraseña incorrecta 10.20.1.5',
        '10:31:40 Contraseña incorrecta 10.20.1.5'
      ]);
      expect(boton('Ver los 3 intentos')!.getAttribute('aria-expanded')).toBe('true');
      expect(texto('p-tabpanel[value="accesos"] .bitacora-barra')).toContain('25 eventos (ingresos, salidas e intentos fallidos)');
      expect(boton('Exportar CSV')).toBeDefined();
    });

    it('keeps the access filters, the date order and the server paging', () => {
      const { component, refrescar, el, servicio } = setup({ accesos: vi.fn(() => of(ACCESOS)) });
      component.irATab('accesos');
      refrescar();
      const panel = el.querySelector('p-tabpanel[value="accesos"]')!;
      for (const etiqueta of ['Filtrar por usuario', 'Filtrar por IP']) {
        expect(panel.querySelector(`input[aria-label="${etiqueta}"]`)).not.toBeNull();
      }
      for (const etiqueta of ['Filtrar por evento', 'Filtrar por resultado', 'Orden']) {
        expect(panel.querySelector(`p-select[ariaLabel="${etiqueta}"]`)).not.toBeNull();
      }

      component.filtroAccesos.resultado = 'FALLIDO';
      component.cambiarOrdenAccesos('asc');
      refrescar();
      expect(servicio.accesos).toHaveBeenLastCalledWith(SIETE_DIAS, expect.objectContaining({ resultado: 'FALLIDO', orden: 'fecha', direccion: 'asc' }), 1, 10);

      (panel.querySelector('.p-paginator-next') as HTMLButtonElement).click();
      refrescar();
      expect(servicio.accesos).toHaveBeenLastCalledWith(SIETE_DIAS, expect.objectContaining({ resultado: 'FALLIDO', orden: 'fecha', direccion: 'asc' }), 2, 10);

      component.cambiarOrdenAccesos('desc');
      expect(servicio.accesos).toHaveBeenLastCalledWith(SIETE_DIAS, expect.objectContaining({ orden: '', direccion: '' }), 1, 10);
    });

    it('shows Cambios auditados as sentences with the difference visible and system names from allSistemas', () => {
      const { component, refrescar, el, textos, servicio } = setup();
      component.irATab('cambios');
      refrescar();
      const panel = el.querySelector('p-tabpanel[value="cambios"]')!;
      expect(panel.querySelector('p-table')).toBeNull();
      const dias = Array.from(panel.querySelectorAll('app-bitacora-dia h3')).map((h) => h.textContent?.replace(/\s+/g, ' ').trim());
      expect(dias).toEqual([
        'Hoy · jueves 26 de noviembre 1 cambio en esta página · 1 de seguridad',
        'Ayer · miércoles 25 de noviembre 1 cambio en esta página',
        'Martes 24 de noviembre de 2026 1 cambio en esta página'
      ]);
      expect(textos('p-tabpanel[value="cambios"] [bitacora-frase]')).toEqual([
        'admin@example.com restableció la contraseña de ana@example.com',
        'admin@example.com modificó los datos de ana@example.com',
        'admin@example.com cambió los sistemas de ana@example.com'
      ]);
      expect(panel.querySelector('li.it.seg .pi-key')).not.toBeNull();
      const cambios = textos('p-tabpanel[value="cambios"] .cambio');
      expect(cambios[0]).toBe('Contraseña: no se registra el valor (las contraseñas nunca se guardan)');
      expect(cambios[1]).toBe('Nombre: Ana pasó a Ana María');
      // Kept, added (allSistemas name) and removed (only in the panel's active systems).
      expect(cambios[2]).toBe('Sistemas: VEO-REGULATOR + agregado SISTEMA RETIRADO − quitado SUI853');
      expect(el.textContent).not.toContain('secreto');
      for (const etiqueta of ['Filtrar por quien hizo el cambio', 'Filtrar por usuario afectado']) {
        expect(panel.querySelector(`input[aria-label="${etiqueta}"]`)).not.toBeNull();
      }
      expect(panel.querySelector('p-select[ariaLabel="Filtrar por tipo"]')).not.toBeNull();
      expect(servicio.cambios).toHaveBeenCalledTimes(1);
    });

    it('shows Sistemas as list rows with icon, counts and bars, choosing a system on click, and the latest events as a bitácora', () => {
      const { component, refrescar, el, textos, servicio } = setup();
      component.irATab('sistemas');
      refrescar();
      const panel = el.querySelector('p-tabpanel[value="sistemas"]')!;
      expect(panel.querySelector('p-table')).toBeNull();
      const filas = textos('p-tabpanel[value="sistemas"] .sis-fila');
      expect(filas).toHaveLength(2);
      expect(filas[0]).toContain('VEO-Regulator');
      expect(filas[0]).toContain('88 % de los ingresos');
      expect(filas[0]).toContain('7 ingresos');
      expect(filas[0]).toContain('3 usuarios únicos');
      expect(filas[0]).toContain('4 fallidos');
      expect(panel.querySelectorAll('.sis-fila .sis-ic .pi')).toHaveLength(2);
      expect(panel.querySelectorAll('.sis-fila .meter span')).toHaveLength(2);
      const elegir = panel.querySelector('.sis-fila .sis-btn') as HTMLButtonElement;
      expect(elegir.getAttribute('aria-pressed')).toBe('false');
      elegir.click();
      refrescar();
      expect(servicio.resumen).toHaveBeenLastCalledWith({ ...SIETE_DIAS, sistema: 1 });
      expect((panel.querySelector('.sis-fila .sis-btn') as HTMLButtonElement).getAttribute('aria-pressed')).toBe('true');

      expect(textos('p-tabpanel[value="sistemas"] [bitacora-frase]')).toEqual(['ana@example.com no pudo iniciar sesión', 'root@example.com Superadmin inició sesión']);
      expect(panel.querySelectorAll('app-bitacora-dia')).toHaveLength(2);
    });

    // NG8011: a multi-root @if around [bitacora-meta] is not projected into the meta line.
    it('shows "Fallido" and the reason inside the meta line of a failed latest event', () => {
      const { component, refrescar, textos } = setup();
      component.irATab('sistemas');
      refrescar();
      const metas = textos('p-tabpanel[value="sistemas"] .it-m');
      expect(metas[0]).toContain('Fallido');
      expect(metas[0]).toContain('Contraseña incorrecta');
      expect(metas[0]).toContain('en VEO-REGULATOR');
      expect(metas[1]).not.toContain('Fallido');
      expect(textos('p-tabpanel[value="sistemas"] .it-m .resultado-fallido')).toEqual(['Fallido']);
    });
  });

  it('opens the access list with a user chip from the ranking', () => {
    const { component, refrescar, el, servicio, textos } = setup();
    component.irATab('usuarios');
    refrescar();
    expect(servicio.usuarios).toHaveBeenCalledWith(SIETE_DIAS, 'ingresos', 6);
    (el.querySelector('#top .rank-row') as HTMLButtonElement).click();
    refrescar();
    expect(component.tab()).toBe('accesos');
    expect(textos('.chip')).toEqual(['Usuario: ana@example.com']);
    expect(servicio.accesos).toHaveBeenLastCalledWith(SIETE_DIAS, expect.objectContaining({ sisuId: 44, dia: null }), 1, 10);
  });

  it('shows empty states and a "Quitar filtros" button while a filter is active', () => {
    const { component, refrescar, el, servicio, boton } = setup({
      resumen: vi.fn(() => of(resumen(VACIO))),
      actividad: vi.fn(() => of(actividad([]))),
      motivos: vi.fn(() => of({ ...MOTIVOS, total: 0, motivos: [], franjaPico: null, cuentasConTresOMas: 0 }))
    });
    component.cambiarSistema(3);
    refrescar();
    expect(servicio.resumen).toHaveBeenLastCalledWith({ ...SIETE_DIAS, sistema: 3 });
    expect(el.textContent).toContain('Sin actividad en este período');
    expect(el.textContent).toContain('Sin intentos fallidos en este período');
    expect(el.textContent).toContain('No depende de Sistema ni Tipo de usuario');
    boton('Quitar filtros')!.click();
    refrescar();
    expect(servicio.resumen).toHaveBeenLastCalledWith(SIETE_DIAS);
  });

  it('shows an error banner and retries', () => {
    let falla = true;
    const { servicio, texto, boton, refrescar } = setup({
      resumen: vi.fn(() => (falla ? throwError(() => ({ status: 500 })) : of(resumen())))
    });
    expect(texto('.error-banner')).toContain('No se pudo actualizar el panel.');
    falla = false;
    boton('Reintentar')!.click();
    refrescar();
    expect(servicio.resumen).toHaveBeenCalledTimes(2);
    expect(texto('.error-banner')).toBe('');
  });

  // T2b: `degradado` = a security script is missing and the figures are fallback zeros; warn without blocking.
  it('warns when the figures are degraded fallback zeros', () => {
    const { texto, el } = setup({ resumen: vi.fn(() => of({ ...resumen(VACIO), degradado: true })) });
    expect(texto('.aviso-degradado')).toContain('Algunas cifras no están disponibles');
    expect(el.querySelectorAll('.kpi-cards article')).toHaveLength(4);
    TestBed.resetTestingModule();
    expect(setup().texto('.aviso-degradado')).toBe('');
  });

  // conectados L11: the access list labels second-factor events in Spanish, not with the stored code.
  it('labels every access event of the list in Spanish', () => {
    const { component } = setup();
    const fila = (evento: string) => ({ evento } as LogAccesoFila);
    expect(component.etiquetaEventoLista(fila('LOGIN'))).toBe('Ingreso');
    expect(component.etiquetaEventoLista(fila('LOGOUT'))).toBe('Salida');
    expect(component.etiquetaEventoLista(fila('SEGUNDO_FACTOR_ACTIVADO'))).toBe('Doble factor activado');
    expect(component.etiquetaEventoLista(fila('BLOQUEO_SEGUNDO_FACTOR'))).toBe('Bloqueo por códigos fallidos');
    expect(component.etiquetaEventoLista(fila('EVENTO_NUEVO'))).toBe('Evento nuevo');
  });

  // "Actividad reciente" refreshes itself every 30 s while the page is visible, like "Conectados ahora".
  describe('live recent activity', () => {
    const S = 1000;
    const MIN = 60 * S;
    let visibilidad: DocumentVisibilityState = 'visible';
    const cambiarVisibilidad = (estado: DocumentVisibilityState) => {
      visibilidad = estado;
      document.dispatchEvent(new Event('visibilitychange'));
    };

    beforeEach(() => {
      visibilidad = 'visible';
      Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => visibilidad });
      vi.useFakeTimers();
      vi.setSystemTime(new Date(2026, 10, 26, 10, 42, 30));
    });
    afterEach(() => {
      delete (document as unknown as Record<string, unknown>)['visibilityState'];
    });

    it('refreshes every 30 s with the chosen source, keeps the tab and ticks the relative times', () => {
      let llamada = 0;
      const { servicio, component, textos, boton, refrescar } = setup({
        actividad: vi.fn(() => of(llamada++ < 2 ? actividad() : { ...actividad(), totalAccesos: 15, totalCambios: 3 }))
      });
      const avanzar = (ms: number) => {
        vi.advanceTimersByTime(ms);
        refrescar();
      };
      expect(textos('.act-list li')[0]).toContain('hace 10 min');
      component.cambiarFuente('cambios');
      component.irATab('usuarios');
      refrescar();
      expect(servicio.actividad).toHaveBeenCalledTimes(2);

      avanzar(29 * S);
      expect(servicio.actividad).toHaveBeenCalledTimes(2);
      expect(textos('.act-list li')[0]).toContain('hace 10 min');
      avanzar(1 * S);
      expect(servicio.actividad).toHaveBeenCalledTimes(3);
      expect(servicio.actividad).toHaveBeenLastCalledWith(SIETE_DIAS, 'cambios', 8, true);
      expect(textos('.act-list li')[0]).toContain('hace 11 min');
      expect(boton('Ver los 15 accesos')).toBeDefined();
      expect(boton('Ver los 3 cambios')).toBeDefined();
      expect(component.fuente()).toBe('cambios');
      expect(component.tab()).toBe('usuarios');
      // Only the activity: the rest of the panel is not reloaded.
      expect(servicio.resumen).toHaveBeenCalledTimes(1);
      expect(servicio.calendario).toHaveBeenCalledTimes(1);
      expect(servicio.usuarios).toHaveBeenCalledTimes(1);
    });

    it('pauses while hidden, refreshes as soon as it is visible again and stops on destroy', () => {
      const { servicio, fixture } = setup();
      expect(servicio.actividad).toHaveBeenCalledTimes(1);

      cambiarVisibilidad('hidden');
      vi.advanceTimersByTime(5 * MIN);
      expect(servicio.actividad).toHaveBeenCalledTimes(1);

      cambiarVisibilidad('visible');
      expect(servicio.actividad).toHaveBeenCalledTimes(2);
      vi.advanceTimersByTime(29 * S);
      expect(servicio.actividad).toHaveBeenCalledTimes(2);
      vi.advanceTimersByTime(1 * S);
      expect(servicio.actividad).toHaveBeenCalledTimes(3);

      fixture.destroy();
      vi.advanceTimersByTime(5 * MIN);
      cambiarVisibilidad('hidden');
      cambiarVisibilidad('visible');
      expect(servicio.actividad).toHaveBeenCalledTimes(3);
    });

    it('asks the automatic refresh without the global toast and shows its failure in the banner with Reintentar', () => {
      let llamada = 0;
      const { servicio, component, texto, boton, refrescar } = setup({
        actividad: vi.fn(() => (llamada++ === 2 ? throwError(() => ({ status: 0 })) : of(actividad())))
      });
      component.cambiarFuente('accesos');
      refrescar();
      expect(servicio.actividad).toHaveBeenLastCalledWith(SIETE_DIAS, 'accesos', 8, false);
      expect(texto('.error-banner')).toBe('');

      vi.advanceTimersByTime(30 * S);
      refrescar();
      expect(servicio.actividad).toHaveBeenLastCalledWith(SIETE_DIAS, 'accesos', 8, true);
      expect(texto('.error-banner')).toContain('No se pudo actualizar el panel.');

      boton('Reintentar')!.click();
      refrescar();
      expect(servicio.actividad).toHaveBeenLastCalledWith(SIETE_DIAS, 'accesos', 8, false);
      expect(texto('.error-banner')).toBe('');
    });

    // User report (production): the page was opened before midnight and the logins made after it never appeared. The
    // default "Últimos 7 días" was computed once from the browser clock (hoy) and every 30 s refresh re-sent that frozen
    // period. A quick range now follows the server's today (resumen.generado) on every load and refresh; custom dates stay.
    describe('period across midnight', () => {
      const dosDigitos = (n: number) => String(n).padStart(2, '0');
      /** The (fake) clock as the server's wall-clock `generado`. */
      const generadoAhora = () => {
        const d = new Date();
        return `${d.getFullYear()}-${dosDigitos(d.getMonth() + 1)}-${dosDigitos(d.getDate())}T${dosDigitos(d.getHours())}:${dosDigitos(d.getMinutes())}:${dosDigitos(d.getSeconds())}`;
      };
      const SIETE_DIAS_27 = { ...SIETE_DIAS, desde: '2026-11-21', hasta: '2026-11-27' };

      it('rolls the default period to the new day on the refresh after midnight and reloads the panel', () => {
        vi.setSystemTime(new Date(2026, 10, 26, 23, 59, 50));
        const { servicio, texto, refrescar } = setup({ resumen: vi.fn(() => of(resumen({ generado: generadoAhora() }))) });
        expect(servicio.actividad).toHaveBeenLastCalledWith(SIETE_DIAS, 'todo', 8, false);

        vi.advanceTimersByTime(30 * S);
        refrescar();

        expect(servicio.actividad).toHaveBeenLastCalledWith(SIETE_DIAS_27, 'todo', 8, false);
        expect(servicio.resumen).toHaveBeenLastCalledWith(SIETE_DIAS_27);
        expect(servicio.sistemas).toHaveBeenLastCalledWith(SIETE_DIAS_27);
        expect(servicio.motivos).toHaveBeenLastCalledWith(SIETE_DIAS_27);
        expect(servicio.calendario).toHaveBeenCalledTimes(2);
        expect(servicio.dia).toHaveBeenLastCalledWith('2026-11-27', null, 'todos');
        expect(texto('.rango')).toContain('Todos los sistemas · Del 21 al 27 de noviembre de 2026');
        expect(texto('.rapidos [aria-pressed="true"]')).toBe('Últimos 7 días');
      });

      it('keeps a custom period fixed after midnight', () => {
        vi.setSystemTime(new Date(2026, 10, 26, 23, 59, 50));
        const { component, servicio, texto, refrescar } = setup({ resumen: vi.fn(() => of(resumen({ generado: generadoAhora() }))) });
        component.borrador = { desde: '2026-11-02', hasta: '2026-11-20', horaDesde: 0, horaHasta: 23 };
        component.cambiarFechas();
        const propio = { ...SIETE_DIAS, desde: '2026-11-02', hasta: '2026-11-20' };

        vi.advanceTimersByTime(30 * S);
        refrescar();

        expect(servicio.actividad).toHaveBeenLastCalledWith(propio, 'todo', 8, expect.any(Boolean));
        expect(servicio.resumen).toHaveBeenLastCalledWith(propio);
        expect(texto('.rango')).toContain('Del 2 al 20 de noviembre de 2026');
        expect(texto('.rapidos [aria-pressed="true"]')).toBe('');
      });

      it('takes today from the server clock when the browser is still on the previous day', () => {
        vi.setSystemTime(new Date(2026, 10, 26, 23, 50, 0));
        const { servicio, texto, refrescar } = setup({ resumen: vi.fn(() => of(resumen({ generado: '2026-11-27T00:05:00' }))) });
        refrescar();

        expect(servicio.resumen).toHaveBeenCalledTimes(2);
        expect(servicio.resumen).toHaveBeenLastCalledWith(SIETE_DIAS_27);
        expect(servicio.actividad).toHaveBeenLastCalledWith(SIETE_DIAS_27, 'todo', 8, false);
        expect(texto('.rango')).toContain('Del 21 al 27 de noviembre de 2026');

        vi.advanceTimersByTime(30 * S);
        expect(servicio.resumen).toHaveBeenCalledTimes(2);
        expect(servicio.actividad).toHaveBeenLastCalledWith(SIETE_DIAS_27, 'todo', 8, true);
      });
    });

    it('does not start a refresh while the previous one is still pending', () => {
      const pendiente = new Subject<PanelActividad>();
      let llamada = 0;
      const { servicio } = setup({ actividad: vi.fn(() => (llamada++ === 0 ? of(actividad()) : pendiente)) });

      vi.advanceTimersByTime(30 * S);
      expect(servicio.actividad).toHaveBeenCalledTimes(2);
      vi.advanceTimersByTime(30 * S);
      expect(servicio.actividad).toHaveBeenCalledTimes(2);

      pendiente.next(actividad());
      pendiente.complete();
      vi.advanceTimersByTime(30 * S);
      expect(servicio.actividad).toHaveBeenCalledTimes(3);
    });
  });

  it('shows only the server denial for a non-superadmin (403)', () => {
    const { el, texto } = setup({ resumen: vi.fn(() => throwError(() => ({ status: 403, error: { message: 'Solo un superadministrador puede ver el panel' } }))) });
    expect(texto('.error-message')).toBe('Solo un superadministrador puede ver el panel');
    expect(el.querySelector('.kpi-cards')).toBeNull();
  });
});
