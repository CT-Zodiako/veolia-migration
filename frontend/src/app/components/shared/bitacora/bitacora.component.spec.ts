import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { BitacoraDiaComponent, BitacoraEventoComponent } from './bitacora.component';

// Shared bitácora blocks (odd/tasks/control-bitacora.md T1, S2, S3): a day group with a sticky header and
// counts, and an event row with a type icon, a sentence, a meta line, an optional detail and side column.

@Component({
  standalone: true,
  imports: [BitacoraDiaComponent, BitacoraEventoComponent],
  template: `
    <app-bitacora-dia titulo="Hoy · martes 1 de diciembre" resumen="3 eventos en esta página" [destacado]="destacado">
      <li app-bitacora-evento fecha="2026-12-01T09:42:18" relativo="hace 3 min" icono="pi-sign-in" etiqueta="Inicio de sesión" lado="10.20.4.17">
        <span bitacora-frase><b>laura.gomez</b> inició sesión</span>
        <span bitacora-meta class="meta-extra">en Sistema 1</span>
        <ul bitacora-detalle class="detalle"><li>09:42:18</li></ul>
      </li>
      <li app-bitacora-evento fecha="2026-12-01T09:41:55" icono="pi-lock" etiqueta="Bloqueo por códigos fallidos" tono="peligro">
        <span bitacora-frase>bloqueado</span>
      </li>
      <li app-bitacora-evento fecha="2026-12-01T09:40:00" icono="pi-shield" etiqueta="Superadmin otorgado" tono="seguridad">
        <span bitacora-frase>otorgó</span>
      </li>
    </app-bitacora-dia>
  `
})
class HostComponent {
  destacado = '1 fallido';
}

function setup(destacado = '1 fallido') {
  TestBed.configureTestingModule({ imports: [HostComponent] });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentInstance.destacado = destacado;
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const text = (n: Element | null | undefined) => n?.textContent?.replace(/\s+/g, ' ').trim();
  return { el, text, eventos: Array.from(el.querySelectorAll('li[app-bitacora-evento]')) };
}

describe('bitácora blocks', () => {
  it('groups the projected events under a sticky day header named after the day, with its counts', () => {
    const { el, text, eventos } = setup();

    const seccion = el.querySelector('app-bitacora-dia section');
    expect(seccion?.getAttribute('aria-label')).toBe('Hoy · martes 1 de diciembre');
    expect(text(seccion?.querySelector('h3.dia-encabezado'))).toBe('Hoy · martes 1 de diciembre 3 eventos en esta página · 1 fallido');
    expect(text(seccion?.querySelector('h3 b'))).toBe('1 fallido');
    expect(eventos).toHaveLength(3);
    expect(eventos.every((li) => li.parentElement?.matches('ol.items'))).toBe(true);
  });

  it('omits the highlighted count when there is none', () => {
    const { el, text } = setup('');

    expect(text(el.querySelector('h3.dia-encabezado'))).toBe('Hoy · martes 1 de diciembre 3 eventos en esta página');
    expect(el.querySelector('h3 b')).toBeNull();
  });

  it('shows the time, the relative time, the type icon with its label, the sentence, the meta line, the detail and the side column', () => {
    const { text, eventos } = setup();
    const [evento] = eventos;

    const hora = evento.querySelector('time.it-t');
    expect(hora?.getAttribute('datetime')).toBe('2026-12-01T09:42:18');
    expect(text(hora)).toBe('09:42:18 hace 3 min');
    const nodo = evento.querySelector('.node');
    expect(nodo?.getAttribute('title')).toBe('Inicio de sesión');
    expect(nodo?.querySelector('i.pi.pi-sign-in')?.getAttribute('aria-hidden')).toBe('true');
    // The icon never stands alone: its label is written in the meta line.
    expect(text(evento.querySelector('.it-m .tipo'))).toBe('Inicio de sesión');
    expect(text(evento.querySelector('p.it-s'))).toBe('laura.gomez inició sesión');
    // Narrow screens: the time moves to the meta line.
    expect(text(evento.querySelector('.it-m .t-m'))).toBe('09:42:18');
    expect(text(evento.querySelector('.it-m .meta-extra'))).toBe('en Sistema 1');
    expect(text(evento.querySelector('.it-b .detalle'))).toBe('09:42:18');
    expect(text(evento.querySelector('.it-r'))).toBe('10.20.4.17');
    expect(evento.classList).not.toContain('wide');
  });

  it('marks the tone and drops the side column when it is not given', () => {
    const { eventos } = setup();
    const [, peligro, seguridad] = eventos;

    expect(eventos[0].classList).toContain('it');
    expect(peligro.classList).toContain('bad');
    expect(peligro.classList).toContain('wide');
    expect(peligro.querySelector('.it-r')).toBeNull();
    expect(peligro.querySelector('time small')).toBeNull();
    expect(seguridad.classList).toContain('seg');
    expect(seguridad.classList).not.toContain('bad');
  });
});
