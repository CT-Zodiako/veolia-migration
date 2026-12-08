using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T3 (L9): the policy read of the login paths (lockout count in LoginRepository,
/// the forced password change in LoginController). A failed read never turns a login into an error and never makes the
/// rules stricter than a configured policy could: it gives <see cref="PoliticaClave.MasPermisiva"/> and warns once per
/// <paramref name="aviso"/> latch (one per process under DI). A cancelled request propagates.
/// </summary>
public static class PoliticaClaveLectura
{
    public static async Task<PoliticaClave> LeerOMasPermisivaAsync(IPoliticaClaveRepository politicaClave, ILogger logger, OnceWarningLatch aviso,
        string mensaje, CancellationToken cancellationToken)
    {
        try
        {
            return await politicaClave.GetAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (aviso.TryFire())
            {
                logger.LogWarning(ex, "{Aviso}", mensaje);
            }

            return PoliticaClave.MasPermisiva;
        }
    }
}
