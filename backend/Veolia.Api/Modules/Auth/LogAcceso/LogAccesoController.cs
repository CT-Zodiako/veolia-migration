using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.LogAcceso;

/// <summary>
/// F4 Logs de acceso screen (docs/requerimientos-seguridad-accesos.md §6 RF-F4-7..9, §8 RF-F6-8,
/// odd/tasks/seguridad.md S1, S3). Read and export only: the log is insert-only, so there is no
/// update or delete route. Every endpoint checks the superadmin flag server-side before anything
/// else (an admin without the flag gets 403, S5).
/// </summary>
[ApiController]
[Route("api/v1/auth/logsAcceso")]
[PermitirSuperAdmin] // T8 (S6): superadmin section.
public class LogAccesoController(
    ILogAccesoRepository logAccesoRepository,
    ISuperAdminAuthorization superAdminAuthorization) : ControllerBase
{
    public const int TamanoPaginaPorDefecto = ConsultaSuperAdmin.TamanoPaginaPorDefecto;
    public const int TamanoPaginaMaximo = ConsultaSuperAdmin.TamanoPaginaMaximo;
    public const int MaxFilasExportacion = 10000;
    public const string TruncadoHeader = "X-Logs-Truncado";

    public const string FechaInvalidaMessage = ConsultaSuperAdmin.FechaInvalidaMessage;
    public const string RangoInvalidoMessage = ConsultaSuperAdmin.RangoInvalidoMessage;
    public const string HastaFueraDeRangoMessage = ConsultaSuperAdmin.HastaFueraDeRangoMessage;
    public const string ResultadoInvalidoMessage = "El resultado debe ser EXITOSO o FALLIDO";
    // Lists every accepted event (LOGIN, LOGOUT and the F3 events, odd/tasks/doble-factor.md T4).
    public static readonly string EventoInvalidoMessage =
        $"El evento debe ser {string.Join(", ", LogAccesoEventos.Todos.SkipLast(1))} o {LogAccesoEventos.Todos[^1]}";
    public const string SisuIdInvalidoMessage = "El usuario debe ser un número entero positivo";
    public const string OrdenInvalidoMessage = "El orden debe ser fecha, sistema, usuario o resultado";
    public const string DireccionInvalidaMessage = "La dirección debe ser asc o desc";
    public const string PaginaInvalidaMessage = ConsultaSuperAdmin.PaginaInvalidaMessage;
    public static readonly string TamanoInvalidoMessage = ConsultaSuperAdmin.TamanoInvalidoMessage;

    // RF-F4-7: filters by date range (inclusive days), user (e-mail contains) and result, paginated.
    // superadmin-panel T2 (S5 "Lista de accesos"), all optional and backward compatible: horaDesde/horaHasta
    // (0-23), sistema (SIST_ID), tipoUsuario (todos | superadmin | normal), evento (LogAccesoEventos.Todos), ip
    // (contains), sisuId, orden (fecha | sistema | usuario | resultado) and direccion (asc | desc).
    // Parameters arrive as text and are parsed here, after the guard, so a non-superadmin always
    // gets 403 whatever the query string holds.
    [HttpGet]
    public async Task<IActionResult> Consultar(
        [FromQuery] string? desde,
        [FromQuery] string? hasta,
        [FromQuery] string? usuario,
        [FromQuery] string? resultado,
        [FromQuery] string? pagina,
        [FromQuery] string? tamanoPagina,
        [FromQuery] LogAccesoFiltroPanelQuery panel,
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!TryBuildFiltro(desde, hasta, usuario, resultado, panel, out var filtro, out var error))
        {
            return BadRequest(new { message = error });
        }

        if (!ConsultaSuperAdmin.TryReadPaginacion(pagina, tamanoPagina, out var numeroPagina, out var tamano, out error))
        {
            return BadRequest(new { message = error });
        }

        var resultadoPagina = await logAccesoRepository.ConsultarAsync(filtro, numeroPagina, tamano, cancellationToken);
        return Ok(new LogAccesoPaginaResponse(
            resultadoPagina.Filas.Select(ToResponse).ToList(),
            resultadoPagina.Total,
            numeroPagina,
            tamano));
    }

    // RF-F4-8: the filtered rows (not just the visible page) as CSV for Excel: UTF-8 with BOM, ';'
    // separator and every value quoted, like the app's other exports. Capped at MaxFilasExportacion
    // rows; the X-Logs-Truncado header tells the screen when more rows matched.
    [HttpGet("exportar")]
    public async Task<IActionResult> Exportar(
        [FromQuery] string? desde,
        [FromQuery] string? hasta,
        [FromQuery] string? usuario,
        [FromQuery] string? resultado,
        [FromQuery] LogAccesoFiltroPanelQuery panel,
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!TryBuildFiltro(desde, hasta, usuario, resultado, panel, out var filtro, out var error))
        {
            return BadRequest(new { message = error });
        }

        var filas = await logAccesoRepository.ExportarAsync(filtro, MaxFilasExportacion + 1, cancellationToken);
        if (filas.Count > MaxFilasExportacion)
        {
            Response.Headers[TruncadoHeader] = "true";
            filas = filas.Take(MaxFilasExportacion).ToList();
        }

        return File(BuildCsv(filas), "text/csv; charset=utf-8", "logs-acceso.csv");
    }

    // KPI cards of the screen: the same filters as the list (same parsing and errors), counted over every
    // matching row, not only the page, in one aggregate query. Sort and paging parameters do not apply.
    [HttpGet("resumen")]
    public async Task<IActionResult> Resumir(
        [FromQuery] string? desde,
        [FromQuery] string? hasta,
        [FromQuery] string? usuario,
        [FromQuery] string? resultado,
        [FromQuery] LogAccesoFiltroPanelQuery panel,
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!TryBuildFiltro(desde, hasta, usuario, resultado, panel, out var filtro, out var error))
        {
            return BadRequest(new { message = error });
        }

        var resumen = await logAccesoRepository.ResumirAsync(filtro, cancellationToken);
        return Ok(new LogAccesoResumenResponse(resumen.Total, resumen.IngresosExitosos, resumen.Fallidos, resumen.Bloqueos,
            resumen.Usuarios, resumen.Ips));
    }

    private static bool TryBuildFiltro(string? desde, string? hasta, string? usuario, string? resultado, LogAccesoFiltroPanelQuery panel,
        out LogAccesoFiltro filtro, out string error)
    {
        filtro = new LogAccesoFiltro(null, null, null, null);

        if (!ConsultaSuperAdmin.TryReadRango(desde, hasta, out var fechaDesde, out var hastaExclusivo, out error))
        {
            return false;
        }

        string? resultadoNormalizado = null;
        if (!string.IsNullOrWhiteSpace(resultado))
        {
            resultadoNormalizado = resultado.Trim().ToUpperInvariant();
            if (!LogAccesoResultados.Todos.Contains(resultadoNormalizado))
            {
                error = ResultadoInvalidoMessage;
                return false;
            }
        }

        if (!LogAccesoFiltros.TryReadHoras(panel.horaDesde, panel.horaHasta, out var horaDesde, out var horaHasta, out error)
            || !LogAccesoFiltros.TryReadSistema(panel.sistema, out var sistema, out error)
            || !LogAccesoFiltros.TryReadTipoUsuario(panel.tipoUsuario, out var tipoUsuario, out error)
            || !TryReadEvento(panel.evento, out var evento, out error)
            || !TryReadSisuId(panel.sisuId, out var sisuId, out error)
            || !TryReadOrden(panel.orden, panel.direccion, out var orden, out var ascendente, out error))
        {
            return false;
        }

        filtro = new LogAccesoFiltro(fechaDesde, hastaExclusivo, ConsultaSuperAdmin.Texto(usuario), resultadoNormalizado,
            horaDesde, horaHasta, sistema, tipoUsuario, evento, ConsultaSuperAdmin.Texto(panel.ip), sisuId, orden, ascendente);
        return true;
    }

    private static bool TryReadEvento(string? value, out string? evento, out string error)
    {
        error = string.Empty;
        evento = ConsultaSuperAdmin.Texto(value)?.ToUpperInvariant();
        if (evento is null || LogAccesoEventos.Todos.Contains(evento))
        {
            return true;
        }

        error = EventoInvalidoMessage;
        return false;
    }

    private static bool TryReadSisuId(string? value, out long? sisuId, out string error)
    {
        error = string.Empty;
        sisuId = null;
        var texto = ConsultaSuperAdmin.Texto(value);
        if (texto is null)
        {
            return true;
        }

        if (long.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            sisuId = id;
            return true;
        }

        error = SisuIdInvalidoMessage;
        return false;
    }

    // Default direction as in the panel list: the date newest first, the other columns A-Z. A direction
    // without a column sorts by date.
    private static bool TryReadOrden(string? orden, string? direccion, out string? columna, out bool ascendente, out string error)
    {
        error = string.Empty;
        ascendente = false;
        columna = ConsultaSuperAdmin.Texto(orden)?.ToLowerInvariant();
        var sentido = ConsultaSuperAdmin.Texto(direccion)?.ToLowerInvariant();

        if (columna is not null && !LogAccesoOrden.Todos.Contains(columna))
        {
            error = OrdenInvalidoMessage;
            return false;
        }

        if (sentido is not null and not "asc" and not "desc")
        {
            error = DireccionInvalidaMessage;
            return false;
        }

        if (columna is null && sentido is null)
        {
            return true;
        }

        columna ??= LogAccesoOrden.Fecha;
        ascendente = sentido is null ? columna != LogAccesoOrden.Fecha : sentido == "asc";
        return true;
    }

    private static LogAccesoFilaResponse ToResponse(LogAccesoFila fila) => new(
        fila.Id,
        ConsultaSuperAdmin.Fecha(fila.Fecha),
        fila.Evento,
        fila.Resultado,
        fila.Motivo,
        LogAccesoMotivos.Etiqueta(fila.Motivo),
        fila.SisuId,
        fila.Correo,
        fila.SuperAdmin,
        fila.IdSistema,
        fila.Ip,
        fila.UserAgent);

    // The typed e-mail comes from whoever tried to log in: ConsultaSuperAdmin.Csv neutralizes values that
    // Excel would run as a formula. The user agent is still recorded (LOAC_USERAGENT) but not exported.
    private static byte[] BuildCsv(IReadOnlyList<LogAccesoFila> filas)
        => ConsultaSuperAdmin.Csv(
            new[] { new string?[] { "Fecha-hora", "Evento", "Resultado", "Motivo", "Usuario / correo", "SISU_ID", "Superadministrador", "Sistema", "IP" } }
                .Concat(filas.Select(fila => new string?[]
                {
                    ConsultaSuperAdmin.FechaCsv(fila.Fecha),
                    fila.Evento,
                    fila.Resultado,
                    LogAccesoMotivos.Etiqueta(fila.Motivo),
                    fila.Correo,
                    fila.SisuId?.ToString(CultureInfo.InvariantCulture),
                    fila.SuperAdmin ? "Sí" : "No",
                    fila.IdSistema?.ToString(CultureInfo.InvariantCulture),
                    fila.Ip
                })));
}

public sealed record LogAccesoFilaResponse(
    long id,
    string fecha,
    string evento,
    string resultado,
    string? motivo,
    string? motivoEtiqueta,
    long? sisuId,
    string? correo,
    bool superAdmin,
    int? idSistema,
    string? ip,
    string? userAgent);

public sealed record LogAccesoPaginaResponse(
    IReadOnlyList<LogAccesoFilaResponse> filas,
    long total,
    int pagina,
    int tamanoPagina);

public sealed record LogAccesoResumenResponse(
    long total,
    long ingresosExitosos,
    long fallidos,
    long bloqueos,
    long usuarios,
    long ips);

/// <summary>
/// Optional filters of the access list added for the superadmin panel (superadmin-panel T2, S5), read as
/// text and parsed after the superadmin guard like the other parameters.
/// </summary>
public sealed class LogAccesoFiltroPanelQuery
{
    public string? horaDesde { get; set; }
    public string? horaHasta { get; set; }
    public string? sistema { get; set; }
    public string? tipoUsuario { get; set; }
    public string? evento { get; set; }
    public string? ip { get; set; }
    public string? sisuId { get; set; }
    public string? orden { get; set; }
    public string? direccion { get; set; }
}
