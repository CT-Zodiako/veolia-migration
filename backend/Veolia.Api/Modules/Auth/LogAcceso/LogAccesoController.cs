using System.Globalization;
using System.Text;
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
    public const int TamanoPaginaPorDefecto = 10;
    public const int TamanoPaginaMaximo = 100;
    public const int MaxFilasExportacion = 10000;
    public const string TruncadoHeader = "X-Logs-Truncado";

    public const string FechaInvalidaMessage = "Las fechas deben tener el formato AAAA-MM-DD";
    public const string RangoInvalidoMessage = "La fecha desde no puede ser posterior a la fecha hasta";
    public const string HastaFueraDeRangoMessage = "La fecha hasta está fuera del rango permitido";
    public const string ResultadoInvalidoMessage = "El resultado debe ser EXITOSO o FALLIDO";
    public const string PaginaInvalidaMessage = "La página debe ser un número mayor o igual a 1";
    public static readonly string TamanoInvalidoMessage = $"El tamaño de página debe estar entre 1 y {TamanoPaginaMaximo}";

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

        if (!TryReadEntero(pagina, 1, out var numeroPagina) || numeroPagina < 1)
        {
            return BadRequest(new { message = PaginaInvalidaMessage });
        }

        if (!TryReadEntero(tamanoPagina, TamanoPaginaPorDefecto, out var tamano) || tamano < 1 || tamano > TamanoPaginaMaximo)
        {
            return BadRequest(new { message = TamanoInvalidoMessage });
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

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(BuildCsv(filas))).ToArray();
        return File(bytes, "text/csv; charset=utf-8", "logs-acceso.csv");
    }

    private static bool TryBuildFiltro(string? desde, string? hasta, string? usuario, string? resultado,
        out LogAccesoFiltro filtro, out string error)
    {
        filtro = new LogAccesoFiltro(null, null, null, null);
        error = string.Empty;

        if (!TryReadFecha(desde, out var fechaDesde) || !TryReadFecha(hasta, out var fechaHasta))
        {
            error = FechaInvalidaMessage;
            return false;
        }

        // T3b (L12): "hasta" is turned into the next day (exclusive bound); the last calendar day has none.
        if (fechaHasta is { } ultimoDia && ultimoDia >= DateTime.MaxValue.Date)
        {
            error = HastaFueraDeRangoMessage;
            return false;
        }

        if (fechaDesde is not null && fechaHasta is not null && fechaDesde > fechaHasta)
        {
            error = RangoInvalidoMessage;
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

        filtro = new LogAccesoFiltro(
            fechaDesde,
            fechaHasta?.AddDays(1),
            string.IsNullOrWhiteSpace(usuario) ? null : usuario.Trim(),
            resultadoNormalizado);
        return true;
    }

    private static bool TryReadFecha(string? value, out DateTime? fecha)
    {
        fecha = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            fecha = parsed;
            return true;
        }

        return false;
    }

    private static bool TryReadEntero(string? value, int porDefecto, out int numero)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            numero = porDefecto;
            return true;
        }

        return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out numero);
    }

    private static LogAccesoFilaResponse ToResponse(LogAccesoFila fila) => new(
        fila.Id,
        fila.Fecha.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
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

    private static string BuildCsv(IReadOnlyList<LogAccesoFila> filas)
    {
        var builder = new StringBuilder();
        AppendLine(builder, ["Fecha-hora", "Evento", "Resultado", "Motivo", "Usuario / correo", "SISU_ID", "Superadministrador", "Sistema", "IP", "User-agent"]);
        foreach (var fila in filas)
        {
            AppendLine(builder, [
                fila.Fecha.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                fila.Evento,
                fila.Resultado,
                LogAccesoMotivos.Etiqueta(fila.Motivo),
                fila.Correo,
                fila.SisuId?.ToString(CultureInfo.InvariantCulture),
                fila.SuperAdmin ? "Sí" : "No",
                fila.IdSistema?.ToString(CultureInfo.InvariantCulture),
                fila.Ip,
                fila.UserAgent
            ]);
        }

        return builder.ToString();
    }

    private static void AppendLine(StringBuilder builder, IEnumerable<string?> values)
    {
        builder.Append(string.Join(';', values.Select(Celda)));
        builder.Append("\r\n");
    }

    // The typed e-mail and the user agent come from whoever tried to log in: a value starting with
    // = + - @ (or a tab/CR) would run as a formula in Excel, so it is prefixed with an apostrophe.
    private static string Celda(string? value)
    {
        var texto = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
        if (texto.Length > 0 && "=+-@\t".Contains(texto[0]))
        {
            texto = "'" + texto;
        }

        return "\"" + texto.Replace("\"", "\"\"") + "\"";
    }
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
