using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Usuarios;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2 (S5): "Desbloquear" of the users screen. User admins only (menu 204,
/// <see cref="IUserAdminAuthorization"/>, checked first, before the body is read: T2b, same rule as the superadmin routes,
/// <see cref="CuerpoSolicitud"/>); a superadmin account answers 403 like every write of Usuarios (L17,
/// <see cref="SuperAdminProteccion"/> on the locked row): another superadmin unlocks it from Superadministradores.
/// 200 <c>{ message }</c> also when the account was not locked (nothing written); 404 unknown user; 400 missing id,
/// malformed body or the caller's own account (L8: nobody unlocks themselves); 409 before F9-T2-SISU_BLOQUEO.sql (T2b).
/// </summary>
[ApiController]
[Route("api/v1/auth")]
[SuperAdminProtegidoFilter]
public sealed class UsuariosDesbloqueoController(
    IUserAdminAuthorization userAdminAuthorization,
    ICuentaDesbloqueoRepository desbloqueo) : ControllerBase
{
    public const string Desbloqueado = "Usuario desbloqueado: ya puede ingresar con su contraseña.";
    public const string NoBloqueado = "El usuario no estaba bloqueado";
    public const string UsuarioNoEncontrado = "Usuario no encontrado";
    public const string UsuarioObligatorio = "Debe indicar el usuario (id)";
    public const string DesbloqueoPropio = "No puede desbloquear su propia cuenta: pídaselo a otro administrador.";

    [HttpPost("desbloquearUsuario")]
    public async Task<IActionResult> Desbloquear(CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var cuerpo = await CuerpoSolicitud.LeerAsync<DesbloqueoRequest>(Request, cancellationToken);
        if (!cuerpo.Valido)
        {
            return BadRequest(new { message = SuperAdminMensajes.SolicitudInvalida });
        }

        if (cuerpo.Valor?.id is not { } id || id <= 0)
        {
            return BadRequest(new { message = UsuarioObligatorio });
        }

        if (id == caller.SisuId)
        {
            return BadRequest(new { message = DesbloqueoPropio });
        }

        return await desbloqueo.DesbloquearUsuarioAsync(id, caller.SisuId, cancellationToken) switch
        {
            DesbloqueoResultado.Desbloqueado => Ok(new { message = Desbloqueado }),
            DesbloqueoResultado.NoBloqueado => Ok(new { message = NoBloqueado }),
            DesbloqueoResultado.BloqueoNoDisponible => Conflict(new { message = UsuarioEscritura.DesbloqueoNoDisponible }),
            _ => NotFound(new { message = UsuarioNoEncontrado })
        };
    }
}

public sealed record DesbloqueoRequest(long? id);
