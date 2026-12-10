import { esValorOculto, etiquetaEventoAcceso } from '../../superadmin-panel/superadmin-panel.util';
import { nombreSistema, relativoHoy } from './bitacora.util';

/**
 * Sentences, icons and differences of the shared bitácora rows (odd/tasks/control-bitacora.md S2; artboard
 * design/control-tablas/02-bitacora-por-dia.html VERBO, EVI, TIPI, SEG), for the Panel tabs "Lista de accesos",
 * "Sistemas · Últimos eventos" and "Cambios auditados", and for the Logs de acceso and Auditoría screens.
 */

/** Control mode system id (auth.service ID_SISTEMA_SUPERADMIN), repeated to keep this file free of services. */
const ID_SISTEMA_CONTROL = -1;

// ---------- access events ----------

export interface EventoAcceso {
  fecha: string;
  evento: string;
  resultado: string | null;
  motivo?: string | null;
  correo: string | null;
  idSistema: number | null;
}

/** Sentence verb per event and result; other events use their label. */
const VERBOS_ACCESO: Readonly<Record<string, Readonly<Record<string, string>>>> = {
  LOGIN: { EXITOSO: 'inició sesión', FALLIDO: 'no pudo iniciar sesión' },
  LOGOUT: { EXITOSO: 'cerró sesión' },
  SEGUNDO_FACTOR: { EXITOSO: 'validó su código de doble factor', FALLIDO: 'ingresó un código de doble factor no válido' },
  BLOQUEO_SEGUNDO_FACTOR: { FALLIDO: 'quedó bloqueado por códigos fallidos' },
  CODIGO_RECUPERACION: { EXITOSO: 'entró con un código de recuperación' }
};

/** PrimeIcons per event type; unknown events get a neutral icon, always next to their label. */
const ICONOS_ACCESO: Readonly<Record<string, string>> = {
  LOGIN: 'pi-sign-in',
  LOGOUT: 'pi-sign-out',
  SEGUNDO_FACTOR: 'pi-mobile',
  SEGUNDO_FACTOR_ACTIVADO: 'pi-mobile',
  SEGUNDO_FACTOR_DESACTIVADO: 'pi-mobile',
  SEGUNDO_FACTOR_RESTABLECIDO: 'pi-mobile',
  BLOQUEO_SEGUNDO_FACTOR: 'pi-lock',
  CODIGO_RECUPERACION: 'pi-key',
  CODIGOS_REGENERADOS: 'pi-key'
};

export function etiquetaAcceso(evento: string): string {
  return evento === 'LOGIN' ? 'Inicio de sesión' : evento === 'LOGOUT' ? 'Cierre de sesión' : etiquetaEventoAcceso(evento);
}

export function verboAcceso(fila: EventoAcceso): string {
  return VERBOS_ACCESO[fila.evento]?.[fila.resultado ?? ''] ?? `registró «${etiquetaAcceso(fila.evento)}»`;
}

export function iconoAcceso(evento: string): string {
  return ICONOS_ACCESO[evento] ?? 'pi-info-circle';
}

/** Consecutive failed attempts of one account with the same event and reason form a burst. */
export function claveRafagaAcceso(fila: EventoAcceso): string | null {
  return fila.resultado === 'FALLIDO' && fila.correo ? [fila.correo, fila.evento, fila.resultado, fila.motivo].join('|') : null;
}

/**
 * "en VEO-REGULATOR" from the allSistemas names. The log stores no system for the Control mode, and every other
 * successful login or logout has one, so those rows are "en Control"; other rows without system are "sin sistema".
 */
export function sistemaAcceso(fila: EventoAcceso, nombres: ReadonlyMap<number, string>): string {
  const nombre = nombreSistemaAcceso(fila, nombres);
  return nombre === null ? 'sin sistema' : `en ${nombre}`;
}

/** The system name of {@link sistemaAcceso} alone: "Control", the allSistemas name, or null for a row without system. */
export function nombreSistemaAcceso(fila: EventoAcceso, nombres: ReadonlyMap<number, string>): string | null {
  const id = fila.idSistema;
  const sesion = fila.resultado === 'EXITOSO' && (fila.evento === 'LOGIN' || fila.evento === 'LOGOUT');
  if (id === ID_SISTEMA_CONTROL || ((id === null || id === undefined) && sesion)) return 'Control';
  return id === null || id === undefined ? null : nombreSistema(id, nombres);
}

// ---------- audited changes ----------

export interface CambioAuditable {
  id: number;
  fecha: string;
  tipo: string;
  tipoEtiqueta: string;
  actorSisuId: number;
  actorCorreo: string | null;
  objetivoSisuId: number | null;
  objetivoCorreo: string | null;
  campo: string | null;
  valorAnterior: string | null;
  valorNuevo: string | null;
}

/** `propio`: the actor changed their own account; `{rol}` is "el rol <name>" from the field, or "un rol". */
const FRASES: Readonly<Record<string, { verbo: string; propio?: string }>> = {
  USUARIO_CREADO: { verbo: 'creó la cuenta de' },
  USUARIO_MODIFICADO: { verbo: 'modificó los datos de', propio: 'modificó sus datos' },
  USUARIO_ACTIVADO: { verbo: 'activó la cuenta de' },
  USUARIO_DESACTIVADO: { verbo: 'desactivó la cuenta de' },
  // odd/tasks/politica-clave-parametrizable.md T2 (S5).
  USUARIO_DESBLOQUEADO: { verbo: 'desbloqueó la cuenta de' },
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

/** PrimeIcons per change family; unknown types get a neutral icon, always next to their label. */
const ICONOS_CAMBIO: Readonly<Record<string, string>> = {
  USUARIO_CREADO: 'pi-user-plus',
  USUARIO_MODIFICADO: 'pi-user-edit',
  USUARIO_ACTIVADO: 'pi-check-circle',
  USUARIO_DESACTIVADO: 'pi-ban',
  USUARIO_DESBLOQUEADO: 'pi-lock-open',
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

/** Security changes: passwords, second factor, superadmin profile, password policy and API keys. */
const SEGURIDAD = new Set([
  'CLAVE_RESTABLECIDA', 'CLAVE_CAMBIADA', 'POLITICA_CLAVE', 'SUPERADMIN_OTORGADO', 'SUPERADMIN_RETIRADO', 'SEGUNDO_FACTOR_ACTIVADO',
  'SEGUNDO_FACTOR_RESTABLECIDO', 'CODIGOS_REGENERADOS', 'SEGUNDO_FACTOR_HABILITADO', 'SEGUNDO_FACTOR_DESHABILITADO', 'APIKEY_EMITIR', 'APIKEY_REVOCAR'
]);

/** Assignments store sorted id lists ("1, 10"; empty = "Ninguno"); so do role items. */
const TIPOS_LISTA = new Set(['ASIGNACION_SISTEMAS', 'ASIGNACION_MENUS', 'ASIGNACION_APS']);
const CAMPO_ITEMS_ROL = /: Ítems (agregados|retirados)$/;
const NINGUNO = 'Ninguno';
/** Role fields: "Rol 7 (Analistas)" with an optional ": Nombre" detail. */
const CAMPO_ROL = /^Rol \d+ \((.*)\)(?:: [^()]*)?$/;
const CAMPO_MENUS = /^Menús del sistema (\d+)$/;

export interface ItemLista {
  texto: string;
  estado: 'igual' | 'agregado' | 'quitado';
}

/** One change as shown: sentence, family icon and the difference (hidden value, single value or list). */
export interface CambioBitacora<T extends CambioAuditable = CambioAuditable> {
  fila: T;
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

export function cambioBitacora<T extends CambioAuditable>(fila: T, ahora: string, nombres: ReadonlyMap<number, string>): CambioBitacora<T> {
  const frase = FRASES[fila.tipo];
  const propio = !!frase?.propio && fila.objetivoSisuId === fila.actorSisuId;
  const objetivo = fila.objetivoSisuId === null || fila.objetivoSisuId === undefined || propio
    ? ''
    : fila.objetivoCorreo || `Usuario ${fila.objetivoSisuId}`;
  const rol = CAMPO_ROL.exec(fila.campo ?? '')?.[1];
  const verbo = frase
    ? (propio ? frase.propio! : frase.verbo).replace('{rol}', rol ? `el rol ${rol}` : 'un rol')
    : `registró «${fila.tipoEtiqueta || fila.tipo}»${objetivo ? ' para' : ''}`;
  const esLista = TIPOS_LISTA.has(fila.tipo) || (fila.tipo === 'ROL_EDITADO' && CAMPO_ITEMS_ROL.test(fila.campo ?? ''));
  const sistema = CAMPO_MENUS.exec(fila.campo ?? '')?.[1];
  return {
    fila,
    relativo: relativoHoy(fila.fecha, ahora),
    actor: fila.actorCorreo || `Usuario ${fila.actorSisuId}`,
    verbo,
    objetivo,
    icono: ICONOS_CAMBIO[fila.tipo] ?? 'pi-info-circle',
    seguridad: SEGURIDAD.has(fila.tipo),
    campo: sistema ? `Menús · ${nombreSistema(Number(sistema), nombres)}` : fila.campo ?? '',
    oculto: esValorOculto(fila),
    lista: esLista ? lista(fila, nombres) : null,
    antes: fila.valorAnterior || 'Sin valor',
    despues: fila.valorNuevo || 'Sin valor'
  };
}

/** The new list with each item marked as kept or added, then the removed items. */
function lista(fila: CambioAuditable, nombres: ReadonlyMap<number, string>): ItemLista[] {
  const antes = items(fila.valorAnterior);
  const despues = items(fila.valorNuevo);
  const texto = (id: string) => (fila.tipo === 'ASIGNACION_SISTEMAS' && /^-?\d+$/.test(id) ? nombreSistema(Number(id), nombres) : id);
  return [
    ...despues.map((id): ItemLista => ({ texto: texto(id), estado: antes.includes(id) ? 'igual' : 'agregado' })),
    ...antes.filter((id) => !despues.includes(id)).map((id): ItemLista => ({ texto: texto(id), estado: 'quitado' }))
  ];
}

/** "1, 10" -> ["1", "10"]; null and "Ninguno" are an empty list. */
const items = (valor: string | null): string[] =>
  !valor || valor === NINGUNO ? [] : valor.split(',').map((x) => x.trim()).filter(Boolean);
