import { ChangeDetectorRef, Component, OnDestroy, OnInit } from '@angular/core';
import { Subscription } from 'rxjs';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { PaginatorModule } from 'primeng/paginator';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { AuditoriaFila, AuditoriaFiltro, AuditoriaResumen, AuditoriaService } from '../../services/auditoria.service';
import { AuthService } from '../../services/auth.service';
import { descargarArchivo, mensajeDeErrorBlob } from '../../services/descarga-archivo';
import { esValorOculto, fmt } from '../superadmin-panel/superadmin-panel.util';
import { BitacoraDiaComponent, BitacoraEventoComponent } from '../shared/bitacora/bitacora.component';
import { agruparPorDia, ahoraLocal, nombreSistema, relativoHoy } from '../shared/bitacora/bitacora.util';

const SIN_FILTROS: AuditoriaFiltro = { desde: '', hasta: '', usuario: '', tipo: '' };

/**
 * Sentence per change type, from the AuditoriaTipos labels (backend AuditoriaContracts.cs). `propio` is used when the
 * actor changed their own account; `{rol}` is "el rol <name>" from the field ("Rol 7 (Analistas): Nombre"), or "un rol".
 */
const FRASES: Readonly<Record<string, { verbo: string; propio?: string }>> = {
  USUARIO_CREADO: { verbo: 'creó la cuenta de' },
  USUARIO_MODIFICADO: { verbo: 'modificó los datos de', propio: 'modificó sus datos' },
  USUARIO_ACTIVADO: { verbo: 'activó la cuenta de' },
  USUARIO_DESACTIVADO: { verbo: 'desactivó la cuenta de' },
  CLAVE_RESTABLECIDA: { verbo: 'restableció la contraseña de' },
  CLAVE_CAMBIADA: { verbo: 'cambió la contraseña de', propio: 'cambió su contraseña' },
  ASIGNACION_SISTEMAS: { verbo: 'cambió los sistemas de' },
  ASIGNACION_MENUS: { verbo: 'cambió los menús de' },
  ASIGNACION_APS: { verbo: 'cambió las APS de' },
  POLITICA_CLAVE: { verbo: 'cambió la política de contraseñas' },
  SUPERADMIN_OTORGADO: { verbo: 'otorgó el perfil superadministrador a' },
  SUPERADMIN_RETIRADO: { verbo: 'retiró el perfil superadministrador a', propio: 'retiró su propio perfil superadministrador' },
  ROL_CREADO: { verbo: 'creó {rol}' },
  ROL_EDITADO: { verbo: 'editó {rol}' },
  ROL_DESACTIVADO: { verbo: 'desactivó {rol}' },
  ROL_REACTIVADO: { verbo: 'reactivó {rol}' },
  ROL_ELIMINADO: { verbo: 'eliminó {rol}' },
  ROL_ASIGNADO: { verbo: 'asignó {rol} a' },
  ROL_RETIRADO: { verbo: 'retiró {rol} a' },
  SEGUNDO_FACTOR_ACTIVADO: { verbo: 'activó el doble factor de', propio: 'activó su doble factor' },
  SEGUNDO_FACTOR_RESTABLECIDO: { verbo: 'restableció el doble factor de', propio: 'restableció su doble factor' },
  CODIGOS_REGENERADOS: { verbo: 'regeneró los códigos de recuperación de', propio: 'regeneró sus códigos de recuperación' },
  SEGUNDO_FACTOR_HABILITADO: { verbo: 'exigió el doble factor a' },
  SEGUNDO_FACTOR_DESHABILITADO: { verbo: 'dejó de exigir el doble factor a' },
  APIKEY_EMITIR: { verbo: 'emitió una llave de API' },
  APIKEY_REVOCAR: { verbo: 'revocó una llave de API' }
};

/** PrimeIcons per change family (artboard TIPI); unknown types get a neutral icon, always next to their label. */
const ICONOS: Readonly<Record<string, string>> = {
  USUARIO_CREADO: 'pi-user-plus',
  USUARIO_MODIFICADO: 'pi-user-edit',
  USUARIO_ACTIVADO: 'pi-check-circle',
  USUARIO_DESACTIVADO: 'pi-ban',
  CLAVE_RESTABLECIDA: 'pi-key',
  CLAVE_CAMBIADA: 'pi-key',
  ASIGNACION_SISTEMAS: 'pi-list',
  ASIGNACION_MENUS: 'pi-list',
  ASIGNACION_APS: 'pi-list',
  POLITICA_CLAVE: 'pi-sliders-h',
  SUPERADMIN_OTORGADO: 'pi-shield',
  SUPERADMIN_RETIRADO: 'pi-shield',
  ROL_CREADO: 'pi-id-card',
  ROL_EDITADO: 'pi-id-card',
  ROL_DESACTIVADO: 'pi-id-card',
  ROL_REACTIVADO: 'pi-id-card',
  ROL_ELIMINADO: 'pi-id-card',
  ROL_ASIGNADO: 'pi-users',
  ROL_RETIRADO: 'pi-users',
  SEGUNDO_FACTOR_ACTIVADO: 'pi-mobile',
  SEGUNDO_FACTOR_RESTABLECIDO: 'pi-mobile',
  CODIGOS_REGENERADOS: 'pi-mobile',
  SEGUNDO_FACTOR_HABILITADO: 'pi-mobile',
  SEGUNDO_FACTOR_DESHABILITADO: 'pi-mobile',
  APIKEY_EMITIR: 'pi-link',
  APIKEY_REVOCAR: 'pi-link'
};

/** Security changes (artboard SEG): passwords, second factor, superadmin profile, password policy and API keys. */
const SEGURIDAD = new Set([
  'CLAVE_RESTABLECIDA', 'CLAVE_CAMBIADA', 'POLITICA_CLAVE', 'SUPERADMIN_OTORGADO', 'SUPERADMIN_RETIRADO', 'SEGUNDO_FACTOR_ACTIVADO',
  'SEGUNDO_FACTOR_RESTABLECIDO', 'CODIGOS_REGENERADOS', 'SEGUNDO_FACTOR_HABILITADO', 'SEGUNDO_FACTOR_DESHABILITADO', 'APIKEY_EMITIR', 'APIKEY_REVOCAR'
]);

/** Assignments store sorted id lists ("1, 10"; empty = "Ninguno", backend AuditoriaEscritura.Lista); so do role items. */
const TIPOS_LISTA = new Set(['ASIGNACION_SISTEMAS', 'ASIGNACION_MENUS', 'ASIGNACION_APS']);
const CAMPO_ITEMS_ROL = /: Ítems (agregados|retirados)$/;
const NINGUNO = 'Ninguno';
/** Role fields: "Rol 7 (Analistas)" with an optional ": Nombre" detail (backend RolesRepository.CampoRol). */
const CAMPO_ROL = /^Rol \d+ \((.*)\)(?:: [^()]*)?$/;
const CAMPO_MENUS = /^Menús del sistema (\d+)$/;

interface ItemLista {
  texto: string;
  estado: 'igual' | 'agregado' | 'quitado';
}

/** One change as shown: sentence, family icon and the difference (hidden value, single value or list). */
interface CambioAuditoria {
  fila: AuditoriaFila;
  relativo: string;
  actor: string;
  verbo: string;
  /** Affected account; '' when the change has none or the sentence already says "su". */
  objetivo: string;
  icono: string;
  seguridad: boolean;
  campo: string;
  /** Password rows never show a value. */
  oculto: boolean;
  /** Item by item for id lists; null for a single value. */
  lista: ItemLista[] | null;
  antes: string;
  despues: string;
}

interface DiaAuditoria {
  titulo: string;
  resumen: string;
  destacado: string;
  cambios: CambioAuditoria[];
}

/**
 * F5 Auditoría (docs/requerimientos-seguridad-accesos.md §7 RF-F5-8, RF-F5-10, RF-F5-11, §8 RF-F6-8;
 * odd/tasks/seguridad.md S4). Superadmin only (route guard + server 403). Read-only: the audit is
 * insert-only, so there is no edit or delete action. Same structure as the access logs screen: server
 * paging and server export, so both cover every matching row and not only the page on screen. The page is
 * shown as a day-grouped log of sentences with the difference visible (odd/tasks/control-bitacora.md T2, S2, S3).
 */
@Component({
  selector: 'app-auditoria',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules, PaginatorModule, BitacoraDiaComponent, BitacoraEventoComponent],
  templateUrl: './auditoria.component.html',
  styleUrls: ['../shared/superadmin-pantalla.css', '../shared/bitacora/bitacora-pantalla.css', './auditoria.component.css']
})
export class AuditoriaComponent implements OnInit, OnDestroy {
  readonly tamanoPagina = 10;
  tipos: { label: string; value: string }[] = [{ label: 'Todos', value: '' }];

  /** Filters being edited on screen. */
  filtro: AuditoriaFiltro = { ...SIN_FILTROS };
  /** Filters of the last search: paging and export use these, not unsearched edits. */
  private aplicado: AuditoriaFiltro = { ...SIN_FILTROS };

  filas: AuditoriaFila[] = [];
  total = 0;
  primero = 0;
  cargando = false;
  exportando = false;
  accesoDenegado = false;
  error = '';
  aviso = '';
  /** Message of the failed list load, shown inside the log with "Reintentar"; '' when the list loaded. */
  errorCarga = '';
  /** The current page grouped by day. */
  dias: DiaAuditoria[] = [];
  /** System names by id (allSistemas, loaded once per screen); empty until it answers or if it fails. */
  private sistemas: ReadonlyMap<number, string> = new Map();

  /** KPI cards: summary of every row the last searched filters match (not just the page). */
  resumen: AuditoriaResumen | null = null;
  cargandoResumen = false;
  errorResumen = '';

  private consulta?: Subscription;
  private consultaResumen?: Subscription;

  constructor(
    private auditoriaService: AuditoriaService,
    private authService: AuthService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.auditoriaService.tipos().subscribe({
      next: (tipos) => {
        this.tipos = [{ label: 'Todos', value: '' }, ...tipos.map((t) => ({ label: t.etiqueta, value: t.codigo }))];
        this.cdr.markForCheck();
      },
      // Without the list the screen still works: the type filter only offers "Todos".
      error: () => undefined
    });
    this.authService.getAllSistemas().subscribe({
      next: (sistemas) => {
        this.sistemas = new Map(sistemas.map((s) => [s.SIST_ID, s.SIST_NOMBRE]));
        this.agrupar();
        this.cdr.markForCheck();
      },
      // Without the names the log still works: systems read "Sistema N".
      error: () => undefined
    });
    this.buscar();
  }

  ngOnDestroy(): void {
    this.consulta?.unsubscribe();
    this.consultaResumen?.unsubscribe();
  }

  buscar(): void {
    this.error = '';
    this.aviso = '';
    if (this.filtro.desde && this.filtro.hasta && this.filtro.desde > this.filtro.hasta) {
      this.error = 'La fecha desde no puede ser posterior a la fecha hasta';
      return;
    }

    this.aplicado = { ...this.filtro };
    this.primero = 0;
    this.cargar(1);
    this.cargarResumen();
  }

  limpiar(): void {
    this.filtro = { ...SIN_FILTROS };
    this.buscar();
  }

  /** Paginator page change (onPageChange). */
  cambiarPagina(event: { first?: number | null; rows?: number | null }): void {
    this.error = '';
    const filas = event.rows || this.tamanoPagina;
    this.primero = event.first ?? 0;
    this.cargar(Math.floor(this.primero / filas) + 1);
  }

  /** Reloads the failed page with the last searched filters. */
  reintentar(): void {
    this.error = '';
    this.cargar(Math.floor(this.primero / this.tamanoPagina) + 1);
  }

  exportar(): void {
    if (this.exportando) {
      return;
    }

    this.exportando = true;
    this.error = '';
    this.aviso = '';
    this.auditoriaService.exportar(this.aplicado).subscribe({
      next: ({ archivo, truncado }) => {
        this.exportando = false;
        descargarArchivo(archivo, 'auditoria.csv');
        if (truncado) {
          this.aviso = 'La exportación se limitó al máximo de registros permitido. Acote el filtro para exportar el resto.';
        }
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        void mensajeDeErrorBlob(err).then((mensaje) => {
          this.exportando = false;
          this.mostrarError({ status: err?.status, error: { message: mensaje } }, 'No se pudo exportar la auditoría');
        });
      }
    });
  }

  fmt(n: number | null | undefined): string {
    return fmt(n ?? 0);
  }

  /** Most frequent change type(s): every type tied at the top count, with its share of the total. */
  get masFrecuentes(): { cantidad: number; etiquetas: string; porcentaje: number } | null {
    const tipos = this.resumen?.tipos ?? [];
    if (!this.resumen?.total || !tipos.length) {
      return null;
    }

    const cantidad = tipos[0].cantidad;
    return {
      cantidad,
      etiquetas: tipos.filter((t) => t.cantidad === cantidad).map((t) => t.etiqueta).join(', '),
      porcentaje: Math.round((cantidad * 100) / this.resumen.total)
    };
  }

  /** Applied filters as chips ("Desde 01/11/2026", "Realizado por: ana", "Tipo: Rol creado"). */
  get chips(): { clave: keyof AuditoriaFiltro; nombre: string; texto: string }[] {
    const a = this.aplicado;
    const chips: { clave: keyof AuditoriaFiltro; nombre: string; texto: string }[] = [];
    if (a.desde) chips.push({ clave: 'desde', nombre: 'Desde', texto: `Desde ${fechaCorta(a.desde)}` });
    if (a.hasta) chips.push({ clave: 'hasta', nombre: 'Hasta', texto: `Hasta ${fechaCorta(a.hasta)}` });
    if (a.usuario.trim()) chips.push({ clave: 'usuario', nombre: 'Realizado por', texto: `Realizado por: ${a.usuario.trim()}` });
    if (a.tipo) {
      const etiqueta = this.tipos.find((t) => t.value === a.tipo)?.label ?? a.tipo;
      chips.push({ clave: 'tipo', nombre: 'Tipo', texto: `Tipo: ${etiqueta}` });
    }
    return chips;
  }

  /** Removes one applied filter and searches again with the rest (unsearched edits are dropped). */
  quitarFiltro(clave: keyof AuditoriaFiltro): void {
    this.filtro = { ...this.aplicado, [clave]: '' };
    this.buscar();
  }

  /** "1–10 de 642 · más recientes primero" / "0 resultados". */
  get conteo(): string {
    return this.total
      ? `${this.primero + 1}–${Math.min(this.total, this.primero + this.tamanoPagina)} de ${fmt(this.total)} · más recientes primero`
      : '0 resultados';
  }

  private cargar(pagina: number): void {
    this.consulta?.unsubscribe();
    this.cargando = true;
    this.errorCarga = '';
    this.consulta = this.auditoriaService.consultar(this.aplicado, pagina, this.tamanoPagina).subscribe({
      next: (resultado) => {
        this.cargando = false;
        this.filas = resultado.filas ?? [];
        this.total = resultado.total ?? 0;
        this.agrupar();
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.cargando = false;
        this.filas = [];
        this.total = 0;
        this.primero = 0;
        this.agrupar();
        this.mostrarError(err, 'No se pudo cargar la auditoría');
        this.errorCarga = this.error;
      }
    });
  }

  private cargarResumen(): void {
    this.consultaResumen?.unsubscribe();
    this.cargandoResumen = true;
    this.errorResumen = '';
    this.consultaResumen = this.auditoriaService.resumen(this.aplicado).subscribe({
      next: (resumen) => {
        this.cargandoResumen = false;
        this.resumen = resumen;
        this.cdr.markForCheck();
      },
      // The list keeps working; a 403 is already shown by the list query.
      error: () => {
        this.cargandoResumen = false;
        this.resumen = null;
        this.errorResumen = 'No se pudieron calcular los indicadores del filtro';
        this.cdr.markForCheck();
      }
    });
  }

  private agrupar(): void {
    const ahora = ahoraLocal();
    this.dias = agruparPorDia(this.filas, ahora.slice(0, 10)).map((dia) => {
      const cambios = dia.filas.map((fila) => this.cambio(fila, ahora));
      const seguridad = cambios.filter((c) => c.seguridad).length;
      return {
        titulo: dia.titulo,
        resumen: `${cambios.length} ${cambios.length === 1 ? 'cambio' : 'cambios'} en esta página`,
        destacado: seguridad ? `${seguridad} de seguridad` : '',
        cambios
      };
    });
  }

  private cambio(fila: AuditoriaFila, ahora: string): CambioAuditoria {
    const frase = FRASES[fila.tipo];
    const propio = !!frase?.propio && fila.objetivoSisuId === fila.actorSisuId;
    const objetivo = fila.objetivoSisuId === null || fila.objetivoSisuId === undefined || propio
      ? ''
      : fila.objetivoCorreo || `Usuario ${fila.objetivoSisuId}`;
    const rol = CAMPO_ROL.exec(fila.campo ?? '')?.[1];
    let verbo: string;
    if (frase) {
      verbo = (propio ? frase.propio! : frase.verbo).replace('{rol}', rol ? `el rol ${rol}` : 'un rol');
    } else {
      verbo = `registró «${fila.tipoEtiqueta || fila.tipo}»${objetivo ? ' para' : ''}`;
    }

    const esLista = TIPOS_LISTA.has(fila.tipo) || (fila.tipo === 'ROL_EDITADO' && CAMPO_ITEMS_ROL.test(fila.campo ?? ''));
    return {
      fila,
      relativo: relativoHoy(fila.fecha, ahora),
      actor: fila.actorCorreo || `Usuario ${fila.actorSisuId}`,
      verbo,
      objetivo,
      icono: ICONOS[fila.tipo] ?? 'pi-info-circle',
      seguridad: SEGURIDAD.has(fila.tipo),
      campo: this.campo(fila.campo ?? ''),
      oculto: esValorOculto(fila),
      lista: esLista ? this.lista(fila) : null,
      antes: fila.valorAnterior || 'Sin valor',
      despues: fila.valorNuevo || 'Sin valor'
    };
  }

  /** "Menús del sistema 1" -> "Menús · VEO-REGULATOR"; any other field as stored. */
  private campo(campo: string): string {
    const sistema = CAMPO_MENUS.exec(campo)?.[1];
    return sistema ? `Menús · ${nombreSistema(Number(sistema), this.sistemas)}` : campo;
  }

  /** The new list with each item marked as kept or added, then the removed items (artboard chg). */
  private lista(fila: AuditoriaFila): ItemLista[] {
    const antes = items(fila.valorAnterior);
    const despues = items(fila.valorNuevo);
    const texto = (id: string) =>
      fila.tipo === 'ASIGNACION_SISTEMAS' && /^-?\d+$/.test(id) ? nombreSistema(Number(id), this.sistemas) : id;
    return [
      ...despues.map((id): ItemLista => ({ texto: texto(id), estado: antes.includes(id) ? 'igual' : 'agregado' })),
      ...antes.filter((id) => !despues.includes(id)).map((id): ItemLista => ({ texto: texto(id), estado: 'quitado' }))
    ];
  }

  private mostrarError(err: any, porDefecto: string): void {
    this.accesoDenegado = err?.status === 403;
    this.error = (typeof err?.error?.message === 'string' && err.error.message) || porDefecto;
    this.cdr.markForCheck();
  }
}

/** "1, 10" -> ["1", "10"]; null and "Ninguno" are an empty list. */
const items = (valor: string | null): string[] =>
  !valor || valor === NINGUNO ? [] : valor.split(',').map((x) => x.trim()).filter(Boolean);

/** AAAA-MM-DD -> DD/MM/AAAA. */
const fechaCorta = (iso: string): string => iso.split('-').reverse().join('/');
