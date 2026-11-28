namespace Veolia.Api.Modules.Auth.SuperAdmin;

public interface ISuperAdminRepository
{
    // F6 Perfil Superadmin (RF-F6-1): reads only the SISU_SUPERADMIN flag of an active user.
    Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken);

    // T8d (S6): reads the SISU_SUPERADMIN flag whatever SISU_ESTADO is. A deactivated superadmin account is still a
    // superadmin account for the exclusive profile (its live token must not reach normal endpoints).
    Task<bool> EsCuentaSuperAdminAsync(long sisuId, CancellationToken cancellationToken);
}
