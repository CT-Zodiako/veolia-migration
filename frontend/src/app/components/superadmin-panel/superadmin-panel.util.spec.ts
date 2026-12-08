import {
  construirMapa,
  esValorOculto,
  etiquetaEventoAcceso,
  etiquetaRango,
  fCorta,
  fLarga,
  hace,
  inicioCalendario,
  nivelDe,
  rangoRapido,
  rangoRapidoDe,
  retencionDe,
  textoComparacion,
  validarConsulta,
  variacion
} from './superadmin-panel.util';
import { PanelCalendario } from '../../services/superadmin-panel.service';

// odd/tasks/superadmin-panel.md T3 (S2 cards, S3 heatmap, S5 artboard 03): period math, card variation
// text and the 53 x 7 calendar heatmap, as pure functions over the API contract (PanelController.cs).

const HOY = '2026-11-26'; // jueves

describe('quick ranges (S5: Hoy / Últimos 7 días / Últimos 30 días / Este mes)', () => {
  it.each([
    ['hoy', '2026-11-26', '2026-11-26'],
    ['7d', '2026-11-20', '2026-11-26'],
    ['30d', '2026-10-28', '2026-11-26'],
    ['mes', '2026-11-01', '2026-11-26']
  ] as const)('%s is %s .. %s', (clave, desde, hasta) => {
    expect(rangoRapido(clave, HOY)).toEqual({ desde, hasta });
    expect(rangoRapidoDe(desde, hasta, HOY)).toBe(clave);
  });

  it('a custom range is no quick range', () => {
    expect(rangoRapidoDe('2026-11-02', '2026-11-20', HOY)).toBe('');
  });

  it('on the 1st "Este mes" is today only and "Hoy" wins', () => {
    expect(rangoRapido('mes', '2026-12-01')).toEqual({ desde: '2026-12-01', hasta: '2026-12-01' });
    expect(rangoRapidoDe('2026-12-01', '2026-12-01', '2026-12-01')).toBe('hoy');
  });
});

describe('retention and validation', () => {
  it('keeps 12 months, clamping 29 February', () => {
    expect(retencionDe(HOY)).toBe('2025-11-26');
    expect(retencionDe('2028-02-29')).toBe('2027-02-28');
  });

  const base = { desde: '2026-11-20', hasta: HOY, horaDesde: 0, horaHasta: 23 };
  it.each([
    [{ ...base, desde: '' }, 'Elija la fecha inicial y la final.'],
    [{ ...base, desde: '2025-11-25' }, 'El registro de accesos guarda 12 meses: elija una fecha desde el mié 26 nov 2025.'],
    [{ ...base, hasta: '2026-11-27' }, 'La fecha final no puede ser posterior a hoy.'],
    [{ ...base, desde: '2026-11-21', hasta: '2026-11-20' }, 'La fecha inicial debe ser anterior o igual a la final.'],
    [{ ...base, desde: '2026-08-26' }, 'El rango máximo es de 92 días.'],
    [{ ...base, horaDesde: 14, horaHasta: 8 }, 'La hora inicial debe ser anterior o igual a la final.']
  ])('rejects %o', (consulta, mensaje) => {
    expect(validarConsulta(consulta, HOY, '2025-11-26')).toBe(mensaje);
  });

  it('accepts 92 days and the retention day', () => {
    expect(validarConsulta({ ...base, desde: '2026-08-27' }, HOY, '2025-11-26')).toBe('');
    expect(validarConsulta({ ...base, desde: '2025-11-26', hasta: '2026-01-31' }, HOY, '2025-11-26')).toBe('');
  });
});

describe('card variation (S2)', () => {
  it('shows the signed rounded percent, green when the change is good', () => {
    expect(variacion(10, 8, 25, true)).toEqual({ texto: '+25 %', clase: 'good', flecha: 'up' });
    expect(variacion(6, 8, -25, true)).toEqual({ texto: '−25 %', clase: 'bad', flecha: 'dn' });
    expect(variacion(5, 8, -38, false)).toEqual({ texto: '−38 %', clase: 'good', flecha: 'dn' });
    expect(variacion(9, 8, 13, false)).toEqual({ texto: '+13 %', clase: 'bad', flecha: 'up' });
  });

  it('is neutral for audit changes and "Sin cambio" at 0 %', () => {
    expect(variacion(9, 8, 13, null)).toEqual({ texto: '+13 %', clase: '', flecha: 'up' });
    expect(variacion(3, 3, 0, true)).toEqual({ texto: 'Sin cambio', clase: '', flecha: null });
  });

  it('says why there is no percent', () => {
    expect(variacion(4, null, null, true)).toEqual({ texto: 'Sin datos del período anterior', clase: 'nd', flecha: null });
    expect(variacion(0, 0, null, true)).toEqual({ texto: 'Sin cambio', clase: 'nd', flecha: null });
    expect(variacion(4, 0, null, true)).toEqual({ texto: 'Antes: 0', clase: 'nd', flecha: null });
  });

  it('names the compared period with its figure', () => {
    expect(textoComparacion(12, { dias: 7, soloHoy: false }, { desde: '2026-11-13T00:00:00' }, '2026-11-26T10:42:10')).toBe('vs. los 7 días anteriores (12)');
    expect(textoComparacion(3, { dias: 1, soloHoy: false }, { desde: '2026-11-15T00:00:00' }, '2026-11-26T10:42:10')).toBe('vs. el día anterior (3)');
    expect(textoComparacion(5, { dias: 1, soloHoy: true }, { desde: '2026-11-19T00:00:00' }, '2026-11-26T10:42:10')).toBe('vs. jue 19 nov hasta las 10:42 (5)');
    expect(textoComparacion(0, { dias: 7, soloHoy: false }, { desde: '2026-11-13T00:00:00' }, '2026-11-26T10:42:10')).toBe('');
    expect(textoComparacion(null, { dias: 7, soloHoy: false }, null, '2026-11-26T10:42:10')).toBe('');
  });
});

describe('heatmap (S3: 53 weeks x 7 days)', () => {
  function calendario(): PanelCalendario {
    const dias = [];
    for (let d = new Date(2025, 10, 24); d <= new Date(2026, 10, 26); d.setDate(d.getDate() + 1)) {
      const fecha = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
      const fuera = fecha < '2025-11-26';
      dias.push({ fecha, ingresos: fuera ? 0 : fecha === '2026-11-16' ? 40 : fecha === '2026-11-17' ? 1 : fecha === '2026-11-18' ? 20 : 0, fueraDeRetencion: fuera });
    }
    return { inicio: '2025-11-24', fin: HOY, retencion: '2025-11-26', semanas: 53, sistema: null, tipoUsuario: 'todos', total: 61, maximo: 40, dias };
  }

  it('starts on the Monday 52 weeks before the current week', () => {
    expect(inicioCalendario(HOY)).toBe('2025-11-24');
    expect(inicioCalendario('2026-11-23')).toBe('2025-11-24');
    expect(inicioCalendario('2026-11-29')).toBe('2025-11-24');
  });

  it('lays 371 cells by week column and weekday row, flagging retention and future days', () => {
    const mapa = construirMapa(calendario());
    expect(mapa.celdas).toHaveLength(371);
    expect(mapa.celdas[0]).toMatchObject({ fecha: '2025-11-24', semana: 0, dia: 0, fuera: true, futuro: false });
    expect(mapa.celdas[2]).toMatchObject({ fecha: '2025-11-26', fuera: false });
    expect(mapa.celdas[367]).toMatchObject({ fecha: HOY, semana: 52, dia: 3, futuro: false, hoy: true });
    expect(mapa.celdas[368]).toMatchObject({ fecha: '2026-11-27', futuro: true });
    expect(mapa.celdas[370]).toMatchObject({ fecha: '2026-11-29', semana: 52, dia: 6, futuro: true });
    expect(mapa.maximo).toBe(40);
    expect(mapa.total).toBe(61);
  });

  it('colors 5 levels by daily logins against the busiest day', () => {
    const porFecha = new Map(construirMapa(calendario()).celdas.map((c) => [c.fecha, c.nivel]));
    expect(porFecha.get('2026-11-16')).toBe(4);
    expect(porFecha.get('2026-11-18')).toBe(3);
    expect(porFecha.get('2026-11-17')).toBe(1);
    expect(porFecha.get('2026-11-19')).toBe(0);
    expect(nivelDe(0, 0)).toBe(0);
    expect(nivelDe(9, 40)).toBe(1);
    expect(nivelDe(10, 40)).toBe(2);
  });

  it('labels months where they start, dropping a first month shorter than 3 weeks', () => {
    const meses = construirMapa(calendario()).meses;
    expect(meses[0]).toEqual({ etiqueta: 'dic', semana: 1 });
    expect(meses.map((m) => m.etiqueta)).toEqual(['dic', 'ene', 'feb', 'mar', 'abr', 'may', 'jun', 'jul', 'ago', 'sep', 'oct', 'nov']);
  });
});

describe('texts', () => {
  it('formats days like the artboard', () => {
    expect(fCorta('2026-11-16')).toBe('lun 16 nov 2026');
    expect(fLarga('2026-11-16')).toBe('lunes 16 de noviembre de 2026');
  });

  it('describes the range with system, user type and hours', () => {
    const consulta = { desde: '2026-11-20', hasta: HOY, horaDesde: 0, horaHasta: 23, sistema: null, tipoUsuario: 'todos' as const };
    expect(etiquetaRango(consulta, null, HOY, '10:42')).toBe('Todos los sistemas · Del 20 al 26 de noviembre de 2026');
    expect(etiquetaRango({ ...consulta, desde: '2026-10-28', sistema: 1, tipoUsuario: 'superadmin', horaDesde: 7, horaHasta: 17 }, 'VEO-Regulator', HOY, '10:42'))
      .toBe('VEO-Regulator · superadministradores · Del 28 de octubre al 26 de noviembre de 2026, de 07:00 a 17:59');
    expect(etiquetaRango({ ...consulta, desde: HOY, tipoUsuario: 'normal' }, null, HOY, '10:42')).toBe('Todos los sistemas · sin perfil superadmin · Hoy hasta las 10:42');
    expect(etiquetaRango({ ...consulta, desde: '2026-11-16', hasta: '2026-11-16' }, null, HOY, '10:42')).toBe('Todos los sistemas · El lunes 16 de noviembre de 2026');
  });

  it('says how long ago an event happened', () => {
    const ahora = '2026-11-26T10:42:00';
    expect(hace('2026-11-26T10:41:40', ahora)).toBe('hace un momento');
    expect(hace('2026-11-26T10:30:00', ahora)).toBe('hace 12 min');
    expect(hace('2026-11-26T08:30:00', ahora)).toBe('hace 2 horas');
    expect(hace('2026-11-26T09:30:00', ahora)).toBe('hace 1 hora');
    expect(hace('2026-11-25T17:05:00', ahora)).toBe('ayer, 17:05');
    expect(hace('2026-11-16T09:03:00', ahora)).toBe('lun 16 nov, 09:03');
  });

  // conectados L11: every access event code (LogAccesoEventos) has a Spanish label; unknown codes stay readable.
  it.each([
    ['LOGIN', 'Ingreso'],
    ['LOGOUT', 'Salida'],
    ['SEGUNDO_FACTOR', 'Código de doble factor'],
    ['SEGUNDO_FACTOR_ACTIVADO', 'Doble factor activado'],
    ['SEGUNDO_FACTOR_DESACTIVADO', 'Doble factor desactivado'],
    ['SEGUNDO_FACTOR_RESTABLECIDO', 'Doble factor restablecido'],
    ['CODIGOS_REGENERADOS', 'Códigos de recuperación regenerados'],
    ['CODIGO_RECUPERACION', 'Código de recuperación usado'],
    ['BLOQUEO_SEGUNDO_FACTOR', 'Bloqueo por códigos fallidos'],
    // odd/tasks/politica-clave-parametrizable.md T2 (S4): same label as LogAccesoEventos.Etiqueta.
    ['BLOQUEO_CUENTA', 'Cuenta bloqueada por contraseñas fallidas'],
    // T3 (S6): same label as LogAccesoEventos.Etiqueta.
    ['CAMBIO_CLAVE_OBLIGATORIO', 'Cambio obligatorio de contraseña']
  ])('labels the access event %s as "%s"', (evento, etiqueta) => {
    expect(etiquetaEventoAcceso(evento)).toBe(etiqueta);
  });

  it('labels an unknown access event in readable words, never the raw code', () => {
    expect(etiquetaEventoAcceso('EVENTO_NUEVO')).toBe('Evento nuevo');
    expect(etiquetaEventoAcceso('')).toBe('Evento');
    expect(etiquetaEventoAcceso(null)).toBe('Evento');
  });

  it('hides password values whatever the stored value', () => {
    expect(esValorOculto({ tipo: 'CLAVE_CAMBIADA', campo: 'Clave' })).toBe(true);
    expect(esValorOculto({ tipo: 'CLAVE_RESTABLECIDA', campo: 'x' })).toBe(true);
    expect(esValorOculto({ tipo: 'USUARIO_MODIFICADO', campo: 'contraseña' })).toBe(true);
    expect(esValorOculto({ tipo: 'USUARIO_MODIFICADO', campo: 'Nombre' })).toBe(false);
  });
});
