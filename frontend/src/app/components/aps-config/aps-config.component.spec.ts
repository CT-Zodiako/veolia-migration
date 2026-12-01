import { ApplicationRef, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Observable, Subject, of } from 'rxjs';
import { Confirmation, ConfirmationService } from 'primeng/api';
import { Table } from 'primeng/table';
import { ApsConfigComponent } from './aps-config.component';
import { ApsConfigItem, ApsService } from '../../services/aps.service';

function render(items: ApsConfigItem[]) {
  TestBed.configureTestingModule({
    imports: [ApsConfigComponent],
    providers: [
      { provide: ApsService, useValue: { consultaGeneral: vi.fn(() => of(items)) } },
      { provide: ConfirmationService, useValue: { confirm: vi.fn() } }
    ]
  });
  const fixture = TestBed.createComponent(ApsConfigComponent);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance };
}

function nombres(fixture: ReturnType<typeof render>['fixture']): string[] {
  const filas = fixture.nativeElement.querySelectorAll('tbody tr') as NodeListOf<HTMLTableRowElement>;
  return Array.from(filas).map((tr) => tr.cells[1]?.textContent?.trim() ?? '');
}

describe('ApsConfigComponent grid', () => {
  // Legacy apsGrid.vue:13-64: 15 rows, [15,30,50,100], every data column sortable, "Contiene" filter on Nombre.
  it('restores legacy paging, sorting by name and the Nombre filter', () => {
    const { fixture, component } = render([
      { APSA_ID: 1, APSA_NOMAPS: 'Zipaquirá', APSA_ESTADO: 1 },
      { APSA_ID: 2, APSA_NOMAPS: 'Bogotá', APSA_ESTADO: 1 },
      { APSA_ID: 3, APSA_NOMAPS: 'Cajicá', APSA_ESTADO: 1 }
    ]);
    const table = fixture.debugElement.query(By.directive(Table)).componentInstance as Table;
    const sortables = Array.from(fixture.nativeElement.querySelectorAll('th[psortablecolumn]') as NodeListOf<HTMLElement>)
      .map((th) => th.getAttribute('psortablecolumn'));

    expect(table.rows).toBe(15);
    expect(table.rowsPerPageOptions).toEqual([15, 30, 50, 100]);
    expect(table.sortField).toBe('APSA_NOMAPS');
    expect(sortables).toEqual(['APSA_ID', 'APSA_NOMAPS', 'APSA_RESOLUCION', 'APSA_PROPIO', 'APSA_SOLORELL', 'APSA_ESTADO', 'APSA_VIAT', 'APSA_IDSUI']);
    expect(nombres(fixture)).toEqual(['Bogotá', 'Cajicá', 'Zipaquirá']);

    component.nombreFilter = 'cá';
    fixture.detectChanges();
    expect(nombres(fixture)).toEqual(['Cajicá']);
  });
});

// odd/tasks/roles-prevalecen.md L11 follow-up: the app is zoneless (main.ts has no provideZoneChangeDetection). The
// confirmation dialog's `accept` is a listener of the dialog's view, not of this one: a state change made there re-renders
// this view only when it is announced; otherwise the view stays stale and the dev-mode check throws NG0100.
describe('ApsConfigComponent delete in a zoneless app (roles-prevalecen L11)', () => {
  it('shows the loading state as soon as the deletion is confirmed, then the reloaded list', async () => {
    const eliminar$ = new Subject<unknown>();
    const recarga$ = new Subject<ApsConfigItem[]>();
    const service = {
      consultaGeneral: vi.fn((): Observable<ApsConfigItem[]> => of([{ APSA_ID: 1, APSA_NOMAPS: 'Zipaquirá', APSA_ESTADO: 1 }, { APSA_ID: 2, APSA_NOMAPS: 'Bogotá', APSA_ESTADO: 1 }])),
      eliminar: vi.fn(() => eliminar$)
    };
    const confirmation = { confirm: vi.fn() };
    TestBed.configureTestingModule({
      imports: [ApsConfigComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: ApsService, useValue: service },
        { provide: ConfirmationService, useValue: confirmation }
      ]
    });
    const appRef = TestBed.inject(ApplicationRef);
    const fixture = TestBed.createComponent(ApsConfigComponent);
    fixture.autoDetectChanges();
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const filas = () => Array.from(el.querySelectorAll<HTMLTableRowElement>('tbody tr'));

    filas().find((tr) => tr.cells[1]?.textContent?.trim() === 'Zipaquirá')!.querySelector('.pi-trash')!.closest('button')!.click();
    await fixture.whenStable();
    expect(service.eliminar).not.toHaveBeenCalled();
    // The dialog's accept button: its click is a listener of the dialog's view, which schedules the tick.
    (confirmation.confirm.mock.calls[0][0] as Confirmation).accept!();
    appRef.tick();
    expect(service.eliminar).toHaveBeenCalledTimes(1);
    expect(el.querySelector('.table-container')).toBeNull();
    expect(el.textContent).toContain('Cargando...');

    service.consultaGeneral.mockImplementation(() => recarga$);
    eliminar$.next({});
    eliminar$.complete();
    recarga$.next([{ APSA_ID: 2, APSA_NOMAPS: 'Bogotá', APSA_ESTADO: 1 }]);
    recarga$.complete();
    await fixture.whenStable();
    expect(filas().map((tr) => tr.cells[1]?.textContent?.trim())).toEqual(['Bogotá']);
  });
});
