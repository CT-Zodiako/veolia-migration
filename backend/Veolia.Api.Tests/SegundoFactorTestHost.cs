using System.Runtime.CompilerServices;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T3: the API refuses to start without SegundoFactor:ClaveCifrado (32-byte base64
/// key, S7). The test host gets an obviously fake key (bytes 1..32) through the same environment variable
/// the server uses, once per test process, so every WebApplicationFactory starts without per-factory setup;
/// a test that needs another value overrides it with UseSetting. Production has no bypass.
/// </summary>
internal static class SegundoFactorTestHost
{
    internal const string Variable = "SegundoFactor__ClaveCifrado";

    internal static readonly byte[] Clave = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    internal static string ClaveBase64 => Convert.ToBase64String(Clave);

    [ModuleInitializer]
    internal static void ConfigurarClaveDePrueba()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
        {
            Environment.SetEnvironmentVariable(Variable, ClaveBase64);
        }
    }
}

/// <summary>Movable clock for the 2FA tests: local wall clock = UTC = <see cref="Ahora"/>.</summary>
internal sealed class SegundoFactorReloj(DateTime inicio) : TimeProvider
{
    internal DateTime Ahora { get; private set; } = inicio;

    internal void Avanzar(TimeSpan intervalo) => Ahora += intervalo;

    public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Ahora, DateTimeKind.Utc));

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

/// <summary>
/// In-memory <see cref="ISegundoFactorRepository"/> with the same transaction contract (all or nothing per
/// operation), so multi-step scenarios (lockout with time travel, one-time codes) run against real state.
/// </summary>
internal sealed class SegundoFactorRepositorioMemoria : ISegundoFactorRepository
{
    internal Dictionary<long, SegundoFactorFila> Filas { get; } = [];
    internal Dictionary<long, List<CodigoRecuperacionFila>> Codigos { get; } = [];
    internal List<RegistroAuditoria> Auditorias { get; } = [];
    internal int Transacciones { get; private set; }
    private long siguienteCodigo = 1;

    public Task<SegundoFactorFila?> LeerAsync(long sisuId, CancellationToken cancellationToken)
        => Task.FromResult(Filas.GetValueOrDefault(sisuId));

    public async Task<T> EnTransaccionAsync<T>(long sisuId, Func<ISegundoFactorTransaccion, SegundoFactorFila?, Task<T>> operacion, CancellationToken cancellationToken)
    {
        Transacciones++;
        var filas = new Dictionary<long, SegundoFactorFila>(Filas);
        var codigos = Codigos.ToDictionary(c => c.Key, c => c.Value.ToList());
        var auditorias = Auditorias.Count;
        try
        {
            return await operacion(new Transaccion(this, sisuId), Filas.GetValueOrDefault(sisuId));
        }
        catch
        {
            Filas.Clear();
            foreach (var (k, v) in filas)
            {
                Filas[k] = v;
            }

            Codigos.Clear();
            foreach (var (k, v) in codigos)
            {
                Codigos[k] = v;
            }

            Auditorias.RemoveRange(auditorias, Auditorias.Count - auditorias);
            throw;
        }
    }

    private sealed class Transaccion(SegundoFactorRepositorioMemoria db, long sisuId) : ISegundoFactorTransaccion
    {
        private SegundoFactorFila Fila => db.Filas[sisuId];

        public Task InsertarPendienteAsync(string secretoCifrado)
        {
            db.Filas.Add(sisuId, new SegundoFactorFila(sisuId, secretoCifrado, 0, null, 0, null, null));
            return Task.CompletedTask;
        }

        public Task ReemplazarPendienteAsync(string secretoCifrado)
        {
            Assert.Equal(0, Fila.Estado);
            db.Filas[sisuId] = Fila with { SecretoCifrado = secretoCifrado, UltimoPaso = null };
            return Task.CompletedTask;
        }

        public Task ActivarAsync(long paso)
        {
            db.Filas[sisuId] = Fila with { Estado = 1, UltimoPaso = paso, IntentosFallidos = 0, FechaUltimoFallo = null, BloqueadoHasta = null };
            return Task.CompletedTask;
        }

        public Task RegistrarAciertoAsync(long? paso)
        {
            db.Filas[sisuId] = Fila with { UltimoPaso = paso ?? Fila.UltimoPaso, IntentosFallidos = 0, FechaUltimoFallo = null, BloqueadoHasta = null };
            return Task.CompletedTask;
        }

        public Task RegistrarFalloAsync(int intentos, DateTime fechaFallo, DateTime? bloqueadoHasta)
        {
            db.Filas[sisuId] = Fila with { IntentosFallidos = intentos, FechaUltimoFallo = fechaFallo, BloqueadoHasta = bloqueadoHasta };
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<CodigoRecuperacionFila>> LeerCodigosAsync()
            => Task.FromResult<IReadOnlyList<CodigoRecuperacionFila>>(db.Codigos.GetValueOrDefault(sisuId)?.ToList() ?? []);

        public Task MarcarCodigoUsadoAsync(long codigoId)
        {
            var lista = db.Codigos[sisuId];
            var i = lista.FindIndex(c => c.Id == codigoId && !c.Usado);
            Assert.True(i >= 0);
            lista[i] = lista[i] with { Usado = true };
            return Task.CompletedTask;
        }

        public Task ReemplazarCodigosAsync(IReadOnlyList<string> hashes)
        {
            db.Codigos[sisuId] = hashes.Select(h => new CodigoRecuperacionFila(db.siguienteCodigo++, h, false)).ToList();
            return Task.CompletedTask;
        }

        public Task EliminarAsync()
        {
            db.Codigos.Remove(sisuId);
            db.Filas.Remove(sisuId);
            return Task.CompletedTask;
        }

        public Task AuditarAsync(RegistroAuditoria registro)
        {
            db.Auditorias.Add(registro);
            return Task.CompletedTask;
        }
    }
}
