using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// F6 Perfil Superadmin (RF-F6-1, RF-F6-4, RF-F6-8): access to access logs (F4), audit (F5) and
/// the superadmin grant/revoke screen is reserved to callers whose AUGE_SISUSUARIO row carries
/// the SISU_SUPERADMIN flag. The check reads only that flag: holding menu 204 "Usuarios" (user
/// admin, see <see cref="UserAdminAuthorization"/>) never grants it. Since S6 (T8, supersedes the S5/D14
/// default) the profile is exclusive: a superadmin reaches only the endpoints marked
/// <see cref="PermitirSuperAdminAttribute"/> (<see cref="SuperAdminExclusivoFilter"/>).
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

    // T8: registered scoped, so this is a per-request cache. The exclusivity filter and the controller's own
    // check share one read. Only successful reads are kept; a failure is re-thrown and read again next time.
    private readonly ConcurrentDictionary<long, bool> leidos = new();

    public async Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
    {
        if (leidos.TryGetValue(sisuId, out var esSuperAdmin))
        {
            return esSuperAdmin;
        }

        esSuperAdmin = await superAdminRepository.IsSuperAdminAsync(sisuId, cancellationToken);
        leidos[sisuId] = esSuperAdmin;
        return esSuperAdmin;
    }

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
