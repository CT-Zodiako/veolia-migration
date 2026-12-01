import { ApplicationRef, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Observable, Subject, of } from 'rxjs';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { Table } from 'primeng/table';
import { RellenosConfigPageComponent } from './rellenos-config-page.component';
import { RellenosService } from '../../services/rellenos.service';
import { RellenoItem } from '../../models/rellenos.models';

const relleno = (id: number, nombre: string): RellenoItem => ({
  RELL_ID: id, RELL_NOMRELLENO: nombre, RELL_DESCRIPCION: 'd', RELL_ESTADO: 1, RELL_PROPIO: 0,
  RELL_REGIONAL: 0, RELL_NUSD: null, RELL_FECHACREACION: '2024-01-01', USUA_USUA: 1
});

describe('RellenosConfigPageComponent grid', () => {
  // Legacy rellGrid.vue:13-124: 15 rows, [15,30,50,100], legacy columns sortable, "Contiene" filter on Nombre.
  it('restores legacy paging, sorting by name and the Nombre filter', () => {
    TestBed.configureTestingModule({
      imports: [RellenosConfigPageComponent],
      providers: [
        { provide: RellenosService, useValue: { getRellenos: vi.fn(() => of([relleno(1, 'Tunja'), relleno(2, 'Doña Juana'), relleno(3, 'Mondoñedo')])) } },
        { provide: ConfirmationService, useValue: { confirm: vi.fn() } }
      ]
    });
    const fixture = TestBed.createComponent(RellenosConfigPageComponent);
    fixture.detectChanges();
    const table = fixture.debugElement.query(By.directive(Table)).componentInstance as Table;
    const sortables = Array.from(fixture.nativeElement.querySelectorAll('th[psortablecolumn]') as NodeListOf<HTMLElement>)
      .map((th) => th.getAttribute('psortablecolumn'));
    const nombres = () => Array.from(fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>)
      .map((tr) => tr.cells[1]?.textContent?.trim());

    expect(table.rows).toBe(15);
    expect(table.rowsPerPageOptions).toEqual([15, 30, 50, 100]);
    expect(table.sortField).toBe('RELL_NOMRELLENO');
    expect(sortables).toEqual(['RELL_ID', 'RELL_NOMRELLENO', 'RELL_ESTADO', 'RELL_PROPIO', 'RELL_REGIONAL', 'RELL_NUSD']);
    expect(nombres()).toEqual(['Doña Juana', 'Mondoñedo', 'Tunja']);

    fixture.componentInstance.nombreFilter = 'doñ';
    fixture.detectChanges();
    expect(nombres()).toEqual(['Doña Juana', 'Mondoñedo']);
  });

  // Legacy rellenos/controller.js:38 and formRell.vue:154,166: inactive is RELL_ESTADO 0 (legacy-characterization-tests S8, T14 L1).
  it('toggling an active relleno saves estado 0 like legacy', () => {
    const editarRelleno = vi.fn(() => of({}));
    TestBed.configureTestingModule({
      imports: [RellenosConfigPageComponent],
      providers: [
        { provide: RellenosService, useValue: { getRellenos: vi.fn(() => of([relleno(1, 'Tunja')])), editarRelleno } },
        { provide: ConfirmationService, useValue: { confirm: vi.fn() } }
      ]
    });
    const fixture = TestBed.createComponent(RellenosConfigPageComponent);
    fixture.detectChanges();
    const item = relleno(1, 'Tunja');

    fixture.componentInstance.toggleEstado(item);

    expect(editarRelleno).toHaveBeenCalledWith(1, expect.objectContaining({ rell_estado: 0 }));
    expect(item.RELL_ESTADO).toBe(0);
  });
});

// odd/tasks/roles-prevalecen.md L11 follow-up: the app is zoneless (main.ts has no provideZoneChangeDetection). The
// confirmation dialog's `accept` is a listener of the dialog's view, not of this one: a state change made there re-renders
// this view only when it is announced; otherwise the view stays stale and the dev-mode check throws NG0100.
describe('RellenosConfigPageComponent delete in a zoneless app (roles-prevalecen L11)', () => {
  it('shows the loading state as soon as the deletion is confirmed, then the reloaded list', async () => {
    const eliminar$ = new Subject<unknown>();
    const recarga$ = new Subject<RellenoItem[]>();
    const service = {
      getRellenos: vi.fn((): Observable<RellenoItem[]> => of([relleno(1, 'Tunja'), relleno(2, 'Doña Juana')])),
      eliminarRelleno: vi.fn(() => eliminar$)
    };
    const confirmation = { confirm: vi.fn() };
    TestBed.configureTestingModule({
      imports: [RellenosConfigPageComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: RellenosService, useValue: service },
        { provide: ConfirmationService, useValue: confirmation }
      ]
    });
    const appRef = TestBed.inject(ApplicationRef);
    const fixture = TestBed.createComponent(RellenosConfigPageComponent);
    fixture.autoDetectChanges();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const filas = () => Array.from(el.querySelectorAll<HTMLTableRowElement>('tbody tr'));

    filas().find((tr) => tr.cells[1]?.textContent?.trim() === 'Tunja')!.querySelector('.pi-trash')!.closest('button')!.click();
    await fixture.whenStable();
    expect(service.eliminarRelleno).not.toHaveBeenCalled();
    // The dialog's accept button: its click is a listener of the dialog's view, which schedules the tick.
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    appRef.tick();
    expect(service.eliminarRelleno).toHaveBeenCalledTimes(1);
    expect(el.querySelector('.table-container')).toBeNull();
    expect(el.textContent).toContain('Cargando...');

    service.getRellenos.mockImplementation(() => recarga$);
    eliminar$.next({});
    eliminar$.complete();
    recarga$.next([relleno(2, 'Doña Juana')]);
    recarga$.complete();
    await fixture.whenStable();
    expect(filas().map((tr) => tr.cells[1]?.textContent?.trim())).toEqual(['Doña Juana']);
  });
});
