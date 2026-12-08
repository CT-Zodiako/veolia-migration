using System.Collections.Concurrent;
using Veolia.Api.Modules.Auth.Presencia;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/conectados.md T2 (S3, S5, S7): in-memory presence of the users with an open Veolia page. One entry per
/// SISU_ID (tabs and devices merge), dropped 5 min after the last processed heartbeat; heartbeats closer than 20 s
/// are accepted but not re-processed (activo=true still upgrades ultimaActividad); correo/nombre/sistema are read
/// once per presence start (or when the session's system changes); estado ACTIVO = activity within 5 min.
/// </summary>
public sealed class PresenciaUsuariosTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero);

    private readonly RelojManual reloj = new(T0);
    private readonly LecturasFalsas lecturas = new();
    private readonly PresenciaUsuarios presencia;

    public PresenciaUsuariosTests()
    {
        presencia = new PresenciaUsuarios(reloj);
    }

    // ---------- Start of presence ----------

    [Fact]
    public async Task FirstHeartbeat_CreatesEntry_WithLookupData_AndAllTimesEqualNow()
    {
        await Senal(101, activo: false);

        var lista = presencia.Listar();

        Assert.Equal(T0, lista.GeneradoEn);
        var usuario = Assert.Single(lista.Usuarios);
        Assert.Equal(101, usuario.SisuId);
        Assert.Equal("u101@veolia.com", usuario.Correo);
        Assert.Equal("Usuario 101", usuario.Nombre);
        Assert.Equal("Sistema 10", usuario.Sistema);
        Assert.Equal(T0, usuario.Desde);
        Assert.Equal(T0, usuario.UltimaSenal);
        // S7: ultimaActividad = last heartbeat with activo=true, or the first heartbeat.
        Assert.Equal(T0, usuario.UltimaActividad);
        Assert.True(usuario.Activo);
        Assert.False(usuario.EsSuperAdmin);
        Assert.Equal(1, lecturas.Cantidad(101));
    }

    [Fact]
    public async Task Lookup_WithoutSystemName_FallsBackToSinSistema()
    {
        lecturas.SinSistema = true;

        await Senal(101, activo: true);

        Assert.Equal(PresenciaUsuarios.SinSistemaNombre, Assert.Single(presencia.Listar().Usuarios).Sistema);
    }

    [Fact]
    public async Task DeactivatedOrDeletedUser_IsNotShown()
    {
        lecturas.Ausentes.Add(202);

        await Senal(202, activo: true);

        Assert.Empty(presencia.Listar().Usuarios);
        Assert.Equal(0, presencia.CantidadEntradas);
    }

    // A1 (verifier follow-up): a null lookup (deactivated or deleted user with a live token) is remembered for 20 s,
    // so repeated heartbeats do not read the database every time; 20 s later the next heartbeat looks up again.
    [Fact]
    public async Task DeactivatedUser_NullLookupIsRemembered20s_ThenLookedUpAgain()
    {
        var activo = false;
        var llamadas = 0;
        Task<PresenciaDatosUsuario?> Leer()
        {
            llamadas++;
            return Task.FromResult(activo ? new PresenciaDatosUsuario("u202@veolia.com", "Usuario 202", "Sistema 10", false) : null);
        }

        await presencia.SenalAsync(202, 10, true, "t202", Leer);
        reloj.Avanzar(TimeSpan.FromSeconds(5));
        await presencia.SenalAsync(202, 10, true, "t202", Leer);
        reloj.Avanzar(TimeSpan.FromSeconds(14)); // 19 s
        await presencia.SenalAsync(202, 10, false, "t202", Leer);
        await presencia.SenalAsync(202, 20, false, "t202", Leer); // another system: still the same deactivated user

        Assert.Equal(1, llamadas);
        Assert.Empty(presencia.Listar().Usuarios);

        activo = true; // reactivated
        reloj.Avanzar(TimeSpan.FromSeconds(1)); // 20 s after the null lookup
        await presencia.SenalAsync(202, 10, false, "t202", Leer);

        Assert.Equal(2, llamadas);
        var usuario = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(T0.AddSeconds(20), usuario.Desde);
    }

    [Fact]
    public async Task DeactivatedDuringSystemChange_IsRemembered20s()
    {
        await Senal(101, activo: true, idSistema: 10);
        lecturas.Ausentes.Add(101);
        reloj.Avanzar(TimeSpan.FromSeconds(30));

        await Senal(101, activo: true, idSistema: 20);
        reloj.Avanzar(TimeSpan.FromSeconds(10));
        await Senal(101, activo: true, idSistema: 20);
        await Senal(101, activo: true, idSistema: 10);

        Assert.Empty(presencia.Listar().Usuarios);
        Assert.Equal(2, lecturas.Cantidad(101));
    }

    // A1: the remembered outcomes are bounded (same cap as the entries) and pruned once their 20 s pass.
    [Fact]
    public async Task RememberedNullLookups_AreBounded_AndPrunedAfter20s()
    {
        var limitada = new PresenciaUsuarios(reloj, maximoEntradas: 2);
        lecturas.Ausentes.Add(1);
        lecturas.Ausentes.Add(2);
        lecturas.Ausentes.Add(3);
        Task Latido(long sisuId) => limitada.SenalAsync(sisuId, 10, true, $"t{sisuId}", () => lecturas.LeerAsync(sisuId, 10));

        await Latido(1);
        await Latido(2);
        await Latido(3); // memory full: user 3 is not remembered
        await Latido(3);
        await Latido(1);

        Assert.Equal(1, lecturas.Cantidad(1));
        Assert.Equal(2, lecturas.Cantidad(3));

        reloj.Avanzar(TimeSpan.FromSeconds(21)); // 1 and 2 forgotten: room for 3
        await Latido(3);
        reloj.Avanzar(TimeSpan.FromSeconds(5));
        await Latido(3);

        Assert.Equal(3, lecturas.Cantidad(3));
        Assert.Equal(0, limitada.CantidadEntradas);
    }

    [Fact]
    public async Task FailedLookup_Propagates_AddsNothing_AndTheNextHeartbeatRetries()
    {
        lecturas.Fallar = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Senal(101, activo: true));
        Assert.Empty(presencia.Listar().Usuarios);

        lecturas.Fallar = false;
        await Senal(101, activo: true);

        Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(2, lecturas.Cantidad(101));
    }

    // ---------- Window (S3) ----------

    [Fact]
    public async Task Window_EntryStaysUpToFiveMinutes_AndIsDroppedAfter_OnRead()
    {
        await Senal(101, activo: true);

        reloj.Avanzar(TimeSpan.FromMinutes(5));
        Assert.Single(presencia.Listar().Usuarios);

        reloj.Avanzar(TimeSpan.FromSeconds(1));
        Assert.Empty(presencia.Listar().Usuarios);
        Assert.Equal(0, presencia.CantidadEntradas);
    }

    [Fact]
    public async Task Window_HeartbeatsKeepTheUser_AndAnExpiredPresenceStartsAgainWithANewLookup()
    {
        await Senal(101, activo: true);
        reloj.Avanzar(TimeSpan.FromMinutes(4));
        await Senal(101, activo: false);
        reloj.Avanzar(TimeSpan.FromMinutes(4));

        var vigente = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(T0, vigente.Desde);
        Assert.Equal(T0.AddMinutes(4), vigente.UltimaSenal);
        Assert.Equal(1, lecturas.Cantidad(101));

        reloj.Avanzar(TimeSpan.FromMinutes(2)); // 6 min since the last heartbeat
        await Senal(101, activo: false);

        var nueva = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(T0.AddMinutes(10), nueva.Desde);
        Assert.Equal(T0.AddMinutes(10), nueva.UltimaActividad);
        Assert.Equal(2, lecturas.Cantidad(101));
    }

    [Fact]
    public async Task Prune_RunsPeriodicallyOnHeartbeats_WithoutAnyRead()
    {
        await Senal(101, activo: true);
        await Senal(202, activo: true);
        Assert.Equal(2, presencia.CantidadEntradas);

        reloj.Avanzar(TimeSpan.FromMinutes(6));
        await Senal(303, activo: true);

        Assert.Equal(1, presencia.CantidadEntradas);
    }

    [Fact]
    public async Task Bounded_NewUsersBeyondTheCapacityAreNotAdded_ExistingOnesKeepUpdating()
    {
        var limitada = new PresenciaUsuarios(reloj, maximoEntradas: 2);

        await limitada.SenalAsync(1, 10, true, "t1", () => lecturas.LeerAsync(1, 10));
        await limitada.SenalAsync(2, 10, true, "t2", () => lecturas.LeerAsync(2, 10));
        await limitada.SenalAsync(3, 10, true, "t3", () => lecturas.LeerAsync(3, 10));
        reloj.Avanzar(TimeSpan.FromSeconds(30));
        await limitada.SenalAsync(1, 10, false, "t1", () => lecturas.LeerAsync(1, 10));

        var usuarios = limitada.Listar().Usuarios;
        Assert.Equal([1L, 2L], usuarios.Select(u => u.SisuId).Order().ToArray());
        Assert.Equal(T0.AddSeconds(30), usuarios.Single(u => u.SisuId == 1).UltimaSenal);
    }

    // A1 (verifier follow-up): a user rejected because the store is full is remembered for 20 s (no lookup per
    // heartbeat); once room appears, the next heartbeat after those 20 s adds the user.
    [Fact]
    public async Task Bounded_RejectedUserIsRemembered20s_ThenAddedWhenThereIsRoom()
    {
        var limitada = new PresenciaUsuarios(reloj, maximoEntradas: 1);
        Task Latido(long sisuId) => limitada.SenalAsync(sisuId, 10, true, $"t{sisuId}", () => lecturas.LeerAsync(sisuId, 10));

        await Latido(1);
        await Latido(2);
        reloj.Avanzar(TimeSpan.FromSeconds(5));
        await Latido(2);
        reloj.Avanzar(TimeSpan.FromSeconds(14)); // 19 s
        await Latido(2);

        Assert.Equal(1, lecturas.Cantidad(2));
        Assert.Equal([1L], limitada.Listar().Usuarios.Select(u => u.SisuId).ToArray());

        reloj.Avanzar(TimeSpan.FromSeconds(1)); // 20 s: still full, looked up again and remembered again
        await Latido(2);
        reloj.Avanzar(TimeSpan.FromSeconds(10));
        await Latido(2);
        Assert.Equal(2, lecturas.Cantidad(2));

        reloj.Avanzar(TimeSpan.FromMinutes(6)); // user 1 expired, user 2 forgotten
        await Latido(2);

        Assert.Equal(3, lecturas.Cantidad(2));
        Assert.Equal([2L], limitada.Listar().Usuarios.Select(u => u.SisuId).ToArray());
    }

    // ---------- Estado (S4, S7) ----------

    [Fact]
    public async Task Estado_ActivoWithinFiveMinutesOfActivity_InactivoAfter_WhileHeartbeatsContinue()
    {
        await Senal(101, activo: true);

        reloj.Avanzar(TimeSpan.FromMinutes(3));
        await Senal(101, activo: false);
        reloj.Avanzar(TimeSpan.FromMinutes(2)); // exactly 5 min since the activity
        var limite = Assert.Single(presencia.Listar().Usuarios);
        Assert.True(limite.Activo);

        await Senal(101, activo: false);
        reloj.Avanzar(TimeSpan.FromSeconds(1));
        var inactivo = Assert.Single(presencia.Listar().Usuarios);
        Assert.False(inactivo.Activo);
        Assert.Equal(T0, inactivo.UltimaActividad);
        Assert.Equal(T0.AddMinutes(5), inactivo.UltimaSenal);

        reloj.Avanzar(TimeSpan.FromMinutes(1));
        await Senal(101, activo: true);
        var deNuevo = Assert.Single(presencia.Listar().Usuarios);
        Assert.True(deNuevo.Activo);
        Assert.Equal(T0.AddMinutes(6).AddSeconds(1), deNuevo.UltimaActividad);
        Assert.Equal(T0, deNuevo.Desde);
    }

    // ---------- Throttle (S7: one per 20 s per user) ----------

    [Fact]
    public async Task Throttle_HeartbeatWithin20s_IsAcceptedButNotReprocessed()
    {
        await Senal(101, activo: true);

        reloj.Avanzar(TimeSpan.FromSeconds(19));
        await Senal(101, activo: false);
        Assert.Equal(T0, Assert.Single(presencia.Listar().Usuarios).UltimaSenal);

        reloj.Avanzar(TimeSpan.FromSeconds(1)); // 20 s after the processed one
        await Senal(101, activo: false);
        var usuario = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(T0.AddSeconds(20), usuario.UltimaSenal);
        Assert.Equal(T0, usuario.UltimaActividad);
        Assert.Equal(1, lecturas.Cantidad(101));
    }

    [Fact]
    public async Task Throttle_ActivoTrueWithin20s_StillUpgradesUltimaActividad()
    {
        await Senal(101, activo: false);

        reloj.Avanzar(TimeSpan.FromSeconds(5));
        await Senal(101, activo: true);

        var usuario = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(T0, usuario.UltimaSenal);
        Assert.Equal(T0.AddSeconds(5), usuario.UltimaActividad);
    }

    // ---------- Merge (several tabs / devices) ----------

    [Fact]
    public async Task Merge_SeveralTabsOfOneUser_AreOneEntry_KeepingTheFirstDesde()
    {
        await presencia.SenalAsync(101, 10, false, "pestana-1", () => lecturas.LeerAsync(101, 10));
        reloj.Avanzar(TimeSpan.FromSeconds(30));
        await presencia.SenalAsync(101, 10, true, "pestana-2", () => lecturas.LeerAsync(101, 10));
        reloj.Avanzar(TimeSpan.FromSeconds(30));
        await presencia.SenalAsync(101, 10, false, "pestana-1", () => lecturas.LeerAsync(101, 10));

        var usuario = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(T0, usuario.Desde);
        Assert.Equal(T0.AddSeconds(60), usuario.UltimaSenal);
        Assert.Equal(T0.AddSeconds(30), usuario.UltimaActividad);
        Assert.Equal(1, lecturas.Cantidad(101));
    }

    [Fact]
    public async Task SystemChange_ReadsTheNewSystemOnce_KeepingDesde()
    {
        await Senal(101, activo: true, idSistema: 10);
        reloj.Avanzar(TimeSpan.FromSeconds(30));
        await Senal(101, activo: false, idSistema: 20);
        reloj.Avanzar(TimeSpan.FromSeconds(30));
        await Senal(101, activo: false, idSistema: 20);

        var usuario = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal("Sistema 20", usuario.Sistema);
        Assert.Equal(T0, usuario.Desde);
        Assert.Equal(T0.AddSeconds(60), usuario.UltimaSenal);
        Assert.Equal(2, lecturas.Cantidad(101));
    }

    // A2 (verifier follow-up): a system switch inside the 20 s throttle is processed at once with one lookup, so the
    // Panel shows the new system right away; later heartbeats of the new system are throttled again.
    [Fact]
    public async Task SystemChange_Within20s_IsProcessedAtOnce_WithOneLookup_ThenThrottledAgain()
    {
        await Senal(101, activo: false, idSistema: 10);
        reloj.Avanzar(TimeSpan.FromSeconds(5));

        await Senal(101, activo: false, idSistema: 20);

        var cambiado = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal("Sistema 20", cambiado.Sistema);
        Assert.Equal(T0, cambiado.Desde);
        Assert.Equal(T0.AddSeconds(5), cambiado.UltimaSenal);
        Assert.Equal(2, lecturas.Cantidad(101));

        reloj.Avanzar(TimeSpan.FromSeconds(5));
        await Senal(101, activo: false, idSistema: 20);

        var throttled = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal("Sistema 20", throttled.Sistema);
        Assert.Equal(T0.AddSeconds(5), throttled.UltimaSenal);
        Assert.Equal(2, lecturas.Cantidad(101));
    }

    [Fact]
    public async Task SystemChange_OfADeactivatedUser_RemovesTheEntry()
    {
        await Senal(101, activo: true, idSistema: 10);
        lecturas.Ausentes.Add(101);
        reloj.Avanzar(TimeSpan.FromSeconds(30));

        await Senal(101, activo: true, idSistema: 20);

        Assert.Empty(presencia.Listar().Usuarios);
    }

    // ---------- Logout ----------

    [Fact]
    public async Task Quitar_RemovesTheUserImmediately_TheClosedSessionCannotReturn_ANewSessionCan()
    {
        await presencia.SenalAsync(101, 10, true, "sesion-1", () => lecturas.LeerAsync(101, 10));

        presencia.Quitar(101, "sesion-1");
        Assert.Empty(presencia.Listar().Usuarios);

        reloj.Avanzar(TimeSpan.FromSeconds(30));
        await presencia.SenalAsync(101, 10, true, "sesion-1", () => lecturas.LeerAsync(101, 10));
        Assert.Empty(presencia.Listar().Usuarios);

        await presencia.SenalAsync(101, 10, true, "sesion-2", () => lecturas.LeerAsync(101, 10));
        var usuario = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(T0.AddSeconds(30), usuario.Desde);
    }

    [Fact]
    public async Task Quitar_DuringAnInFlightLookup_TheLookupDoesNotAddTheUserBack()
    {
        var puerta = new TaskCompletionSource<PresenciaDatosUsuario?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var enCurso = presencia.SenalAsync(101, 10, true, "sesion-1", () => puerta.Task);

        presencia.Quitar(101, "sesion-1");
        puerta.SetResult(new PresenciaDatosUsuario("u101@veolia.com", "Usuario 101", "Sistema 10", false));
        await enCurso;

        Assert.Empty(presencia.Listar().Usuarios);
    }

    [Fact]
    public void Quitar_UnknownUserOrNoSession_DoesNothing()
    {
        presencia.Quitar(999, null);

        Assert.Empty(presencia.Listar().Usuarios);
    }

    // ---------- Ordering ----------

    [Fact]
    public async Task Listar_OrdersActivoFirst_ThenUltimaActividadDescending_ThenSisuId()
    {
        await Senal(1, activo: true);                  // activity T0 → inactive at the end
        reloj.Avanzar(TimeSpan.FromMinutes(1));
        await Senal(2, activo: true);                  // activity T0+1
        await Senal(3, activo: true);                  // activity T0+1 (tie with 2)
        reloj.Avanzar(TimeSpan.FromMinutes(2));
        await Senal(4, activo: true);                  // activity T0+3
        reloj.Avanzar(TimeSpan.FromMinutes(2));        // T0+5
        await Senal(1, activo: false);
        reloj.Avanzar(TimeSpan.FromMinutes(1));        // T0+6: 1 inactive (activity T0), still present (signal T0+5)
        await Senal(5, activo: false);                 // activity T0+6

        var lista = presencia.Listar().Usuarios;

        Assert.Equal([5L, 4L, 2L, 3L, 1L], lista.Select(u => u.SisuId).ToArray());
        Assert.Equal([true, true, true, true, false], lista.Select(u => u.Activo).ToArray());
    }

    // ---------- Concurrency ----------

    [Fact]
    public async Task Concurrency_ParallelFirstHeartbeatsOfOneUser_ShareOneLookup_AndMakeOneEntry()
    {
        var puerta = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lecturasPorUsuario = 0;

        var senales = Enumerable.Range(0, 50).Select(i => Task.Run(() => presencia.SenalAsync(101, 10, i % 2 == 0, $"pestana-{i}", async () =>
        {
            Interlocked.Increment(ref lecturasPorUsuario);
            await puerta.Task;
            return new PresenciaDatosUsuario("u101@veolia.com", "Usuario 101", "Sistema 10", false);
        }))).ToArray();

        await Task.Delay(100);
        puerta.SetResult();
        await Task.WhenAll(senales);

        Assert.Equal(1, lecturasPorUsuario);
        Assert.Single(presencia.Listar().Usuarios);
    }

    [Fact]
    public async Task Concurrency_ManyUsersHeartbeatingAndReadingInParallel_EveryUserAppearsOnce()
    {
        var senales = Enumerable.Range(1, 300).Select(i => Task.Run(async () =>
        {
            await presencia.SenalAsync(i, 10 + i % 3, true, $"t{i}", () => lecturas.LeerAsync(i, 10 + i % 3));
            await presencia.SenalAsync(i, 10 + i % 3, false, $"t{i}", () => lecturas.LeerAsync(i, 10 + i % 3));
            _ = presencia.Listar();
            if (i % 10 == 0)
            {
                presencia.Quitar(i, $"t{i}");
            }
        })).ToArray();

        await Task.WhenAll(senales);

        var usuarios = presencia.Listar().Usuarios;
        Assert.Equal(270, usuarios.Count);
        Assert.Equal(270, usuarios.Select(u => u.SisuId).Distinct().Count());
        Assert.DoesNotContain(usuarios, u => u.SisuId % 10 == 0);
    }

    private Task Senal(long sisuId, bool activo, int idSistema = 10)
        => presencia.SenalAsync(sisuId, idSistema, activo, $"token-{sisuId}", () => lecturas.LeerAsync(sisuId, idSistema));

    internal sealed class LecturasFalsas
    {
        private readonly ConcurrentDictionary<long, int> cantidades = new();

        public ConcurrentBag<long> Ausentes { get; } = new();

        public bool SinSistema { get; set; }

        public bool Fallar { get; set; }

        public int Cantidad(long sisuId) => cantidades.TryGetValue(sisuId, out var cantidad) ? cantidad : 0;

        public Task<PresenciaDatosUsuario?> LeerAsync(long sisuId, int idSistema)
        {
            cantidades.AddOrUpdate(sisuId, 1, (_, actual) => actual + 1);
            if (Fallar)
            {
                throw new InvalidOperationException("ORA-03113");
            }

            return Task.FromResult(Ausentes.Contains(sisuId)
                ? null
                : new PresenciaDatosUsuario($"u{sisuId}@veolia.com", $"Usuario {sisuId}", SinSistema ? null : $"Sistema {idSistema}", false));
        }
    }
}

/// <summary>Test clock: the presence store and the panel read the time only through TimeProvider.</summary>
internal sealed class RelojManual(DateTimeOffset inicio) : TimeProvider
{
    private long ticks = inicio.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);

    // politica-clave-parametrizable T3 (L9): the monotonic clock moves with Avanzar too (ColumnasBloqueoFaltantes).
    public override long GetTimestamp() => Interlocked.Read(ref ticks);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Avanzar(TimeSpan tiempo) => Interlocked.Add(ref ticks, tiempo.Ticks);
}
