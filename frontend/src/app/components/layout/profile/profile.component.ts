import { Component, ElementRef, HostListener, ViewChild, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { CommonModule } from '@angular/common';
import { CommonPrimeNgModules } from '../../../shared/primeng-imports';
import { AuthService } from '../../../services/auth.service';
import { AuthState } from '../../../state';

@Component({
  selector: 'app-profile',
  standalone: true,
  imports: [CommonModule, ...CommonPrimeNgModules],
  templateUrl: './profile.component.html',
  styleUrls: ['./profile.component.css']
})
export class ProfileComponent {
  // A signal, so closing the menu from a document listener or code re-renders under zoneless change detection.
  readonly showDropdown = signal(false);
  @ViewChild('trigger') private trigger?: ElementRef<HTMLButtonElement>;

  // Inyección moderna
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly authService = inject(AuthService);
  private readonly authState = inject(AuthState);
  private readonly router = inject(Router);

  // Signals directos para el template
  readonly userName = this.authState.userFullName;
  readonly user = this.authState.user;
  readonly nombre = computed(() => this.user()?.SISU_NOMBRE || 'Usuario');
  readonly inicial = computed(() => this.nombre().charAt(0).toUpperCase());

  toggleDropdown(): void {
    this.showDropdown.update((abierto) => !abierto);
  }

  // A click anywhere outside the menu closes it; clicks on its button or panel keep their own handling.
  @HostListener('document:click', ['$event'])
  cerrarAlHacerClicFuera(event: MouseEvent): void {
    if (this.showDropdown() && !this.host.nativeElement.contains(event.target as Node)) {
      this.showDropdown.set(false);
    }
  }

  @HostListener('document:keydown.escape')
  cerrarConEscape(): void {
    if (!this.showDropdown()) return;
    this.showDropdown.set(false);
    this.trigger?.nativeElement.focus();
  }

  logout(): void {
    const token = localStorage.getItem('jwtOken');
    if (token) {
      this.authService.logout(token).subscribe({
        next: () => this.clearSession(),
        error: () => this.clearSession()
      });
    } else {
      this.clearSession();
    }
  }

  private clearSession(): void {
    this.authState.clearSession();
    localStorage.removeItem('jwtOken');
    localStorage.removeItem('usuario');
    localStorage.removeItem('sistema');
    this.router.navigate(['/login']);
  }

  goToChangePass(): void {
    this.showDropdown.set(false);
    this.router.navigate(['/cambiar-clave']);
  }
}
