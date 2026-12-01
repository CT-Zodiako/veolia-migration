using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// F2 "Módulo de Seguridad" (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2).
/// T9 (S2, S6; user, verbatim: "lo de modulo de seguridad paso a lo de superusuarios a ese menu"): the screen
/// moved to the Superadministrador section, so its endpoints (seguridad/politicaClave GET and PUT) are reserved to
/// active superadmins, checked server-side before anything else; admins (menu 204) and everyone else get the
/// superadmin guard's 403 (superadmin-multisistema T2: the session must be in the superadmin mode too). They are
/// allowlisted for that mode ([PermitirSuperAdmin]). The active policy
/// is still readable by every signed-in user so the password forms can validate before sending (RF-F2-6).
/// </summary>
[ApiController]
[Route("api/v1/auth")]
public class SeguridadController(
    IPoliticaClaveRepository politicaClaveRepository,
    ISuperAdminAuthorization superAdminAuthorization) : ControllerBase
{
    public const string ActualizadaMessage = "Política de contraseñas actualizada";
    public const string CamposObligatoriosMessage = "Debe indicar longitudMinima, exigirNumeros y exigirEspecial";
    public static readonly string BajoPisoMessage = $"La longitud mínima no puede ser menor a {PoliticaClave.LongitudMinimaPiso} caracteres";
    public static readonly string SobreTechoMessage = $"La longitud mínima no puede ser mayor a {PoliticaClave.LongitudMinimaTecho} caracteres";

    // RF-F2-6: hint for the registro / cambio de contraseña forms (any authenticated user; the
    // token middleware already rejects anonymous calls).
    [HttpGet("politicaClave")]
    [PermitirSuperAdmin] // T8 (S6): the own password change form reads the policy.
    public async Task<IActionResult> GetPoliticaVigente(CancellationToken cancellationToken)
        => Ok(ToResponse(await politicaClaveRepository.GetAsync(cancellationToken)));

    // RF-F2-1: Módulo de Seguridad screen load (T9: superadmin section).
    [HttpGet("seguridad/politicaClave")]
    [PermitirSuperAdmin] // T9 (S2, S6): superadmin section.
    public async Task<IActionResult> GetPoliticaAdmin(CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        return Ok(ToResponse(await politicaClaveRepository.GetAsync(cancellationToken)));
    }

    // RF-F2-2..4: the minimum length cannot go below the 10-character system floor.
    // The superadmin guard runs before the body is validated: a non-superadmin always gets 403.
    [HttpPut("seguridad/politicaClave")]
    [PermitirSuperAdmin] // T9 (S2, S6): superadmin section.
    public async Task<IActionResult> PutPoliticaAdmin([FromBody] PoliticaClaveRequest? request, CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (request?.longitudMinima is not { } longitudMinima
            || request.exigirNumeros is not { } exigirNumeros
            || request.exigirEspecial is not { } exigirEspecial)
        {
            return BadRequest(new { message = CamposObligatoriosMessage });
        }

        if (longitudMinima < PoliticaClave.LongitudMinimaPiso)
        {
            return BadRequest(new { message = BajoPisoMessage });
        }

        if (longitudMinima > PoliticaClave.LongitudMinimaTecho)
        {
            return BadRequest(new { message = SobreTechoMessage });
        }

        // The acting superadmin is recorded with the change: never save without a readable SISU_ID.
        if (!AuthTokenContextAccessor.TryRead(Request.Headers["x-access-token"].FirstOrDefault(), out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        // RF-F2-9: the repository audits each changed parameter (previous/new value, acting user,
        // date-time) in the same transaction as the change (odd/tasks/seguridad.md T4).
        var cambio = await politicaClaveRepository.UpdateAsync(
            new PoliticaClave(longitudMinima, exigirNumeros, exigirEspecial), caller.SisuId, cancellationToken);

        return Ok(new { message = ActualizadaMessage, politica = ToResponse(cambio.Nueva) });
    }

    private static PoliticaClaveResponse ToResponse(PoliticaClave politica)
        => new(politica.LongitudMinima, politica.ExigirNumeros, politica.ExigirEspecial,
            PoliticaClave.LongitudMinimaPiso, PoliticaClave.LongitudMinimaTecho);
}

public sealed record PoliticaClaveRequest(int? longitudMinima, bool? exigirNumeros, bool? exigirEspecial);

public sealed record PoliticaClaveResponse(
    int longitudMinima,
    bool exigirNumeros,
    bool exigirEspecial,
    int longitudMinimaPiso,
    int longitudMinimaTecho);
