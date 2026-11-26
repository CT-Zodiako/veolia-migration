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
    public const string PaginaInvalidaMessage = ConsultaSuperAdmin.PaginaInvalidaMessage;
    public static readonly string TamanoInvalidoMessage = ConsultaSuperAdmin.TamanoInvalidoMessage;

    // RF-F4-7: filters by date range (inclusive days), user (e-mail contains) and result, paginated.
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
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!TryBuildFiltro(desde, hasta, usuario, resultado, out var filtro, out var error))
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
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!TryBuildFiltro(desde, hasta, usuario, resultado, out var filtro, out var error))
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

    private static bool TryBuildFiltro(string? desde, string? hasta, string? usuario, string? resultado,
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

        filtro = new LogAccesoFiltro(fechaDesde, hastaExclusivo, ConsultaSuperAdmin.Texto(usuario), resultadoNormalizado);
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

    // The typed e-mail and the user agent come from whoever tried to log in: ConsultaSuperAdmin.Csv
    // neutralizes values that Excel would run as a formula.
    private static byte[] BuildCsv(IReadOnlyList<LogAccesoFila> filas)
        => ConsultaSuperAdmin.Csv(
            new[] { new string?[] { "Fecha-hora", "Evento", "Resultado", "Motivo", "Usuario / correo", "SISU_ID", "Superadministrador", "Sistema", "IP", "User-agent" } }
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
                    fila.Ip,
                    fila.UserAgent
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
