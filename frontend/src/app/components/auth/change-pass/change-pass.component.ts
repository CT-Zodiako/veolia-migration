import { Component, OnInit } from '@angular/core';
import { Router } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { CommonModule } from '@angular/common';
import { CommonPrimeNgModules } from '../../../shared/primeng-imports';
import { AuthService } from '../../../services/auth.service';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveService, mensajeRechazoClave } from '../../../services/politica-clave.service';
import { PasswordStrengthComponent } from '../../shared/password-strength.component';

@Component({
  selector: 'app-change-pass',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules, PasswordStrengthComponent],
  templateUrl: './change-pass.component.html',
  styleUrls: ['./change-pass.component.css']
})
export class ChangePassComponent implements OnInit {
  oldPass = '';
  newPass = '';
  confirmPass = '';
  error = '';
  success = '';
  loading = false;
  // F2 (RF-F2-6): active policy; the doc defaults stay as a visual hint if it cannot be read.
  politica: PoliticaClave = POLITICA_CLAVE_POR_DEFECTO;
  // T2b (L9 R4-002/R3-003): the form only blocks client-side with a policy the server actually sent;
  // without it the request goes out and the server's 400 message is shown (the server is the authority).
  politicaCargada = false;

  constructor(
    private authService: AuthService,
    private router: Router,
    private politicaClaveService: PoliticaClaveService
  ) {}

  ngOnInit(): void {
    this.politicaClaveService.obtenerVigente().subscribe({
      next: (politica) => {
        this.politica = politica;
        this.politicaCargada = true;
      },
      error: () => {
        this.politica = POLITICA_CLAVE_POR_DEFECTO;
        this.politicaCargada = false;
      }
    });
  }

  changePassword(): void {
    this.oldPass = this.oldPass?.trim() ?? '';
    this.newPass = this.newPass?.trim() ?? '';
    this.confirmPass = this.confirmPass?.trim() ?? '';

    if (!this.oldPass || !this.newPass || !this.confirmPass) {
      this.error = 'Todos los campos son obligatorios';
      return;
    }

    if (this.newPass !== this.confirmPass) {
      this.error = 'El campo de "Nueva Clave" y "Confirmar Nueva Clave" no son iguales';
      return;
    }

    // F2 (RF-F2-6/8): same rules and message as the server, before sending (only with the loaded policy).
    const rechazo = this.politicaCargada ? mensajeRechazoClave(this.newPass, this.politica) : null;
    if (rechazo) {
      this.error = rechazo;
      return;
    }

    this.loading = true;
    this.error = '';
    this.success = '';

    this.authService.changePass(this.oldPass, this.newPass, this.confirmPass).subscribe({
      next: (response) => {
        this.loading = false;

        if (response.status === 200) {
          // Legacy AuthService.js:134.
          this.success = 'Clave cambiada';
          // Paridad AS-IS: el viejo limpia localStorage tras cambio exitoso.
          setTimeout(() => {
            localStorage.removeItem('jwtOken');
            localStorage.removeItem('usuario');
            localStorage.removeItem('sistema');
            this.router.navigate(['/login']);
          }, 2000);
        } else {
          this.error = response.msg || 'Error al cambiar contraseña';
        }
      },
      error: (err) => {
        this.loading = false;

        // El backend devuelve { status, response, msg } con HTTP 400 (política F2), 403 o 500.
        if (err.status === 403) {
          this.error = err.error?.msg || 'Clave Actual Erronea';
          this.oldPass = '';
        } else {
          this.error = err.error?.msg || err.error?.message || 'Error de conexión';
        }
      }
    });
  }
}
