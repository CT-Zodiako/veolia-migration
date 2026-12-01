using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// odd/tasks/superadmin-multisistema.md T2 (S3, S4, S6; supersedes the exclusive profile of seguridad.md S6/T8 and T8d).
/// Registered for every controller in Program.cs; it runs after the token middleware (AuthJwtParityMiddleware) and
/// before model binding. The session token's mode decides (<see cref="AuthTokenContext.ModoSuperAdmin"/>, never client
/// input):
/// <list type="bullet">
/// <item>Normal mode (any system): nothing to do, no lookup. A superadmin is any user of that system, authorized by the
/// endpoint's own checks with their menus and roles (S3); the superadmin section refuses this mode itself
/// (<see cref="ISuperAdminAuthorization.RequireSuperAdminAsync"/>).</item>
/// <item>Superadmin mode: only endpoints marked <see cref="PermitirSuperAdminAttribute"/>; anything else is 403
/// <see cref="ExclusivoMessage"/>. On every allowlisted request the caller must still be an ACTIVE superadmin
/// (<see cref="ISuperAdminAuthorization.IsSuperAdminAsync"/>, cached per request with the section guard), else 403
/// <see cref="SuperAdminAuthorization.NotSuperAdminMessage"/>: a revoked or deactivated superadmin's mode token reaches
/// only the routes marked <see cref="PermitirSuperAdminAttribute.SinPerfilVigente"/> (logout, switchSistema,
/// getSistemasByCorreo and the empty layout menus), so the user can leave the mode but sees nothing of the section.</item>
/// </list>
/// Fail closed: if the flag cannot be read the mode is not granted: 503, logged (SISU_ID and route only). A cancelled
/// request propagates.
/// Only requests whose token the middleware verified are checked (T8c, verifier blocker B1;
/// <see cref="AuthTokenValidado"/>): outside /api/v1 (e.g. GET /api/health) and on the anonymous login routes the
/// token is unverified and possibly forged, so the filter does nothing there. A verified token whose caller cannot be
/// read (signed and live, but without SISU_ID/idSistema, or an inconsistent mode) gets the middleware's own 401
/// "No Autorizado!" on non-allowlisted endpoints; allowlisted ones keep their own handling.
/// </summary>
public sealed class SuperAdminExclusivoFilter(
    ISuperAdminAuthorization superAdminAuthorization,
    ILogger<SuperAdminExclusivoFilter> logger) : IAsyncAuthorizationFilter
{
    public const string ExclusivoMessage = "El perfil superadministrador solo puede acceder a la sección de superadministración.";
    public const string VerificacionNoDisponibleMessage = "No se pudo verificar el perfil del usuario. Intente de nuevo en unos minutos.";

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (!AuthTokenValidado.EsValidado(context.HttpContext))
        {
            return;
        }

        var permisos = context.ActionDescriptor.EndpointMetadata.OfType<PermitirSuperAdminAttribute>().ToList();
        if (!AuthTokenContextAccessor.TryReadCaller(context.HttpContext.Request, out var caller))
        {
            if (permisos.Count > 0)
            {
                return;
            }

            logger.LogWarning(
                "Token verificado sin usuario legible (SISU_ID/idSistema); se rechaza {Ruta} con 401 (fail closed).",
                context.HttpContext.Request.Path.Value);
            context.Result = new ObjectResult(new { message = AuthJwtParityMiddleware.UnauthorizedMessage })
            {
                StatusCode = StatusCodes.Status401Unauthorized
            };
            return;
        }

        if (!caller.ModoSuperAdmin)
        {
            return;
        }

        if (permisos.Count == 0)
        {
            context.Result = new ObjectResult(new { message = ExclusivoMessage }) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        if (permisos.Any(permiso => permiso.SinPerfilVigente))
        {
            return;
        }

        var cancellationToken = context.HttpContext.RequestAborted;
        bool esSuperAdmin;
        try
        {
            esSuperAdmin = await superAdminAuthorization.IsSuperAdminAsync(caller.SisuId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "No se pudo leer el perfil superadministrador de SISU_ID {SisuId}; se rechaza {Ruta} con 503 (fail closed).",
                caller.SisuId, context.HttpContext.Request.Path.Value);
            context.Result = VerificacionNoDisponible();
            return;
        }

        if (!esSuperAdmin)
        {
            context.Result = new ObjectResult(new { message = SuperAdminAuthorization.NotSuperAdminMessage })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
        }
    }

    /// <summary>503 answered when the superadmin flag cannot be read.</summary>
    public static IActionResult VerificacionNoDisponible()
        => new ObjectResult(new { message = VerificacionNoDisponibleMessage }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
}
