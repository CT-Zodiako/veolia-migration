import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClaveService } from '../../services/politica-clave.service';

/**
 * F2 "Módulo de Seguridad" (docs/requerimientos-seguridad-accesos.md §4 RF-F2-1..4,
 * odd/tasks/seguridad.md S2): sets the password policy for new passwords. Since T9 (S2, S6) the screen
 * belongs to the Superadministrador section: the server checks the caller is an active superadmin
 * (403 otherwise, admins included) and enforces the 10-character floor; the checks here only avoid a
 * useless round trip.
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
  exigirNumeros = POLITICA_CLAVE_POR_DEFECTO.exigirNumeros;
  exigirEspecial = POLITICA_CLAVE_POR_DEFECTO.exigirEspecial;
  longitudMinimaPiso = POLITICA_CLAVE_POR_DEFECTO.longitudMinimaPiso;
  longitudMinimaTecho = POLITICA_CLAVE_POR_DEFECTO.longitudMinimaTecho;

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
        this.longitudMinima = politica.longitudMinima;
        this.exigirNumeros = politica.exigirNumeros;
        this.exigirEspecial = politica.exigirEspecial;
        this.longitudMinimaPiso = politica.longitudMinimaPiso;
        this.longitudMinimaTecho = politica.longitudMinimaTecho;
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

    const longitud = this.longitudMinima;
    if (longitud === null || longitud === undefined || !Number.isFinite(Number(longitud))) {
      // Same message as the backend for a missing field (T2b, L9 R2).
      this.error = 'Debe indicar longitudMinima, exigirNumeros y exigirEspecial';
      return;
    }
    if (Number(longitud) < this.longitudMinimaPiso) {
      this.error = `La longitud mínima no puede ser menor a ${this.longitudMinimaPiso} caracteres`;
      return;
    }
    if (Number(longitud) > this.longitudMinimaTecho) {
      this.error = `La longitud mínima no puede ser mayor a ${this.longitudMinimaTecho} caracteres`;
      return;
    }
    if (!Number.isInteger(Number(longitud))) {
      this.error = 'La longitud mínima debe ser un número entero';
      return;
    }

    this.guardando = true;
    this.politicaClaveService
      .guardar({ longitudMinima: Number(longitud), exigirNumeros: this.exigirNumeros, exigirEspecial: this.exigirEspecial })
      .subscribe({
        next: (respuesta) => {
          this.guardando = false;
          this.longitudMinima = respuesta.politica.longitudMinima;
          this.exigirNumeros = respuesta.politica.exigirNumeros;
          this.exigirEspecial = respuesta.politica.exigirEspecial;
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
}
