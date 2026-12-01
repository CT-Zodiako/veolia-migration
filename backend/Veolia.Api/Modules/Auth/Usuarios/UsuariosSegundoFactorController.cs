using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Usuarios;

/// <summary>
/// odd/tasks/doble-factor.md T5 (S7; RF-F3-8 "el administrador puede restablecer el doble factor de un usuario",
/// RF-F4-4; D12 the reset stays with the admins): the "Doble factor" column and the reset action of Usuarios. User
/// admins only (menu 204, <see cref="IUserAdminAuthorization"/>, checked first); the superadmin mode never reaches
/// Usuarios (superadmin-multisistema T2, S4). An admin cannot reset their own second factor (400) and, as every write of
/// Usuarios (L17, <see cref="SuperAdminProteccion"/> on the locked rows), never a superadmin account, whoever asks (403).
/// </summary>
[ApiController]
[Route("api/v1/auth")]
[SuperAdminProtegidoFilter]
public sealed class UsuariosSegundoFactorController(
    IUserAdminAuthorization userAdminAuthorization,
    ISegundoFactorService segundoFactor,
    ILogAccesoRegistrador logAcceso) : ControllerBase
{
    /// <summary>State of every enrolled user (ACTIVO with its date, PENDIENTE); a user missing from the list is SIN_ENROLAR.</summary>
    [HttpGet("getSegundoFactorUsuarios")]
    public async Task<IActionResult> Estados(CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var estados = await segundoFactor.ListarEstadosAsync(cancellationToken);
        return Ok(estados.Select(SegundoFactorRestablecimiento.Fila).ToList());
    }

    /// <summary>Deletes the user's enrolment and recovery codes: they enrol again at the next login (S3).</summary>
    [HttpPost("restablecerSegundoFactor")]
    public async Task<IActionResult> Restablecer([FromBody] SegundoFactorRestablecerRequest? request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        if (request?.id is not > 0)
        {
            return BadRequest(new { message = SegundoFactorRestablecimiento.UsuarioObligatorio });
        }

        var resultado = await segundoFactor.RestablecerPorAdministradorAsync(request.id.Value, caller.SisuId, cancellationToken);
        if (resultado is ResultadoSegundoFactor.Restablecido)
        {
            // The L17 check let it through with a non-superadmin actor: the target is a normal account.
            await SegundoFactorRestablecimiento.RegistrarAsync(logAcceso, HttpContext, request.id.Value, superAdmin: false, cancellationToken);
        }

        return SegundoFactorRestablecimiento.Respuesta(resultado, SegundoFactorRestablecimiento.PropioAdministrador);
    }
}

public sealed record SegundoFactorRestablecerRequest(long? id);
