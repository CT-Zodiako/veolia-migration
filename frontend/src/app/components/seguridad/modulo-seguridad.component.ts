import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClave, PoliticaClaveParametros, PoliticaClaveService } from '../../services/politica-clave.service';

/**
 * F2 "Módulo de Seguridad" (docs/requerimientos-seguridad-accesos.md §4 RF-F2-1..4,
 * odd/tasks/seguridad.md S2): sets the password policy for new passwords. Since T9 (S2, S6) the screen
 * belongs to the Superadministrador section: the server checks the caller is an active superadmin
 * (403 otherwise, admins included) and enforces the limits; the checks here only avoid a useless round trip.
 * odd/tasks/politica-clave-parametrizable.md S1-S4, S7: minimum length (10..72), minimum numbers and minimum
 * special characters (0 or more, their sum not above the length) and failed attempts before the lockout (1..10),
 * with the server messages.
 */
@Component({
  selector: 'app-modulo-seguridad',
  standalone: true,
  imports: [CommonModule, FormsModule, ...CommonPrimeNgModules],
  templateUrl: './modulo-seguridad.component.html',
  styleUrls: ['./modulo-seguridad.component.css']
})
export class ModuloSeguridadComponent implements OnInit {
  longitudMinima: number | null = POLITICA_CLAVE_POR_DEFECTO.longitudMinima;
  minimoNumeros: number | null = POLITICA_CLAVE_POR_DEFECTO.minimoNumeros;
  minimoEspeciales: number | null = POLITICA_CLAVE_POR_DEFECTO.minimoEspeciales;
  intentosBloqueo: number | null = POLITICA_CLAVE_POR_DEFECTO.intentosBloqueo;
  longitudMinimaPiso = POLITICA_CLAVE_POR_DEFECTO.longitudMinimaPiso;
  longitudMinimaTecho = POLITICA_CLAVE_POR_DEFECTO.longitudMinimaTecho;
  intentosBloqueoMinimo = POLITICA_CLAVE_POR_DEFECTO.intentosBloqueoMinimo;
  intentosBloqueoMaximo = POLITICA_CLAVE_POR_DEFECTO.intentosBloqueoMaximo;
  readonly porDefecto = POLITICA_CLAVE_POR_DEFECTO;

  cargando = false;
  guardando = false;
  accesoDenegado = false;
  // T2b (L9 R3-001/R4-001): true after a non-403 load failure. The form keeps placeholder values the
  // server never sent, so Guardar stays disabled until a retry loads the real policy.
  cargaFallida = false;
  private cargada = false;
  error = '';
  success = '';

  /** Guardar only when the values on screen came from the server. */
  get puedeGuardar(): boolean {
    return this.cargada && !this.cargando && !this.guardando && !this.accesoDenegado;
  }

  constructor(
    private politicaClaveService: PoliticaClaveService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.cargar();
  }

  /** Loads the active policy; also the retry action after a failed load. */
  cargar(): void {
    this.cargando = true;
    this.cargada = false;
    this.cargaFallida = false;
    this.error = '';
    this.success = '';
    this.politicaClaveService.obtenerAdmin().subscribe({
      next: (politica) => {
        this.mostrar(politica);
        this.longitudMinimaPiso = politica.longitudMinimaPiso;
        this.longitudMinimaTecho = politica.longitudMinimaTecho;
        this.intentosBloqueoMinimo = politica.intentosBloqueoMinimo;
        this.intentosBloqueoMaximo = politica.intentosBloqueoMaximo;
        this.cargando = false;
        this.cargada = true;
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.cargando = false;
        this.accesoDenegado = err?.status === 403;
        this.cargaFallida = !this.accesoDenegado;
        this.error = (typeof err?.error?.message === 'string' && err.error.message) || 'No se pudo cargar la política de contraseñas';
        this.cdr.markForCheck();
      }
    });
  }

  guardar(): void {
    if (!this.puedeGuardar) {
      return;
    }

    this.error = '';
    this.success = '';

    const parametros = this.validar();
    if (typeof parametros === 'string') {
      this.error = parametros;
      return;
    }

    this.guardando = true;
    this.politicaClaveService.guardar(parametros).subscribe({
      next: (respuesta) => {
        this.guardando = false;
        this.mostrar(respuesta.politica);
        this.success = respuesta.message;
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.guardando = false;
        this.accesoDenegado = err?.status === 403;
        this.error = err?.error?.message || 'No se pudo guardar la política de contraseñas';
        this.cdr.markForCheck();
      }
    });
  }

  private mostrar(politica: PoliticaClave): void {
    this.longitudMinima = politica.longitudMinima;
    this.minimoNumeros = politica.minimoNumeros;
    this.minimoEspeciales = politica.minimoEspeciales;
    this.intentosBloqueo = politica.intentosBloqueo;
  }

  /** S7, in the server order (length, numbers, specials, their sum, attempts): the parameters, or the server message. */
  private validar(): PoliticaClaveParametros | string {
    const valores = [this.longitudMinima, this.minimoNumeros, this.minimoEspeciales, this.intentosBloqueo];
    if (valores.some((valor) => valor === null || valor === undefined || !Number.isFinite(Number(valor)))) {
      // Same message as the backend for a missing field (T2b, L9 R2).
      return 'Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo';
    }

    const [longitudMinima, minimoNumeros, minimoEspeciales, intentosBloqueo] = valores.map(Number);
    if (longitudMinima < this.longitudMinimaPiso) return `La longitud mínima no puede ser menor a ${this.longitudMinimaPiso} caracteres`;
    if (longitudMinima > this.longitudMinimaTecho) return `La longitud mínima no puede ser mayor a ${this.longitudMinimaTecho} caracteres`;
    if (!Number.isInteger(longitudMinima)) return 'La longitud mínima debe ser un número entero';
    if (minimoNumeros < 0) return 'El mínimo de números no puede ser negativo';
    if (!Number.isInteger(minimoNumeros)) return 'El mínimo de números debe ser un número entero';
    if (minimoEspeciales < 0) return 'El mínimo de caracteres especiales no puede ser negativo';
    if (!Number.isInteger(minimoEspeciales)) return 'El mínimo de caracteres especiales debe ser un número entero';
    if (minimoNumeros + minimoEspeciales > longitudMinima) {
      return `La suma del mínimo de números (${minimoNumeros}) y de caracteres especiales (${minimoEspeciales}) no puede ser mayor a la longitud mínima (${longitudMinima})`;
    }
    if (intentosBloqueo < this.intentosBloqueoMinimo || intentosBloqueo > this.intentosBloqueoMaximo) {
      return `Los intentos fallidos antes del bloqueo deben estar entre ${this.intentosBloqueoMinimo} y ${this.intentosBloqueoMaximo}`;
    }
    if (!Number.isInteger(intentosBloqueo)) return 'Los intentos fallidos antes del bloqueo deben ser un número entero';

    return { longitudMinima, minimoNumeros, minimoEspeciales, intentosBloqueo };
  }
}
