import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { AuditoriaComponent } from './auditoria.component';
import { AuditoriaFila, AuditoriaService } from '../../services/auditoria.service';

// F5 audit screen (docs/requerimientos-seguridad-accesos.md §7 RF-F5-10, RF-F5-11, §8 RF-F6-8;
// odd/tasks/seguridad.md S4). Superadmin only (route guard + server 403); read-only: the audit is
// insert-only, so the screen offers no edit or delete.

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

function setup(servicio: Partial<Record<keyof AuditoriaService, unknown>> = {}) {
  const auditoria = {
    consultar: vi.fn(() => of({ filas: FILAS, total: 12, pagina: 1, tamanoPagina: 10 })),
    exportar: vi.fn(() => of({ archivo: new Blob(['x']), truncado: false })),
    tipos: vi.fn(() => of([{ codigo: 'USUARIO_DESACTIVADO', etiqueta: 'Usuario desactivado' }, { codigo: 'POLITICA_CLAVE', etiqueta: 'Política de contraseñas' }])),
    ...servicio
  };
  TestBed.configureTestingModule({ imports: [AuditoriaComponent], providers: [{ provide: AuditoriaService, useValue: auditoria }] });
  const fixture = TestBed.createComponent(AuditoriaComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const texts = (selector: string) => Array.from(el.querySelectorAll(selector)).map((n) => n.textContent?.replace(/\s+/g, ' ').trim());
  return { fixture, component: fixture.componentInstance, auditoria, el, texts };
}

describe('AuditoriaComponent', () => {
  afterEach(() => vi.restoreAllMocks());

  // Criterio: el superadministrador ve quién, a quién, qué cambió, valor anterior, valor nuevo y fecha-hora.
  it('loads the first page and the change types, and shows every audit field', () => {
    const { component, auditoria, el, texts } = setup();

    expect(auditoria.consultar).toHaveBeenCalledWith(SIN_FILTROS, 1, 10);
    expect(component.tipos.map((t) => t.value)).toEqual(['', 'USUARIO_DESACTIVADO', 'POLITICA_CLAVE']);
    const filas = texts('tbody tr');
    expect(filas).toHaveLength(2);
    for (const valor of ['2026-11-25 10:30:00', 'Usuario desactivado', 'admin@veolia.com', 'ada@veolia.com', 'Estado', 'Activo', 'Inactivo']) {
      expect(filas[0]).toContain(valor);
    }
    // A password change has no values: never shown, only "Contraseña".
    expect(filas[1]).toContain('Contraseña');
    // No edit/delete action and no repeated screen title (the top bar shows "Auditoría").
    expect(el.querySelector('.pi-pencil, .pi-trash')).toBeNull();
    expect(el.textContent).not.toContain('Auditoría');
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

  // Criterio: un administrador que no es superadministrador recibe acceso denegado.
  it('shows the server denial and no table when the query answers 403', () => {
    const { fixture, el, texts } = setup({
      consultar: vi.fn(() => throwError(() => ({ status: 403, error: { message: 'Acceso denegado: esta opción es exclusiva del superadministrador' } })))
    });
    fixture.detectChanges();

    expect(el.querySelector('p-table')).toBeNull();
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

  it('shows the server denial from the Blob body when the export answers 403', async () => {
    const cuerpo = new Blob([JSON.stringify({ message: 'Acceso denegado: esta opción es exclusiva del superadministrador' })], { type: 'application/json' });
    const { component } = setup({ exportar: vi.fn(() => throwError(() => ({ status: 403, error: cuerpo }))) });

    component.exportar();

    await vi.waitFor(() => expect(component.accesoDenegado).toBe(true));
    expect(component.error).toBe('Acceso denegado: esta opción es exclusiva del superadministrador');
    expect(component.exportando).toBe(false);
  });
});
