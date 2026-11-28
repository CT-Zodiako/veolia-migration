import { Injectable, inject } from '@angular/core';
import { CanActivate, Router, UrlTree } from '@angular/router';
import { AuthService } from '../services/auth.service';

/**
 * F6 (RF-F6-1, RF-F6-8; odd/tasks/seguridad.md S1, S5): superadmin-only screens open only when the
 * session carries esSuperAdmin (login response). It is not an AUGE_MENU permission, so no menu
 * assignment grants it, and an admin without the flag is sent to Inicio. Only a UI gate: every
 * superadmin endpoint checks the flag on the server.
 */
@Injectable({ providedIn: 'root' })
export class SuperAdminGuard implements CanActivate {
  private readonly authService = inject(AuthService);
  private readonly router = inject(Router);

  canActivate(): boolean | UrlTree {
    return this.authService.isSuperAdmin() ? true : this.router.parseUrl('/');
  }
}
