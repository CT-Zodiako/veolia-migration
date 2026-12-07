import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { AuditoriaComponent } from './auditoria.component';
import { AuditoriaFila, AuditoriaPagina, AuditoriaResumen, AuditoriaService } from '../../services/auditoria.service';
import { AuthService, Sistema } from '../../services/auth.service';

// F5 audit screen (docs/requerimientos-seguridad-accesos.md §7 RF-F5-10, RF-F5-11, §8 RF-F6-8;
// odd/tasks/seguridad.md S4). Superadmin only (route guard + server 403); read-only: the audit is
// insert-only, so the screen offers no edit or delete. Shown as a day-grouped log of sentences with the
// difference visible (odd/tasks/control-bitacora.md T2, S2, S3).

const FILAS: AuditoriaFila[] = [
  {
    id: 2, fecha: '2026-11-25T10:30:00', tipo: 'USUARIO_DESACTIVADO', tipoEtiqueta: 'Usuario desactivado', actorSisuId: 101,
    actorCorreo: 'admin@veolia.com', objetivoSisuId: 44, objetivoCorreo: 'ada@veolia.com', campo: 'Estado', valorAnterior: 'Activo', valorNuevo: 'Inactivo'
  },
  {
    id: 1, fecha: '2026-11-25T09:00:00', tipo: 'CLAVE_RESTABLECIDA', tipoEtiqueta: 'Contraseña restablecida por el administrador', actorSisuId: 101,
    actorCorreo: 'admin@veolia.com', objetivoSisuId: 44, objetivoCorreo: 'ada@veolia.com', campo: 'Contraseña', valorAnterior: null, valorNuevo: null
  }
];

const SIN_FILTROS = { desde: '', hasta: '', usuario: '', tipo: '' };

const RESUMEN: AuditoriaResumen = {
  total: 1200, actores: 3, afectados: 45,
  tipos: [
    { codigo: 'ASIGNACION_MENUS', etiqueta: 'Asignación de menús', cantidad: 500 },
    { codigo: 'POLITICA_CLAVE', etiqueta: 'Política de contraseñas', cantidad: 500 },
    { codigo: 'ROL_CREADO', etiqueta: 'Rol creado', cantidad: 200 }
  ]
};

const SISTEMAS: Sistema[] = [{ SIST_ID: 1, SIST_NOMBRE: 'VEO-REGULATOR' }, { SIST_ID: 2, SIST_NOMBRE: 'SUI853' }];

const EVENTO = 'li[app-bitacora-evento]';
const pagina = (filas: AuditoriaFila[], total = filas.length) => of({ filas, total, pagina: 1, tamanoPagina: 10 });
const fila = (id: number, cambios: Partial<AuditoriaFila>): AuditoriaFila => ({ ...FILAS[0], id, ...cambios });

function setup(servicio: Partial<Record<keyof AuditoriaService, unknown>> = {}, getAllSistemas: () => unknown = vi.fn(() => of(SISTEMAS))) {
  const auditoria = {
    consultar: vi.fn(() => of({ filas: FILAS, total: 12, pagina: 1, tamanoPagina: 10 })),
    exportar: vi.fn(() => of({ archivo: new Blob(['x']), truncado: false })),
    tipos: vi.fn(() => of([{ codigo: 'USUARIO_DESACTIVADO', etiqueta: 'Usuario desactivado' }, { codigo: 'POLITICA_CLAVE', etiqueta: 'Política de contraseñas' }])),
    resumen: vi.fn(() => of(RESUMEN)),
    ...servicio
  };
  const auth = { getAllSistemas };
  TestBed.configureTestingModule({
    imports: [AuditoriaComponent],
    providers: [{ provide: AuditoriaService, useValue: auditoria }, { provide: AuthService, useValue: auth }]
  });
  const fixture = TestBed.createComponent(AuditoriaComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const texts = (selector: string) => Array.from(el.querySelectorAll(selector)).map((n) => n.textContent?.replace(/\s+/g, ' ').trim());
  const click = (selector: string) => {
    (el.querySelector(selector) as HTMLElement).click();
    fixture.detectChanges();
  };
  return { fixture, component: fixture.componentInstance, auditoria, auth, el, texts, click };
}

describe('AuditoriaComponent', () => {
  // "Hoy", "Ayer" and "hace X" are measured against the browser clock (the list API sends no server time).
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 10, 25, 10, 33, 0));
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  // Criterio: el superadministrador ve quién, a quién, qué cambió, valor anterior, valor nuevo y fecha-hora.
  // control-bitacora S2: one sentence per change, grouped by day, the difference visible without opening anything.
  it('loads the first page and the change types, and shows every audit field as a day-grouped log', () => {
    const { component, auditoria, el, texts } = setup();

    expect(auditoria.consultar).toHaveBeenCalledWith(SIN_FILTROS, 1, 10);
    expect(component.tipos.map((t) => t.value)).toEqual(['', 'USUARIO_DESACTIVADO', 'POLITICA_CLAVE']);
    expect(el.querySelector('p-table')).toBeNull();
    expect(texts('.bitacora-barra h2')).toEqual(['Bitácora de cambios']);
    expect(texts('.bitacora-barra .count')).toEqual(['1–10 de 12 · más recientes primero']);
    expect(texts('app-bitacora-dia h3')).toEqual(['Hoy · miércoles 25 de noviembre 2 cambios en esta página · 1 de seguridad']);
    expect(texts(`${EVENTO} p.it-s`)).toEqual([
      'admin@veolia.com desactivó la cuenta de ada@veolia.com',
      'admin@veolia.com restableció la contraseña de ada@veolia.com'
    ]);
    expect(texts(`${EVENTO} time`)).toEqual(['10:30:00 hace 3 min', '09:00:00 hace 1 hora']);
    expect(texts(`${EVENTO} .it-m .tipo`)).toEqual(['Usuario desactivado', 'Contraseña restablecida por el administrador']);
    expect(texts(`${EVENTO} .it-m .seguridad`)).toEqual(['Cambio de seguridad']);
    expect(el.querySelectorAll(EVENTO)[1].querySelector('.it-m .seguridad')).not.toBeNull();
    // The difference is on the row: field, previous value and new value.
    expect(texts('.cambio')).toEqual([
      'Estado: Activo pasó a Inactivo',
      'Contraseña: no se registra el valor (las contraseñas nunca se guardan)'
    ]);
    expect(texts('.cambio .val-antes')).toEqual(['Activo']);
    expect(texts('.cambio .val-nuevo')).toEqual(['Inactivo']);
    // Icon per change family, always named by its label; security changes are tinted.
    const [desactivado, clave] = Array.from(el.querySelectorAll(EVENTO));
    expect(desactivado.querySelector('.node i')?.classList).toContain('pi-ban');
    expect(desactivado.querySelector('.node')?.getAttribute('title')).toBe('Usuario desactivado');
    expect(desactivado.classList).not.toContain('seg');
    expect(clave.querySelector('.node i')?.classList).toContain('pi-key');
    expect(clave.classList).toContain('seg');
    // No side column, no edit/delete action and no repeated screen title (the top bar shows "Auditoría").
    expect(el.querySelector(`${EVENTO} .it-r`)).toBeNull();
    expect(el.querySelector('.pi-pencil, .pi-trash')).toBeNull();
    expect(el.textContent).not.toContain('Auditoría');
    expect(el.querySelector('p-paginator')).not.toBeNull();
  });

  it('starts a new group for each day and names a missing account by its id', () => {
    const ayer = fila(0, { fecha: '2026-11-24T18:05:44', actorCorreo: null, objetivoCorreo: null, objetivoSisuId: 45 });
    const { texts } = setup({ consultar: vi.fn(() => pagina([...FILAS, ayer])) });

    expect(texts('app-bitacora-dia h3')).toEqual([
      'Hoy · miércoles 25 de noviembre 2 cambios en esta página · 1 de seguridad',
      'Ayer · martes 24 de noviembre 1 cambio en esta página'
    ]);
    expect(texts(`${EVENTO} p.it-s`)[2]).toBe('Usuario 101 desactivó la cuenta de Usuario 45');
    expect(texts(`${EVENTO} time`)[2]).toBe('18:05:44');
  });

  // control-bitacora T2: a sentence per change type, from the AuditoriaTipos labels; the actor acting on
  // themself reads "su"; roles are named from the field ("Rol 7 (Analistas)"); unknown types keep their label.
  it('reads every change type as a sentence with its family icon', () => {
    const casos: [Partial<AuditoriaFila>, string, string][] = [
      [{ tipo: 'USUARIO_CREADO', campo: 'Usuario', valorAnterior: null, valorNuevo: 'Ada L <ada@veolia.com> (Activo)' }, 'admin@veolia.com creó la cuenta de ada@veolia.com', 'pi-user-plus'],
      [{ tipo: 'USUARIO_MODIFICADO', campo: 'Nombre' }, 'admin@veolia.com modificó los datos de ada@veolia.com', 'pi-user-edit'],
      [{ tipo: 'USUARIO_ACTIVADO' }, 'admin@veolia.com activó la cuenta de ada@veolia.com', 'pi-check-circle'],
      // odd/tasks/politica-clave-parametrizable.md T2 (S5): manual unlock of an account locked by failed passwords.
      [{ tipo: 'USUARIO_DESBLOQUEADO', campo: 'Bloqueo por intentos fallidos', valorAnterior: 'Sí', valorNuevo: 'No' }, 'admin@veolia.com desbloqueó la cuenta de ada@veolia.com', 'pi-lock-open'],
      [{ tipo: 'CLAVE_CAMBIADA', actorSisuId: 44, actorCorreo: 'ada@veolia.com', valorAnterior: null, valorNuevo: null }, 'ada@veolia.com cambió su contraseña', 'pi-key'],
      [{ tipo: 'ASIGNACION_SISTEMAS', campo: 'Sistemas', valorAnterior: '1', valorNuevo: '1, 2' }, 'admin@veolia.com cambió los sistemas de ada@veolia.com', 'pi-list'],
      [{ tipo: 'ASIGNACION_MENUS', campo: 'Menús del sistema 1', valorAnterior: '11', valorNuevo: '11, 12' }, 'admin@veolia.com cambió los menús de ada@veolia.com', 'pi-list'],
      [{ tipo: 'ASIGNACION_APS', campo: 'APS', valorAnterior: '1101', valorNuevo: '1101, 1102' }, 'admin@veolia.com cambió las APS de ada@veolia.com', 'pi-list'],
      [{ tipo: 'POLITICA_CLAVE', objetivoSisuId: null, objetivoCorreo: null, campo: 'Longitud mínima' }, 'admin@veolia.com cambió la política de contraseñas', 'pi-sliders-h'],
      [{ tipo: 'SUPERADMIN_OTORGADO' }, 'admin@veolia.com otorgó el perfil superadministrador a ada@veolia.com', 'pi-shield'],
      [{ tipo: 'SUPERADMIN_RETIRADO' }, 'admin@veolia.com retiró el perfil superadministrador a ada@veolia.com', 'pi-shield'],
      [{ tipo: 'ROL_CREADO', objetivoSisuId: null, objetivoCorreo: null, campo: 'Rol 7 (Analistas)' }, 'admin@veolia.com creó el rol Analistas', 'pi-id-card'],
      [{ tipo: 'ROL_EDITADO', objetivoSisuId: null, objetivoCorreo: null, campo: 'Rol 7 (Analistas (zona)): Nombre' }, 'admin@veolia.com editó el rol Analistas (zona)', 'pi-id-card'],
      [{ tipo: 'ROL_DESACTIVADO', objetivoSisuId: null, objetivoCorreo: null, campo: 'Rol 7 (Analistas)' }, 'admin@veolia.com desactivó el rol Analistas', 'pi-id-card'],
      [{ tipo: 'ROL_REACTIVADO', objetivoSisuId: null, objetivoCorreo: null, campo: 'Rol 7 (Analistas)' }, 'admin@veolia.com reactivó el rol Analistas', 'pi-id-card'],
      [{ tipo: 'ROL_ELIMINADO', objetivoSisuId: null, objetivoCorreo: null, campo: 'Rol 7 (Analistas)' }, 'admin@veolia.com eliminó el rol Analistas', 'pi-id-card'],
      [{ tipo: 'ROL_ASIGNADO', campo: 'Rol 7 (Analistas)', valorAnterior: 'No', valorNuevo: 'Sí' }, 'admin@veolia.com asignó el rol Analistas a ada@veolia.com', 'pi-users'],
      [{ tipo: 'ROL_RETIRADO', campo: 'Rol sin nombre legible', valorAnterior: 'Sí', valorNuevo: 'No' }, 'admin@veolia.com retiró un rol a ada@veolia.com', 'pi-users'],
      [{ tipo: 'SEGUNDO_FACTOR_ACTIVADO', actorSisuId: 44, actorCorreo: 'ada@veolia.com' }, 'ada@veolia.com activó su doble factor', 'pi-mobile'],
      [{ tipo: 'SEGUNDO_FACTOR_RESTABLECIDO' }, 'admin@veolia.com restableció el doble factor de ada@veolia.com', 'pi-mobile'],
      [{ tipo: 'CODIGOS_REGENERADOS', actorSisuId: 44, actorCorreo: 'ada@veolia.com' }, 'ada@veolia.com regeneró sus códigos de recuperación', 'pi-mobile'],
      [{ tipo: 'SEGUNDO_FACTOR_HABILITADO' }, 'admin@veolia.com exigió el doble factor a ada@veolia.com', 'pi-mobile'],
      [{ tipo: 'SEGUNDO_FACTOR_DESHABILITADO' }, 'admin@veolia.com dejó de exigir el doble factor a ada@veolia.com', 'pi-mobile'],
      [{ tipo: 'APIKEY_EMITIR', objetivoSisuId: null, objetivoCorreo: null }, 'admin@veolia.com emitió una llave de API', 'pi-link'],
      [{ tipo: 'APIKEY_REVOCAR', objetivoSisuId: null, objetivoCorreo: null }, 'admin@veolia.com revocó una llave de API', 'pi-link'],
      [{ tipo: 'TIPO_NUEVO', tipoEtiqueta: 'Tipo nuevo' }, 'admin@veolia.com registró «Tipo nuevo» para ada@veolia.com', 'pi-info-circle']
    ];
    const filas = casos.map(([cambios], i) => fila(casos.length - i, { fecha: '2026-11-25T10:00:00', ...cambios }));
    const { el, texts } = setup({ consultar: vi.fn(() => pagina(filas)) });

    expect(texts(`${EVENTO} p.it-s`)).toEqual(casos.map(([, frase]) => frase));
    expect(Array.from(el.querySelectorAll(`${EVENTO} .node i`)).map((i) => Array.from(i.classList).find((c) => c !== 'pi'))).toEqual(casos.map(([, , icono]) => icono));
    expect(el.textContent).not.toContain('TIPO_NUEVO');
  });

  it('tints only security changes: passwords, second factor, superadmin profile, password policy and API keys', () => {
    const tipos = ['CLAVE_RESTABLECIDA', 'CLAVE_CAMBIADA', 'POLITICA_CLAVE', 'SUPERADMIN_OTORGADO', 'SUPERADMIN_RETIRADO', 'SEGUNDO_FACTOR_ACTIVADO',
      'SEGUNDO_FACTOR_RESTABLECIDO', 'CODIGOS_REGENERADOS', 'SEGUNDO_FACTOR_HABILITADO', 'SEGUNDO_FACTOR_DESHABILITADO', 'APIKEY_EMITIR', 'APIKEY_REVOCAR',
      'USUARIO_CREADO', 'USUARIO_DESACTIVADO', 'ASIGNACION_MENUS', 'ROL_ASIGNADO', 'TIPO_NUEVO'];
    const { el, texts } = setup({ consultar: vi.fn(() => pagina(tipos.map((tipo, i) => fila(100 - i, { tipo })))) });

    const seguridad = Array.from(el.querySelectorAll(EVENTO)).map((li) => li.classList.contains('seg'));
    expect(seguridad).toEqual(tipos.map((_, i) => i < 12));
    expect(texts(`${EVENTO} .seguridad`)).toHaveLength(12);
    expect(texts('app-bitacora-dia h3')[0]).toContain('17 cambios en esta página · 12 de seguridad');
  });

  // control-bitacora S2: lists show what was added and removed (and what stayed); system ids are named.
  it('shows the list difference item by item and names systems from allSistemas', () => {
    const filas = [
      fila(5, { tipo: 'ASIGNACION_APS', campo: 'APS', valorAnterior: '1101, 1102', valorNuevo: '1101, 1103' }),
      fila(4, { tipo: 'ASIGNACION_MENUS', campo: 'Menús del sistema 1', valorAnterior: 'Ninguno', valorNuevo: '11, 12' }),
      fila(3, { tipo: 'ASIGNACION_SISTEMAS', campo: 'Sistemas', valorAnterior: '1, 9', valorNuevo: 'Ninguno' }),
      fila(2, { tipo: 'ROL_EDITADO', objetivoSisuId: null, objetivoCorreo: null, campo: 'Rol 7 (Analistas): Ítems agregados', valorAnterior: null, valorNuevo: '4, 5' }),
      fila(1, { tipo: 'ASIGNACION_MENUS', campo: 'Menús del sistema 9', valorAnterior: '11', valorNuevo: 'Ninguno' })
    ];
    const { auth, texts } = setup({ consultar: vi.fn(() => pagina(filas)) });

    expect(texts('.cambio')).toEqual([
      'APS: 1101 + agregado 1103 − quitado 1102',
      'Menús · VEO-REGULATOR: + agregado 11 + agregado 12',
      'Sistemas: − quitado VEO-REGULATOR − quitado Sistema 9',
      'Rol 7 (Analistas): Ítems agregados: + agregado 4 + agregado 5',
      'Menús · Sistema 9: − quitado 11'
    ]);
    expect(texts('.cambio .d-igual')).toEqual(['1101']);
    expect(texts('.cambio .d-agregado')[0]).toBe('+ agregado 1103');
    expect(texts('.cambio .d-quitado')[0]).toBe('− quitado 1102');
    expect(auth.getAllSistemas).toHaveBeenCalledTimes(1);
  });

  it('shows "Sin valor" for a missing side of a single value', () => {
    const filas = [
      fila(2, { tipo: 'USUARIO_CREADO', campo: 'Usuario', valorAnterior: null, valorNuevo: 'Ada L <ada@veolia.com> (Activo)' }),
      fila(1, { tipo: 'ROL_ELIMINADO', objetivoSisuId: null, objetivoCorreo: null, campo: 'Rol 7 (Analistas)', valorAnterior: 'Analistas; activo', valorNuevo: null })
    ];
    const { texts } = setup({ consultar: vi.fn(() => pagina(filas)) });

    expect(texts('.cambio')).toEqual([
      'Usuario: Sin valor pasó a Ada L <ada@veolia.com> (Activo)',
      'Rol 7 (Analistas): Analistas; activo pasó a Sin valor'
    ]);
  });

  it('names systems with "Sistema N" until allSistemas answers, and keeps it when it fails', () => {
    const filas = [fila(1, { tipo: 'ASIGNACION_SISTEMAS', campo: 'Sistemas', valorAnterior: 'Ninguno', valorNuevo: '2' })];
    const nombres = new Subject<Sistema[]>();
    const { fixture, texts } = setup({ consultar: vi.fn(() => pagina(filas)) }, vi.fn(() => nombres));

    expect(texts('.cambio')).toEqual(['Sistemas: + agregado Sistema 2']);
    nombres.next(SISTEMAS);
    fixture.detectChanges();
    expect(texts('.cambio')).toEqual(['Sistemas: + agregado SUI853']);

    TestBed.resetTestingModule();
    const fallido = setup({ consultar: vi.fn(() => pagina(filas)) }, vi.fn(() => throwError(() => ({ status: 500 }))));
    expect(fallido.texts('.cambio')).toEqual(['Sistemas: + agregado Sistema 2']);
    expect(fallido.texts('.error-message')).toEqual([]);
  });

  // RF-F5-10: date, acting user and change type, from page 1; paging keeps the last searched filters.
  it('searches with the filters from page 1 and pages with the last searched filters', () => {
    const { component, auditoria } = setup();
    component.filtro = { desde: '2026-11-01', hasta: '2026-11-25', usuario: 'admin', tipo: 'POLITICA_CLAVE' };
    component.buscar();
    component.filtro = { ...SIN_FILTROS, usuario: 'sin buscar' };

    component.cambiarPagina({ first: 10, rows: 10 });

    expect(auditoria.consultar).toHaveBeenNthCalledWith(2, { desde: '2026-11-01', hasta: '2026-11-25', usuario: 'admin', tipo: 'POLITICA_CLAVE' }, 1, 10);
    expect(auditoria.consultar).toHaveBeenLastCalledWith({ desde: '2026-11-01', hasta: '2026-11-25', usuario: 'admin', tipo: 'POLITICA_CLAVE' }, 2, 10);
  });

  it('blocks a range whose start is after its end, without calling the server', () => {
    const { component, auditoria } = setup();
    component.filtro = { ...SIN_FILTROS, desde: '2026-11-25', hasta: '2026-11-01' };

    component.buscar();

    expect(component.error).toBe('La fecha desde no puede ser posterior a la fecha hasta');
    expect(auditoria.consultar).toHaveBeenCalledTimes(1);
  });

  it('shows the applied filters as removable chips; removing one searches again without it', () => {
    const { component, fixture, auditoria, texts, click } = setup();
    component.filtro = { desde: '2026-11-01', hasta: '2026-11-25', usuario: 'admin', tipo: 'POLITICA_CLAVE' };
    component.buscar();
    fixture.detectChanges();
    expect(texts('.bitacora-barra .chip')).toEqual(['Desde 01/11/2026', 'Hasta 25/11/2026', 'Realizado por: admin', 'Tipo: Política de contraseñas']);
    component.filtro = { ...SIN_FILTROS, usuario: 'otro (sin buscar)' };

    click('.bitacora-barra .chip button[aria-label="Quitar filtro Tipo"]');

    expect(auditoria.consultar).toHaveBeenLastCalledWith({ desde: '2026-11-01', hasta: '2026-11-25', usuario: 'admin', tipo: '' }, 1, 10);
    expect(component.filtro).toEqual({ desde: '2026-11-01', hasta: '2026-11-25', usuario: 'admin', tipo: '' });
    expect(texts('.bitacora-barra .chip')).toEqual(['Desde 01/11/2026', 'Hasta 25/11/2026', 'Realizado por: admin']);
  });

  it('shows a loading state while the page loads', () => {
    const { el, texts } = setup({ consultar: vi.fn(() => new Subject<AuditoriaPagina>()) });

    expect(texts('.estado-cargando[role="status"]')).toEqual(['Cargando auditoría…']);
    expect(el.querySelector('.bitacora')?.getAttribute('aria-busy')).toBe('true');
    expect(el.querySelectorAll(EVENTO)).toHaveLength(0);
    expect(texts('.bitacora-barra .count')).toEqual([]);
  });

  it('shows the no-results state with the applied filters and "Limpiar filtros"', () => {
    const { component, fixture, auditoria, el, texts, click } = setup({ consultar: vi.fn(() => pagina([])) });
    expect(texts('.estado-vacio b')).toEqual(['No hay registros para el filtro seleccionado.']);
    expect(el.querySelector('.estado-vacio button')).toBeNull();
    expect(texts('.bitacora-barra .count')).toEqual(['0 resultados']);
    expect(el.querySelector('p-paginator')).toBeNull();

    component.filtro = { ...SIN_FILTROS, usuario: 'j.perez' };
    component.buscar();
    fixture.detectChanges();

    expect(texts('.estado-vacio .chip')).toEqual(['Realizado por: j.perez']);
    click('.estado-vacio .limpiar-filtros button');

    expect(component.filtro).toEqual(SIN_FILTROS);
    expect(auditoria.consultar).toHaveBeenLastCalledWith(SIN_FILTROS, 1, 10);
  });

  it('shows a load error inside the log, keeps the filters and retries the same search', () => {
    const consultar = vi.fn()
      .mockReturnValueOnce(of({ filas: FILAS, total: 30, pagina: 1, tamanoPagina: 10 }))
      .mockReturnValueOnce(throwError(() => ({ status: 500 })))
      .mockReturnValue(pagina(FILAS, 30));
    const { component, fixture, el, texts, click } = setup({ consultar });
    component.cambiarPagina({ first: 20, rows: 10 });
    fixture.detectChanges();

    expect(texts('.estado-error[role="alert"] b')).toEqual(['No se pudo cargar la auditoría']);
    expect(texts('.estado-error')[0]).toContain('El registro es de solo lectura: no se modificó nada. Se conservan sus filtros.');
    expect(texts('.error-message')).toEqual([]);
    expect(el.querySelector('#auditoria-usuario')).not.toBeNull();

    click('.estado-error button');

    expect(consultar).toHaveBeenCalledTimes(3);
    expect(consultar).toHaveBeenLastCalledWith(SIN_FILTROS, 1, 10);
    expect(el.querySelector('.estado-error')).toBeNull();
    expect(el.querySelectorAll(EVENTO)).toHaveLength(2);
  });

  // Criterio: un administrador que no es superadministrador recibe acceso denegado.
  it('shows the server denial and no log when the query answers 403', () => {
    const { fixture, el, texts } = setup({
      consultar: vi.fn(() => throwError(() => ({ status: 403, error: { message: 'Acceso denegado: esta opción es exclusiva del superadministrador' } })))
    });
    fixture.detectChanges();

    expect(el.querySelector('.bitacora')).toBeNull();
    expect(texts('.error-message')).toEqual(['Acceso denegado: esta opción es exclusiva del superadministrador']);
  });

  // RF-F5-11: export all rows of the last search; the capped notice comes from the server header.
  it('exports the last searched filters to auditoria.csv and warns when capped', () => {
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:auditoria');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const { component, auditoria } = setup({ exportar: vi.fn(() => of({ archivo: new Blob(['x']), truncado: true })) });
    component.filtro = { ...SIN_FILTROS, tipo: 'USUARIO_DESACTIVADO' };
    component.buscar();
    component.filtro = { ...SIN_FILTROS };

    component.exportar();

    expect(auditoria.exportar).toHaveBeenCalledWith({ ...SIN_FILTROS, tipo: 'USUARIO_DESACTIVADO' });
    expect((click.mock.contexts[0] as HTMLAnchorElement).download).toBe('auditoria.csv');
    expect(component.aviso).toBe('La exportación se limitó al máximo de registros permitido. Acote el filtro para exportar el resto.');
  });

  // KPI cards: what the current filters match (whole set, not the page), computed by the server.
  it('shows the KPI cards of the whole filtered set, with tied most frequent types', () => {
    const { auditoria, texts } = setup();

    expect(auditoria.resumen).toHaveBeenCalledWith(SIN_FILTROS);
    const tarjetas = texts('.kpi-cards article');
    expect(tarjetas).toHaveLength(4);
    expect(tarjetas[0]).toContain('Cambios');
    expect(tarjetas[0]).toContain('1.200');
    expect(tarjetas[1]).toContain('Realizado por');
    expect(tarjetas[1]).toContain('3');
    expect(tarjetas[2]).toContain('Usuarios afectados');
    expect(tarjetas[2]).toContain('45');
    expect(tarjetas[3]).toContain('Tipo más frecuente');
    expect(tarjetas[3]).toContain('500');
    expect(tarjetas[3]).toContain('Asignación de menús, Política de contraseñas');
    expect(tarjetas[3]).toContain('42 % del total');
    expect(tarjetas[3]).not.toContain('Rol creado');
  });

  it('refreshes the cards on every search and clear, not when paging or on an invalid range', () => {
    const resumen = vi.fn()
      .mockReturnValueOnce(of(RESUMEN))
      .mockReturnValueOnce(of({ total: 0, actores: 0, afectados: 0, tipos: [] }))
      .mockReturnValue(of(RESUMEN));
    const { fixture, component, texts } = setup({ resumen });

    component.filtro = { ...SIN_FILTROS, tipo: 'ROL_CREADO' };
    component.buscar();
    fixture.detectChanges();

    expect(resumen).toHaveBeenLastCalledWith({ ...SIN_FILTROS, tipo: 'ROL_CREADO' });
    const tarjetas = texts('.kpi-cards article');
    expect(tarjetas[0]).toContain('0');
    expect(tarjetas[3]).toContain('—');
    expect(tarjetas[3]).toContain('Sin cambios para el filtro');

    component.cambiarPagina({ first: 10, rows: 10 });
    component.filtro = { ...SIN_FILTROS, desde: '2026-11-25', hasta: '2026-11-01' };
    component.buscar();
    expect(resumen).toHaveBeenCalledTimes(2);

    component.limpiar();
    expect(resumen).toHaveBeenCalledTimes(3);
    expect(resumen).toHaveBeenLastCalledWith(SIN_FILTROS);
  });

  it('marks the cards busy while the summary loads', () => {
    const pendiente = new Subject<AuditoriaResumen>();
    const { fixture, el, texts } = setup({ resumen: vi.fn(() => pendiente) });

    const fila = el.querySelector('.kpi-cards') as HTMLElement;
    expect(fila.classList).toContain('cargando');
    expect(fila.getAttribute('aria-busy')).toBe('true');
    expect(texts('.kpi-value')).toEqual(['—', '—', '—', '—']);

    pendiente.next(RESUMEN);
    pendiente.complete();
    fixture.detectChanges();

    expect(fila.classList).not.toContain('cargando');
    expect(fila.getAttribute('aria-busy')).toBe('false');
    expect(texts('.kpi-value')).toEqual(['1.200', '3', '45', '500']);
  });

  it('shows a summary error without hiding the log, and clears it on the next search', () => {
    const resumen = vi.fn()
      .mockReturnValueOnce(throwError(() => ({ status: 500, error: { message: 'ORA-01013' } })))
      .mockReturnValue(of(RESUMEN));
    const { fixture, component, el, texts } = setup({ resumen });

    expect(texts('.kpi-error')).toEqual(['No se pudieron calcular los indicadores del filtro']);
    expect(texts('.kpi-value')).toEqual(['—', '—', '—', '—']);
    expect(el.querySelectorAll(EVENTO)).toHaveLength(2);
    expect(el.querySelector('.kpi-cards')?.classList).not.toContain('cargando');

    component.buscar();
    fixture.detectChanges();

    expect(texts('.kpi-error')).toEqual([]);
    expect(texts('.kpi-value')).toEqual(['1.200', '3', '45', '500']);
  });

  it('shows the server denial from the Blob body when the export answers 403', async () => {
    const cuerpo = new Blob([JSON.stringify({ message: 'Acceso denegado: esta opción es exclusiva del superadministrador' })], { type: 'application/json' });
    const { component } = setup({ exportar: vi.fn(() => throwError(() => ({ status: 403, error: cuerpo }))) });

    component.exportar();

    await vi.waitFor(() => expect(component.accesoDenegado).toBe(true));
    expect(component.error).toBe('Acceso denegado: esta opción es exclusiva del superadministrador');
    expect(component.exportando).toBe(false);
  });
});
