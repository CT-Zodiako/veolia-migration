namespace Veolia.Api.Modules.Auth.SuperAdmin;

public interface ISuperAdminRepository
{
    // F6 Perfil Superadmin (RF-F6-1): reads only the SISU_SUPERADMIN flag of an active user.
    Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken);
}
