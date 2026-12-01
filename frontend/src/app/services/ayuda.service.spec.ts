import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AyudaService } from './ayuda.service';
import { AuthService } from './auth.service';
import { NotificationService } from './notification.service';
import { ArticuloDocumentacion, DOCUMENTACION_ARTICULOS } from './documentacion';

// RT-5: the documentation a session sees depends on its mode (seguridad.md S6, exclusive profile, superseded by
// superadmin-multisistema.md S2-S5). Sin audiencia = sesiones en un sistema normal; 'todos' = cualquier sesión;
// 'superadmin' = solo el modo Superadministrador.
// odd/tasks/superadmin-multisistema.md T4 (S4): keyed on the session mode — a superadmin working in a normal system
// reads the normal help, like any user there.

const ARTICULOS: ArticuloDocumentacion[] = [
  { categoria: 'Primeros pasos', titulo: 'Ingresar al sistema', contenido: 'a' },
  { categoria: 'Seguridad', titulo: 'Activar el doble factor', contenido: 'b', audiencia: 'todos' },
  { categoria: 'Superadministrador', titulo: 'Consultar los logs de acceso', contenido: 'c', audiencia: 'superadmin' },
  { categoria: 'Preguntas frecuentes', titulo: '¿Cómo recupero mi contraseña?', contenido: 'd' },
  { categoria: 'Preguntas frecuentes', titulo: '¿Qué hago si perdí el celular?', contenido: 'e', audiencia: 'todos' }
];

function crear(modoSuperAdmin: { valor: boolean }, esSuperAdmin = modoSuperAdmin.valor) {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: DOCUMENTACION_ARTICULOS, useValue: ARTICULOS },
      { provide: NotificationService, useValue: { info: vi.fn() } },
      { provide: AuthService, useValue: { isSuperAdmin: vi.fn(() => esSuperAdmin), isModoSuperAdmin: vi.fn(() => modoSuperAdmin.valor) } }
    ]
  });
  return TestBed.inject(AyudaService);
}

const titulos = (lista: ArticuloDocumentacion[]) => lista.map(a => a.titulo);

describe('AyudaService: documentación por perfil', () => {
  it('gives a superadmin only the articles for superadmins or for everyone, with slugs', () => {
    const servicio = crear({ valor: true });
    expect(titulos(servicio.articulosDocumentacion)).toEqual([
      'Activar el doble factor',
      'Consultar los logs de acceso',
      '¿Qué hago si perdí el celular?'
    ]);
    expect(servicio.capitulosDocumentacion.map(c => c.categoria)).toEqual(['Seguridad', 'Superadministrador', 'Preguntas frecuentes']);
    expect(servicio.articulosDocumentacion[1].slug).toBe('consultar-los-logs-de-acceso');
  });

  it('never gives the Superadministrador articles to any other session', () => {
    const servicio = crear({ valor: false });
    expect(titulos(servicio.articulosDocumentacion)).toEqual([
      'Ingresar al sistema',
      'Activar el doble factor',
      '¿Cómo recupero mi contraseña?',
      '¿Qué hago si perdí el celular?'
    ]);
    expect(servicio.capitulosDocumentacion.map(c => c.categoria)).toEqual(['Primeros pasos', 'Seguridad', 'Preguntas frecuentes']);
  });

  it('gives a superadmin working in a normal system the normal articles, without the Superadministrador ones', () => {
    const servicio = crear({ valor: false }, true);
    expect(titulos(servicio.articulosDocumentacion)).toEqual([
      'Ingresar al sistema',
      'Activar el doble factor',
      '¿Cómo recupero mi contraseña?',
      '¿Qué hago si perdí el celular?'
    ]);
    expect(servicio.esPerfilSuperAdmin()).toBe(false);
  });

  it('follows a profile change in the same session (e.g. own superadmin revocation)', () => {
    const perfil = { valor: true };
    const servicio = crear(perfil);
    expect(titulos(servicio.articulosDocumentacion)).toContain('Consultar los logs de acceso');
    perfil.valor = false;
    expect(titulos(servicio.articulosDocumentacion)).not.toContain('Consultar los logs de acceso');
    expect(titulos(servicio.articulosDocumentacion)).toContain('Ingresar al sistema');
  });
});
