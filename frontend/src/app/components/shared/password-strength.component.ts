import { Component, Input } from '@angular/core';
import { CommonModule } from '@angular/common';
import {
  FortalezaClave,
  POLITICA_CLAVE_POR_DEFECTO,
  PoliticaClave,
  RequisitoClave,
  fortalezaClave,
  requisitosClave
} from '../../services/politica-clave.service';

/**
 * F2 (RF-F2-6, RF-F2-7): strength indicator plus the checklist of the active policy requirements,
 * shown by the registro, cambio de contraseña and restablecimiento screens. Display only: the
 * forms block the submit with mensajeRechazoClave only when the active policy loaded (if the policy
 * GET fails they do not block client-side), and the server stays authoritative.
 */
@Component({
  selector: 'app-password-strength',
  standalone: true,
  imports: [CommonModule],
  template: `
    <div class="clave-fortaleza" *ngIf="clave">
      <div class="fortaleza-barra" [attr.data-nivel]="fortaleza.nivel">
        <span class="fortaleza-relleno nivel-{{ fortaleza.nivel }}" [style.width.%]="(fortaleza.nivel + 1) * 25"></span>
      </div>
      <span class="fortaleza-etiqueta">Fortaleza: {{ fortaleza.etiqueta }}</span>
    </div>
    <ul class="clave-requisitos" *ngIf="mostrarRequisitos">
      <li *ngFor="let requisito of requisitos" [class.cumple]="requisito.cumple">
        <i class="pi" [ngClass]="requisito.cumple ? 'pi-check' : 'pi-times'"></i>
        {{ requisito.texto }}
      </li>
    </ul>
  `,
  styles: [`
    :host { display: block; margin-top: 8px; }
    .clave-fortaleza { display: flex; align-items: center; gap: 10px; margin-bottom: 6px; }
    .fortaleza-barra { flex: 1; height: 6px; border-radius: 3px; background: var(--color-border); overflow: hidden; }
    .fortaleza-relleno { display: block; height: 100%; border-radius: 3px; transition: width 0.2s ease; }
    .fortaleza-relleno.nivel-0 { background: var(--color-brand-accent); }
    .fortaleza-relleno.nivel-1 { background: var(--color-text-success); opacity: 0.45; }
    .fortaleza-relleno.nivel-2 { background: var(--color-text-success); opacity: 0.7; }
    .fortaleza-relleno.nivel-3 { background: var(--color-text-success); }
    .fortaleza-etiqueta { font-size: 12px; font-weight: 600; color: var(--color-text-secondary); white-space: nowrap; }
    .clave-requisitos { list-style: none; margin: 0; padding: 0; font-size: 12px; color: var(--color-brand-accent); }
    .clave-requisitos li { display: flex; align-items: center; gap: 6px; margin-bottom: 2px; }
    .clave-requisitos li.cumple { color: var(--color-text-success); }
    .clave-requisitos i { font-size: 11px; }
  `]
})
export class PasswordStrengthComponent {
  @Input() clave: string | null | undefined = '';
  @Input() politica: PoliticaClave = POLITICA_CLAVE_POR_DEFECTO;
  @Input() mostrarRequisitos = true;

  get fortaleza(): FortalezaClave {
    return fortalezaClave(this.clave, this.politica);
  }

  get requisitos(): RequisitoClave[] {
    return requisitosClave(this.clave, this.politica);
  }
}
