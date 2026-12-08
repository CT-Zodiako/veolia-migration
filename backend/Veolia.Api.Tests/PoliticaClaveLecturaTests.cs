using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T3b (L10 item 6): the policy read of the login paths (lockout count, forced
/// change at validate-credentials, the second-factor step, the change itself and the login re-check) shares one warning:
/// an unreadable policy is replaced by the most lenient one and warned once; a successful read re-arms the warning, so the
/// next outage is warned again.
/// </summary>
public sealed class PoliticaClaveLecturaTests
{
    private const string Aviso = "No se pudo leer la política de contraseñas: mientras no se pueda leer, el ingreso usa la política más permisiva "
        + "(10 caracteres, sin mínimos de números ni de caracteres especiales, 10 intentos fallidos antes del bloqueo). "
        + "El aviso se vuelve a registrar solo si la política se lee bien y después vuelve a fallar.";

    [Fact]
    public async Task Outage_WarnsOnce_UntilASuccessfulReadReArmsTheWarning()
    {
        var politica = new PoliticaConmutable { Falla = true };
        var logger = new Registro();
        var aviso = new OnceWarningLatch();

        Assert.Equal(PoliticaClave.MasPermisiva, await PoliticaClaveLectura.LeerOMasPermisivaAsync(politica, logger, aviso, default));
        Assert.Equal(PoliticaClave.MasPermisiva, await PoliticaClaveLectura.LeerOMasPermisivaAsync(politica, logger, aviso, default));
        Assert.Equal([(LogLevel.Warning, Aviso)], logger.Entradas.ToArray());

        politica.Falla = false;
        Assert.Equal(PoliticaClave.PorDefecto, await PoliticaClaveLectura.LeerOMasPermisivaAsync(politica, logger, aviso, default));
        Assert.Single(logger.Entradas);

        politica.Falla = true;
        Assert.Equal(PoliticaClave.MasPermisiva, await PoliticaClaveLectura.LeerOMasPermisivaAsync(politica, logger, aviso, default));
        Assert.Equal([(LogLevel.Warning, Aviso), (LogLevel.Warning, Aviso)], logger.Entradas.ToArray());
        Assert.Equal(Aviso, PoliticaClaveLectura.AvisoIlegible);
    }

    // PRESERVE: a cancelled request still propagates and warns nothing.
    [Fact]
    public async Task CancelledRequest_Propagates_AndWarnsNothing()
    {
        var logger = new Registro();
        using var cancelado = new CancellationTokenSource();
        cancelado.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => PoliticaClaveLectura.LeerOMasPermisivaAsync(
            new PoliticaConmutable { Cancelar = true }, logger, new OnceWarningLatch(), cancelado.Token));
        Assert.Empty(logger.Entradas);
    }

    private sealed class PoliticaConmutable : IPoliticaClaveRepository
    {
        public bool Falla { get; set; }
        public bool Cancelar { get; init; }

        public Task<PoliticaClave> GetAsync(CancellationToken cancellationToken)
        {
            if (Cancelar)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return Falla ? throw SuperAdminRepositoryFailClosedTests.MakeOra(3135) : Task.FromResult(PoliticaClave.PorDefecto);
        }

        public Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Registro : ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entradas { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entradas.Enqueue((logLevel, formatter(state, exception)));
    }
}
