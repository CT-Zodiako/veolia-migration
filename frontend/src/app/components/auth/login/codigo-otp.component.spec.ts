import { TestBed } from '@angular/core/testing';
import { CodigoOtpComponent } from './codigo-otp.component';

// odd/tasks/doble-factor.md T6, S8 (artboard 03): 6-digit code field — one box per digit, auto-advance,
// paste of the whole code, autocomplete="one-time-code" and completion event for the auto-submit.
function setup() {
  const fixture = TestBed.createComponent(CodigoOtpComponent);
  fixture.componentRef.setInput('etiqueta', 'Código de verificación de 6 dígitos');
  fixture.detectChanges();
  const completos: string[] = [];
  fixture.componentInstance.completo.subscribe((v: string) => completos.push(v));
  const inputs = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('input'));
  return { fixture, component: fixture.componentInstance, inputs, completos };
}

function escribir(input: HTMLInputElement, valor: string) {
  input.value = valor;
  input.dispatchEvent(new Event('input', { bubbles: true }));
}

function pegar(input: HTMLInputElement, texto: string) {
  const ev = new Event('paste', { bubbles: true, cancelable: true });
  Object.defineProperty(ev, 'clipboardData', { value: { getData: () => texto } });
  input.dispatchEvent(ev);
  return ev;
}

describe('CodigoOtpComponent', () => {
  it('renders six numeric boxes; the first one offers the one-time-code autofill', () => {
    const { inputs, fixture } = setup();
    expect(inputs).toHaveLength(6);
    expect(inputs[0].getAttribute('autocomplete')).toBe('one-time-code');
    expect(inputs.slice(1).every(i => i.getAttribute('autocomplete') === 'off')).toBe(true);
    expect(inputs.every(i => i.getAttribute('inputmode') === 'numeric')).toBe(true);
    expect(inputs.map(i => i.getAttribute('aria-label'))).toEqual(['Dígito 1 de 6', 'Dígito 2 de 6', 'Dígito 3 de 6', 'Dígito 4 de 6', 'Dígito 5 de 6', 'Dígito 6 de 6']);
    expect((fixture.nativeElement as HTMLElement).querySelector('legend')?.textContent?.trim()).toBe('Código de verificación de 6 dígitos');
  });

  it('moves to the next box after a digit and emits the code once the six digits are typed', () => {
    const { inputs, completos } = setup();
    '12345'.split('').forEach((d, i) => escribir(inputs[i], d));
    expect(document.activeElement).toBe(inputs[5]);
    expect(completos).toEqual([]);
    escribir(inputs[5], '6');
    expect(completos).toEqual(['123456']);
  });

  it('ignores letters', () => {
    const { inputs, component } = setup();
    escribir(inputs[0], 'a');
    expect(inputs[0].value).toBe('');
    expect(component.valor()).toBe('');
  });

  it('spreads a pasted code (spaces and dashes ignored) and emits it', () => {
    const { inputs, completos } = setup();
    const ev = pegar(inputs[0], '123 456');
    expect(ev.defaultPrevented).toBe(true);
    expect(inputs.map(i => i.value).join('')).toBe('123456');
    expect(completos).toEqual(['123456']);
  });

  it('spreads an autofilled code typed into the first box', () => {
    const { inputs, completos } = setup();
    escribir(inputs[0], '654321');
    expect(completos).toEqual(['654321']);
  });

  it('Backspace on an empty box clears and focuses the previous one', () => {
    const { inputs } = setup();
    escribir(inputs[0], '1');
    escribir(inputs[1], '2');
    inputs[2].focus();
    inputs[2].dispatchEvent(new KeyboardEvent('keydown', { key: 'Backspace', bubbles: true }));
    expect(inputs[1].value).toBe('');
    expect(document.activeElement).toBe(inputs[1]);
  });

  it('limpiar() empties every box', () => {
    const { inputs, component } = setup();
    pegar(inputs[0], '123456');
    component.limpiar();
    expect(inputs.map(i => i.value).join('')).toBe('');
  });

  it('disables every box while locked', () => {
    const { fixture, inputs } = setup();
    fixture.componentRef.setInput('deshabilitado', true);
    fixture.detectChanges();
    expect(inputs.every(i => i.disabled)).toBe(true);
  });
});
