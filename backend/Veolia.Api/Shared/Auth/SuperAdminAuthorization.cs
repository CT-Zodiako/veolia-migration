using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// F6 Perfil Superadmin (RF-F6-1, RF-F6-4, RF-F6-8): access to access logs (F4), audit (F5) and the superadmin
/// section is reserved to callers whose AUGE_SISUSUARIO row carries the SISU_SUPERADMIN flag (active account). The
/// check reads only that flag: holding menu 204 "Usuarios" (user admin, see <see cref="UserAdminAuthorization"/>) never
/// grants it. odd/tasks/superadmin-multisistema.md T2 (S4 "cada uno separado"): the section also requires the session
/// to be in the superadmin mode (<see cref="AuthTokenContext.ModoSuperAdmin"/>); a normal-system session is refused
/// before any lookup, superadmin or not. Outside the section the mode is enforced by <see cref="SuperAdminExclusivoFilter"/>.
/// Controllers call this before touching the repository; a non-null result is the rejection to return as is.
/// </summary>
public interface ISuperAdminAuthorization
{
    /// <summary>Allows only an active superadmin whose session is in the superadmin mode.</summary>
    Task<IActionResult?> RequireSuperAdminAsync(HttpRequest request, CancellationToken cancellationToken);

    /// <summary>Active superadmin (SISU_SUPERADMIN = 1 and SISU_ESTADO = 1).</summary>
    Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken);
}

public sealed class SuperAdminAuthorization(ISuperAdminRepository superAdminRepository) : ISuperAdminAuthorization
{
    public const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";

    // T8: registered scoped, so this is a per-request cache. The mode filter and the controller's own check share
    // one read. Only successful reads are kept; a failure is re-thrown and read again next time.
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

        if (caller.ModoSuperAdmin && await IsSuperAdminAsync(caller.SisuId, cancellationToken))
        {
            return null;
        }

        return new ObjectResult(new { message = NotSuperAdminMessage }) { StatusCode = StatusCodes.Status403Forbidden };
    }
}
