using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Tests;

/// <summary>
/// T8 (odd/tasks/seguridad.md S6): every authenticated request now reads the caller's superadmin flag
/// (SuperAdminExclusivoFilter), and a failed read answers 503 (fail closed). Test hosts that fake the Oracle
/// connection for other modules declare here that none of their callers is a superadmin, so their requests
/// reach the controllers exactly as before.
/// </summary>
internal static class TestSuperAdmins
{
    internal static IServiceCollection SinSuperAdmins(this IServiceCollection services)
    {
        services.RemoveAll<ISuperAdminRepository>();
        services.AddSingleton<ISuperAdminRepository>(new NingunSuperAdminRepository());
        return services;
    }

    private sealed class NingunSuperAdminRepository : ISuperAdminRepository
    {
        public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<bool> EsCuentaSuperAdminAsync(long sisuId, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}
