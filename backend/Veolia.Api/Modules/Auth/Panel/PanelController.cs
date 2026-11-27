using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Modules.Auth.Panel;

/// <summary>
/// Superadmin panel read API (odd/tasks/superadmin-panel.md T2, S1-S3, S5; artboard
/// design/superadmin-panel/03-tablero-referencia.html). Read only (GET); every route checks the superadmin
/// flag server-side first (403 for anyone else, fail-closed), then parses the parameters (400 with a message,
/// nothing read). The paged lists are the existing <c>GET api/v1/auth/logsAcceso</c> and
/// <c>GET api/v1/auth/auditoria</c> (extended with the panel filters).
/// <para>
/// Dates are the stored wall-clock values (as in Logs de acceso): days <c>AAAA-MM-DD</c>, date-times
/// <c>AAAA-MM-DDTHH:mm:ss</c>. Period parameters (resumen, sistemas, usuarios, motivos, actividad):
/// <c>desde</c>, <c>hasta</c> (required, inclusive, at most 92 days, not before the 12-month retention, not
/// after today, desde not after hasta), <c>horaDesde</c>/<c>horaHasta</c> (0-23, optional), <c>sistema</c> (SIST_ID, optional),
/// <c>tipoUsuario</c> (todos | superadmin | normal, default todos). Audit figures ignore sistema/tipoUsuario.
/// </para>
/// <para>
/// Every response also carries <c>degradado</c> (boolean, T2b): true when a security script is not applied
/// (ORA-00942 / ORA-00904) and the affected figures are zeros/empty instead of real data.
/// </para>
/// <para>Routes and response fields (JSON):</para>
/// <list type="bullet">
/// <item><c>GET resumen</c> → periodo {desde, hasta, dias, horaDesde, horaHasta, sistema, tipoUsuario, soloHoy},
/// anterior {desde, hastaExclusivo, dias} | null, generado, retencion,
/// ingresos {total, anterior, variacionPct, hoy, ultimos7Dias},
/// fallidos {total, anterior, variacionPct, motivoPrincipal {motivo, etiqueta, cantidad} | null},
/// usuariosActivos {total, anterior, variacionPct, habilitados},
/// cambiosAuditados {total, anterior, variacionPct, tipoPrincipal {tipo, etiqueta, cantidad} | null}, degradado.
/// "anterior"/"variacionPct" are null without a previous period (before retention); variacionPct is also null
/// when the previous figure is 0. "Hoy" alone compares with the same weekday last week up to now.</item>
/// <item><c>GET calendario?sistema&amp;tipoUsuario</c> → inicio (Monday 52 weeks before the current week), fin (today),
/// retencion, semanas (53), sistema, tipoUsuario, total, maximo, dias [{fecha, ingresos, fueraDeRetencion}] through today, degradado.</item>
/// <item><c>GET dia?fecha&amp;sistema&amp;tipoUsuario</c> → fecha, sistema, tipoUsuario, esHoy, generado, ingresos, fallidos,
/// salidas, eventos, horas [24 × {hora, ingresos, fallidos, salidas, eventos}], degradado. The date must be inside the
/// retention and not after today ("La fecha no puede ser posterior a hoy").</item>
/// <item><c>GET sistemas</c> → periodo, anterior, totalIngresos, sistemas [{idSistema, nombre, ingresos, participacionPct,
/// ingresosAnterior, variacionPct, usuariosUnicos, fallidos, ingresosPorHora[24]}], degradado; every system is listed
/// (periodo.sistema only marks the selected one).</item>
/// <item><c>GET usuarios?orden=ingresos|fallidos&amp;limite=1..50 (10)</c> → periodo, orden, limite,
/// ranking [{sisuId, correo, superAdmin, ingresos, fallidos, ultimoIngreso}],
/// cuentasConFallidos [{sisuId, correo, existe, superAdmin, fallidos, ultimoFallo, ultimoMotivo, ultimoMotivoEtiqueta, ultimaIp}], degradado.</item>
/// <item><c>GET motivos</c> → periodo, total, motivos [{motivo, etiqueta, cantidad, porcentaje}] (every known reason),
/// fallidosPorHora[24], franjaPico {hora, cantidad} | null, cuentasConTresOMas (accounts with at least
/// minimoFallidosCuenta failures; name kept for compatibility), minimoFallidosCuenta (3), degradado.</item>
/// <item><c>GET actividad?limite=1..50 (8)&amp;fuente=todo|accesos|cambios</c> → periodo, limite, fuente, totalAccesos,
/// totalCambios, eventos [{fuente (acceso | cambio), id, fecha, tipo, tipoEtiqueta, resultado, motivo, motivoEtiqueta,
/// correo, superAdmin, actorCorreo, objetivoCorreo, idSistema, sistemaNombre, ip, campo, valorAnterior, valorNuevo,
/// valorOculto}] newest first, degradado; password changes never carry values (valorOculto = true).</item>
/// </list>
/// </summary>
[ApiController]
[Route("api/v1/auth/panel")]
[PermitirSuperAdmin] // T8 (S6): superadmin section.
public class PanelController(
    IPanelRepository panelRepository,
    ISuperAdminAuthorization superAdminAuthorization,
    TimeProvider timeProvider) : ControllerBase
{
    public const int LimiteMaximo = 50;
    public const int LimiteUsuariosPorDefecto = 10;
    public const int LimiteActividadPorDefecto = 8;
    public const int MinimoFallidosCuenta = 3;

    public const string FechasRequeridasMessage = "Indique la fecha desde y la fecha hasta";
    public const string FechaRequeridaMessage = "Indique la fecha del día";
    public static readonly string LimiteInvalidoMessage = $"El límite debe estar entre 1 y {LimiteMaximo}";
    public const string OrdenInvalidoMessage = "El orden debe ser ingresos o fallidos";
    public const string FuenteInvalidaMessage = "La fuente debe ser todo, accesos o cambios";

    public const string SinMotivoEtiqueta = "Sin motivo";
    public const string SinSistemaNombre = "Sin sistema";

    private const string FuenteTodo = "todo";
    private const string FuenteAccesos = "accesos";
    private const string FuenteCambios = "cambios";
    private const string CampoContrasena = "Contraseña";

    [HttpGet("resumen")]
    public async Task<IActionResult> Resumen(
        [FromQuery] string? desde, [FromQuery] string? hasta, [FromQuery] string? horaDesde, [FromQuery] string? horaHasta,
        [FromQuery] string? sistema, [FromQuery] string? tipoUsuario, CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var ahora = Ahora();
        if (!TryLeerConsulta(desde, hasta, horaDesde, horaHasta, sistema, tipoUsuario, ahora, out var consulta, out var error))
        {
            return BadRequest(new { message = error });
        }

        var rangos = PanelPeriodo.Rangos(consulta, ahora);
        var datos = await panelRepository.ResumenAsync(consulta, rangos, cancellationToken);
        var hayAnterior = rangos.Anterior is not null;
        long? Anterior(long valor) => hayAnterior ? valor : null;

        return Ok(new PanelResumenResponse(
            Periodo(consulta, ahora),
            AnteriorDe(rangos.Anterior, consulta),
            ConsultaSuperAdmin.Fecha(ahora),
            Dia(PanelPeriodo.Retencion(ahora)),
            new PanelIngresosResponse(datos.Ingresos, Anterior(datos.IngresosAnterior), PanelPeriodo.Variacion(datos.Ingresos, Anterior(datos.IngresosAnterior)),
                datos.IngresosHoy, datos.IngresosSieteDias),
            new PanelFallidosResponse(datos.Fallidos, Anterior(datos.FallidosAnterior), PanelPeriodo.Variacion(datos.Fallidos, Anterior(datos.FallidosAnterior)),
                datos.MotivoPrincipalCantidad > 0
                    ? new PanelMotivoPrincipalResponse(datos.MotivoPrincipal, EtiquetaMotivo(datos.MotivoPrincipal), datos.MotivoPrincipalCantidad)
                    : null),
            new PanelUsuariosActivosResponse(datos.Usuarios, Anterior(datos.UsuariosAnterior), PanelPeriodo.Variacion(datos.Usuarios, Anterior(datos.UsuariosAnterior)),
                datos.Habilitados),
            new PanelCambiosResponse(datos.Cambios, Anterior(datos.CambiosAnterior), PanelPeriodo.Variacion(datos.Cambios, Anterior(datos.CambiosAnterior)),
                datos.TipoPrincipal is { } tipo && datos.TipoPrincipalCantidad > 0
                    ? new PanelTipoPrincipalResponse(tipo, AuditoriaTipos.Etiqueta(tipo), datos.TipoPrincipalCantidad)
                    : null),
            datos.Degradado));
    }

    [HttpGet("calendario")]
    public async Task<IActionResult> Calendario([FromQuery] string? sistema, [FromQuery] string? tipoUsuario, CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!LogAccesoFiltros.TryReadSistema(sistema, out var idSistema, out var error)
            || !LogAccesoFiltros.TryReadTipoUsuario(tipoUsuario, out var tipo, out error))
        {
            return BadRequest(new { message = error });
        }

        var hoy = Ahora().Date;
        var inicio = PanelPeriodo.InicioCalendario(hoy);
        var retencion = PanelPeriodo.Retencion(hoy);
        var desde = inicio > retencion ? inicio : retencion;
        var lectura = await panelRepository.CalendarioAsync(new PanelRango(desde, hoy.AddDays(1)), idSistema, tipo, cancellationToken);
        var conteos = lectura.Filas
            .GroupBy(c => c.Dia.Date)
            .ToDictionary(g => g.Key, g => g.Sum(c => c.Ingresos));

        var dias = new List<PanelCalendarioDiaResponse>();
        for (var dia = inicio; dia <= hoy; dia = dia.AddDays(1))
        {
            var fuera = dia < retencion;
            dias.Add(new PanelCalendarioDiaResponse(Dia(dia), fuera ? 0 : conteos.GetValueOrDefault(dia), fuera));
        }

        return Ok(new PanelCalendarioResponse(Dia(inicio), Dia(hoy), Dia(retencion), PanelPeriodo.SemanasCalendario, idSistema,
            tipo ?? TiposUsuario.Todos, dias.Sum(d => d.ingresos), dias.Count == 0 ? 0 : dias.Max(d => d.ingresos), dias, lectura.Degradado));
    }

    [HttpGet("dia")]
    public async Task<IActionResult> DiaDetalle([FromQuery] string? fecha, [FromQuery] string? sistema, [FromQuery] string? tipoUsuario, CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var ahora = Ahora();
        string error;
        if (string.IsNullOrWhiteSpace(fecha))
        {
            return BadRequest(new { message = FechaRequeridaMessage });
        }

        if (!ConsultaSuperAdmin.TryReadRango(fecha, fecha, out var dia, out var diaSiguiente, out error)
            || !PanelPeriodo.TryValidarDia(dia!.Value, ahora.Date, out error)
            || !LogAccesoFiltros.TryReadSistema(sistema, out var idSistema, out error)
            || !LogAccesoFiltros.TryReadTipoUsuario(tipoUsuario, out var tipo, out error))
        {
            return BadRequest(new { message = error });
        }

        var lectura = await panelRepository.DiaAsync(new PanelRango(dia.Value, diaSiguiente!.Value), idSistema, tipo, cancellationToken);
        var horas = Enumerable.Range(0, 24)
            .Select(h => lectura.Filas.Where(c => c.Hora == h).ToList())
            .Select((c, h) => new PanelHoraResponse(h, c.Sum(x => x.Ingresos), c.Sum(x => x.Fallidos), c.Sum(x => x.Salidas), c.Sum(x => x.Eventos)))
            .ToList();

        return Ok(new PanelDiaResponse(Dia(dia.Value), idSistema, tipo ?? TiposUsuario.Todos, dia.Value == ahora.Date, ConsultaSuperAdmin.Fecha(ahora),
            horas.Sum(h => h.ingresos), horas.Sum(h => h.fallidos), horas.Sum(h => h.salidas), horas.Sum(h => h.eventos), horas, lectura.Degradado));
    }

    [HttpGet("sistemas")]
    public async Task<IActionResult> Sistemas(
        [FromQuery] string? desde, [FromQuery] string? hasta, [FromQuery] string? horaDesde, [FromQuery] string? horaHasta,
        [FromQuery] string? sistema, [FromQuery] string? tipoUsuario, CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var ahora = Ahora();
        if (!TryLeerConsulta(desde, hasta, horaDesde, horaHasta, sistema, tipoUsuario, ahora, out var consulta, out var error))
        {
            return BadRequest(new { message = error });
        }

        // Every system is listed whatever the selected one (artboard 03 highlights it in the table).
        var anterior = PanelPeriodo.Anterior(consulta.Desde, consulta.Hasta, ahora);
        var lectura = await panelRepository.SistemasAsync(consulta with { Sistema = null }, anterior, cancellationToken);
        var total = lectura.Filas.Sum(f => f.Ingresos);

        var sistemas = lectura.Filas
            .OrderByDescending(f => f.Ingresos)
            .ThenBy(f => f.IdSistema is null)
            .ThenBy(f => f.Nombre, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.IdSistema)
            .Select(f =>
            {
                long? ingresosAnterior = anterior is null ? null : f.IngresosAnterior;
                return new PanelSistemaResponse(
                    f.IdSistema,
                    f.Nombre ?? (f.IdSistema is { } id ? "Sistema " + id.ToString(CultureInfo.InvariantCulture) : SinSistemaNombre),
                    f.Ingresos,
                    Porcentaje(f.Ingresos, total),
                    ingresosAnterior,
                    PanelPeriodo.Variacion(f.Ingresos, ingresosAnterior),
                    f.Usuarios,
                    f.Fallidos,
                    Serie24(f.IngresosPorHora));
            })
            .ToList();

        return Ok(new PanelSistemasResponse(Periodo(consulta, ahora), AnteriorDe(anterior, consulta), total, sistemas, lectura.Degradado));
    }

    [HttpGet("usuarios")]
    public async Task<IActionResult> Usuarios(
        [FromQuery] string? desde, [FromQuery] string? hasta, [FromQuery] string? horaDesde, [FromQuery] string? horaHasta,
        [FromQuery] string? sistema, [FromQuery] string? tipoUsuario, [FromQuery] string? orden, [FromQuery] string? limite,
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var ahora = Ahora();
        if (!TryLeerConsulta(desde, hasta, horaDesde, horaHasta, sistema, tipoUsuario, ahora, out var consulta, out var error))
        {
            return BadRequest(new { message = error });
        }

        var ordenUsuarios = ConsultaSuperAdmin.Texto(orden)?.ToLowerInvariant() ?? PanelOrdenUsuarios.Ingresos;
        if (ordenUsuarios is not (PanelOrdenUsuarios.Ingresos or PanelOrdenUsuarios.Fallidos))
        {
            return BadRequest(new { message = OrdenInvalidoMessage });
        }

        if (!TryLeerLimite(limite, LimiteUsuariosPorDefecto, out var tope))
        {
            return BadRequest(new { message = LimiteInvalidoMessage });
        }

        var datos = await panelRepository.UsuariosAsync(consulta, ordenUsuarios, tope, cancellationToken);
        return Ok(new PanelUsuariosResponse(
            Periodo(consulta, ahora),
            ordenUsuarios,
            tope,
            datos.Ranking.Select(u => new PanelUsuarioResponse(u.SisuId, u.Correo, u.SuperAdmin, u.Ingresos, u.Fallidos,
                u.UltimoIngreso is { } ultimo ? ConsultaSuperAdmin.Fecha(ultimo) : null)).ToList(),
            datos.Cuentas.Select(c => new PanelCuentaFallidaResponse(c.SisuId, c.Correo, c.SisuId is not null, c.SuperAdmin, c.Fallidos,
                ConsultaSuperAdmin.Fecha(c.UltimoFallo), c.UltimoMotivo, LogAccesoMotivos.Etiqueta(c.UltimoMotivo), c.UltimaIp)).ToList(),
            datos.Degradado));
    }

    [HttpGet("motivos")]
    public async Task<IActionResult> Motivos(
        [FromQuery] string? desde, [FromQuery] string? hasta, [FromQuery] string? horaDesde, [FromQuery] string? horaHasta,
        [FromQuery] string? sistema, [FromQuery] string? tipoUsuario, CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var ahora = Ahora();
        if (!TryLeerConsulta(desde, hasta, horaDesde, horaHasta, sistema, tipoUsuario, ahora, out var consulta, out var error))
        {
            return BadRequest(new { message = error });
        }

        var datos = await panelRepository.MotivosAsync(consulta, MinimoFallidosCuenta, cancellationToken);
        var total = datos.Motivos.Sum(m => m.Cantidad);
        long Cantidad(string? motivo) => datos.Motivos.Where(m => m.Motivo == motivo).Sum(m => m.Cantidad);

        // Every known reason (zero included), then stored codes not known here, then failures without a reason.
        var codigos = LogAccesoMotivos.Todos
            .Concat(datos.Motivos.Select(m => m.Motivo).OfType<string>().Where(m => !LogAccesoMotivos.Todos.Contains(m)).Distinct())
            .Select(m => (Motivo: (string?)m, Cantidad: Cantidad(m)))
            .ToList();
        if (Cantidad(null) is > 0 and var sinMotivo)
        {
            codigos.Add((null, sinMotivo));
        }

        var porHora = Serie24(datos.PorHora);
        var pico = porHora.Max();
        return Ok(new PanelMotivosResponse(
            Periodo(consulta, ahora),
            total,
            codigos.Select(m => new PanelMotivoResponse(m.Motivo, EtiquetaMotivo(m.Motivo), m.Cantidad, Porcentaje(m.Cantidad, total))).ToList(),
            porHora,
            pico > 0 ? new PanelFranjaResponse(porHora.IndexOf(pico), pico) : null,
            datos.CuentasConMinimo,
            MinimoFallidosCuenta,
            datos.Degradado));
    }

    [HttpGet("actividad")]
    public async Task<IActionResult> Actividad(
        [FromQuery] string? desde, [FromQuery] string? hasta, [FromQuery] string? horaDesde, [FromQuery] string? horaHasta,
        [FromQuery] string? sistema, [FromQuery] string? tipoUsuario, [FromQuery] string? limite, [FromQuery] string? fuente,
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var ahora = Ahora();
        if (!TryLeerConsulta(desde, hasta, horaDesde, horaHasta, sistema, tipoUsuario, ahora, out var consulta, out var error))
        {
            return BadRequest(new { message = error });
        }

        if (!TryLeerLimite(limite, LimiteActividadPorDefecto, out var tope))
        {
            return BadRequest(new { message = LimiteInvalidoMessage });
        }

        var origen = ConsultaSuperAdmin.Texto(fuente)?.ToLowerInvariant() ?? FuenteTodo;
        if (origen is not (FuenteTodo or FuenteAccesos or FuenteCambios))
        {
            return BadRequest(new { message = FuenteInvalidaMessage });
        }

        var datos = await panelRepository.ActividadAsync(consulta, tope, cancellationToken);
        IEnumerable<(OrdenEvento Orden, PanelEventoResponse Respuesta)> accesos = origen == FuenteCambios ? [] : datos.Accesos.Select(a => Evento(a));
        IEnumerable<(OrdenEvento Orden, PanelEventoResponse Respuesta)> cambios = origen == FuenteAccesos ? [] : datos.Cambios.Select(c => Evento(c));
        var eventos = accesos.Concat(cambios)
            .OrderByDescending(e => e.Orden.Fecha)
            .ThenBy(e => e.Orden.Fuente)
            .ThenByDescending(e => e.Orden.Id)
            .Take(tope)
            .Select(e => e.Respuesta)
            .ToList();

        return Ok(new PanelActividadResponse(Periodo(consulta, ahora), tope, origen, datos.TotalAccesos, datos.TotalCambios, eventos, datos.Degradado));
    }

    // ---------- helpers ----------

    private DateTime Ahora() => timeProvider.GetLocalNow().DateTime;

    private static bool TryLeerConsulta(string? desde, string? hasta, string? horaDesde, string? horaHasta, string? sistema, string? tipoUsuario,
        DateTime ahora, out PanelConsulta consulta, out string error)
    {
        consulta = null!;
        if (string.IsNullOrWhiteSpace(desde) || string.IsNullOrWhiteSpace(hasta))
        {
            error = FechasRequeridasMessage;
            return false;
        }

        if (!ConsultaSuperAdmin.TryReadRango(desde, hasta, out var fechaDesde, out var hastaExclusivo, out error)
            || !PanelPeriodo.TryValidarDias(fechaDesde!.Value, hastaExclusivo!.Value.AddDays(-1), ahora.Date, out error)
            || !LogAccesoFiltros.TryReadHoras(horaDesde, horaHasta, out var desdeHora, out var hastaHora, out error)
            || !LogAccesoFiltros.TryReadSistema(sistema, out var idSistema, out error)
            || !LogAccesoFiltros.TryReadTipoUsuario(tipoUsuario, out var tipo, out error))
        {
            return false;
        }

        consulta = new PanelConsulta(fechaDesde.Value, hastaExclusivo.Value.AddDays(-1), desdeHora, hastaHora, idSistema, tipo);
        return true;
    }

    private static bool TryLeerLimite(string? value, int porDefecto, out int limite)
    {
        limite = porDefecto;
        var texto = ConsultaSuperAdmin.Texto(value);
        return texto is null
            || (int.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out limite) && limite is >= 1 and <= LimiteMaximo);
    }

    private static PanelPeriodoResponse Periodo(PanelConsulta consulta, DateTime ahora) => new(
        Dia(consulta.Desde),
        Dia(consulta.Hasta),
        (consulta.Hasta - consulta.Desde).Days + 1,
        consulta.HoraDesde,
        consulta.HoraHasta,
        consulta.Sistema,
        consulta.TipoUsuario ?? TiposUsuario.Todos,
        consulta.Desde == ahora.Date && consulta.Hasta == ahora.Date);

    private static PanelAnteriorResponse? AnteriorDe(PanelRango? anterior, PanelConsulta consulta)
        => anterior is null
            ? null
            : new PanelAnteriorResponse(ConsultaSuperAdmin.Fecha(anterior.Desde), ConsultaSuperAdmin.Fecha(anterior.HastaExclusivo), (consulta.Hasta - consulta.Desde).Days + 1);

    private static string Dia(DateTime fecha) => fecha.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string EtiquetaMotivo(string? motivo) => LogAccesoMotivos.Etiqueta(motivo) ?? SinMotivoEtiqueta;

    private static int Porcentaje(long parte, long total)
        => total == 0 ? 0 : (int)Math.Round(parte * 100m / total, MidpointRounding.AwayFromZero);

    private static List<long> Serie24(IReadOnlyList<long> serie) => Enumerable.Range(0, 24).Select(h => h < serie.Count ? serie[h] : 0).ToList();

    private sealed record OrdenEvento(DateTime Fecha, int Fuente, long Id);

    private static (OrdenEvento Orden, PanelEventoResponse Respuesta) Evento(PanelEventoAcceso e)
    {
        var etiqueta = e.Resultado == LogAccesoResultados.Fallido ? "Intento fallido"
            : e.Evento == LogAccesoEventos.Login ? "Ingreso"
            : e.Evento == LogAccesoEventos.Logout ? "Salida"
            : e.Evento;
        return (new OrdenEvento(e.Fecha, 0, e.Id), new PanelEventoResponse(
            fuente: "acceso",
            id: e.Id,
            fecha: ConsultaSuperAdmin.Fecha(e.Fecha),
            tipo: e.Evento,
            tipoEtiqueta: etiqueta,
            resultado: e.Resultado,
            motivo: e.Motivo,
            motivoEtiqueta: LogAccesoMotivos.Etiqueta(e.Motivo),
            correo: e.Correo,
            superAdmin: e.SuperAdmin,
            actorCorreo: null,
            objetivoCorreo: null,
            idSistema: e.IdSistema,
            sistemaNombre: e.SistemaNombre,
            ip: e.Ip,
            campo: null,
            valorAnterior: null,
            valorNuevo: null,
            valorOculto: false));
    }

    // Password changes are audited without values (UsuariosRepository writes null); the panel never shows
    // a value for them even if one was stored.
    private static (OrdenEvento Orden, PanelEventoResponse Respuesta) Evento(AuditoriaFila a)
    {
        var oculto = a.Tipo is AuditoriaTipos.ClaveCambiada or AuditoriaTipos.ClaveRestablecida
            || string.Equals(a.Campo, CampoContrasena, StringComparison.OrdinalIgnoreCase);
        return (new OrdenEvento(a.Fecha, 1, a.Id), new PanelEventoResponse(
            fuente: "cambio",
            id: a.Id,
            fecha: ConsultaSuperAdmin.Fecha(a.Fecha),
            tipo: a.Tipo,
            tipoEtiqueta: AuditoriaTipos.Etiqueta(a.Tipo),
            resultado: null,
            motivo: null,
            motivoEtiqueta: null,
            correo: null,
            superAdmin: false,
            actorCorreo: a.ActorCorreo,
            objetivoCorreo: a.ObjetivoCorreo,
            idSistema: null,
            sistemaNombre: null,
            ip: null,
            campo: a.Campo,
            valorAnterior: oculto ? null : a.ValorAnterior,
            valorNuevo: oculto ? null : a.ValorNuevo,
            valorOculto: oculto));
    }
}

public sealed record PanelPeriodoResponse(string desde, string hasta, int dias, int? horaDesde, int? horaHasta, int? sistema, string tipoUsuario, bool soloHoy);

public sealed record PanelAnteriorResponse(string desde, string hastaExclusivo, int dias);

public sealed record PanelIngresosResponse(long total, long? anterior, int? variacionPct, long hoy, long ultimos7Dias);

public sealed record PanelMotivoPrincipalResponse(string? motivo, string etiqueta, long cantidad);

public sealed record PanelFallidosResponse(long total, long? anterior, int? variacionPct, PanelMotivoPrincipalResponse? motivoPrincipal);

public sealed record PanelUsuariosActivosResponse(long total, long? anterior, int? variacionPct, long habilitados);

public sealed record PanelTipoPrincipalResponse(string tipo, string etiqueta, long cantidad);

public sealed record PanelCambiosResponse(long total, long? anterior, int? variacionPct, PanelTipoPrincipalResponse? tipoPrincipal);

public sealed record PanelResumenResponse(
    PanelPeriodoResponse periodo,
    PanelAnteriorResponse? anterior,
    string generado,
    string retencion,
    PanelIngresosResponse ingresos,
    PanelFallidosResponse fallidos,
    PanelUsuariosActivosResponse usuariosActivos,
    PanelCambiosResponse cambiosAuditados,
    bool degradado);

public sealed record PanelCalendarioDiaResponse(string fecha, long ingresos, bool fueraDeRetencion);

public sealed record PanelCalendarioResponse(
    string inicio,
    string fin,
    string retencion,
    int semanas,
    int? sistema,
    string tipoUsuario,
    long total,
    long maximo,
    IReadOnlyList<PanelCalendarioDiaResponse> dias,
    bool degradado);

public sealed record PanelHoraResponse(int hora, long ingresos, long fallidos, long salidas, long eventos);

public sealed record PanelDiaResponse(
    string fecha,
    int? sistema,
    string tipoUsuario,
    bool esHoy,
    string generado,
    long ingresos,
    long fallidos,
    long salidas,
    long eventos,
    IReadOnlyList<PanelHoraResponse> horas,
    bool degradado);

public sealed record PanelSistemaResponse(
    int? idSistema,
    string nombre,
    long ingresos,
    int participacionPct,
    long? ingresosAnterior,
    int? variacionPct,
    long usuariosUnicos,
    long fallidos,
    IReadOnlyList<long> ingresosPorHora);

public sealed record PanelSistemasResponse(
    PanelPeriodoResponse periodo,
    PanelAnteriorResponse? anterior,
    long totalIngresos,
    IReadOnlyList<PanelSistemaResponse> sistemas,
    bool degradado);

public sealed record PanelUsuarioResponse(long sisuId, string? correo, bool superAdmin, long ingresos, long fallidos, string? ultimoIngreso);

public sealed record PanelCuentaFallidaResponse(
    long? sisuId,
    string? correo,
    bool existe,
    bool superAdmin,
    long fallidos,
    string ultimoFallo,
    string? ultimoMotivo,
    string? ultimoMotivoEtiqueta,
    string? ultimaIp);

public sealed record PanelUsuariosResponse(
    PanelPeriodoResponse periodo,
    string orden,
    int limite,
    IReadOnlyList<PanelUsuarioResponse> ranking,
    IReadOnlyList<PanelCuentaFallidaResponse> cuentasConFallidos,
    bool degradado);

public sealed record PanelMotivoResponse(string? motivo, string etiqueta, long cantidad, int porcentaje);

public sealed record PanelFranjaResponse(int hora, long cantidad);

public sealed record PanelMotivosResponse(
    PanelPeriodoResponse periodo,
    long total,
    IReadOnlyList<PanelMotivoResponse> motivos,
    IReadOnlyList<long> fallidosPorHora,
    PanelFranjaResponse? franjaPico,
    long cuentasConTresOMas,
    int minimoFallidosCuenta,
    bool degradado);

public sealed record PanelEventoResponse(
    string fuente,
    long id,
    string fecha,
    string tipo,
    string tipoEtiqueta,
    string? resultado,
    string? motivo,
    string? motivoEtiqueta,
    string? correo,
    bool superAdmin,
    string? actorCorreo,
    string? objetivoCorreo,
    int? idSistema,
    string? sistemaNombre,
    string? ip,
    string? campo,
    string? valorAnterior,
    string? valorNuevo,
    bool valorOculto);

public sealed record PanelActividadResponse(
    PanelPeriodoResponse periodo,
    int limite,
    string fuente,
    long totalAccesos,
    long totalCambios,
    IReadOnlyList<PanelEventoResponse> eventos,
    bool degradado);
