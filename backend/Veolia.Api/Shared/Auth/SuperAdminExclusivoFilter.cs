using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// odd/tasks/seguridad.md T8, S6 (user, verbatim): "Menú + API: perfil exclusivo de verdad". Registered for every
/// controller in Program.cs; it runs after the token middleware (AuthJwtParityMiddleware) and before model binding.
/// A caller whose AUGE_SISUSUARIO row carries SISU_SUPERADMIN = 1 (read with <see cref="ISuperAdminAuthorization"/>,
/// the same flag the superadmin guard reads) gets 403 on every endpoint not marked
/// <see cref="PermitirSuperAdminAttribute"/>, whatever menus or roles they hold. Callers that are not superadmin pass
/// unchanged, and allowlisted endpoints skip the lookup entirely.
/// Cost: at most one indexed read (AUGE_SISUSUARIO by SISU_ID) per request; the scoped
/// <see cref="SuperAdminAuthorization"/> keeps the result, so a controller that checks the flag again reuses it.
/// Fail closed: if the flag cannot be read the caller might be a superadmin, so the request is refused with 503
/// and logged (SISU_ID and route only); it is never let through. A cancelled request propagates.
/// A request without a readable caller is left to the token middleware and the controller (nothing to identify).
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
            || !AuthTokenContextAccessor.TryReadCaller(context.HttpContext.Request, out var caller))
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

        if (esSuperAdmin)
        {
            context.Result = new ObjectResult(new { message = ExclusivoMessage }) { StatusCode = StatusCodes.Status403Forbidden };
        }
    }

    /// <summary>503 answered when the superadmin flag cannot be read (also used by getUserMenu).</summary>
    public static IActionResult VerificacionNoDisponible()
        => new ObjectResult(new { message = VerificacionNoDisponibleMessage }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
}
