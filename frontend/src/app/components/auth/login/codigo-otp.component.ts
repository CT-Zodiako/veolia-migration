import { Component, ElementRef, QueryList, ViewChildren, input, output } from '@angular/core';

/**
 * 6-digit second-factor code field (odd/tasks/doble-factor.md T6, S8 artboard 03): one box per digit,
 * auto-advance, paste or autofill of the whole code, and `completo` when the six digits are in, so the login
 * submits by itself. The value lives only in the inputs; it is never stored.
 */
@Component({
  selector: 'app-codigo-otp',
  standalone: true,
  template: `
    <fieldset class="otp" [class.otp-error]="invalido()">
      <legend class="sr-only">{{ etiqueta() }}</legend>
      @for (i of indices; track i) {
        @if (i === 3) {
          <span class="otp-dash" aria-hidden="true"></span>
        }
        <input
          #celda
          type="text"
          inputmode="numeric"
          pattern="[0-9]*"
          [attr.autocomplete]="i === 0 ? 'one-time-code' : 'off'"
          [attr.aria-label]="'Dígito ' + (i + 1) + ' de 6'"
          [attr.aria-invalid]="invalido()"
          [disabled]="deshabilitado()"
          (input)="alEscribir(i, $event)"
          (keydown)="alTecla(i, $event)"
          (paste)="alPegar(i, $event)"
          (focus)="seleccionar($event)"
        />
      }
    </fieldset>
  `,
  styles: [`
    .otp { display: flex; align-items: center; gap: 10px; margin: 0; padding: 0; border: 0; }
    .otp input {
      width: 62px; height: 74px; border: 1.5px solid var(--color-text-secondary); border-radius: 12px;
      background: var(--color-bg-card); color: var(--color-text-primary); caret-color: var(--color-brand-accent);
      font: inherit; font-size: 32px; font-weight: 600; text-align: center; font-variant-numeric: tabular-nums;
      transition: border-color 0.15s ease, box-shadow 0.15s ease;
    }
    .otp input:focus { outline: none; border-color: var(--color-brand-accent); box-shadow: 0 0 0 3px rgba(241, 4, 0, 0.18); }
    .otp input:disabled { opacity: 0.45; cursor: not-allowed; }
    .otp.otp-error input { border-color: var(--color-brand-accent); background: var(--color-bg-danger-soft); }
    .otp-dash { width: 14px; height: 2px; margin: 0 4px; background: var(--color-text-secondary); }
    .sr-only { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
    @media (max-width: 760px) {
      .otp { gap: 6px; }
      .otp input { width: 44px; height: 56px; font-size: 24px; }
      .otp-dash { margin: 0; }
    }
    @media (prefers-reduced-motion: reduce) { .otp input { transition: none; } }
  `]
})
export class CodigoOtpComponent {
  readonly etiqueta = input('Código de verificación de 6 dígitos');
  readonly deshabilitado = input(false);
  readonly invalido = input(false);
  /** Six digits typed or pasted. */
  readonly completo = output<string>();
  /** Any edit, so the parent can clear a previous error. */
  readonly editado = output<void>();

  readonly indices = [0, 1, 2, 3, 4, 5];
  @ViewChildren('celda') private celdas?: QueryList<ElementRef<HTMLInputElement>>;

  private get inputs(): HTMLInputElement[] {
    return this.celdas?.map(c => c.nativeElement) ?? [];
  }

  valor(): string {
    return this.inputs.map(i => i.value).join('');
  }

  limpiar(): void {
    this.inputs.forEach(i => { i.value = ''; });
  }

  enfocar(): void {
    this.inputs[0]?.focus();
  }

  alEscribir(i: number, event: Event): void {
    const el = event.target as HTMLInputElement;
    const digitos = el.value.replace(/\D/g, '');
    if (digitos.length > 1) {
      el.value = '';
      this.llenar(i, digitos.slice(0, 6 - i));
      return;
    }
    el.value = digitos;
    if (digitos && i < 5) this.inputs[i + 1].focus();
    this.revisar();
  }

  alTecla(i: number, event: KeyboardEvent): void {
    const ins = this.inputs;
    if (event.key === 'Backspace' && !ins[i].value && i > 0) {
      ins[i - 1].value = '';
      ins[i - 1].focus();
      event.preventDefault();
      this.editado.emit();
    } else if (event.key === 'ArrowLeft' && i > 0) {
      ins[i - 1].focus();
      event.preventDefault();
    } else if (event.key === 'ArrowRight' && i < 5) {
      ins[i + 1].focus();
      event.preventDefault();
    }
  }

  alPegar(i: number, event: ClipboardEvent): void {
    const texto = (event.clipboardData?.getData('text') ?? '').replace(/\D/g, '');
    if (!texto) return;
    event.preventDefault();
    this.llenar(i, texto.slice(0, 6 - i));
  }

  seleccionar(event: FocusEvent): void {
    (event.target as HTMLInputElement).select();
  }

  private llenar(desde: number, digitos: string): void {
    const ins = this.inputs;
    digitos.split('').forEach((d, k) => { if (ins[desde + k]) ins[desde + k].value = d; });
    ins[Math.min(desde + digitos.length, 5)].focus();
    this.revisar();
  }

  private revisar(): void {
    this.editado.emit();
    const v = this.valor();
    if (/^\d{6}$/.test(v)) this.completo.emit(v);
  }
}
