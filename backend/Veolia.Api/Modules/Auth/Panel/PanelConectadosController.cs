using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Presencia;

namespace Veolia.Api.Modules.Auth.Panel;

/// <summary>
/// "Conectados ahora" of the superadmin Panel (odd/tasks/conectados.md T2, contract S7):
/// <c>GET api/v1/auth/panel/conectados</c>, active superadmins only (same server-side guard as the other panel
/// routes: 403 for anyone else). Read from memory (<see cref="PresenciaUsuarios"/>), no database read.
/// <para>
/// Response: ventanaMinutos (5), generadoEn, total, activos, inactivos, porSistema [{sistema, cantidad}] (most users
/// first, then by name), usuarios [{sisuId, correo, nombre, sistema, desde, ultimaSenal, ultimaActividad, estado,
/// esSuperAdmin}] ordered ACTIVO first, then ultimaActividad descending. estado = ACTIVO when ultimaActividad is
/// within the last 5 min, otherwise INACTIVO. Timestamps are ISO 8601 UTC (<c>AAAA-MM-DDTHH:mm:ssZ</c>).
/// </para>
/// </summary>
[ApiController]
[Route("api/v1/auth/panel")]
[PermitirSuperAdmin] // T8 (S6): superadmin section.
public class PanelConectadosController(
    PresenciaUsuarios presencia,
    ISuperAdminAuthorization superAdminAuthorization) : ControllerBase
{
    public const string EstadoActivo = "ACTIVO";
    public const string EstadoInactivo = "INACTIVO";

    [HttpGet("conectados")]
    public async Task<IActionResult> Conectados(CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        Response.Headers.CacheControl = "no-store";
        var lista = presencia.Listar();
        var usuarios = lista.Usuarios.Select(u => new PanelConectadoResponse(
                u.SisuId,
                u.Correo,
                u.Nombre,
                u.Sistema,
                Utc(u.Desde),
                Utc(u.UltimaSenal),
                Utc(u.UltimaActividad),
                u.Activo ? EstadoActivo : EstadoInactivo,
                u.EsSuperAdmin))
            .ToList();
        var activos = lista.Usuarios.Count(u => u.Activo);
        var porSistema = lista.Usuarios
            .GroupBy(u => u.Sistema, StringComparer.Ordinal)
            .Select(grupo => new PanelConectadosSistemaResponse(grupo.Key, grupo.Count()))
            .OrderByDescending(s => s.cantidad)
            .ThenBy(s => s.sistema, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.sistema, StringComparer.Ordinal)
            .ToList();

        return Ok(new PanelConectadosResponse(
            PresenciaUsuarios.VentanaMinutos,
            Utc(lista.GeneradoEn),
            usuarios.Count,
            activos,
            usuarios.Count - activos,
            porSistema,
            usuarios));
    }

    private static string Utc(DateTimeOffset momento)
        => momento.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}

public sealed record PanelConectadosSistemaResponse(string sistema, int cantidad);

public sealed record PanelConectadoResponse(
    long sisuId,
    string? correo,
    string nombre,
    string sistema,
    string desde,
    string ultimaSenal,
    string ultimaActividad,
    string estado,
    bool esSuperAdmin);

public sealed record PanelConectadosResponse(
    int ventanaMinutos,
    string generadoEn,
    int total,
    int activos,
    int inactivos,
    IReadOnlyList<PanelConectadosSistemaResponse> porSistema,
    IReadOnlyList<PanelConectadoResponse> usuarios);
