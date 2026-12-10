using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// F2 "Módulo de Seguridad" (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2).
/// T9 (S2, S6; user, verbatim: "lo de modulo de seguridad paso a lo de superusuarios a ese menu"): the screen
/// moved to the Control section, so its endpoints (seguridad/politicaClave GET and PUT) are reserved to
/// active superadmins, checked server-side before anything else; admins (menu 204) and everyone else get the
/// superadmin guard's 403 (superadmin-multisistema T2: the session must be in the superadmin mode too). They are
/// allowlisted for that mode ([PermitirSuperAdmin]). The active policy
/// is still readable by every signed-in user so the password forms can validate before sending (RF-F2-6).
/// odd/tasks/politica-clave-parametrizable.md S1-S4, S7: the policy is minimum length, minimum digits, minimum special
/// characters and failed attempts before the lockout; out-of-range values are rejected and nothing is stored.
/// </summary>
[ApiController]
[Route("api/v1/auth")]
public class SeguridadController(
    IPoliticaClaveRepository politicaClaveRepository,
    ISuperAdminAuthorization superAdminAuthorization) : ControllerBase
{
    public const string ActualizadaMessage = "Política de contraseñas actualizada";
    public const string CamposObligatoriosMessage = "Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo";
    public static readonly string BajoPisoMessage = $"La longitud mínima no puede ser menor a {PoliticaClave.LongitudMinimaPiso} caracteres";
    public static readonly string SobreTechoMessage = $"La longitud mínima no puede ser mayor a {PoliticaClave.LongitudMinimaTecho} caracteres";
    public const string NumerosNegativoMessage = "El mínimo de números no puede ser negativo";
    public const string EspecialesNegativoMessage = "El mínimo de caracteres especiales no puede ser negativo";
    public static readonly string IntentosFueraDeRangoMessage =
        $"Los intentos fallidos antes del bloqueo deben estar entre {PoliticaClave.IntentosBloqueoMinimo} y {PoliticaClave.IntentosBloqueoMaximo}";

    public static string CantidadesSobreLongitudMessage(int minimoNumeros, int minimoEspeciales, int longitudMinima)
        => $"La suma del mínimo de números ({minimoNumeros}) y de caracteres especiales ({minimoEspeciales}) no puede ser mayor a la longitud mínima ({longitudMinima})";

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

    // RF-F2-2..4, S7: length 10..72, counts >= 0 with digits + specials <= length, attempts 1..10.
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
            || request.minimoNumeros is not { } minimoNumeros
            || request.minimoEspeciales is not { } minimoEspeciales
            || request.intentosBloqueo is not { } intentosBloqueo)
        {
            return BadRequest(new { message = CamposObligatoriosMessage });
        }

        var politica = new PoliticaClave(longitudMinima, minimoNumeros, minimoEspeciales, intentosBloqueo);
        if (FueraDeLimites(politica) is { } rechazo)
        {
            return BadRequest(new { message = rechazo });
        }

        // The acting superadmin is recorded with the change: never save without a readable SISU_ID.
        if (!AuthTokenContextAccessor.TryRead(Request.Headers["x-access-token"].FirstOrDefault(), out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        // RF-F2-9: the repository audits each changed parameter (previous/new value, acting user,
        // date-time) in the same transaction as the change (odd/tasks/seguridad.md T4).
        var cambio = await politicaClaveRepository.UpdateAsync(politica, caller.SisuId, cancellationToken);

        return Ok(new { message = ActualizadaMessage, politica = ToResponse(cambio.Nueva) });
    }

    /// <summary>S7 limits, checked in the order length, digits, specials, digits + specials, attempts; null when valid.</summary>
    private static string? FueraDeLimites(PoliticaClave politica)
    {
        if (politica.LongitudMinima < PoliticaClave.LongitudMinimaPiso)
        {
            return BajoPisoMessage;
        }

        if (politica.LongitudMinima > PoliticaClave.LongitudMinimaTecho)
        {
            return SobreTechoMessage;
        }

        if (politica.MinimoNumeros < 0)
        {
            return NumerosNegativoMessage;
        }

        if (politica.MinimoEspeciales < 0)
        {
            return EspecialesNegativoMessage;
        }

        // long: two large counts must not overflow into a sum that passes the check.
        if ((long)politica.MinimoNumeros + politica.MinimoEspeciales > politica.LongitudMinima)
        {
            return CantidadesSobreLongitudMessage(politica.MinimoNumeros, politica.MinimoEspeciales, politica.LongitudMinima);
        }

        if (politica.IntentosBloqueo is < PoliticaClave.IntentosBloqueoMinimo or > PoliticaClave.IntentosBloqueoMaximo)
        {
            return IntentosFueraDeRangoMessage;
        }

        return null;
    }

    /// <summary>Also the policy shown by the forced password change of the login (odd/tasks/politica-clave-parametrizable.md T3).</summary>
    public static PoliticaClaveResponse ToResponse(PoliticaClave politica)
        => new(politica.LongitudMinima, politica.MinimoNumeros, politica.MinimoEspeciales, politica.IntentosBloqueo,
            PoliticaClave.LongitudMinimaPiso, PoliticaClave.LongitudMinimaTecho,
            PoliticaClave.IntentosBloqueoMinimo, PoliticaClave.IntentosBloqueoMaximo);
}

public sealed record PoliticaClaveRequest(int? longitudMinima, int? minimoNumeros, int? minimoEspeciales, int? intentosBloqueo);

public sealed record PoliticaClaveResponse(
    int longitudMinima,
    int minimoNumeros,
    int minimoEspeciales,
    int intentosBloqueo,
    int longitudMinimaPiso,
    int longitudMinimaTecho,
    int intentosBloqueoMinimo,
    int intentosBloqueoMaximo);
