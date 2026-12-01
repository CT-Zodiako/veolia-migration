import { Injectable, inject } from '@angular/core';
import { CanActivate, Router, UrlTree } from '@angular/router';
import { AuthService } from '../services/auth.service';

/**
 * F6 (RF-F6-1, RF-F6-8; odd/tasks/seguridad.md S1, S5): superadmin-only screens are not an AUGE_MENU permission,
 * so no menu assignment grants them. odd/tasks/superadmin-multisistema.md T4 (S4): they open only in superadmin
 * mode (the "Superadministrador" option); anyone else, a superadmin working in a normal system included, is sent
 * to Inicio. Only a UI gate: every superadmin endpoint checks the session token on the server.
 */
@Injectable({ providedIn: 'root' })
export class SuperAdminGuard implements CanActivate {
  private readonly authService = inject(AuthService);
  private readonly router = inject(Router);

  canActivate(): boolean | UrlTree {
    return this.authService.isModoSuperAdmin() ? true : this.router.parseUrl('/');
  }
}
