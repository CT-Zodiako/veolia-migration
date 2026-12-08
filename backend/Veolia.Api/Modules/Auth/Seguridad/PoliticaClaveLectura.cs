using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T3 (L9): the policy read of the login paths (lockout count in LoginRepository,
/// the forced password change in LoginController). A failed read never turns a login into an error and never makes the
/// rules stricter than a configured policy could: it gives <see cref="PoliticaClave.MasPermisiva"/>. A cancelled request
/// propagates.
/// T3b (L10 items 2, 6): also the second-factor step that hands out the change token, the change itself and the login
/// re-check. One warning (<see cref="AvisoIlegible"/>) for all of them, on one latch (<see cref="AvisoProceso"/> under DI;
/// tests pass their own): logged once per outage, re-armed by the next successful read.
/// </summary>
public static class PoliticaClaveLectura
{
    public static readonly string AvisoIlegible =
        $"No se pudo leer la política de contraseñas: mientras no se pueda leer, el ingreso usa la política más permisiva ({PoliticaClave.MasPermisiva.LongitudMinima} caracteres, "
        + $"sin mínimos de números ni de caracteres especiales, {PoliticaClave.MasPermisiva.IntentosBloqueo} intentos fallidos antes del bloqueo). "
        + "El aviso se vuelve a registrar solo si la política se lee bien y después vuelve a fallar.";

    /// <summary>The process-wide latch of <see cref="AvisoIlegible"/>, shared by every login path.</summary>
    public static OnceWarningLatch AvisoProceso { get; } = new();

    public static async Task<PoliticaClave> LeerOMasPermisivaAsync(IPoliticaClaveRepository politicaClave, ILogger logger, OnceWarningLatch aviso,
        CancellationToken cancellationToken)
    {
        PoliticaClave politica;
        try
        {
            politica = await politicaClave.GetAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (aviso.TryFire())
            {
                logger.LogWarning(ex, "{Aviso}", AvisoIlegible);
            }

            return PoliticaClave.MasPermisiva;
        }

        aviso.Rearmar();
        return politica;
    }
}
