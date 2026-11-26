using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// F6 Perfil Superadmin (RF-F6-1, RF-F6-4, RF-F6-8): access to access logs (F4), audit (F5) and
/// the superadmin grant/revoke screen is reserved to callers whose AUGE_SISUSUARIO row carries
/// the SISU_SUPERADMIN flag. The check reads only that flag: holding menu 204 "Usuarios" (user
/// admin, see <see cref="UserAdminAuthorization"/>) never grants it, and being superadmin grants
/// no admin rights (odd/tasks/seguridad.md S5, open D14).
/// Controllers call this before touching the repository; a non-null result is the rejection
/// to return as is.
/// </summary>
public interface ISuperAdminAuthorization
{
    /// <summary>Allows only superadministrators.</summary>
    Task<IActionResult?> RequireSuperAdminAsync(HttpRequest request, CancellationToken cancellationToken);

    Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken);
}

public sealed class SuperAdminAuthorization(ISuperAdminRepository superAdminRepository) : ISuperAdminAuthorization
{
    public const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";

    public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
        => superAdminRepository.IsSuperAdminAsync(sisuId, cancellationToken);

    public async Task<IActionResult?> RequireSuperAdminAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var token = request.Headers["x-access-token"].FirstOrDefault();
        if (!AuthTokenContextAccessor.TryRead(token, out var caller))
        {
            return new UnauthorizedObjectResult(new { message = "No Autorizado!" });
        }

        if (await IsSuperAdminAsync(caller.SisuId, cancellationToken))
        {
            return null;
        }

        return new ObjectResult(new { message = NotSuperAdminMessage }) { StatusCode = StatusCodes.Status403Forbidden };
    }
}
