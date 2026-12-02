using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Modules.Auth.Auditoria;

/// <summary>
/// F5 audit screen (docs/requerimientos-seguridad-accesos.md §7 RF-F5-10, RF-F5-11, §8 RF-F6-8,
/// odd/tasks/seguridad.md S1, S4). Read and export only: the audit is insert-only, so there is no
/// update or delete route. Every endpoint checks the superadmin flag server-side before anything else
/// (an admin without the flag gets 403, S5).
/// </summary>
[ApiController]
[Route("api/v1/auth/auditoria")]
[PermitirSuperAdmin] // T8 (S6): superadmin section.
public class AuditoriaController(
    IAuditoriaRepository auditoriaRepository,
    ISuperAdminAuthorization superAdminAuthorization) : ControllerBase
{
    public const int MaxFilasExportacion = 10000;
    public const string TruncadoHeader = "X-Auditoria-Truncado";
    public const string TipoInvalidoMessage = "El tipo de cambio no es válido";

    // RF-F5-10: date range (inclusive days), acting user (e-mail contains) and change type, paginated.
    // superadmin-panel T2 (S5 "Cambios auditados"), optional: objetivo (target e-mail contains) and
    // horaDesde/horaHasta (0-23).
    [HttpGet]
    public async Task<IActionResult> Consultar(
        [FromQuery] string? desde,
        [FromQuery] string? hasta,
        [FromQuery] string? usuario,
        [FromQuery] string? tipo,
        [FromQuery] string? pagina,
        [FromQuery] string? tamanoPagina,
        [FromQuery] string? objetivo,
        [FromQuery] string? horaDesde,
        [FromQuery] string? horaHasta,
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!TryBuildFiltro(desde, hasta, usuario, tipo, objetivo, horaDesde, horaHasta, out var filtro, out var error)
            || !ConsultaSuperAdmin.TryReadPaginacion(pagina, tamanoPagina, out var numeroPagina, out var tamano, out error))
        {
            return BadRequest(new { message = error });
        }

        var resultado = await auditoriaRepository.ConsultarAsync(filtro, numeroPagina, tamano, cancellationToken);
        return Ok(new AuditoriaPaginaResponse(resultado.Filas.Select(ToResponse).ToList(), resultado.Total, numeroPagina, tamano));
    }

    // Auditoría KPI cards: summary of every row the list's filters match (one bounded aggregate), same filters,
    // validation and superadmin check as the list.
    [HttpGet("resumen")]
    public async Task<IActionResult> Resumen(
        [FromQuery] string? desde,
        [FromQuery] string? hasta,
        [FromQuery] string? usuario,
        [FromQuery] string? tipo,
        [FromQuery] string? objetivo,
        [FromQuery] string? horaDesde,
        [FromQuery] string? horaHasta,
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!TryBuildFiltro(desde, hasta, usuario, tipo, objetivo, horaDesde, horaHasta, out var filtro, out var error))
        {
            return BadRequest(new { message = error });
        }

        var resumen = await auditoriaRepository.ResumirAsync(filtro, cancellationToken);
        return Ok(new AuditoriaResumenResponse(resumen.Total, resumen.Actores, resumen.Afectados,
            resumen.Tipos.Select(t => new AuditoriaConteoTipoResponse(t.Tipo, AuditoriaTipos.Etiqueta(t.Tipo), t.Cantidad)).ToList()));
    }

    // RF-F5-11: the filtered rows (not just the visible page) as CSV for Excel, capped at
    // MaxFilasExportacion rows; the X-Auditoria-Truncado header tells the screen when more rows matched.
    [HttpGet("exportar")]
    public async Task<IActionResult> Exportar(
        [FromQuery] string? desde,
        [FromQuery] string? hasta,
        [FromQuery] string? usuario,
        [FromQuery] string? tipo,
        [FromQuery] string? objetivo,
        [FromQuery] string? horaDesde,
        [FromQuery] string? horaHasta,
        CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!TryBuildFiltro(desde, hasta, usuario, tipo, objetivo, horaDesde, horaHasta, out var filtro, out var error))
        {
            return BadRequest(new { message = error });
        }

        var filas = await auditoriaRepository.ExportarAsync(filtro, MaxFilasExportacion + 1, cancellationToken);
        if (filas.Count > MaxFilasExportacion)
        {
            Response.Headers[TruncadoHeader] = "true";
            filas = filas.Take(MaxFilasExportacion).ToList();
        }

        var csv = ConsultaSuperAdmin.Csv(
            new[] { new string?[] { "Fecha-hora", "Tipo de cambio", "Realizado por", "Usuario afectado", "Qué cambió", "Valor anterior", "Valor nuevo" } }
                .Concat(filas.Select(fila => new string?[]
                {
                    ConsultaSuperAdmin.FechaCsv(fila.Fecha),
                    AuditoriaTipos.Etiqueta(fila.Tipo),
                    fila.ActorCorreo ?? fila.ActorSisuId.ToString(CultureInfo.InvariantCulture),
                    fila.ObjetivoCorreo ?? fila.ObjetivoSisuId?.ToString(CultureInfo.InvariantCulture),
                    fila.Campo,
                    fila.ValorAnterior,
                    fila.ValorNuevo
                })));
        return File(csv, "text/csv; charset=utf-8", "auditoria.csv");
    }

    // Change types for the screen's filter (codes and Spanish labels), so they are defined once.
    [HttpGet("tipos")]
    public async Task<IActionResult> Tipos(CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        return Ok(AuditoriaTipos.Todos.Select(codigo => new AuditoriaTipoResponse(codigo, AuditoriaTipos.Etiqueta(codigo))));
    }

    private static bool TryBuildFiltro(string? desde, string? hasta, string? usuario, string? tipo, string? objetivo, string? horaDesde, string? horaHasta,
        out AuditoriaFiltro filtro, out string error)
    {
        filtro = new AuditoriaFiltro(null, null, null, null);
        if (!ConsultaSuperAdmin.TryReadRango(desde, hasta, out var fechaDesde, out var hastaExclusivo, out error))
        {
            return false;
        }

        var tipoNormalizado = ConsultaSuperAdmin.Texto(tipo)?.ToUpperInvariant();
        if (tipoNormalizado is not null && !AuditoriaTipos.Todos.Contains(tipoNormalizado))
        {
            error = TipoInvalidoMessage;
            return false;
        }

        if (!LogAccesoFiltros.TryReadHoras(horaDesde, horaHasta, out var desdeHora, out var hastaHora, out error))
        {
            return false;
        }

        filtro = new AuditoriaFiltro(fechaDesde, hastaExclusivo, ConsultaSuperAdmin.Texto(usuario), tipoNormalizado,
            ConsultaSuperAdmin.Texto(objetivo), desdeHora, hastaHora);
        return true;
    }

    private static AuditoriaFilaResponse ToResponse(AuditoriaFila fila) => new(
        fila.Id,
        ConsultaSuperAdmin.Fecha(fila.Fecha),
        fila.Tipo,
        AuditoriaTipos.Etiqueta(fila.Tipo),
        fila.ActorSisuId,
        fila.ActorCorreo,
        fila.ObjetivoSisuId,
        fila.ObjetivoCorreo,
        fila.Campo,
        fila.ValorAnterior,
        fila.ValorNuevo);
}

public sealed record AuditoriaFilaResponse(
    long id,
    string fecha,
    string tipo,
    string tipoEtiqueta,
    long actorSisuId,
    string? actorCorreo,
    long? objetivoSisuId,
    string? objetivoCorreo,
    string campo,
    string? valorAnterior,
    string? valorNuevo);

public sealed record AuditoriaPaginaResponse(
    IReadOnlyList<AuditoriaFilaResponse> filas,
    long total,
    int pagina,
    int tamanoPagina);

/// <summary>Auditoría KPI cards: summary of every row the filters match (see <see cref="AuditoriaResumen"/>).</summary>
public sealed record AuditoriaResumenResponse(long total, long actores, long afectados, IReadOnlyList<AuditoriaConteoTipoResponse> tipos);

public sealed record AuditoriaConteoTipoResponse(string codigo, string etiqueta, long cantidad);

public sealed record AuditoriaTipoResponse(string codigo, string etiqueta);
