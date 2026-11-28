namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// odd/tasks/seguridad.md T8c (verifier blocker B1): marks a request whose x-access-token the token middleware
/// (<see cref="AuthJwtParityMiddleware"/>) actually verified — signature, expiry and dead-token list. Only those
/// requests are checked by <see cref="SuperAdminExclusivoFilter"/>; a request the middleware did not verify (routes
/// outside /api/v1 such as GET /api/health, or the anonymous login routes) carries an unverified, possibly forged
/// token, so nothing may be looked up or decided from it.
/// </summary>
public static class AuthTokenValidado
{
    private static readonly object Clave = new();

    /// <summary>Called by the token middleware once every check passed, right before the request continues.</summary>
    public static void Marcar(HttpContext context) => context.Items[Clave] = true;

    public static bool EsValidado(HttpContext context)
        => context.Items.TryGetValue(Clave, out var valor) && valor is true;
}
