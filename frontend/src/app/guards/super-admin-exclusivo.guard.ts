import { Injectable, inject } from '@angular/core';
import { ActivatedRouteSnapshot, CanActivateChild, Router, UrlTree } from '@angular/router';
import { AuthService } from '../services/auth.service';

/** odd/tasks/seguridad.md T8, S6: landing page of the superadmin profile (Panel of the Superadministrador section). */
export const RUTA_INICIO_SUPERADMIN = '/panel';

/**
 * Child paths of the authenticated shell a superadmin may open: the Superadministrador section (T9: Módulo de
 * Seguridad included), the own password change of the profile menu and the Centro de documentación (RT-5: static
 * content, no API call; AyudaService shows a superadmin only Seguridad and Superadministrador articles). Mirrors the
 * API allowlist ([PermitirSuperAdmin], commit 7769734; T9 seguridad/politicaClave GET/PUT).
 * odd/tasks/apikeys.md T4 (S1): Llaves de API of APItarifasOCI (api/v1/auth/apikeys).
 */
export const RUTAS_SUPERADMIN: ReadonlySet<string> = new Set([
  'panel',
  'logs-acceso',
  'auditoria',
  'superadministradores',
  'seguridad',
  'llaves-api',
  'cambiar-clave',
  'documentacion'
]);

/**
 * odd/tasks/seguridad.md T8, S6 (user, verbatim): "los super admin solo ven tod la parte suepr admin no peuden ve
 * nada mas dle sitema"; "Menú + API: perfil exclusivo de verdad". Applied as canActivateChild on the authenticated
 * shell, so a superadmin typing any other URL (Inicio, /usuarios, /suministros/..., unknown paths via '**') lands
 * on /panel. Non-superadmins pass unchanged. Only a UI gate: the API answers 403 to a superadmin on every other
 * endpoint.
 */
@Injectable({ providedIn: 'root' })
export class SuperAdminExclusivoGuard implements CanActivateChild {
  private readonly authService = inject(AuthService);
  private readonly router = inject(Router);

  canActivateChild(childRoute: ActivatedRouteSnapshot): boolean | UrlTree {
    if (!this.authService.isSuperAdmin() || RUTAS_SUPERADMIN.has(childRoute.routeConfig?.path ?? '')) {
      return true;
    }
    return this.router.parseUrl(RUTA_INICIO_SUPERADMIN);
  }
}
