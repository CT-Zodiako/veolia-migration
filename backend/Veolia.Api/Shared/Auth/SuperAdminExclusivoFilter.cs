using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// odd/tasks/seguridad.md T8, S6 (user, verbatim): "Menú + API: perfil exclusivo de verdad". Registered for every
/// controller in Program.cs; it runs after the token middleware (AuthJwtParityMiddleware) and before model binding.
/// A caller whose AUGE_SISUSUARIO row carries SISU_SUPERADMIN = 1 (read with
/// <see cref="ISuperAdminAuthorization.EsCuentaSuperAdminAsync"/>: the flag WHATEVER SISU_ESTADO is, T8d) gets 403 on
/// every endpoint not marked
/// <see cref="PermitirSuperAdminAttribute"/>, whatever menus or roles they hold. Callers that are not superadmin pass
/// unchanged, and allowlisted endpoints skip the lookup entirely.
/// T8d (T8b verifier blocker): a superadmin deactivated with superadmin/desactivar keeps a live token for up to 12 h;
/// it is still a superadmin account, so normal endpoints stay closed to it (even with menu 204), while the superadmin
/// section guard keeps requiring an ACTIVE superadmin (<see cref="ISuperAdminAuthorization.IsSuperAdminAsync"/>) and
/// answers it 403 too — the deactivated account reaches nothing.
/// Cost: at most one indexed read (AUGE_SISUSUARIO by SISU_ID) per request; the scoped
/// <see cref="SuperAdminAuthorization"/> keeps the result, so a controller that checks the flag again reuses it.
/// Fail closed: if the flag cannot be read the caller might be a superadmin, so the request is refused with 503
/// and logged (SISU_ID and route only); it is never let through. A cancelled request propagates.
/// Only requests whose token the middleware verified are checked (T8c, verifier blocker B1;
/// <see cref="AuthTokenValidado"/>): outside /api/v1 (e.g. GET /api/health) and on the anonymous login routes the
/// token is unverified and possibly forged, so the filter does nothing there — no lookup, no 403/503 — exactly as
/// before it existed; otherwise a forged unsigned token would reveal which SISU_IDs are superadmins.
/// A verified token whose caller cannot be read (signed and live, but without SISU_ID/idSistema) fails closed with
/// the middleware's own invalid-token answer, 401 "No Autorizado!": the caller might be a superadmin, and the
/// frontend already treats 401 as "sign in again".
/// </summary>
public sealed class SuperAdminExclusivoFilter(
    ISuperAdminAuthorization superAdminAuthorization,
    ILogger<SuperAdminExclusivoFilter> logger) : IAsyncAuthorizationFilter
{
    public const string ExclusivoMessage = "El perfil superadministrador solo puede acceder a la sección de superadministración.";
    public const string VerificacionNoDisponibleMessage = "No se pudo verificar el perfil del usuario. Intente de nuevo en unos minutos.";

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor.EndpointMetadata.OfType<PermitirSuperAdminAttribute>().Any()
            || !AuthTokenValidado.EsValidado(context.HttpContext))
        {
            return;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(context.HttpContext.Request, out var caller))
        {
            logger.LogWarning(
                "Token verificado sin usuario legible (SISU_ID/idSistema); se rechaza {Ruta} con 401 (fail closed).",
                context.HttpContext.Request.Path.Value);
            context.Result = new ObjectResult(new { message = AuthJwtParityMiddleware.UnauthorizedMessage })
            {
                StatusCode = StatusCodes.Status401Unauthorized
            };
            return;
        }

        var cancellationToken = context.HttpContext.RequestAborted;
        bool esCuentaSuperAdmin;
        try
        {
            esCuentaSuperAdmin = await superAdminAuthorization.EsCuentaSuperAdminAsync(caller.SisuId, cancellationToken);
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

        if (esCuentaSuperAdmin)
        {
            context.Result = new ObjectResult(new { message = ExclusivoMessage }) { StatusCode = StatusCodes.Status403Forbidden };
        }
    }

    /// <summary>503 answered when the superadmin flag cannot be read (also used by getUserMenu).</summary>
    public static IActionResult VerificacionNoDisponible()
        => new ObjectResult(new { message = VerificacionNoDisponibleMessage }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
}
