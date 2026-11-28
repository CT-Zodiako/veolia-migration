import { Injectable, NgZone, inject } from '@angular/core';
import { HttpBackend, HttpClient, HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthService } from './auth.service';

const INTERVALO_MS = 60_000;
const MINIMO_POR_VISIBILIDAD_MS = 20_000;
const EVENTOS_ACTIVIDAD = ['pointerdown', 'keydown', 'wheel', 'scroll', 'touchstart'] as const;
// Capture so element scrolls (which do not bubble) are seen too; passive so the listeners never delay input.
const OPCIONES_ACTIVIDAD: AddEventListenerOptions = { capture: true, passive: true };

/**
 * odd/tasks/conectados.md T3 (S7): presence heartbeat of the open page.
 * POST api/v1/auth/presencia {activo} on start, every 60 s while a session is open (never on /login nor without
 * a token) and when the tab becomes visible again (at most once per 20 s). activo = the user interacted with a
 * visible page since the previous heartbeat. Started/stopped by LayoutComponent (the authenticated shell) and
 * stopped as soon as logout starts.
 *
 * The request bypasses the HTTP interceptors (HttpClient on HttpBackend, parent decision B): a heartbeat error is
 * silent, never shows the global toast and never ends the session; httpErrorInterceptor would clear it on a 401.
 * A 401/403 stops the heartbeat until the next session (a different token); other errors wait for the next tick.
 * Timer and listeners run outside the Angular zone so the ticks do not trigger change detection.
 */
@Injectable({ providedIn: 'root' })
export class PresenciaService {
  private readonly http = new HttpClient(inject(HttpBackend));
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly zone = inject(NgZone);
  private readonly url = `${environment.apiBaseUrl}/api/v1/auth/presencia`;

  private intervalo: ReturnType<typeof setInterval> | null = null;
  private envio: Subscription | null = null;
  private enCurso = false;
  private huboActividad = false;
  private ultimoEnvio = 0;
  /** Token answered with 401/403: the heartbeat does not start again until the session changes. */
  private tokenRechazado: string | null = null;

  private readonly alInteractuar = (): void => {
    // Throttled by the flag: once marked, further events are ignored until the next heartbeat resets it.
    if (!this.huboActividad && document.visibilityState === 'visible') {
      this.huboActividad = true;
    }
  };

  private readonly alCambiarVisibilidad = (): void => {
    if (document.visibilityState === 'visible' && Date.now() - this.ultimoEnvio >= MINIMO_POR_VISIBILIDAD_MS) {
      this.enviar();
    }
  };

  constructor() {
    this.auth.sesionCerrada$.subscribe(() => this.detener());
  }

  iniciar(): void {
    if (this.intervalo !== null) {
      return;
    }
    const token = this.tokenVigente();
    if (!token || token === this.tokenRechazado) {
      return;
    }
    this.tokenRechazado = null;
    this.zone.runOutsideAngular(() => {
      for (const evento of EVENTOS_ACTIVIDAD) {
        document.addEventListener(evento, this.alInteractuar, OPCIONES_ACTIVIDAD);
      }
      document.addEventListener('visibilitychange', this.alCambiarVisibilidad);
      this.intervalo = setInterval(() => this.enviar(), INTERVALO_MS);
      // Opening the page or logging in is itself use of a visible page.
      this.huboActividad = document.visibilityState === 'visible';
      this.enviar();
    });
  }

  detener(): void {
    if (this.intervalo !== null) {
      clearInterval(this.intervalo);
      this.intervalo = null;
    }
    for (const evento of EVENTOS_ACTIVIDAD) {
      document.removeEventListener(evento, this.alInteractuar, OPCIONES_ACTIVIDAD);
    }
    document.removeEventListener('visibilitychange', this.alCambiarVisibilidad);
    this.envio?.unsubscribe();
    this.envio = null;
    this.enCurso = false;
    this.huboActividad = false;
    this.ultimoEnvio = 0;
  }

  private enviar(): void {
    const token = this.tokenVigente();
    if (!token) {
      this.detener();
      return;
    }
    // One heartbeat at a time: a slow answer never stacks requests.
    if (this.enCurso) {
      return;
    }
    const activo = this.huboActividad;
    this.huboActividad = false;
    this.ultimoEnvio = Date.now();
    this.enCurso = true;
    const headers = new HttpHeaders({ 'Content-Type': 'application/json', 'x-access-token': token });
    this.envio = this.http.post(this.url, { activo }, { headers }).subscribe({
      next: () => (this.enCurso = false),
      complete: () => (this.enCurso = false),
      error: (error: HttpErrorResponse) => {
        this.enCurso = false;
        if (error.status === 401 || error.status === 403) {
          this.tokenRechazado = token;
          this.detener();
        }
      }
    });
  }

  /** The session token, or null on /login or without a session (the heartbeat never runs there). */
  private tokenVigente(): string | null {
    if (this.router.url.startsWith('/login')) {
      return null;
    }
    return this.auth.tokenSesion();
  }
}
