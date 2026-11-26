import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { POLITICA_CLAVE_POR_DEFECTO, PoliticaClaveService } from '../../services/politica-clave.service';

/**
 * F2 "Módulo de Seguridad" (docs/requerimientos-seguridad-accesos.md §4 RF-F2-1..4,
 * odd/tasks/seguridad.md S2): the admin sets the password policy for new passwords. The server
 * checks the caller is an admin (403 otherwise) and enforces the 10-character floor; the
 * checks here only avoid a useless round trip.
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
  error = '';
  success = '';

  constructor(
    private politicaClaveService: PoliticaClaveService,
    private cdr: ChangeDetectorRef
  ) {}

  ngOnInit(): void {
    this.cargando = true;
    this.politicaClaveService.obtenerAdmin().subscribe({
      next: (politica) => {
        this.longitudMinima = politica.longitudMinima;
        this.exigirNumeros = politica.exigirNumeros;
        this.exigirEspecial = politica.exigirEspecial;
        this.longitudMinimaPiso = politica.longitudMinimaPiso;
        this.longitudMinimaTecho = politica.longitudMinimaTecho;
        this.cargando = false;
        this.cdr.markForCheck();
      },
      error: (err: any) => {
        this.cargando = false;
        this.accesoDenegado = err?.status === 403;
        this.error = err?.error?.message || 'No se pudo cargar la política de contraseñas';
        this.cdr.markForCheck();
      }
    });
  }

  guardar(): void {
    this.error = '';
    this.success = '';

    const longitud = this.longitudMinima;
    if (longitud === null || longitud === undefined || !Number.isFinite(Number(longitud)) || Number(longitud) < this.longitudMinimaPiso) {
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
