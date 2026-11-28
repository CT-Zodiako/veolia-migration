using Microsoft.Extensions.DependencyInjection;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T4: POST login only issues a session with a second-factor proof. Tests about other
/// login behaviour (log events, superadmin flag, SISU_ID shapes, policy) get a real proof from the host's own
/// <see cref="SegundoFactorSesiones"/> through its public flow (start the attempt, complete it), the same calls the
/// second-factor routes make after a valid code; the full HTTP flow is covered by SegundoFactorLoginContractTests.
/// </summary>
internal static class SegundoFactorPrueba
{
    internal static string Comprobante(IServiceProvider services, long sisuId)
        => Comprobante(services.GetRequiredService<SegundoFactorSesiones>(), sisuId);

    internal static string Comprobante(SegundoFactorSesiones sesiones, long sisuId)
    {
        var paso = sesiones.LeerPaso(sesiones.IniciarPaso(sisuId, "prueba@veolia.com", superAdmin: false))!;
        return sesiones.Completar(paso)!;
    }
}
