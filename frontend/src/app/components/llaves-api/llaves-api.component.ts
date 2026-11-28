import { ChangeDetectorRef, Component, ElementRef, HostListener, OnDestroy, OnInit, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ButtonModule } from 'primeng/button';
import { InputTextModule } from 'primeng/inputtext';
import { TextareaModule } from 'primeng/textarea';
import { NotificationService } from '../../services/notification.service';
import { LlaveApi, LlaveEmitida, LlavesApiService } from '../../services/llaves-api.service';
import {
  DIAS_AVISO,
  GrupoCliente,
  OpcionVencimiento,
  agruparPorCliente,
  avisoVencimiento,
  bytesUtf8,
  claveCliente,
  diasHasta,
  etiquetaEstado,
  etiquetaUltimoUso,
  etiquetaVencimiento,
  formatoFecha,
  fraseUltimoUso,
  iniciales,
  isoDia,
  porVencer,
  prefijoVisible,
  vencimientoPara,
  vidaRestante
} from './llaves-api.util';

type FiltroClientes = 'todos' | 'activa' | 'pronto' | 'sin';

interface FormularioEmision {
  cliente: string;
  descripcion: string;
  opcion: OpcionVencimiento;
  fecha: string;
  /** Rotation: the key being replaced; the client is locked. */
  reemplaza: LlaveApi | null;
  clienteBloqueado: boolean;
  errorCliente: string;
  errorDescripcion: string;
  errorFecha: string;
  errorServidor: string;
  enviando: boolean;
}

interface Revocacion {
  llave: LlaveApi;
  motivo: string;
  enviando: boolean;
  error: string;
  /** 404/409: the key is no longer revocable; only "Cerrar" is left. */
  terminada: boolean;
}

/** Example of the delivery modal: the key goes in an environment variable, never inside the command. */
export const EJEMPLO_USO =
  'curl -H "X-Api-Key: $APITARIFAS_API_KEY" \\\n  "https://<servidor>/v1/publicaciones-tarifas?localidad=15001&anno=2026&mes=11"';

// Server limits in UTF-8 bytes (VARCHAR2 columns, S9); same messages as the API (ApiKeysMensajes), roles-screen style.
const MAX_CLIENTE = 100;
const MAX_DESCRIPCION = 400;
const MAX_MOTIVO = 400;
const CLIENTE_LARGO = 'El nombre del cliente es demasiado largo: máximo 100 caracteres (las letras con tilde cuentan como 2)';
const DESCRIPCION_LARGA = 'La descripción es demasiado larga: máximo 400 caracteres (las letras con tilde cuentan como 2)';
const MOTIVO_LARGO = 'El motivo es demasiado largo: máximo 400 caracteres (las letras con tilde cuentan como 2)';
/** Revoke answers after which the key is not revocable any more: the list is stale. */
const REVOCAR_SIN_EFECTO = [404, 409];

/**
 * odd/tasks/apikeys.md T4 (S1, S3, S5, S7, S8, S9): superadmin screen "Llaves de API" for the clients of APItarifasOCI,
 * artboard design/apikeys/02-tarjetas-por-cliente.html. One card per client with its current key (lifetime bar, last
 * use), a collapsible history with the revocation reasons, and a rotation shown as "Cambio de llave en curso" until the
 * previous key is revoked. Issuing opens a modal with the expiry options (S3) and then the show-once delivery: the full
 * key lives only in `entrega` while that modal is open and is cleared when it closes; it is never stored or logged.
 * Superadmin only (route guard + server 403).
 */
@Component({
  selector: 'app-llaves-api',
  standalone: true,
  imports: [CommonModule, FormsModule, ButtonModule, InputTextModule, TextareaModule],
  templateUrl: './llaves-api.component.html',
  styleUrls: ['../shared/superadmin-pantalla.css', './llaves-api.component.css']
})
export class LlavesApiComponent implements OnInit, OnDestroy {
  private readonly api = inject(LlavesApiService);
  private readonly notificaciones = inject(NotificationService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly diasAviso = DIAS_AVISO;
  readonly ejemplo = EJEMPLO_USO;
  readonly maxCliente = MAX_CLIENTE;
  readonly maxDescripcion = MAX_DESCRIPCION;
  readonly maxMotivo = MAX_MOTIVO;
  readonly filtros: ReadonlyArray<{ valor: FiltroClientes; texto: string }> = [
    { valor: 'todos', texto: 'Todos los clientes' },
    { valor: 'activa', texto: 'Con llave activa' },
    { valor: 'pronto', texto: 'Por vencer' },
    { valor: 'sin', texto: 'Sin llave activa' }
  ];

  llaves: LlaveApi[] = [];
  grupos: GrupoCliente[] = [];
  hoy = new Date();
  cargando = false;
  cargada = false;
  errorCarga = false;
  accesoDenegado = false;
  mensajeAcceso = '';

  busqueda = '';
  filtro: FiltroClientes = 'todos';
  /** Client of the last issued key: its card gets a highlight. */
  clienteNuevo: string | null = null;

  formulario: FormularioEmision | null = null;
  /** Show-once delivery: the only place the full key exists; null when the modal is closed. */
  entrega: LlaveEmitida | null = null;
  llaveCopiada = false;
  avisoCierre = false;
  private reemplazada: LlaveApi | null = null;
  revocacion: Revocacion | null = null;

  ngOnInit(): void {
    this.cargar();
  }

  ngOnDestroy(): void {
    this.olvidarLlave();
  }

  // ------------------------------------------------------------------ list

  cargar(): void {
    this.cargando = true;
    this.errorCarga = false;
    this.api.listar().subscribe({
      next: (llaves) => {
        this.cargando = false;
        this.cargada = true;
        this.llaves = llaves ?? [];
        this.hoy = new Date();
        this.grupos = agruparPorCliente(this.llaves, this.hoy);
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.cargando = false;
        if (err?.status === 403) {
          this.accesoDenegado = true;
          this.mensajeAcceso = this.mensajeServidor(err) || 'No tiene permiso para administrar las llaves de API.';
        } else {
          this.errorCarga = true;
        }
        this.cdr.markForCheck();
      }
    });
  }

  get gruposVisibles(): GrupoCliente[] {
    return this.grupos.filter((g) => this.cumpleBusqueda(g) && this.cumpleFiltro(g, this.filtro));
  }

  cantidadPorFiltro(filtro: FiltroClientes): number {
    return this.grupos.filter((g) => this.cumpleFiltro(g, filtro)).length;
  }

  get llavesActivas(): number {
    return this.llaves.filter((k) => k.estado === 'ACTIVA').length;
  }

  get clientesEnCambio(): number {
    return this.grupos.filter((g) => g.cambio).length;
  }

  get clientesPorVencer(): number {
    return this.grupos.filter((g) => g.activas.some((k) => porVencer(k, this.hoy))).length;
  }

  elegirFiltro(filtro: FiltroClientes): void {
    this.filtro = filtro;
  }

  limpiarFiltros(): void {
    this.busqueda = '';
    this.filtro = 'todos';
    this.enfocar('#buscar-cliente');
  }

  // ------------------------------------------------------------------ view helpers

  etiquetaEstado = etiquetaEstado;
  etiquetaVencimiento = etiquetaVencimiento;
  formatoFecha = formatoFecha;
  prefijo = prefijoVisible;
  iniciales = iniciales;

  ultimoUso(llave: LlaveApi): string {
    return etiquetaUltimoUso(llave.ultimoUso, this.hoy);
  }

  fraseUso(llave: LlaveApi): string {
    return fraseUltimoUso(llave.ultimoUso, this.hoy);
  }

  vida(llave: LlaveApi): number | null {
    return vidaRestante(llave, this.hoy);
  }

  porVencer(llave: LlaveApi): boolean {
    return porVencer(llave, this.hoy);
  }

  /** Tag of the card header (artboard 02 "cabTag"). */
  cabecera(grupo: GrupoCliente): { texto: string; clase: string; icono: string | null } {
    if (grupo.cambio) return { texto: 'Cambio de llave en curso', clase: 'tag st-pend', icono: 'pi-sync' };
    const proxima = grupo.activas.find((k) => porVencer(k, this.hoy));
    if (proxima) return { texto: avisoVencimiento(proxima, this.hoy), clase: 'warn', icono: 'pi-clock' };
    if (grupo.activas.length) return { texto: 'Llave activa', clase: 'tag st-activa', icono: null };
    if (grupo.vigente) return { texto: 'Llave vencida', clase: 'tag st-vencida', icono: 'pi-exclamation-triangle' };
    return { texto: 'Sin llave activa', clase: 'tag st-revocada', icono: 'pi-ban' };
  }

  /** "dd/mm/aaaa → dd/mm/aaaa" of a history row. */
  periodo(llave: LlaveApi): string {
    const fin = llave.estado === 'REVOCADA' ? formatoFecha(llave.fechaRevocacion) : etiquetaVencimiento(llave);
    return `${formatoFecha(llave.fechaCreacion)} → ${fin}`;
  }

  // ------------------------------------------------------------------ issue

  abrirEmitir(cliente?: string): void {
    const previa = cliente ? this.grupos.find((g) => claveCliente(g.nombre) === claveCliente(cliente)) : undefined;
    this.abrirFormulario({
      cliente: cliente ?? '',
      descripcion: previa?.descripcion ?? '',
      reemplaza: null,
      clienteBloqueado: !!cliente
    });
  }

  abrirReemplazo(llave: LlaveApi): void {
    this.abrirFormulario({
      cliente: llave.cliente.trim(),
      descripcion: llave.descripcion ?? '',
      reemplaza: llave,
      clienteBloqueado: true
    });
  }

  cerrarFormulario(): void {
    if (this.formulario?.enviando) return;
    this.formulario = null;
  }

  get opcionesVencimiento(): ReadonlyArray<{ valor: OpcionVencimiento; titulo: string; detalle: string }> {
    const fecha = (op: OpcionVencimiento) => formatoFecha(vencimientoPara(op, '', this.hoy));
    return [
      { valor: 'nunca', titulo: 'Sin vencimiento', detalle: 'Funciona hasta que la revoques.' },
      { valor: '90', titulo: '90 días', detalle: `Vence el ${fecha('90')}.` },
      { valor: '365', titulo: '1 año', detalle: `Vence el ${fecha('365')}. Recomendado.` }
    ];
  }

  get fechaMinima(): string {
    const manana = new Date(this.hoy.getFullYear(), this.hoy.getMonth(), this.hoy.getDate() + 1);
    return isoDia(manana);
  }

  /** Active keys of the typed client (new key, not a rotation): the form suggests "Reemplazar" instead. */
  get activasDelCliente(): LlaveApi[] {
    const f = this.formulario;
    if (!f || f.clienteBloqueado || !f.cliente.trim()) return [];
    const clave = claveCliente(f.cliente);
    return this.llaves.filter((k) => k.estado === 'ACTIVA' && claveCliente(k.cliente) === clave);
  }

  elegirOpcion(opcion: OpcionVencimiento): void {
    if (!this.formulario) return;
    this.formulario.opcion = opcion;
    this.formulario.errorFecha = '';
    if (opcion === 'fecha') this.enfocar('#f-fecha');
  }

  emitir(): void {
    const f = this.formulario;
    if (!f || f.enviando) return;

    this.hoy = new Date();
    const cliente = f.cliente.trim();
    const descripcion = f.descripcion.trim();
    f.errorCliente = !cliente ? 'Escribí el nombre del cliente.' : bytesUtf8(cliente) > MAX_CLIENTE ? CLIENTE_LARGO : '';
    f.errorDescripcion = bytesUtf8(descripcion) > MAX_DESCRIPCION ? DESCRIPCION_LARGA : '';
    f.errorFecha = '';
    if (f.opcion === 'fecha') {
      f.errorFecha = !f.fecha ? 'Elegí la fecha de vencimiento.' : diasHasta(f.fecha, this.hoy) < 1 ? 'La fecha tiene que ser posterior a hoy.' : '';
    }
    f.errorServidor = '';
    if (f.errorCliente || f.errorDescripcion || f.errorFecha) {
      this.enfocar(f.errorCliente ? '#f-cliente' : f.errorDescripcion ? '#f-desc' : '#f-fecha');
      return;
    }

    f.enviando = true;
    this.api.emitir({ cliente, descripcion: descripcion || null, vence: vencimientoPara(f.opcion, f.fecha, this.hoy) }).subscribe({
      next: (emitida) => {
        this.reemplazada = f.reemplaza;
        this.formulario = null;
        this.entrega = emitida;
        this.llaveCopiada = false;
        this.avisoCierre = false;
        this.clienteNuevo = claveCliente(emitida.cliente || cliente);
        this.busqueda = '';
        this.filtro = 'todos';
        this.cargar();
        this.enfocar('.accion-copiar button');
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        f.enviando = false;
        if (err?.status === 403) {
          this.formulario = null;
          this.accesoDenegado = true;
          this.mensajeAcceso = this.mensajeServidor(err) || 'No tiene permiso para administrar las llaves de API.';
        } else {
          f.errorServidor = this.mensajeServidor(err) || 'No se pudo emitir la llave. Intentá de nuevo.';
        }
        this.cdr.markForCheck();
      }
    });
  }

  // ------------------------------------------------------------------ show-once delivery

  async copiarLlave(): Promise<void> {
    const llave = this.entrega?.llave;
    if (!llave) return;
    try {
      await this.copiarAlPortapapeles(llave);
      if (!this.entrega) return;
      this.llaveCopiada = true;
      this.avisoCierre = false;
      this.notificaciones.success('Llave copiada al portapapeles.', 'Copiada');
    } catch {
      this.notificaciones.error('No se pudo copiar. Seleccioná la llave y copiala a mano.');
    }
    this.cdr.markForCheck();
  }

  async copiarEjemplo(): Promise<void> {
    try {
      await this.copiarAlPortapapeles(EJEMPLO_USO);
      this.notificaciones.success('Ejemplo copiado. La llave va en la variable APITARIFAS_API_KEY.', 'Copiado');
    } catch {
      this.notificaciones.error('No se pudo copiar el ejemplo.');
    }
  }

  /** "Ya la copié", the close button and Escape: without a copy, warn first. */
  solicitarCierreEntrega(): void {
    if (!this.entrega) return;
    if (!this.llaveCopiada) {
      this.avisoCierre = true;
      this.enfocar('.accion-volver');
      return;
    }
    this.finalizarEntrega();
  }

  volverALlave(): void {
    this.avisoCierre = false;
    this.enfocar('.accion-copiar button');
  }

  cerrarSinCopiar(): void {
    this.finalizarEntrega();
  }

  private finalizarEntrega(): void {
    const emitida = this.entrega;
    const anterior = this.reemplazada;
    this.olvidarLlave();
    if (!emitida) return;
    const sigueActiva = anterior && this.llaves.some((k) => k.id === anterior.id && k.estado === 'ACTIVA');
    if (sigueActiva) {
      this.notificaciones.info(`Llave nueva entregada. Revocá ${prefijoVisible(anterior)} cuando el cliente confirme el cambio.`, 'Cambio de llave');
    } else {
      this.notificaciones.success(`Llave ${prefijoVisible(emitida)} emitida para ${emitida.cliente}.`);
    }
  }

  /** Drops the only reference to the full key. */
  private olvidarLlave(): void {
    if (this.entrega) {
      this.entrega.llave = '';
    }
    this.entrega = null;
    this.reemplazada = null;
    this.llaveCopiada = false;
    this.avisoCierre = false;
  }

  // ------------------------------------------------------------------ revoke

  abrirRevocar(llave: LlaveApi, motivo = ''): void {
    this.revocacion = { llave, motivo, enviando: false, error: '', terminada: false };
    this.enfocar('.accion-cancelar-revocar button');
  }

  /** Step 3 of a rotation: the reason names the new key. */
  revocarAnterior(grupo: GrupoCliente, anterior: LlaveApi): void {
    this.abrirRevocar(anterior, grupo.cambio ? `Reemplazada por ${prefijoVisible(grupo.cambio.nueva)}` : '');
  }

  cerrarRevocar(): void {
    if (this.revocacion?.enviando) return;
    this.revocacion = null;
  }

  confirmarRevocar(): void {
    const r = this.revocacion;
    if (!r || r.enviando || r.terminada) return;
    const motivo = r.motivo.trim();
    if (bytesUtf8(motivo) > MAX_MOTIVO) {
      r.error = MOTIVO_LARGO;
      this.enfocar('#dlg-motivo');
      return;
    }
    r.enviando = true;
    r.error = '';
    this.api.revocar(r.llave.id, motivo || null).subscribe({
      next: () => {
        this.revocacion = null;
        this.notificaciones.success(`Llave ${prefijoVisible(r.llave)} revocada. Deja de funcionar en hasta 1 minuto.`);
        this.cargar();
      },
      error: (err: any) => {
        r.enviando = false;
        if (REVOCAR_SIN_EFECTO.includes(err?.status)) {
          // L13 A4: revoked or removed meanwhile: say so and refresh the cards so they stop showing it as active.
          r.terminada = true;
          r.error = this.mensajeServidor(err) || 'La llave ya no se puede revocar.';
          this.cargar();
          this.enfocar('.accion-cancelar-revocar button');
        } else {
          r.error = this.mensajeServidor(err) || 'No se pudo revocar la llave. Sigue funcionando.';
        }
        this.cdr.markForCheck();
      }
    });
  }

  // ------------------------------------------------------------------ keyboard

  @HostListener('document:keydown.escape')
  alPresionarEscape(): void {
    if (this.entrega) this.solicitarCierreEntrega();
    else if (this.revocacion) this.cerrarRevocar();
    else if (this.formulario) this.cerrarFormulario();
    this.cdr.markForCheck();
  }

  // ------------------------------------------------------------------ private

  private abrirFormulario(datos: Pick<FormularioEmision, 'cliente' | 'descripcion' | 'reemplaza' | 'clienteBloqueado'>): void {
    this.hoy = new Date();
    this.formulario = {
      ...datos,
      opcion: '365',
      fecha: '',
      errorCliente: '',
      errorDescripcion: '',
      errorFecha: '',
      errorServidor: '',
      enviando: false
    };
    this.enfocar(datos.clienteBloqueado ? '#f-desc' : '#f-cliente');
  }

  private cumpleBusqueda(grupo: GrupoCliente): boolean {
    const termino = this.busqueda.trim().toLocaleLowerCase('es');
    return !termino || grupo.nombre.toLocaleLowerCase('es').includes(termino);
  }

  private cumpleFiltro(grupo: GrupoCliente, filtro: FiltroClientes): boolean {
    switch (filtro) {
      case 'activa':
        return grupo.activas.length > 0;
      case 'pronto':
        return grupo.activas.some((k) => porVencer(k, this.hoy));
      case 'sin':
        return grupo.activas.length === 0;
      default:
        return true;
    }
  }

  /** Clipboard API in a secure context; otherwise a temporary textarea + execCommand('copy'), removed right after. */
  private async copiarAlPortapapeles(texto: string): Promise<void> {
    if (navigator.clipboard && window.isSecureContext) {
      try {
        await navigator.clipboard.writeText(texto);
        return;
      } catch {
        // Falls back below (e.g. permission denied).
      }
    }
    const area = document.createElement('textarea');
    area.className = 'copia-temporal';
    area.value = texto;
    area.setAttribute('readonly', '');
    area.style.position = 'fixed';
    area.style.opacity = '0';
    document.body.appendChild(area);
    try {
      area.select();
      if (!document.execCommand('copy')) {
        throw new Error('No se pudo copiar.');
      }
    } finally {
      area.value = '';
      area.remove();
    }
  }

  private enfocar(selector: string): void {
    setTimeout(() => (this.host.nativeElement.querySelector(selector) as HTMLElement | null)?.focus());
  }

  private mensajeServidor(err: any): string {
    return (typeof err?.error?.message === 'string' && err.error.message) || '';
  }
}
