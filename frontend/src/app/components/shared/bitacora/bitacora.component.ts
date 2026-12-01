import { ChangeDetectionStrategy, Component, Input } from '@angular/core';
import { NgClass } from '@angular/common';

/**
 * Shared bitácora blocks (odd/tasks/control-bitacora.md T1, S2, S3; artboard
 * design/control-tablas/02-bitacora-por-dia.html), for Logs de acceso and Auditoría. Group rows with
 * bitacora.util (agruparPorDia, agruparRafagas) and render:
 *
 * <app-bitacora-dia [titulo]="dia.titulo" resumen="3 eventos en esta página" destacado="1 fallido">
 *   <li app-bitacora-evento [fecha]="fila.fecha" [relativo]="'hace 3 min'" icono="pi-sign-in"
 *       etiqueta="Inicio de sesión" tono="peligro" [lado]="fila.ip">
 *     <span bitacora-frase><b>correo</b> inició sesión</span>   sentence (required)
 *     <span bitacora-meta>…</span>                              extra meta items, after the type label (0..n)
 *     <div bitacora-detalle>…</div>                             detail under the meta line (burst list, antes → después)
 *   </li>
 * </app-bitacora-dia>
 *
 * The projected content is styled by the consumer's stylesheet (it belongs to the consumer's template); the screen
 * parts around the blocks (log card, bar, filter chips, sentence, loading/empty/error states) are in
 * bitacora-pantalla.css, which the consumer adds to its styleUrls.
 * Narrow screens use a container query on the day group (≤ 640 px): the time column hides and the
 * time moves to the meta line, the side column moves under the sentence.
 */

/** A day: sticky header with its title and counts, and an ordered list of `li[app-bitacora-evento]`. */
@Component({
  selector: 'app-bitacora-dia',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section [attr.aria-label]="titulo">
      <h3 class="dia-encabezado">{{ titulo }} <small>{{ resumen }}@if (destacado) { · <b>{{ destacado }}</b>}</small></h3>
      <ol class="items"><ng-content></ng-content></ol>
    </section>
  `,
  styleUrls: ['./bitacora-dia.component.css']
})
export class BitacoraDiaComponent {
  /** Day title, also the section's accessible name (bitacora.util tituloDia). */
  @Input({ required: true }) titulo = '';
  /** Neutral count, e.g. "3 eventos en esta página". */
  @Input() resumen = '';
  /** Highlighted count after the neutral one, e.g. "1 fallido"; '' hides it. */
  @Input() destacado = '';
}

export type TonoBitacora = 'normal' | 'peligro' | 'seguridad';

/** One event: time column, type icon on the timeline, sentence, meta line, optional detail and side column. */
@Component({
  selector: 'li[app-bitacora-evento]',
  standalone: true,
  imports: [NgClass],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'it',
    '[class.bad]': "tono === 'peligro'",
    '[class.seg]': "tono === 'seguridad'",
    '[class.wide]': 'lado === undefined'
  },
  template: `
    <time class="it-t num" [attr.datetime]="fecha">{{ hora }} @if (relativo) {<small>{{ relativo }}</small>}</time>
    <span class="it-n"><span class="node" [title]="etiqueta"><i class="pi" [ngClass]="icono" aria-hidden="true"></i></span></span>
    <div class="it-b">
      <p class="it-s"><ng-content select="[bitacora-frase]"></ng-content></p>
      <p class="it-m"><span class="t-m num">{{ hora }}</span><span class="tipo">{{ etiqueta }}</span><ng-content select="[bitacora-meta]"></ng-content></p>
      <ng-content select="[bitacora-detalle]"></ng-content>
    </div>
    @if (lado !== undefined) {<div class="it-r num">{{ lado }}</div>}
  `,
  styleUrls: ['./bitacora-evento.component.css']
})
export class BitacoraEventoComponent {
  /** AAAA-MM-DDTHH:mm:ss; the row shows HH:mm:ss (the day is in the group header). */
  @Input({ required: true }) fecha = '';
  /** Relative time under the hour ("hace 3 min", bitacora.util relativoHoy); '' hides it. */
  @Input() relativo = '';
  /** PrimeIcons class of the event type, e.g. "pi-sign-in" (decorative: `etiqueta` names it). */
  @Input({ required: true }) icono = '';
  /** Event type label: icon tooltip and first meta item, so the icon never stands alone. */
  @Input({ required: true }) etiqueta = '';
  /** "peligro" (failures) and "seguridad" (security changes) tint the icon node. */
  @Input() tono: TonoBitacora = 'normal';
  /** Right column text (e.g. the IP); not bound = no side column. */
  @Input() lado?: string;

  get hora(): string {
    return this.fecha.slice(11, 19);
  }
}
