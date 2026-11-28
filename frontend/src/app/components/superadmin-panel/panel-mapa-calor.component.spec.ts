import { TestBed } from '@angular/core/testing';
import { PanelMapaCalorComponent } from './panel-mapa-calor.component';
import { construirMapa } from './superadmin-panel.util';
import { PanelCalendario } from '../../services/superadmin-panel.service';

// odd/tasks/superadmin-panel.md T3 (S3, artboard 03): on narrow screens the heatmap scrolls horizontally; the
// selected day (today by default) must stay in view on first render, on resize and when the selection changes.
// jsdom has no layout: the wrapper is given a 1000 px content in a 400 px viewport and each cell sits at 14 px per week.

function calendario(): PanelCalendario {
  const dias = [];
  for (let d = new Date(2025, 10, 24); d <= new Date(2026, 10, 26); d.setDate(d.getDate() + 1)) {
    const fecha = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    dias.push({ fecha, ingresos: 1, fueraDeRetencion: fecha < '2025-11-26' });
  }
  return { inicio: '2025-11-24', fin: '2026-11-26', retencion: '2025-11-26', semanas: 53, sistema: null, tipoUsuario: 'todos', total: 0, maximo: 1, dias };
}

describe('PanelMapaCalorComponent horizontal scroll', () => {
  const props = ['scrollWidth', 'clientWidth', 'offsetLeft', 'scrollLeft'] as const;
  const originales = new Map(props.map((p) => [p, Object.getOwnPropertyDescriptor(HTMLElement.prototype, p) ?? Object.getOwnPropertyDescriptor(Element.prototype, p)]));
  let anchoVisible = 400;
  const scroll = new WeakMap<Element, number>();

  beforeAll(() => {
    const def = (p: string, get: (this: HTMLElement) => number, set?: (this: HTMLElement, v: number) => void) =>
      Object.defineProperty(HTMLElement.prototype, p, { configurable: true, get, set });
    def('scrollWidth', function () { return this.classList.contains('hm-wrap') ? 1000 : 0; });
    def('clientWidth', function () { return this.classList.contains('hm-wrap') ? anchoVisible : 0; });
    def('offsetLeft', function () {
      const fecha = this.dataset['fecha'];
      if (!fecha) return 0;
      const semana = Math.floor((new Date(fecha).getTime() - new Date('2025-11-24').getTime()) / 86400000 / 7);
      return 30 + semana * 18;
    });
    def('scrollLeft', function () { return scroll.get(this) ?? 0; }, function (v: number) { scroll.set(this, v); });
  });

  afterAll(() => {
    for (const p of props) {
      const original = originales.get(p);
      if (original) Object.defineProperty(HTMLElement.prototype, p, original);
      else delete (HTMLElement.prototype as unknown as Record<string, unknown>)[p];
    }
  });

  function setup(seleccion: string) {
    anchoVisible = 400;
    const fixture = TestBed.createComponent(PanelMapaCalorComponent);
    fixture.componentRef.setInput('mapa', construirMapa(calendario()));
    fixture.componentRef.setInput('seleccion', seleccion);
    fixture.detectChanges();
    const wrap = (fixture.nativeElement as HTMLElement).querySelector('.hm-wrap') as HTMLElement;
    return { fixture, wrap };
  }

  it('scrolls to the selected day on first render', () => {
    // 26 nov 2026 is week 52: left 30 + 52 * 18 = 966, centered in 400 px => 766, capped at 1000 - 400.
    const { wrap } = setup('2026-11-26');
    expect(wrap.scrollLeft).toBe(600);
  });

  it('follows the selection and the window size', () => {
    const { fixture, wrap } = setup('2026-11-26');
    fixture.componentRef.setInput('seleccion', '2026-06-15'); // week 29: 30 + 522 - 200
    fixture.detectChanges();
    expect(wrap.scrollLeft).toBe(352);

    anchoVisible = 600;
    window.dispatchEvent(new Event('resize'));
    expect(wrap.scrollLeft).toBe(252);
  });

  it('does not scroll when the whole year fits', () => {
    anchoVisible = 1000;
    const fixture = TestBed.createComponent(PanelMapaCalorComponent);
    fixture.componentRef.setInput('mapa', construirMapa(calendario()));
    fixture.componentRef.setInput('seleccion', '2026-11-26');
    anchoVisible = 1000;
    fixture.detectChanges();
    expect(((fixture.nativeElement as HTMLElement).querySelector('.hm-wrap') as HTMLElement).scrollLeft).toBe(0);
  });
});
