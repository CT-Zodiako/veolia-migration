using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6,
/// odd/tasks/seguridad.md S1, S4): list users with their flag and grant or revoke it. Every endpoint
/// checks the superadmin flag server-side first (an admin gets 403 and nothing changes, RF-F6-4); the
/// last-superadmin rule and the audit row are decided in the repository's locked transaction.
/// </summary>
[ApiController]
[Route("api/v1/auth/superadmin")]
[PermitirSuperAdmin] // T8 (S6): superadmin section.
public class SuperAdminController(
    ISuperAdminPerfilRepository perfilRepository,
    ISuperAdminAuthorization superAdminAuthorization) : ControllerBase
{
    [HttpGet("usuarios")]
    public async Task<IActionResult> Usuarios(CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        return Ok(await perfilRepository.ListarUsuariosAsync(cancellationToken));
    }

    [HttpPost("otorgar")]
    public Task<IActionResult> Otorgar([FromBody] SuperAdminCambioRequest? request, CancellationToken cancellationToken)
        => CambiarAsync(request, superAdmin: true, cancellationToken);

    [HttpPost("retirar")]
    public Task<IActionResult> Retirar([FromBody] SuperAdminCambioRequest? request, CancellationToken cancellationToken)
        => CambiarAsync(request, superAdmin: false, cancellationToken);

    private async Task<IActionResult> CambiarAsync(SuperAdminCambioRequest? request, bool superAdmin, CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryRead(Request.Headers["x-access-token"].FirstOrDefault(), out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        if (request?.sisuId is not > 0)
        {
            return BadRequest(new { message = SuperAdminMensajes.UsuarioObligatorio });
        }

        var resultado = await perfilRepository.CambiarPerfilAsync(request.sisuId.Value, superAdmin, caller.SisuId, cancellationToken);
        return resultado switch
        {
            CambioPerfilResultado.Aplicado => Ok(new { message = superAdmin ? SuperAdminMensajes.Otorgado : SuperAdminMensajes.Retirado }),
            CambioPerfilResultado.SinCambio => Ok(new { message = superAdmin ? SuperAdminMensajes.YaEraSuperAdmin : SuperAdminMensajes.NoEraSuperAdmin }),
            CambioPerfilResultado.UsuarioNoEncontrado => NotFound(new { message = SuperAdminMensajes.UsuarioNoEncontrado }),
            CambioPerfilResultado.UsuarioInactivo => BadRequest(new { message = SuperAdminMensajes.UsuarioInactivo }),
            CambioPerfilResultado.UltimoSuperAdmin => Conflict(new { message = SuperAdminMensajes.UltimoRetiro }),
            _ => StatusCode(StatusCodes.Status403Forbidden, new { message = SuperAdminAuthorization.NotSuperAdminMessage })
        };
    }
}

public sealed record SuperAdminCambioRequest(long? sisuId);
