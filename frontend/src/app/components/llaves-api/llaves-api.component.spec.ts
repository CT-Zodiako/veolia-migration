import { TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { of, throwError } from 'rxjs';
import { NotificationService } from '../../services/notification.service';
import { EmitirLlave, LlaveApi, LlaveEmitida, LlavesApiService } from '../../services/llaves-api.service';
import { LlavesApiComponent } from './llaves-api.component';

// odd/tasks/apikeys.md T4 (S1, S3, S5, S7, S8, S9): superadmin screen "Llaves de API", artboard
// design/apikeys/02-tarjetas-por-cliente.html: cards per client, issue with expiry, show-once delivery, revoke with an
// optional reason, rotation in progress. The key exists only in component memory while the delivery modal is open.

const HOY = new Date(2026, 10, 27, 10, 30);
const LLAVE_COMPLETA = 'ato_Zt8eQw1rTy2uIo3pAs4dFg5hJk6lZx7cVb8nM9qWe0r';

function llave(p: Partial<LlaveApi> & Pick<LlaveApi, 'id' | 'cliente'>): LlaveApi {
  return {
    descripcion: null,
    prefijo: `ato_Pref${p.id}xxxx`.slice(0, 12),
    fechaCreacion: '2026-01-10T09:00:00',
    creadoPor: 'admin@veolia.com',
    vence: null,
    revocada: false,
    fechaRevocacion: null,
    revocadaPor: null,
    motivoRevocacion: null,
    ultimoUso: null,
    estado: 'ACTIVA',
    ...p
  };
}

const LLAVES: LlaveApi[] = [
  llave({ id: 1, cliente: 'Portal web', prefijo: 'ato_Qm7vAbCd', descripcion: 'Tarifas del sitio público', fechaCreacion: '2026-03-12T10:18:00', ultimoUso: '2026-11-27T09:41:00' }),
  llave({ id: 8, cliente: 'Portal web', prefijo: 'ato_Pa0wEfGh', fechaCreacion: '2025-03-03T14:25:00', estado: 'REVOCADA', revocada: true,
    fechaRevocacion: '2026-03-12T10:20:00', revocadaPor: 'admin@veolia.com', motivoRevocacion: 'La anterior quedó en un repositorio.' }),
  llave({ id: 2, cliente: 'App móvil', prefijo: 'ato_Lx2TIjKl', fechaCreacion: '2025-12-09T17:35:00', vence: '2026-12-09' }),
  llave({ id: 3, cliente: 'ERP SAP', prefijo: 'ato_r9KdMnOp', fechaCreacion: '2026-11-24T15:02:00', vence: '2027-11-24' }),
  llave({ id: 9, cliente: 'ERP SAP', prefijo: 'ato_Ve1nQrSt', fechaCreacion: '2025-12-20T09:00:00', vence: '2026-12-20', ultimoUso: '2026-11-26T06:00:00' }),
  llave({ id: 4, cliente: 'Consultora Andina', prefijo: 'ato_Hw3pUvWx', fechaCreacion: '2026-08-02T09:12:00', vence: '2026-10-31', estado: 'VENCIDA' })
];

const EMITIDA: LlaveEmitida = { id: 20, llave: LLAVE_COMPLETA, prefijo: 'ato_Zt8eQw1r', cliente: 'Alcaldía de Tunja', vence: '2027-11-27' };

function setup(servicio: Partial<Record<keyof LlavesApiService, unknown>> = {}) {
  const api = {
    listar: vi.fn(() => of(LLAVES.map((k) => ({ ...k })))),
    emitir: vi.fn((_: EmitirLlave) => of({ ...EMITIDA })),
    revocar: vi.fn((_id: number, _motivo: string | null) => of(null)),
    ...servicio
  };
  const notificaciones = { success: vi.fn(), error: vi.fn(), info: vi.fn(), warn: vi.fn() };
  TestBed.configureTestingModule({
    imports: [LlavesApiComponent],
    providers: [
      { provide: LlavesApiService, useValue: api },
      { provide: NotificationService, useValue: notificaciones },
      provideNoopAnimations()
    ]
  });
  const fixture = TestBed.createComponent(LlavesApiComponent);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const limpio = (n: Element | null) => n?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  const texts = (selector: string) => Array.from(el.querySelectorAll(selector)).map(limpio);
  const tarjeta = (cliente: string) =>
    Array.from(el.querySelectorAll('article.cc')).find((a) => limpio(a.querySelector('h3')) === cliente) as HTMLElement | undefined;
  const clic = (selector: string, raiz: ParentNode = el) => {
    const nodo = raiz.querySelector(selector) as HTMLElement | null;
    if (!nodo) throw new Error(`No existe ${selector}`);
    nodo.click();
    fixture.detectChanges();
  };
  const escribir = async (selector: string, valor: string) => {
    // NgModel inside a form registers its control asynchronously: let it settle before typing.
    await fixture.whenStable();
    const campo = el.querySelector(selector) as HTMLInputElement | HTMLTextAreaElement;
    campo.value = valor;
    campo.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    await fixture.whenStable();
  };
  const elegir = async (opcion: string) => {
    (el.querySelector(`input[name="vence"][value="${opcion}"]`) as HTMLInputElement).click();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  };
  return { fixture, component: fixture.componentInstance, api, notificaciones, el, texts, tarjeta, clic, escribir, elegir, limpio };
}

describe('LlavesApiComponent (T4)', () => {
  const clipboardOriginal = Object.getOwnPropertyDescriptor(navigator, 'clipboard');
  const seguroOriginal = Object.getOwnPropertyDescriptor(window, 'isSecureContext');
  const execOriginal = document.execCommand;

  function portapapeles(clipboard: unknown, seguro: boolean): void {
    Object.defineProperty(navigator, 'clipboard', { value: clipboard, configurable: true });
    Object.defineProperty(window, 'isSecureContext', { value: seguro, configurable: true });
  }

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(HOY);
  });

  afterEach(() => {
    vi.useRealTimers();
    if (clipboardOriginal) Object.defineProperty(navigator, 'clipboard', clipboardOriginal);
    else delete (navigator as unknown as Record<string, unknown>)['clipboard'];
    if (seguroOriginal) Object.defineProperty(window, 'isSecureContext', seguroOriginal);
    else delete (window as unknown as Record<string, unknown>)['isSecureContext'];
    document.execCommand = execOriginal;
  });

  describe('list (S7, S8)', () => {
    it('shows one card per client, those needing attention first', () => {
      const { api, texts } = setup();
      expect(api.listar).toHaveBeenCalledTimes(1);
      expect(texts('article.cc h3')).toEqual(['ERP SAP', 'App móvil', 'Consultora Andina', 'Portal web']);
      expect(texts('article.cc .cabecera-tag')).toEqual(['Cambio de llave en curso', 'Vence en 12 días', 'Llave vencida', 'Llave activa']);
    });

    it('shows the state badge of each key, the last use and "Sin uso todavía"', () => {
      const { tarjeta, limpio } = setup();
      const portal = tarjeta('Portal web')!;
      expect(limpio(portal.querySelector('.vig .estado-tag'))).toBe('Activa');
      expect(limpio(portal.querySelector('.vig .ultimo-uso'))).toBe('Hoy, 09:41');
      expect(limpio(portal.querySelector('.vig .pref'))).toBe('ato_Qm7vAbCd…');
      expect(limpio(portal.querySelector('.hist .estado-tag'))).toBe('Revocada');
      expect(limpio(portal.querySelector('.hist .mot'))).toBe('Motivo: La anterior quedó en un repositorio.');
      expect(limpio(tarjeta('App móvil')!.querySelector('.vig .ultimo-uso'))).toBe('Sin uso todavía');
      expect(limpio(tarjeta('Consultora Andina')!.querySelector('.vig .estado-tag'))).toBe('Vencida');
    });

    it('draws the lifetime bar only for keys with expiry', () => {
      const { tarjeta } = setup();
      expect(tarjeta('Portal web')!.querySelector('.meter')).toBeNull();
      const barra = tarjeta('App móvil')!.querySelector('.meter') as HTMLElement;
      expect(barra.classList).toContain('w');
    });

    it('shows the rotation in progress with "Revocar la anterior"', () => {
      const { tarjeta, limpio } = setup();
      const erp = tarjeta('ERP SAP')!;
      expect(limpio(erp.querySelector('.cambio h4'))).toBe('Cambio de llave en curso');
      expect(limpio(erp.querySelector('.cambio'))).toContain('ato_r9KdMnOp…');
      expect(limpio(erp.querySelector('.cambio'))).toContain('Esperando que el cliente use la nueva');
      expect(limpio(erp.querySelector('.accion-revocar-anterior'))).toContain('Revocar la anterior');
    });

    it('filters by search and by state, with an empty-result message', async () => {
      const { texts, clic, escribir } = setup();
      clic('.seg button[data-f="pronto"]');
      // ERP SAP: its previous key (still active) expires on 20/12/2026.
      expect(texts('article.cc h3')).toEqual(['ERP SAP', 'App móvil']);
      clic('.seg button[data-f="todos"]');
      await escribir('#buscar-cliente', 'zzz');
      expect(texts('article.cc h3')).toEqual([]);
      expect(texts('.vacio h3')).toEqual(['Ninguna llave coincide']);
      clic('.accion-limpiar');
      expect(texts('article.cc h3')).toHaveLength(4);
    });

    it('shows the empty state when there are no keys', () => {
      const { texts, el } = setup({ listar: vi.fn(() => of([])) });
      expect(texts('.vacio h3')).toEqual(['Todavía no hay llaves de API']);
      expect(el.querySelector('.barra')).toBeNull();
    });

    it('shows the error state with Reintentar when the list cannot be loaded', () => {
      const listar = vi.fn(() => throwError(() => ({ status: 500 })));
      const { texts, el, clic, api } = setup({ listar });
      expect(texts('.error-banner b')).toEqual(['No se pudo cargar la lista de llaves.']);
      expect(el.querySelector('article.cc')).toBeNull();
      listar.mockReturnValue(of(LLAVES.map((k) => ({ ...k }))) as never);
      clic('.accion-reintentar');
      expect(api.listar).toHaveBeenCalledTimes(2);
      expect(el.querySelector('.error-banner')).toBeNull();
      expect(el.querySelectorAll('article.cc')).toHaveLength(4);
    });

    it('shows the server message instead of the cards on 403', () => {
      const { texts, el } = setup({ listar: vi.fn(() => throwError(() => ({ status: 403, error: { message: 'Solo superadministradores' } }))) });
      expect(texts('.error-message')).toEqual(['Solo superadministradores']);
      expect(el.querySelector('.barra')).toBeNull();
    });
  });

  describe('issue (S3, S9)', () => {
    async function emitirCon(ctx: ReturnType<typeof setup>, opcion: string, fecha = '') {
      ctx.clic('.accion-emitir button');
      await ctx.escribir('#f-cliente', '  Alcaldía de Tunja ');
      await ctx.escribir('#f-desc', 'Publicaciones por localidad');
      await ctx.elegir(opcion);
      if (fecha) await ctx.escribir('#f-fecha', fecha);
      ctx.clic('.accion-confirmar-emitir button');
    }

    it.each([
      ['nunca', '', null],
      ['90', '', '2027-02-25'],
      ['365', '', '2027-11-27'],
      ['fecha', '2027-03-15', '2027-03-15']
    ])('sends vence for "%s"', async (opcion, fecha, vence) => {
      const ctx = setup();
      await emitirCon(ctx, opcion, fecha);
      expect(ctx.api.emitir).toHaveBeenCalledWith({ cliente: 'Alcaldía de Tunja', descripcion: 'Publicaciones por localidad', vence });
    });

    it('sends descripcion null when it is empty and defaults to 1 year', async () => {
      const ctx = setup();
      ctx.clic('.accion-emitir button');
      await ctx.escribir('#f-cliente', 'Portal nuevo');
      ctx.clic('.accion-confirmar-emitir button');
      expect(ctx.api.emitir).toHaveBeenCalledWith({ cliente: 'Portal nuevo', descripcion: null, vence: '2027-11-27' });
    });

    it('validates the client and a future date before calling the API', async () => {
      const ctx = setup();
      ctx.clic('.accion-emitir button');
      ctx.clic('.accion-confirmar-emitir button');
      expect(ctx.texts('.field-err')).toContain('Escribí el nombre del cliente.');
      await ctx.escribir('#f-cliente', 'Portal nuevo');
      await ctx.elegir('fecha');
      ctx.clic('.accion-confirmar-emitir button');
      expect(ctx.texts('.field-err')).toContain('Elegí la fecha de vencimiento.');
      await ctx.escribir('#f-fecha', '2026-11-27');
      ctx.clic('.accion-confirmar-emitir button');
      expect(ctx.texts('.field-err')).toContain('La fecha tiene que ser posterior a hoy.');
      expect(ctx.api.emitir).not.toHaveBeenCalled();
    });

    // L13 A4: the server limits are UTF-8 bytes (client 100, description 400): a letter with an accent counts as 2.
    it('counts the client and description in UTF-8 bytes, with the server message', async () => {
      const ctx = setup();
      ctx.clic('.accion-emitir button');
      await ctx.escribir('#f-cliente', 'Á'.repeat(51));
      await ctx.escribir('#f-desc', 'ñ'.repeat(201));
      ctx.clic('.accion-confirmar-emitir button');
      expect(ctx.texts('.field-err').filter(Boolean)).toEqual([
        'El nombre del cliente es demasiado largo: máximo 100 caracteres (las letras con tilde cuentan como 2)',
        'La descripción es demasiado larga: máximo 400 caracteres (las letras con tilde cuentan como 2)'
      ]);
      expect(ctx.api.emitir).not.toHaveBeenCalled();

      await ctx.escribir('#f-cliente', 'Á'.repeat(50));
      await ctx.escribir('#f-desc', 'ñ'.repeat(200));
      ctx.clic('.accion-confirmar-emitir button');
      expect(ctx.api.emitir).toHaveBeenCalledWith({ cliente: 'Á'.repeat(50), descripcion: 'ñ'.repeat(200), vence: '2027-11-27' });
    });

    it('accepts 100 plain characters in the client name', async () => {
      const ctx = setup();
      ctx.clic('.accion-emitir button');
      await ctx.escribir('#f-cliente', 'a'.repeat(100));
      ctx.clic('.accion-confirmar-emitir button');
      expect(ctx.api.emitir).toHaveBeenCalledWith({ cliente: 'a'.repeat(100), descripcion: null, vence: '2027-11-27' });
    });

    it('warns when the client already has an active key', async () => {
      const ctx = setup();
      ctx.clic('.accion-emitir button');
      await ctx.escribir('#f-cliente', 'portal web');
      expect(ctx.limpio(ctx.el.querySelector('.dup'))).toContain('ya tiene una llave activa (ato_Qm7vAbCd…)');
    });

    it('keeps the form open with the server message on 400', async () => {
      const ctx = setup({ emitir: vi.fn(() => throwError(() => ({ status: 400, error: { message: 'La fecha de vencimiento tiene que ser futura.' } }))) });
      await emitirCon(ctx, 'nunca');
      expect(ctx.texts('.form-error')).toEqual(['La fecha de vencimiento tiene que ser futura.']);
      expect(ctx.el.querySelector('.modal-emitir')).not.toBeNull();
      expect(ctx.el.querySelector('.modal-entrega')).toBeNull();
    });

    it('replaces a key: same client, locked, then reloads', async () => {
      const ctx = setup();
      ctx.clic('.accion-reemplazar button', ctx.tarjeta('Portal web')!);
      const cliente = ctx.el.querySelector('#f-cliente') as HTMLInputElement;
      await ctx.fixture.whenStable();
      expect(cliente.value).toBe('Portal web');
      expect(cliente.readOnly).toBe(true);
      expect(ctx.limpio(ctx.el.querySelector('.modal-emitir .info'))).toContain('sigue funcionando');
      ctx.clic('.accion-confirmar-emitir button');
      expect(ctx.api.emitir).toHaveBeenCalledWith({ cliente: 'Portal web', descripcion: 'Tarifas del sitio público', vence: '2027-11-27' });
      expect(ctx.api.listar).toHaveBeenCalledTimes(2);
    });
  });

  describe('show-once delivery (S5)', () => {
    async function entregar(ctx: ReturnType<typeof setup>) {
      ctx.clic('.accion-emitir button');
      await ctx.escribir('#f-cliente', 'Alcaldía de Tunja');
      ctx.clic('.accion-confirmar-emitir button');
    }

    it('shows the full key once, then clears it from memory and the screen when closed after copying', async () => {
      const writeText = vi.fn(() => Promise.resolve());
      portapapeles({ writeText }, true);
      const setItem = vi.spyOn(Storage.prototype, 'setItem');
      const log = vi.spyOn(console, 'log');
      const ctx = setup();
      await entregar(ctx);

      expect(ctx.limpio(ctx.el.querySelector('.modal-entrega output.llave-completa'))).toBe(LLAVE_COMPLETA);
      expect(ctx.limpio(ctx.el.querySelector('.once-warn'))).toContain('es la única vez que se muestra completa');

      ctx.clic('.accion-copiar button');
      await Promise.resolve();
      await Promise.resolve();
      ctx.fixture.detectChanges();
      expect(writeText).toHaveBeenCalledWith(LLAVE_COMPLETA);
      expect(ctx.limpio(ctx.el.querySelector('.accion-copiar'))).toContain('Copiada');

      ctx.clic('.accion-listo button');
      expect(ctx.el.querySelector('.modal-entrega')).toBeNull();
      expect(ctx.component.entrega).toBeNull();
      expect(ctx.el.textContent).not.toContain(LLAVE_COMPLETA);
      expect(setItem.mock.calls.flat().join(' ')).not.toContain(LLAVE_COMPLETA);
      expect(log.mock.calls.flat().join(' ')).not.toContain(LLAVE_COMPLETA);
      expect(ctx.notificaciones.success.mock.calls.flat().join(' ')).not.toContain(LLAVE_COMPLETA);
      setItem.mockRestore();
      log.mockRestore();
    });

    it('warns when closing without copying, "Volver a la llave" keeps it, "Cerrar sin copiar" clears it', async () => {
      const ctx = setup();
      await entregar(ctx);

      ctx.clic('.accion-listo button');
      expect(ctx.limpio(ctx.el.querySelector('.aviso-cierre'))).toContain('Todavía no copiaste la llave.');
      expect(ctx.el.querySelector('.modal-entrega')).not.toBeNull();

      ctx.clic('.accion-volver');
      expect(ctx.el.querySelector('.aviso-cierre')).toBeNull();
      expect(ctx.limpio(ctx.el.querySelector('output.llave-completa'))).toBe(LLAVE_COMPLETA);

      ctx.clic('.accion-cerrar-entrega');
      expect(ctx.el.querySelector('.aviso-cierre')).not.toBeNull();
      ctx.clic('.accion-forzar');
      expect(ctx.el.querySelector('.modal-entrega')).toBeNull();
      expect(ctx.component.entrega).toBeNull();
      expect(ctx.el.textContent).not.toContain(LLAVE_COMPLETA);
    });

    it('warns too when Escape is pressed without copying', async () => {
      const ctx = setup();
      await entregar(ctx);
      document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
      ctx.fixture.detectChanges();
      expect(ctx.el.querySelector('.aviso-cierre')).not.toBeNull();
      expect(ctx.component.entrega?.llave).toBe(LLAVE_COMPLETA);
    });

    it('copies with the execCommand fallback outside a secure context', async () => {
      portapapeles(undefined, false);
      let copiado: string | undefined;
      document.execCommand = vi.fn(() => {
        copiado = (document.querySelector('textarea.copia-temporal') as HTMLTextAreaElement | null)?.value;
        return true;
      }) as unknown as typeof document.execCommand;
      const ctx = setup();
      await entregar(ctx);

      ctx.clic('.accion-copiar button');
      await Promise.resolve();
      ctx.fixture.detectChanges();

      expect(copiado).toBe(LLAVE_COMPLETA);
      expect(document.querySelector('textarea.copia-temporal')).toBeNull();
      expect(ctx.limpio(ctx.el.querySelector('.accion-copiar'))).toContain('Copiada');
    });

    it('clears the key when the component is destroyed', async () => {
      const ctx = setup();
      await entregar(ctx);
      const componente = ctx.component;
      ctx.fixture.destroy();
      expect(componente.entrega).toBeNull();
    });
  });

  describe('revoke (S9)', () => {
    it('revokes with the optional reason and reloads', async () => {
      const ctx = setup();
      ctx.clic('.accion-revocar button', ctx.tarjeta('Portal web')!);
      expect(ctx.limpio(ctx.el.querySelector('.dialog-revocar h3'))).toBe('Revocar la llave ato_Qm7vAbCd…');
      expect(ctx.limpio(ctx.el.querySelector('.dialog-revocar .consecuencia'))).toContain('Deja de funcionar en hasta 1 minuto');
      await ctx.escribir('#dlg-motivo', '  Terminó el contrato ');
      ctx.clic('.accion-confirmar-revocar button');
      expect(ctx.api.revocar).toHaveBeenCalledWith(1, 'Terminó el contrato');
      expect(ctx.el.querySelector('.dialog-revocar')).toBeNull();
      expect(ctx.api.listar).toHaveBeenCalledTimes(2);
      expect(ctx.notificaciones.success).toHaveBeenCalledWith('Llave ato_Qm7vAbCd… revocada. Deja de funcionar en hasta 1 minuto.');
    });

    it('sends motivo null when the reason is empty', () => {
      const ctx = setup();
      ctx.clic('.accion-revocar button', ctx.tarjeta('App móvil')!);
      ctx.clic('.accion-confirmar-revocar button');
      expect(ctx.api.revocar).toHaveBeenCalledWith(2, null);
    });

    it('prefills the reason when revoking the previous key of a rotation', async () => {
      const ctx = setup();
      ctx.clic('.accion-revocar-anterior button', ctx.tarjeta('ERP SAP')!);
      await ctx.fixture.whenStable();
      expect((ctx.el.querySelector('#dlg-motivo') as HTMLTextAreaElement).value).toBe('Reemplazada por ato_r9KdMnOp…');
      ctx.clic('.accion-confirmar-revocar button');
      expect(ctx.api.revocar).toHaveBeenCalledWith(9, 'Reemplazada por ato_r9KdMnOp…');
    });

    it('keeps the dialog open with the server message when revoking fails', () => {
      const ctx = setup({ revocar: vi.fn(() => throwError(() => ({ status: 400, error: { message: 'El motivo es demasiado largo' } }))) });
      ctx.clic('.accion-revocar button', ctx.tarjeta('Portal web')!);
      ctx.clic('.accion-confirmar-revocar button');
      expect(ctx.texts('.dialog-revocar .form-error')).toEqual(['El motivo es demasiado largo']);
      expect(ctx.el.querySelector('.accion-confirmar-revocar')).not.toBeNull();
      expect(ctx.api.listar).toHaveBeenCalledTimes(1);
    });

    // L13 A4: someone else revoked it meanwhile (409) or it no longer exists (404): say so and reload the list, so the
    // card stops showing "Activa"; nothing left to confirm.
    it.each([
      [409, 'La llave de API ya está revocada'],
      [404, 'La llave de API no existe']
    ])('on %s shows the message, reloads the list and only offers Cerrar', (status, mensaje) => {
      const revocada = LLAVES.map((k) => (k.id === 1
        ? { ...k, estado: 'REVOCADA' as const, revocada: true, fechaRevocacion: '2026-11-27T10:00:00', revocadaPor: 'otro@veolia.com' }
        : { ...k }));
      const listar = vi.fn().mockReturnValueOnce(of(LLAVES.map((k) => ({ ...k })))).mockReturnValue(of(revocada));
      const ctx = setup({ listar, revocar: vi.fn(() => throwError(() => ({ status, error: { message: mensaje } }))) });
      ctx.clic('.accion-revocar button', ctx.tarjeta('Portal web')!);
      ctx.clic('.accion-confirmar-revocar button');

      expect(ctx.texts('.dialog-revocar .form-error')).toEqual([mensaje]);
      expect(ctx.api.listar).toHaveBeenCalledTimes(2);
      expect(ctx.el.querySelector('.accion-confirmar-revocar')).toBeNull();
      expect(ctx.limpio(ctx.el.querySelector('.accion-cancelar-revocar'))).toBe('Cerrar');
      const portal = ctx.tarjeta('Portal web')!;
      expect(ctx.texts('article.cc .cabecera-tag')).toContain('Sin llave activa');
      expect(portal.querySelector('.accion-revocar')).toBeNull();
      ctx.clic('.accion-cancelar-revocar button');
      expect(ctx.el.querySelector('.dialog-revocar')).toBeNull();
    });

    // L13 A4: the server counts UTF-8 bytes (VARCHAR2 400): a letter with an accent counts as 2.
    it('refuses a reason over 400 UTF-8 bytes before calling the API', async () => {
      const ctx = setup();
      ctx.clic('.accion-revocar button', ctx.tarjeta('Portal web')!);
      await ctx.escribir('#dlg-motivo', 'á'.repeat(201));
      ctx.clic('.accion-confirmar-revocar button');
      expect(ctx.texts('.dialog-revocar .form-error')).toEqual([
        'El motivo es demasiado largo: máximo 400 caracteres (las letras con tilde cuentan como 2)'
      ]);
      expect(ctx.api.revocar).not.toHaveBeenCalled();
      await ctx.escribir('#dlg-motivo', 'á'.repeat(200));
      ctx.clic('.accion-confirmar-revocar button');
      expect(ctx.api.revocar).toHaveBeenCalledWith(1, 'á'.repeat(200));
    });

    it('accepts the {message} answer of the API', () => {
      const ctx = setup({ revocar: vi.fn(() => of({ message: 'Llave de API revocada' })) });
      ctx.clic('.accion-revocar button', ctx.tarjeta('Portal web')!);
      ctx.clic('.accion-confirmar-revocar button');
      expect(ctx.el.querySelector('.dialog-revocar')).toBeNull();
      expect(ctx.api.listar).toHaveBeenCalledTimes(2);
      expect(ctx.notificaciones.success).toHaveBeenCalledWith('Llave ato_Qm7vAbCd… revocada. Deja de funcionar en hasta 1 minuto.');
    });

    it('cancelling does not call the API', () => {
      const ctx = setup();
      ctx.clic('.accion-revocar button', ctx.tarjeta('Portal web')!);
      ctx.clic('.accion-cancelar-revocar button');
      expect(ctx.el.querySelector('.dialog-revocar')).toBeNull();
      expect(ctx.api.revocar).not.toHaveBeenCalled();
    });
  });
});
