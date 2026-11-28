namespace Veolia.Api.Modules.Auth.Seguridad;

public interface IPoliticaClaveRepository
{
    // F2 (RF-F2-5): active policy read before registering, changing or resetting a password.
    Task<PoliticaClave> GetAsync(CancellationToken cancellationToken);

    // F2 (RF-F2-2..4): replaces the policy in one transaction and returns previous and new values.
    Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken);
}
