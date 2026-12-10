import { ChangeDetectorRef, Component, DestroyRef, ElementRef, HostListener, OnDestroy, ViewChild, inject } from '@angular/core';
import { Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable, finalize } from 'rxjs';
import { FormsModule } from '@angular/forms';
import { CommonModule } from '@angular/common';
import { CommonPrimeNgModules } from '../../../shared/primeng-imports';
import { AuthService, CambioClaveObligatorio, Sistema, ValidacionCredenciales, esOpcionSuperAdmin, leerCambioClave } from '../../../services/auth.service';
import { PoliticaClave, mensajeRechazoClave } from '../../../services/politica-clave.service';
import { PasswordStrengthComponent } from '../../shared/password-strength.component';
import {
  PasoSegundoFactor, SegundoFactorActivado, SegundoFactorActivadoCambioClave, SegundoFactorCambioClave, SegundoFactorComprobante,
  SegundoFactorError, SegundoFactorService
} from '../../../services/segundo-factor.service';
import { RUTA_INICIO_SUPERADMIN } from '../../../guards/super-admin-exclusivo.guard';
import { CodigoOtpComponent } from './codigo-otp.component';
import { generarQr, qrSvgPath } from './qr-code';

/** Screens of the conversational login (design/login-dinamico/02-conversacional.html + design/doble-factor/03). */
export type PantallaLogin = 'correo' | 'clave' | 'cambioClave' | 'codigo' | 'recuperacion' | 'vencido' | 'enrolamiento' | 'codigos' | 'sistema';
type PantallaSegundoFactor = Exclude<PantallaLogin, 'correo' | 'clave' | 'cambioClave' | 'sistema'>;
export type PasoEnrolamiento = 1 | 2 | 3 | 'ok';
/** What the illustrated phone shows (S8): the app entry, the store, the camera, the saved code list. */
export type GuiaTelefono = 'codigo' | 'bloqueo' | 'recuperacion' | 'instalar' | 'escanear' | 'escribir' | 'activado' | 'codigos';

const ARCHIVO_CODIGOS = 'veolia-codigos-recuperacion.txt';
const CAMBIO_VENCIDO = 'El cambio de contraseña venció. Volvé a ingresar tu contraseña actual.';
const BLOQUEO_POR_DEFECTO_SEGUNDOS = 300;

/** T3b, T3c: when a change token expires (Date.now() ms), counted from the moment its answer arrived. */
const venceCambio = (cambio: CambioClaveObligatorio): number => Date.now() + cambio.expiraEnSegundos * 1000;

@Component({
  selector: 'app-login',
  standalone: true,
  imports: [CommonModule, FormsModule, CodigoOtpComponent, PasswordStrengthComponent, ...CommonPrimeNgModules],
  templateUrl: './login.component.html',
  styleUrls: ['./login.component.css']
})
export class LoginComponent implements OnDestroy {
  email = '';
  password = '';
  idSistema: number | null = null;
  sistemas: Sistema[] = [];
  /** superadmin-multisistema S4: the "Control" option is shown apart from the normal systems. */
  readonly esOpcionSuperAdmin = esOpcionSuperAdmin;
  error = '';
  loading = false;
  validating = false;
  credentialsValidated = false;
  showSistemas = false;
  emailConfirmed = false;
  private validationVersion = 0;

  // odd/tasks/doble-factor.md T6: second-factor state. Tokens, the key, the QR and the recovery codes live only
  // in this component (never in storage, never logged) and are cleared when the user leaves or the step ends.
  private pasoToken: string | null = null;
  private comprobante: string | null = null;
  private pantallaSf: PantallaSegundoFactor | null = null;
  enrolFlow = false;
  /** doble-factor-por-usuario S6: the user has the second factor off: the code step disappears and the system step is 3 of 3. */
  private sinSegundoFactor = false;
  enPaso: PasoEnrolamiento = 1;
  claveManual = '';
  qrPath = '';
  qrTamano = 0;
  codigosRecuperacion: string[] = [];
  codigosGuardados = false;
  codigoRecuperacion = '';
  verificando = false;
  otpInvalido = false;
  segundosBloqueo = 0;
  notaClave = '';
  notaSistema: { tipo: 'recuperacion'; restantes: number | null } | { tipo: 'activado' } | null = null;
  estadoClave = '';
  estadoCodigos = '';
  /** Rows of the illustrated (masked) recovery-code sheet; never the real codes. */
  readonly diezCodigos = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
  private bloqueoHasta = 0;
  private bloqueoTimer: ReturnType<typeof setInterval> | null = null;
  // odd/tasks/politica-clave-parametrizable.md T3 (S6): forced change of a password that does not comply with the policy.
  // The change token lives only here (never in storage, never logged) and is dropped when the step ends.
  private cambioClaveToken: string | null = null;
  /** T3b: when the change token expires (Date.now() ms, from expiraEnSegundos). */
  private cambioClaveVence = 0;
  /**
   * T3b: change token of a first enrolment, used once the recovery codes were saved. T3c (L11 item 3): with its deadline,
   * counted from the second-factor answer, not from leaving the codes screen.
   */
  private cambioTrasCodigos: { cambio: CambioClaveObligatorio; vence: number } | null = null;
  politicaCambio: PoliticaClave | null = null;
  nuevaClave = '';
  confirmarClave = '';
  cambiandoClave = false;
  /** Password eye: shown only while the mouse is over it, it is pressed, or Space/Enter is held on it. */
  private readonly revelado = { encima: false, presion: false, tecla: false };

  @ViewChild('emailInput') private emailInput?: ElementRef<HTMLInputElement>;
  @ViewChild('passwordInput') private passwordInput?: ElementRef<HTMLInputElement>;
  @ViewChild('systemOptions') private systemOptions?: ElementRef<HTMLElement>;
  @ViewChild('stage') private stage?: ElementRef<HTMLElement>;
  @ViewChild('otp') private otp?: CodigoOtpComponent;
  private readonly destroyRef = inject(DestroyRef);
  private readonly changeDetectorRef = inject(ChangeDetectorRef);

  private readonly authService = inject(AuthService);
  private readonly segundoFactor = inject(SegundoFactorService);
  private readonly router = inject(Router);

  private isValidEmail(email: string): boolean {
    // eslint-disable-next-line no-useless-escape
    const re = /^(([^<>()[\]\\.,;:\s@\"]+(\.[^<>()[\]\\.,;:\s@\"]+)*)|(\".+\"))@((\[[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\])|(([a-zA-Z\-0-9]+\.)+[a-zA-Z]{2,}))$/;
    return re.test(email);
  }

  /** One question per screen: email, password, second factor (code or enrolment + recovery codes), system. */
  get pantalla(): PantallaLogin {
    if (this.showSistemas) return 'sistema';
    if (this.cambioClaveToken) return 'cambioClave';
    if (this.pantallaSf) return this.pantallaSf;
    return this.emailConfirmed && this.email ? 'clave' : 'correo';
  }

  /** 1 email, 2 password, 3 second factor, 4 recovery codes (enrolment only), last the system. */
  get step(): number {
    switch (this.pantalla) {
      case 'correo': return 1;
      case 'clave': return 2;
      case 'codigos': return 4;
      case 'sistema': return this.totalPasos;
      default: return 3;
    }
  }

  /** Enrolment: email, password, QR, recovery codes, system. Second factor off: email, password, system. Otherwise 4. */
  get totalPasos(): number {
    if (this.enrolFlow) {
      return 5;
    }
    if (this.sinSegundoFactor) {
      return 3;
    }
    return 4;
  }

  get bloqueado(): boolean {
    return this.segundosBloqueo > 0;
  }

  get tiempoBloqueo(): string {
    const s = this.segundosBloqueo;
    return `${String(Math.floor(s / 60)).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}`;
  }

  get guia(): GuiaTelefono | null {
    switch (this.pantalla) {
      case 'codigo': return this.bloqueado ? 'bloqueo' : 'codigo';
      case 'recuperacion': return 'recuperacion';
      case 'codigos': return 'codigos';
      case 'enrolamiento':
        return this.enPaso === 1 ? 'instalar' : this.enPaso === 2 ? 'escanear' : this.enPaso === 3 ? 'escribir' : 'activado';
      default: return null;
    }
  }

  get nombre(): string {
    const first = this.email.split('@')[0].split(/[._-]/)[0];
    return first.charAt(0).toUpperCase() + first.slice(1);
  }

  nextFromEmail(): void {
    this.error = '';
    this.notaClave = '';
    if (!this.email) {
      this.error = 'El email es obligatorio';
    } else if (!this.isValidEmail(this.email)) {
      this.error = 'El email no es valido';
    } else {
      this.emailConfirmed = true;
    }
    this.focusStep();
  }

  get claveVisible(): boolean {
    return this.revelado.encima || this.revelado.presion || this.revelado.tecla;
  }

  /** Touch has no hover: a finger only reveals while pressing (pointerdown). */
  ojoEntra(event: PointerEvent): void {
    if (event.pointerType !== 'touch') this.cambiarRevelado({ encima: true });
  }

  ojoSale(): void {
    this.cambiarRevelado({ encima: false, presion: false });
  }

  ojoPresion(presionado: boolean): void {
    this.cambiarRevelado({ presion: presionado });
  }

  /** Space/Enter held on the eye reveals; preventDefault keeps them from activating anything. */
  ojoTecla(event: KeyboardEvent, abajo: boolean): void {
    if (event.key !== ' ' && event.key !== 'Enter') return;
    event.preventDefault();
    this.cambiarRevelado({ tecla: abajo });
  }

  ojoBlur(): void {
    this.cambiarRevelado({ tecla: false, presion: false });
  }

  private ocultarClave(): void {
    this.cambiarRevelado({ encima: false, presion: false, tecla: false });
  }

  /** Switches the field type right away, keeping the caret/selection where the user left it. */
  private cambiarRevelado(cambio: Partial<LoginComponent['revelado']>): void {
    Object.assign(this.revelado, cambio);
    const input = this.passwordInput?.nativeElement;
    const tipo = this.claveVisible ? 'text' : 'password';
    if (input && input.type !== tipo) {
      const enfocado = document.activeElement === input;
      const { selectionStart, selectionEnd, selectionDirection } = input;
      input.type = tipo;
      if (enfocado && selectionStart !== null && selectionEnd !== null) {
        input.setSelectionRange(selectionStart, selectionEnd, selectionDirection ?? undefined);
      }
    }
    this.changeDetectorRef.markForCheck();
  }

  backToEmail(): void {
    this.ocultarClave();
    this.onCredentialsChange();
    this.password = '';
    this.notaClave = '';
    this.emailConfirmed = false;
    this.focusStep();
  }

  @HostListener('document:keydown', ['$event'])
  onKeydown(event: KeyboardEvent): void {
    if (this.pantalla !== 'sistema' || this.loading || event.ctrlKey || event.metaKey || event.altKey || !/^[1-9]$/.test(event.key)) return;
    const sistema = this.sistemas[Number(event.key) - 1];
    if (!sistema) return;
    event.preventDefault();
    this.selectSistema(sistema.SIST_ID);
  }

  private focusStep(): void {
    setTimeout(() => {
      const pantalla = this.pantalla;
      const raiz = this.stage?.nativeElement;
      const target = pantalla === 'correo' ? this.emailInput?.nativeElement
        : pantalla === 'clave' ? this.passwordInput?.nativeElement
        : pantalla === 'sistema' ? this.systemOptions?.nativeElement.querySelector('button')
        : (this.bloqueado ? raiz?.querySelector<HTMLElement>('.lock-box') : null)
          ?? raiz?.querySelector<HTMLElement>('[data-autofocus]:not([disabled]), .login-step input:not([disabled]):not([type=checkbox]), .login-step button:not([disabled])');
      target?.focus();
    });
  }

  onCredentialsChange(): void {
    this.validationVersion++;
    this.showSistemas = false;
    this.credentialsValidated = false;
    this.validating = false;
    this.sistemas = [];
    this.idSistema = null;
    this.error = '';
    this.limpiarSegundoFactor();
    this.limpiarCambioClave();
  }

  onPasswordChange(): void {
    this.onCredentialsChange();
  }

  validateCredentials(): void {
    this.ocultarClave();
    if (this.loading || this.validating) return;
    if (this.credentialsValidated) {
      this.showSistemasStep();
      return;
    }
    this.onCredentialsChange();
    // Legacy Login.vue:114-120 lists the missing fields; Login.vue:111-112 rejects an invalid email.
    const errores: string[] = [];
    if (!this.email) errores.push('El email es obligatorio');
    if (!this.password) errores.push('El pass es obligatorio');
    if (!errores.length && !this.isValidEmail(this.email)) errores.push('El email no es valido');
    this.emailConfirmed = !!this.email && this.isValidEmail(this.email);
    if (errores.length) {
      this.error = errores.join('\n');
      this.focusStep();
      return;
    }

    const version = this.validationVersion;
    this.validating = true;
    this.authService.validateCredentials(this.email, this.password)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => {
          if (version !== this.validationVersion || this.destroyRef.destroyed) return;
          this.validating = false;
          this.changeDetectorRef.markForCheck();
        })
      )
      .subscribe({
        next: ({ sistemas, segundoFactor, cambioClave }: ValidacionCredenciales) => {
          if (version !== this.validationVersion) return;
          this.validating = false;
          if (cambioClave) {
            // T3 (S6): the password is right but no longer complies: change it before anything else.
            this.iniciarCambioClave(cambioClave);
            this.changeDetectorRef.markForCheck();
            return;
          }
          this.credentialsValidated = true;
          this.sistemas = sistemas;
          this.idSistema = sistemas.length === 1 ? sistemas[0].SIST_ID : null;
          if (!sistemas.length) {
            this.error = 'No tiene sistemas activos asignados';
          } else if (!segundoFactor) {
            this.credentialsValidated = false;
            this.error = 'No se pudo iniciar la verificación en dos pasos. Intentá de nuevo.';
          } else if (segundoFactor.requerido === false) {
            // doble-factor-por-usuario T4a (S6): second factor off; the server proof goes straight to login.
            this.sinSegundoFactor = true;
            this.irSistemas(segundoFactor.segundoFactorToken, null);
          } else {
            this.iniciarSegundoFactor(segundoFactor);
          }
          this.changeDetectorRef.markForCheck();
          this.focusStep();
        },
        error: (err) => {
          if (version !== this.validationVersion) return;
          this.validating = false;
          this.showSistemas = false;
          // odd/tasks/politica-clave-parametrizable.md L8: a locked account is one more 401, shown with the generic text.
          this.error = err.status === 401 ? 'Usuario o Pass Incorrecto' : 'Error de conexión';
          this.changeDetectorRef.markForCheck();
          this.focusStep();
        }
      });
  }

  showSistemasStep(): void {
    if (this.credentialsValidated && this.comprobante && this.sistemas.length > 0) {
      this.showSistemas = true;
      this.focusStep();
    }
  }

  // ---------- forced password change (odd/tasks/politica-clave-parametrizable.md T3, S6) ----------

  private iniciarCambioClave(cambio: CambioClaveObligatorio, vence = venceCambio(cambio)): void {
    this.cambioClaveToken = cambio.token;
    this.cambioClaveVence = vence;
    this.politicaCambio = cambio.politica;
    this.nuevaClave = '';
    this.confirmarClave = '';
    this.notaClave = '';
    this.error = '';
    this.focusStep();
  }

  /**
   * T3b (L10 item 1): the accepted second-factor code answered the change token instead of the proof: the second factor is
   * done for this attempt, so its state goes and the change step comes; afterwards the flow starts again from the password.
   */
  private cambioClaveTrasSegundoFactor(cambio: CambioClaveObligatorio, vence = venceCambio(cambio)): void {
    this.limpiarSegundoFactor();
    this.credentialsValidated = false;
    this.sistemas = [];
    this.idSistema = null;
    this.iniciarCambioClave(cambio, vence);
  }

  /**
   * Same checks and messages as the change-password screen, with the policy the server sent. On success the normal
   * flow starts again with the new password (validate-credentials, then the second factor and the system).
   * T3b (L10 items 5, 8): the passwords go as typed (the login does not trim either); an expired change goes back to the
   * password without sending; an error other than 400/401 keeps the step, the typed values and the token for a retry.
   */
  cambiarClave(): void {
    const token = this.cambioClaveToken;
    const politica = this.politicaCambio;
    if (!token || !politica || this.cambiandoClave) return;
    if (Date.now() >= this.cambioClaveVence) {
      this.cancelarCambioClave(CAMBIO_VENCIDO);
      return;
    }
    if (!this.nuevaClave || !this.confirmarClave) {
      this.error = 'Todos los campos son obligatorios';
      return;
    }
    if (this.nuevaClave !== this.confirmarClave) {
      this.error = 'El campo de "Nueva Clave" y "Confirmar Nueva Clave" no son iguales';
      return;
    }
    const rechazo = mensajeRechazoClave(this.nuevaClave, politica);
    if (rechazo) {
      this.error = rechazo;
      return;
    }
    if (this.nuevaClave === this.password) {
      this.error = 'La nueva contraseña debe ser distinta de la actual.';
      return;
    }

    const version = this.validationVersion;
    const nueva = this.nuevaClave;
    this.cambiandoClave = true;
    this.error = '';
    this.authService.cambiarClaveObligatoria(token, nueva, this.confirmarClave)
      .pipe(takeUntilDestroyed(this.destroyRef), finalize(() => { this.cambiandoClave = false; }))
      .subscribe({
        next: () => {
          if (version !== this.validationVersion) return;
          this.password = nueva;
          // validateCredentials resets the change step itself (onCredentialsChange).
          this.validateCredentials();
        },
        error: (err) => {
          if (version !== this.validationVersion) return;
          const mensaje = typeof err?.error?.message === 'string' ? err.error.message : '';
          if (err?.status === 401) {
            this.cancelarCambioClave(CAMBIO_VENCIDO);
          } else if (err?.status === 400) {
            this.error = mensaje || 'Error de conexión';
          } else {
            this.error = 'No se pudo cambiar la contraseña. Intentá de nuevo.';
          }
          this.changeDetectorRef.markForCheck();
        }
      });
  }

  /** Back to the password step: nothing was changed and no session was started. */
  cancelarCambioClave(nota = ''): void {
    this.limpiarCambioClave();
    this.credentialsValidated = false;
    this.password = '';
    this.error = '';
    this.notaClave = nota;
    this.focusStep();
  }

  private limpiarCambioClave(): void {
    this.cambioClaveToken = null;
    this.cambioClaveVence = 0;
    this.politicaCambio = null;
    this.nuevaClave = '';
    this.confirmarClave = '';
    this.cambiandoClave = false;
  }

  // ---------- second factor (odd/tasks/doble-factor.md T6) ----------

  private iniciarSegundoFactor(paso: PasoSegundoFactor): void {
    this.pasoToken = paso.token;
    this.notaClave = '';
    if (paso.requiereEnrolamiento) {
      this.irEnrolamiento();
    } else {
      this.irCodigo();
    }
  }

  private irCodigo(mensaje = ''): void {
    this.enrolFlow = false;
    this.pantallaSf = 'codigo';
    this.otpInvalido = false;
    this.otp?.limpiar();
    this.error = mensaje;
    this.focusStep();
  }

  private irEnrolamiento(): void {
    this.enrolFlow = true;
    this.pantallaSf = 'enrolamiento';
    this.enPaso = 1;
    this.error = '';
    this.pedirEnrolamiento();
  }

  private pedirEnrolamiento(): void {
    const token = this.pasoToken;
    if (!token) return;
    const version = this.validationVersion;
    this.claveManual = '';
    this.qrPath = '';
    this.segundoFactor.iniciarEnrolamiento(token)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: ({ otpauthUri, claveManual }) => {
          if (version !== this.validationVersion) return;
          this.claveManual = claveManual;
          try {
            const matriz = generarQr(otpauthUri);
            this.qrTamano = matriz.length;
            this.qrPath = qrSvgPath(matriz);
          } catch {
            this.error = 'No se pudo dibujar el código QR. Ingresá la clave a mano.';
          }
          this.changeDetectorRef.markForCheck();
        },
        error: (err) => {
          if (version !== this.validationVersion) return;
          this.manejarErrorPaso(err, 'enrolamiento');
        }
      });
  }

  pasoEnrolamientoHecho(n: number): boolean {
    return this.enPaso === 'ok' || n < this.enPaso;
  }

  enrolSiguiente(): void {
    if (this.enPaso === 'ok') return;
    this.enPaso = Math.min(3, this.enPaso + 1) as PasoEnrolamiento;
    this.error = '';
    this.otpInvalido = false;
    this.focusStep();
  }

  enrolAtras(): void {
    if (this.enPaso === 'ok') return;
    this.enPaso = Math.max(1, this.enPaso - 1) as PasoEnrolamiento;
    this.error = '';
    this.focusStep();
  }

  verificarCodigo(codigo: string): void {
    this.enviarCodigo(codigo, 'codigo');
  }

  confirmarEnrolamiento(codigo: string): void {
    this.enviarCodigo(codigo, 'enrolamiento');
  }

  private enviarCodigo(codigo: string, origen: 'codigo' | 'enrolamiento'): void {
    const token = this.pasoToken;
    if (!token || this.verificando || this.bloqueado) return;
    if (!/^\d{6}$/.test(codigo)) {
      this.otpInvalido = true;
      this.error = 'Escribí los 6 dígitos del código.';
      return;
    }
    const version = this.validationVersion;
    this.verificando = true;
    this.error = '';
    const peticion: Observable<SegundoFactorComprobante | SegundoFactorCambioClave | SegundoFactorActivado | SegundoFactorActivadoCambioClave> =
      origen === 'codigo' ? this.segundoFactor.verificar(token, codigo) : this.segundoFactor.confirmarEnrolamiento(token, codigo);
    peticion
      .pipe(takeUntilDestroyed(this.destroyRef), finalize(() => { this.verificando = false; }))
      .subscribe({
        next: (respuesta) => {
          if (version !== this.validationVersion) return;
          this.verificando = false;
          // T3b: the password of this login must be changed: the change token instead of the proof.
          const cambio = 'cambioClave' in respuesta ? leerCambioClave(respuesta.cambioClave) : null;
          if ('codigosRecuperacion' in respuesta) {
            this.codigosRecuperacion = [...respuesta.codigosRecuperacion];
            this.comprobante = 'segundoFactorToken' in respuesta ? respuesta.segundoFactorToken : null;
            this.cambioTrasCodigos = cambio ? { cambio, vence: venceCambio(cambio) } : null;
            this.pasoToken = null;
            this.enPaso = 'ok';
            this.claveManual = '';
            this.qrPath = '';
            this.focusStep();
          } else if (cambio) {
            this.cambioClaveTrasSegundoFactor(cambio);
          } else {
            this.irSistemas((respuesta as SegundoFactorComprobante).segundoFactorToken, null);
          }
          this.changeDetectorRef.markForCheck();
        },
        error: (err) => {
          if (version !== this.validationVersion) return;
          this.verificando = false;
          this.manejarErrorPaso(err, origen);
        }
      });
  }

  usarRecuperacion(): void {
    if (this.bloqueado || !this.pasoToken) return;
    this.pantallaSf = 'recuperacion';
    this.codigoRecuperacion = '';
    this.error = '';
    this.focusStep();
  }

  volverAlCodigo(): void {
    this.irCodigo();
  }

  alEscribirRecuperacion(event: Event): void {
    const el = event.target as HTMLInputElement;
    let v = el.value.toUpperCase().replace(/[^A-Z0-9]/g, '').slice(0, 8);
    if (v.length > 4) v = `${v.slice(0, 4)}-${v.slice(4)}`;
    el.value = v;
    this.codigoRecuperacion = v;
    this.error = '';
  }

  enviarRecuperacion(): void {
    const token = this.pasoToken;
    if (!token || this.verificando || this.bloqueado) return;
    const codigo = this.codigoRecuperacion.trim().toUpperCase();
    if (!/^[A-Z0-9]{4}-[A-Z0-9]{4}$/.test(codigo)) {
      this.error = 'Escribí el código completo: 8 caracteres, con formato XXXX-XXXX.';
      return;
    }
    const version = this.validationVersion;
    this.verificando = true;
    this.error = '';
    this.segundoFactor.recuperacion(token, codigo)
      .pipe(takeUntilDestroyed(this.destroyRef), finalize(() => { this.verificando = false; }))
      .subscribe({
        next: (respuesta) => {
          if (version !== this.validationVersion) return;
          this.verificando = false;
          this.codigoRecuperacion = '';
          const cambio = 'cambioClave' in respuesta ? leerCambioClave(respuesta.cambioClave) : null;
          if (cambio) {
            this.cambioClaveTrasSegundoFactor(cambio);
          } else {
            const { segundoFactorToken, codigosRecuperacionRestantes } = respuesta as SegundoFactorComprobante;
            this.irSistemas(segundoFactorToken, { tipo: 'recuperacion', restantes: codigosRecuperacionRestantes ?? null });
          }
          this.changeDetectorRef.markForCheck();
        },
        error: (err) => {
          if (version !== this.validationVersion) return;
          this.verificando = false;
          this.manejarErrorPaso(err, 'recuperacion');
        }
      });
  }

  verCodigos(): void {
    if (!this.codigosRecuperacion.length) return;
    this.pantallaSf = 'codigos';
    this.codigosGuardados = false;
    this.estadoCodigos = '';
    this.error = '';
    this.focusStep();
  }

  /** The codes are shown only once: leaving this screen drops them from memory. */
  continuarTrasCodigos(): void {
    const cambio = this.cambioTrasCodigos;
    if (!this.codigosGuardados || (!this.comprobante && !cambio)) return;
    this.codigosRecuperacion = [];
    if (cambio) {
      // T3b: first enrolment of a login whose password must be changed (T3c: deadline from the code answer).
      this.cambioClaveTrasSegundoFactor(cambio.cambio, cambio.vence);
      return;
    }
    this.irSistemas(this.comprobante!, { tipo: 'activado' });
  }

  async copiarClave(): Promise<void> {
    this.estadoClave = await this.copiar(this.claveManual.replace(/\s/g, ''))
      ? 'Clave copiada. Pegala en la app como «Ingresar clave de configuración».'
      : 'No se pudo copiar. Seleccioná la clave y copiala a mano.';
    this.changeDetectorRef.markForCheck();
  }

  async copiarCodigos(): Promise<void> {
    this.estadoCodigos = await this.copiar(this.textoCodigos())
      ? 'Copiaste los 10 códigos. Pegalos en un lugar seguro, por ejemplo tu gestor de contraseñas.'
      : 'No se pudo copiar. Descargá el archivo .txt o anotalos a mano.';
    this.changeDetectorRef.markForCheck();
  }

  descargarCodigos(): void {
    const url = URL.createObjectURL(new Blob([this.textoCodigos()], { type: 'text/plain;charset=utf-8' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = ARCHIVO_CODIGOS;
    document.body.appendChild(a);
    a.click();
    a.remove();
    URL.revokeObjectURL(url);
    this.estadoCodigos = `Se descargó ${ARCHIVO_CODIGOS}. Guardalo fuera de esta computadora si es compartida.`;
  }

  reingresarClave(): void {
    this.limpiarSegundoFactor();
    this.credentialsValidated = false;
    this.showSistemas = false;
    this.password = '';
    this.error = '';
    this.notaClave = 'Volvé a ingresar tu contraseña. La verificación anterior venció y no se inició ninguna sesión.';
    this.focusStep();
  }

  private async copiar(texto: string): Promise<boolean> {
    try {
      if (!navigator.clipboard?.writeText) return false;
      await navigator.clipboard.writeText(texto);
      return true;
    } catch {
      return false;
    }
  }

  private textoCodigos(): string {
    const hoy = new Date();
    const fecha = `${String(hoy.getDate()).padStart(2, '0')}/${String(hoy.getMonth() + 1).padStart(2, '0')}/${hoy.getFullYear()}`;
    return `Veolia · Códigos de recuperación del doble factor\nCuenta: ${this.email}\nGenerados: ${fecha}\n`
      + `Cada código sirve una sola vez.\n\n${this.codigosRecuperacion.join('\n')}\n`;
  }

  private irSistemas(comprobante: string, nota: LoginComponent['notaSistema']): void {
    this.comprobante = comprobante;
    this.pasoToken = null;
    this.pantallaSf = null;
    this.notaSistema = nota;
    this.error = '';
    this.otpInvalido = false;
    this.showSistemas = true;
    this.focusStep();
  }

  /** T4 step errors: 401 expired step, 429 lockout, 400 wrong/used code, 409 enrolment state. */
  private manejarErrorPaso(err: { status?: number; error?: unknown; headers?: { get(n: string): string | null } }, origen: 'codigo' | 'recuperacion' | 'enrolamiento'): void {
    const cuerpo = (err?.error ?? null) as Partial<SegundoFactorError> | null;
    const mensaje = typeof cuerpo?.message === 'string' && cuerpo.message ? cuerpo.message : '';
    switch (err?.status) {
      case 401:
        this.vencer();
        break;
      case 429: {
        const retry = Number(err.headers?.get('Retry-After'));
        const segundos = typeof cuerpo?.segundosRestantes === 'number' && cuerpo.segundosRestantes > 0
          ? cuerpo.segundosRestantes
          : (Number.isFinite(retry) && retry > 0 ? retry : BLOQUEO_POR_DEFECTO_SEGUNDOS);
        this.bloquear(segundos);
        break;
      }
      case 409:
        if (cuerpo?.codigo === 'YA_ACTIVO') {
          this.irCodigo(mensaje);
        } else if (cuerpo?.codigo === 'ENROLAMIENTO_REQUERIDO') {
          this.irEnrolamiento();
          this.error = mensaje;
        } else if (cuerpo?.codigo === 'ENROLAMIENTO_NO_INICIADO') {
          this.enPaso = 2;
          this.pedirEnrolamiento();
          this.error = mensaje;
        } else {
          this.error = mensaje || 'Error de conexión';
        }
        break;
      case 400:
        this.error = mensaje || (origen === 'recuperacion' ? 'El código de recuperación no es correcto.' : 'El código no es correcto.');
        if (origen !== 'recuperacion') {
          this.otpInvalido = true;
          this.otp?.limpiar();
          this.otp?.enfocar();
        }
        break;
      default:
        this.error = mensaje || 'Error de conexión';
    }
    this.changeDetectorRef.markForCheck();
  }

  private vencer(): void {
    const enrolando = this.enrolFlow;
    this.limpiarSegundoFactor();
    this.enrolFlow = enrolando;
    this.credentialsValidated = false;
    this.pantallaSf = 'vencido';
    this.error = '';
    this.focusStep();
  }

  private bloquear(segundos: number): void {
    this.bloqueoHasta = Date.now() + segundos * 1000;
    this.error = '';
    this.otpInvalido = false;
    this.otp?.limpiar();
    if (this.pantallaSf === 'recuperacion') this.pantallaSf = 'codigo';
    this.detenerBloqueo();
    this.tickBloqueo();
    this.bloqueoTimer = setInterval(() => this.tickBloqueo(), 1000);
    this.focusStep();
  }

  private tickBloqueo(): void {
    const restantes = Math.max(0, Math.ceil((this.bloqueoHasta - Date.now()) / 1000));
    this.segundosBloqueo = restantes;
    if (restantes <= 0) {
      this.detenerBloqueo();
      this.error = 'Ya podés intentar de nuevo. Escribí el código que muestra la app ahora.';
      this.focusStep();
    }
    this.changeDetectorRef.markForCheck();
  }

  private detenerBloqueo(): void {
    if (this.bloqueoTimer !== null) {
      clearInterval(this.bloqueoTimer);
      this.bloqueoTimer = null;
    }
  }

  /** Drops every second-factor secret from memory (tokens, key, QR, recovery codes, T3b pending change token) and the lockout timer. */
  private limpiarSegundoFactor(): void {
    this.pasoToken = null;
    this.comprobante = null;
    this.pantallaSf = null;
    this.enrolFlow = false;
    this.sinSegundoFactor = false;
    this.enPaso = 1;
    this.claveManual = '';
    this.qrPath = '';
    this.qrTamano = 0;
    this.codigosRecuperacion = [];
    this.codigosGuardados = false;
    this.cambioTrasCodigos = null;
    this.codigoRecuperacion = '';
    this.verificando = false;
    this.otpInvalido = false;
    this.notaSistema = null;
    this.estadoClave = '';
    this.estadoCodigos = '';
    this.detenerBloqueo();
    this.segundosBloqueo = 0;
    this.bloqueoHasta = 0;
  }

  ngOnDestroy(): void {
    this.validationVersion++;
    this.limpiarSegundoFactor();
    this.limpiarCambioClave();
    this.password = '';
  }

  selectSistema(idSistema: number): void {
    if (this.loading || !this.credentialsValidated || !this.comprobante) return;
    this.idSistema = idSistema;
    this.login();
  }

  login(): void {
    this.error = '';

    if (this.loading || this.validating) return;

    if (!this.credentialsValidated || !this.comprobante || !this.email || !this.password ||
        !this.sistemas.some(sistema => sistema.SIST_ID === this.idSistema)) {
      this.error = 'Complete todos los campos';
      return;
    }

    if (!this.isValidEmail(this.email)) {
      this.error = 'El email no es válido';
      return;
    }

    this.loading = true;

    this.authService.login({
      correo: this.email,
      pass: this.password,
      idSistema: this.idSistema!,
      segundoFactorToken: this.comprobante
    }).subscribe({
      next: (response: any) => {
        this.loading = false;

        if (response.auth_token) {
          this.limpiarSegundoFactor();
          localStorage.setItem('jwtOken', response.auth_token);
          localStorage.setItem('usuario', JSON.stringify(response.usuario));
          localStorage.setItem('sistema', JSON.stringify(response.sistema));
          // T8 (S6) by mode (superadmin-multisistema S4): the "Control" option lands on its Panel; a
          // normal system lands on Inicio, a superadmin's included.
          const modoSuperAdmin = response.usuario?.esSuperAdmin === true && esOpcionSuperAdmin(response.sistema);
          this.router.navigate([modoSuperAdmin ? RUTA_INICIO_SUPERADMIN : '/']);
        } else {
          this.error = response.message || 'Error en login';
        }
      },
      error: (err: any) => {
        this.loading = false;

        if (err.status === 401 && err.error?.codigo === 'SEGUNDO_FACTOR_REQUERIDO') {
          // T4: the proof expired or was spent; the password must be validated again to start a new step.
          this.onCredentialsChange();
          this.password = '';
          this.error = err.error?.message || 'Complete la verificación en dos pasos para iniciar sesión.';
          this.focusStep();
        } else if (err.status === 401) {
          this.onCredentialsChange();
          this.error = 'Usuario o Pass Incorrecto';
          this.password = '';
          this.focusStep();
        } else if (err.status === 404) {
          this.onCredentialsChange();
          this.error = 'Usuario no existe o inactivo';
          this.email = '';
          this.password = '';
          this.sistemas = [];
          this.idSistema = null;
          this.emailConfirmed = false;
          this.focusStep();
        } else {
          this.error = err.error?.message || 'Error de conexión';
        }
      }
    });
  }
}
