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

    /// <summary>Active superadmin (SISU_SUPERADMIN = 1 and SISU_ESTADO = 1): the superadmin section guard.</summary>
    Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken);

    /// <summary>
    /// T8d: superadmin account (SISU_SUPERADMIN = 1) whatever its estado: the exclusive-profile filter, so a
    /// deactivated superadmin with a live token is still kept out of the normal endpoints; T9 (L67): also the layout
    /// menu calls (getUserMenu, getGeneralMenuTree), which answer such an account an empty menu.
    /// </summary>
    Task<bool> EsCuentaSuperAdminAsync(long sisuId, CancellationToken cancellationToken);
}

public sealed class SuperAdminAuthorization(ISuperAdminRepository superAdminRepository) : ISuperAdminAuthorization
{
    public const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";

    // T8: registered scoped, so this is a per-request cache. The exclusivity filter and the controller's own
    // check share one read. Only successful reads are kept; a failure is re-thrown and read again next time.
    private readonly ConcurrentDictionary<long, bool> leidos = new();

    // T8d: same per-request cache for the flag regardless of estado. The two answers imply each other in one
    // direction each (an active superadmin is a superadmin account; no account means no active superadmin), so a
    // request still reads AUGE_SISUSUARIO at most once in the common cases (filter + controller check).
    private readonly ConcurrentDictionary<long, bool> cuentas = new();

    public async Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
    {
        if (leidos.TryGetValue(sisuId, out var esSuperAdmin))
        {
            return esSuperAdmin;
        }

        if (cuentas.TryGetValue(sisuId, out var esCuenta) && !esCuenta)
        {
            leidos[sisuId] = false;
            return false;
        }

        esSuperAdmin = await superAdminRepository.IsSuperAdminAsync(sisuId, cancellationToken);
        leidos[sisuId] = esSuperAdmin;
        return esSuperAdmin;
    }

    public async Task<bool> EsCuentaSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
    {
        if (cuentas.TryGetValue(sisuId, out var esCuenta))
        {
            return esCuenta;
        }

        if (leidos.TryGetValue(sisuId, out var esSuperAdmin) && esSuperAdmin)
        {
            cuentas[sisuId] = true;
            return true;
        }

        esCuenta = await superAdminRepository.EsCuentaSuperAdminAsync(sisuId, cancellationToken);
        cuentas[sisuId] = esCuenta;
        return esCuenta;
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
