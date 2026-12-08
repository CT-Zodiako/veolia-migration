using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.Seguridad;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2 (S4): LoginRepository counts consecutive wrong passwords per user in
/// TARIFICADOR.AUGE_SISUSUARIO (F9-T2-SISU_BLOQUEO.sql). Every path that checks a password (validate-credentials, login,
/// the superadmin mode) goes through it. A wrong password increments SISU_INTENTOS_FALLIDOS in SQL (one UPDATE under the
/// row lock Oracle takes, so concurrent failures never lose an increment) and the attempt that reaches the policy's
/// IntentosBloqueo locks the account (SISU_BLOQUEADO = 1, SISU_FECHA_BLOQUEO); a locked account is refused whatever the
/// password, with one bcrypt check either way and nothing written; a correct password on an unlocked account resets the
/// counter. Without the F9-T2 columns (ORA-00904) the login keeps working without lockout and warns once per process.
/// </summary>
public sealed class CuentaBloqueoLoginRepositoryTests
{
    private const string Correo = "ana@veolia.com";
    private const long AnaId = 55;
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly string Hash = BCrypt.Net.BCrypt.HashPassword(Pass, workFactor: 4);
    private static readonly string WrongPass = TestPasswords.Compliant(14);

    private const string RegistrarFalloSql = "UPDATE AUGE_SISUSUARIO SET SISU_INTENTOS_FALLIDOS = SISU_INTENTOS_FALLIDOS + 1, "
        + "SISU_BLOQUEADO = CASE WHEN SISU_INTENTOS_FALLIDOS + 1 >= :maximo THEN 1 ELSE 0 END, "
        + "SISU_FECHA_BLOQUEO = CASE WHEN SISU_INTENTOS_FALLIDOS + 1 >= :maximo THEN SYSDATE ELSE NULL END "
        + "WHERE SISU_ID = :sisuId AND SISU_BLOQUEADO = 0";
    private const string LeerContadorSql = "SELECT SISU_INTENTOS_FALLIDOS, SISU_BLOQUEADO FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId";
    private const string ReiniciarSql = "UPDATE AUGE_SISUSUARIO SET SISU_INTENTOS_FALLIDOS = 0 WHERE SISU_ID = :sisuId AND SISU_BLOQUEADO = 0";

    // ---------- SQL shape ----------

    [Fact]
    public async Task UserLookup_ReadsTheLockoutColumns_WithThePasswordCheck()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO)", Usuario(intentos: 0, bloqueado: 0));

        await Repository(db).ValidarCredencialesDobleFactorAsync(Correo, Pass, default);

        Assert.Contains("SISU_DOBLEFACTOR, SISU_INTENTOS_FALLIDOS, SISU_BLOQUEADO FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO) = LOWER(:correo)", db.Sqls.First());
    }

    // The increment is computed by the UPDATE itself (no counter value is bound from C#) and read back inside the same
    // transaction, while this attempt still holds the row lock.
    [Fact]
    public async Task WrongPassword_IncrementsInSql_ReadsItBackUnderTheLock_AndCommits()
    {
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO)", Usuario(intentos: 1, bloqueado: 0))
            .Responder(LeerContadorSql, Tabla(["SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"], [2m, 0m]));
        var politica = new StubPoliticaClaveRepository { Politica = PoliticaClave.PorDefecto with { IntentosBloqueo = 3 } };

        var resultado = await Repository(db, politica).ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);

        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, AnaId), resultado.Validacion);
        var update = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal(RegistrarFalloSql, update.Sql);
        Assert.Equal(new Dictionary<string, object?> { ["maximo"] = 3, ["sisuId"] = AnaId }, update.Binds);
        var indice = db.Commands.IndexOf(update);
        Assert.Equal(LeerContadorSql, db.Commands[indice + 1].Sql);
        Assert.NotNull(db.CommandTransactions[indice]);
        Assert.Same(db.CommandTransactions[indice], db.CommandTransactions[indice + 1]);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.Equal(["Get"], politica.Calls);
    }

    // ---------- S4: the Nth failure locks, N-1 does not ----------

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    public async Task ConsecutiveFailures_LockOnTheNth_NotBefore(int maximo)
    {
        var fila = new FilaUsuario();
        var repository = Repository(fila, maximo);

        for (var intento = 1; intento < maximo; intento++)
        {
            var fallo = await repository.ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);
            Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, AnaId), fallo.Validacion);
            Assert.Equal((intento, 0), (fila.Intentos, fila.Bloqueado));
        }

        Assert.Null(fila.FechaBloqueo);
        var ultimo = await repository.LoginAsync(Correo, WrongPass, 1, default);

        Assert.Equal(new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida",
            Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: AnaId, BloqueoAplicado: true), ultimo);
        Assert.Equal((maximo, 1), (fila.Intentos, fila.Bloqueado));
        Assert.NotNull(fila.FechaBloqueo);
    }

    // A locked account is refused with the correct password exactly as with a wrong one: same result, one bcrypt check,
    // nothing written (the counter, the flag and the lock date stay), no system list.
    [Fact]
    public async Task LockedAccount_IsRefused_WhateverThePassword_AndNothingChanges()
    {
        var fila = new FilaUsuario { Intentos = 3, Bloqueado = 1, FechaBloqueo = new DateTime(2026, 12, 7, 9, 0, 0) };
        var verificador = new VerificadorContado();
        var repository = Repository(fila, 3, verificador);

        var correcta = await repository.ValidarCredencialesDobleFactorAsync(Correo, Pass, default);
        var incorrecta = await repository.ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);
        var login = await repository.LoginAsync(Correo, Pass, 1, default);
        var modo = await repository.ValidarUsuarioAsync(Correo, Pass, default);

        var esperado = new ValidacionCredencialesResult(null, LoginMotivoFallo.CuentaBloqueada, AnaId);
        Assert.Equal(esperado, correcta.Validacion);
        Assert.Equal(esperado, incorrecta.Validacion);
        var rechazo = new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida",
            Motivo: LoginMotivoFallo.CuentaBloqueada, SisuIdIntento: AnaId);
        Assert.Equal(rechazo, login);
        Assert.Equal(rechazo, modo);
        Assert.Equal(4, verificador.Llamadas);
        Assert.Equal((3, 1, new DateTime(2026, 12, 7, 9, 0, 0)), (fila.Intentos, fila.Bloqueado, fila.FechaBloqueo));
        Assert.Equal(0, fila.Escrituras);
    }

    // ---------- S4: a correct password resets the counter ----------

    [Fact]
    public async Task CorrectPassword_ResetsTheCounter_AndTheNextFailureStartsFromOne()
    {
        var fila = new FilaUsuario { Intentos = 2 };
        var politica = new StubPoliticaClaveRepository { Politica = PoliticaClave.PorDefecto with { IntentosBloqueo = 3 } };
        var repository = new LoginRepository(new FilaFactory(fila), Configuracion(), new BcryptVerificadorClave(), politica,
            new ListLogger(), new OnceWarningLatch());

        var ok = await repository.ValidarCredencialesDobleFactorAsync(Correo, Pass, default);

        Assert.Equal(AnaId, ok.Validacion.SisuIdIntento);
        Assert.NotNull(ok.Validacion.Sistemas);
        Assert.Equal((0, 0), (fila.Intentos, fila.Bloqueado));
        Assert.Empty(politica.Calls);

        await repository.ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);
        Assert.Equal((1, 0), (fila.Intentos, fila.Bloqueado));
    }

    // T2b (L7): a correct password always runs the reset, which only matches an unlocked row, also when the counter read
    // was 0: the success is decided by what is stored when it commits, not by the earlier read.
    [Fact]
    public async Task CorrectPassword_WithNoFailuresRead_StillConfirmsTheAccountIsUnlocked()
    {
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO)", Usuario(intentos: 0, bloqueado: 0))
            .Responder("FROM AUGE_USUASISTEMA", Tabla(["SIST_ID", "SIST_NOMBRE"], [1m, "Regulator"]));

        var ok = await Repository(db).LoginAsync(Correo, Pass, 1, default);

        Assert.Equal(LoginOutcomeKind.Success, Assert.IsType<LoginRepositoryResult>(ok).Kind);
        var reset = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal(ReiniciarSql, reset.Sql);
        Assert.Equal(new Dictionary<string, object?> { ["sisuId"] = AnaId }, reset.Binds);
        Assert.Empty(db.TransactionEvents);
    }

    // T2b (L7): the counter was read as 0 and unlocked, then a concurrent failure locked the account before this correct
    // password committed (the reset matches 0 rows): refused as locked on every path, and no system list is read.
    [Fact]
    public async Task CorrectPassword_CounterReadAsZero_AConcurrentLock_RefusesTheLogin()
    {
        var db = new AudRecConnection { FilasAfectadas = (sql, _) => sql == ReiniciarSql ? 0 : 1 }
            .Responder("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO)", Usuario(intentos: 0, bloqueado: 0), Usuario(intentos: 0, bloqueado: 0),
                Usuario(intentos: 0, bloqueado: 0))
            .Responder("FROM AUGE_USUASISTEMA", Tabla(["SIST_ID", "SIST_NOMBRE"], [1m, "Regulator"]));
        var repository = Repository(db);

        var validacion = await repository.ValidarCredencialesDobleFactorAsync(Correo, Pass, default);
        var login = await repository.LoginAsync(Correo, Pass, 1, default);
        var modo = await repository.ValidarUsuarioAsync(Correo, Pass, default);

        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.CuentaBloqueada, AnaId), validacion.Validacion);
        var rechazo = new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida",
            Motivo: LoginMotivoFallo.CuentaBloqueada, SisuIdIntento: AnaId);
        Assert.Equal(rechazo, login);
        Assert.Equal(rechazo, modo);
        Assert.Equal(3, db.Commands.Count(c => c.Sql == ReiniciarSql));
        Assert.DoesNotContain(db.Sqls, s => s.Contains("FROM AUGE_USUASISTEMA", StringComparison.Ordinal));
    }

    // ---------- T2b (L7): the policy cannot be read ----------

    // A wrong password still counts and keeps the normal wrong-password result, so the controller answers the usual 401
    // and logs LOGIN FALLIDO. T3 (L9): it is counted against the most lenient limit the policy allows (10, S7), so an
    // outage never locks earlier than any configured policy would, and the warning is latched (once per process).
    [Fact]
    public async Task WrongPassword_PolicyReadFails_CountsAgainstTheMostLenientLimit_AndWarnsOnce()
    {
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO)", Usuario(intentos: 1, bloqueado: 0), Usuario(intentos: 2, bloqueado: 0))
            .Responder(LeerContadorSql, Tabla(["SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"], [2m, 0m]), Tabla(["SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"], [3m, 0m]));
        var logger = new ListLogger();
        var repository = new LoginRepository(new AudRecFactory(db), Configuracion(), new BcryptVerificadorClave(), new PoliticaQueFalla(),
            logger, new OnceWarningLatch());

        var primero = await repository.ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);
        var segundo = await repository.LoginAsync(Correo, WrongPass, 1, default);

        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, AnaId), primero.Validacion);
        Assert.Equal(new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida",
            Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: AnaId), segundo);
        var updates = db.Commands.Where(c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, updates.Count);
        Assert.All(updates, u =>
        {
            Assert.Equal(RegistrarFalloSql, u.Sql);
            Assert.Equal(new Dictionary<string, object?> { ["maximo"] = 10, ["sisuId"] = AnaId }, u.Binds);
        });
        Assert.Equal(10, PoliticaClave.IntentosBloqueoMaximo);
        Assert.Equal(["begin", "commit", "begin", "commit"], db.TransactionEvents);
        var aviso = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, aviso.Level);
        Assert.Equal("No se pudo leer la política de contraseñas: los intentos fallidos se cuentan con el límite más permisivo (10 intentos) "
            + "mientras no se pueda leer. Este aviso se registra una sola vez por proceso.", aviso.Message);
    }

    // T3 (L9): the remembered "columns missing" state is timed with the monotonic clock, so a wall-clock change (NTP step,
    // manual change) neither ends it early nor extends it.
    [Fact]
    public void MissingLockoutColumns_AreTimedWithTheMonotonicClock_NotTheWallClock()
    {
        var reloj = new RelojSaltos();
        var faltantes = new ColumnasBloqueoFaltantes(reloj);
        Assert.False(faltantes.Faltan);

        faltantes.Registrar();
        reloj.SaltarHoraDePared(TimeSpan.FromHours(1));
        Assert.True(faltantes.Faltan);
        reloj.SaltarHoraDePared(TimeSpan.FromHours(-3));
        Assert.True(faltantes.Faltan);

        reloj.Transcurrir(ColumnasBloqueoFaltantes.Reintento - TimeSpan.FromSeconds(1));
        Assert.True(faltantes.Faltan);
        reloj.Transcurrir(TimeSpan.FromSeconds(1));
        Assert.False(faltantes.Faltan);
    }

    // Reset statement: only the counter, only while unlocked. A lock that a concurrent failure committed between the
    // read and the reset (0 rows) refuses this login as a locked account.
    [Fact]
    public async Task CorrectPassword_ResetSql_AndAConcurrentLock_RefusesTheLogin()
    {
        var db = new AudRecConnection { FilasAfectadas = (sql, _) => sql == ReiniciarSql ? 0 : 1 }
            .Responder("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO)", Usuario(intentos: 2, bloqueado: 0));

        var resultado = await Repository(db).ValidarCredencialesDobleFactorAsync(Correo, Pass, default);

        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.CuentaBloqueada, AnaId), resultado.Validacion);
        var reset = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal(ReiniciarSql, reset.Sql);
        Assert.Equal(new Dictionary<string, object?> { ["sisuId"] = AnaId }, reset.Binds);
        Assert.DoesNotContain(db.Sqls, s => s.Contains("FROM AUGE_USUASISTEMA", StringComparison.Ordinal));
    }

    // An inactive account still counts failures (they are attempts on that account); unknown e-mails touch nothing.
    [Fact]
    public async Task UnknownEmail_TouchesNoCounter_InactiveAccount_Counts()
    {
        var desconocido = new AudRecConnection();
        var inactivo = new FilaUsuario { Estado = 0 };

        var r1 = await Repository(desconocido).ValidarCredencialesDobleFactorAsync("nadie@veolia.com", WrongPass, default);
        var r2 = await Repository(inactivo, 3).ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);

        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.UsuarioInexistente, null), r1.Validacion);
        Assert.Single(desconocido.Commands);
        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, AnaId), r2.Validacion);
        Assert.Equal(1, inactivo.Intentos);
    }

    // ---------- concurrency (repository level) ----------

    // Parallel wrong passwords against one row: every increment lands (no lost update), exactly one attempt reports the
    // lock, and the counter never passes the limit (a locked row is not incremented).
    [Theory]
    [InlineData(10, 9, 9, false)]
    [InlineData(10, 10, 10, true)]
    [InlineData(5, 20, 5, true)]
    public async Task ParallelFailures_LoseNoIncrement_AndLockOnce(int maximo, int intentos, int esperado, bool bloquea)
    {
        var fila = new FilaUsuario();
        var repository = Repository(fila, maximo);

        var resultados = await Task.WhenAll(Enumerable.Range(0, intentos)
            .Select(_ => Task.Run(() => repository.ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default))));

        Assert.Equal((esperado, bloquea ? 1 : 0), (fila.Intentos, fila.Bloqueado));
        Assert.Equal(bloquea ? 1 : 0, resultados.Count(r => r.Validacion.BloqueoAplicado));
        Assert.Equal(Math.Min(intentos, maximo), resultados.Count(r => r.Validacion.Motivo == LoginMotivoFallo.ClaveIncorrecta));
        Assert.Equal(intentos - Math.Min(intentos, maximo), resultados.Count(r => r.Validacion.Motivo == LoginMotivoFallo.CuentaBloqueada));
        Assert.Equal(0, fila.LocksPendientes);
    }

    // ---------- script not applied ----------

    // T2b (L7): the missing columns are remembered (shared state, like the process-wide one of DI): the failing SELECT is
    // not sent again on every attempt, only once the re-check period has passed, and once F9-T2 is applied lockout resumes.
    [Fact]
    public async Task MissingLockoutColumns_AreRemembered_AndReCheckedAfterThePeriod()
    {
        var fila = new FilaUsuario { SinColumnas = true };
        var reloj = new RelojManual(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero));
        var faltantes = new ColumnasBloqueoFaltantes(reloj);
        var logger = new ListLogger();
        var latch = new OnceWarningLatch();
        LoginRepository Nuevo() => new(new FilaFactory(fila), Configuracion(), new BcryptVerificadorClave(),
            new StubPoliticaClaveRepository { Politica = PoliticaClave.PorDefecto with { IntentosBloqueo = 2 } }, logger, latch, faltantes);

        for (var i = 0; i < 4; i++)
        {
            var fallo = await Nuevo().ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);
            Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, AnaId), fallo.Validacion);
        }

        Assert.Equal(1, fila.LecturasConBloqueo);
        reloj.Avanzar(ColumnasBloqueoFaltantes.Reintento - TimeSpan.FromSeconds(1));
        await Nuevo().LoginAsync(Correo, Pass, 1, default);
        Assert.Equal(1, fila.LecturasConBloqueo);
        Assert.Equal(TimeSpan.FromMinutes(5), ColumnasBloqueoFaltantes.Reintento);

        // F9-T2 applied meanwhile: after the period the next attempt reads the columns again and counts.
        fila.SinColumnas = false;
        reloj.Avanzar(TimeSpan.FromSeconds(1));
        await Nuevo().ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);
        var bloqueo = await Nuevo().ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);

        Assert.Equal(3, fila.LecturasConBloqueo);
        Assert.True(bloqueo.Validacion.BloqueoAplicado);
        Assert.Equal((2, 1), (fila.Intentos, fila.Bloqueado));
        Assert.Single(logger.Entries);
    }

    [Fact]
    public async Task MissingLockoutColumns_LoginWorksWithoutLockout_AndWarnsOncePerProcess()
    {
        var fila = new FilaUsuario { SinColumnas = true };
        var logger = new ListLogger();
        var latch = new OnceWarningLatch();
        LoginRepository Nuevo() => new(new FilaFactory(fila), Configuracion(), new BcryptVerificadorClave(),
            new StubPoliticaClaveRepository { Politica = PoliticaClave.PorDefecto with { IntentosBloqueo = 1 } }, logger, latch);

        for (var i = 0; i < 3; i++)
        {
            var fallo = await Nuevo().ValidarCredencialesDobleFactorAsync(Correo, WrongPass, default);
            Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, AnaId), fallo.Validacion);
        }

        var ok = await Nuevo().LoginAsync(Correo, Pass, 1, default);

        Assert.Equal(LoginOutcomeKind.Success, Assert.IsType<LoginRepositoryResult>(ok).Kind);
        Assert.Equal(0, fila.Escrituras);
        var aviso = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, aviso.Level);
        Assert.Equal("Faltan las columnas de bloqueo por intentos de AUGE_SISUSUARIO (ORA-00904): aplique el script "
            + "Database/SeguridadAccesos/F9-T2-SISU_BLOQUEO.sql. Mientras tanto el login funciona sin bloqueo por intentos fallidos. "
            + "Este aviso se registra una sola vez por proceso.", aviso.Message);
    }

    // Any other Oracle error on the user read still propagates (no silent fallback).
    [Fact]
    public async Task OtherOracleErrors_OnTheUserRead_Propagate()
    {
        var db = new AudRecConnection { FailWith = _ => SuperAdminRepositoryFailClosedTests.MakeOra(3135) };

        var ex = await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(
            () => Repository(db).ValidarCredencialesDobleFactorAsync(Correo, Pass, default));

        Assert.Equal(3135, ex.Number);
    }

    // ---------- helpers ----------

    private static IConfiguration Configuracion() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret })
        .Build();

    private static LoginRepository Repository(AudRecConnection db, IPoliticaClaveRepository? politica = null)
        => new(new AudRecFactory(db), Configuracion(), new BcryptVerificadorClave(), politica ?? new StubPoliticaClaveRepository(),
            new ListLogger(), new OnceWarningLatch());

    private static LoginRepository Repository(FilaUsuario fila, int maximo, IVerificadorClave? verificador = null)
        => new(new FilaFactory(fila), Configuracion(), verificador ?? new BcryptVerificadorClave(),
            new StubPoliticaClaveRepository { Politica = PoliticaClave.PorDefecto with { IntentosBloqueo = maximo } },
            new ListLogger(), new OnceWarningLatch());

    private static DataTable Usuario(int intentos, int bloqueado, int estado = 1)
        => Tabla(["SISU_ID", "SISU_NOMBRE", "SISU_APELLIDO", "SISU_CORREO", "SISU_PASS", "SISU_ESTADO", "SISU_DOBLEFACTOR", "SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"],
            [(decimal)AnaId, "Ana", "Pérez", Correo, Hash, (decimal)estado, 0m, (decimal)intentos, (decimal)bloqueado]);

    /// <summary>Wall clock and monotonic clock moved independently (a wall-clock step does not move the timestamp).</summary>
    private sealed class RelojSaltos : TimeProvider
    {
        private DateTimeOffset pared = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        private long marca = 1_000_000;

        public override DateTimeOffset GetUtcNow() => pared;
        public override long GetTimestamp() => marca;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void SaltarHoraDePared(TimeSpan salto) => pared += salto;

        public void Transcurrir(TimeSpan tiempo)
        {
            pared += tiempo;
            marca += tiempo.Ticks;
        }
    }

    private sealed class PoliticaQueFalla : IPoliticaClaveRepository
    {
        public Task<PoliticaClave> GetAsync(CancellationToken cancellationToken) => throw SuperAdminRepositoryFailClosedTests.MakeOra(3135);

        public Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class VerificadorContado : IVerificadorClave
    {
        private int llamadas;
        public int Llamadas => llamadas;

        public bool Verificar(string clave, string hash)
        {
            Interlocked.Increment(ref llamadas);
            return new BcryptVerificadorClave().Verificar(clave, hash);
        }
    }

    private sealed class ListLogger : ILogger<LoginRepository>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, formatter(state, exception)));
    }

    /// <summary>
    /// One AUGE_SISUSUARIO row as Oracle would treat it for the lockout statements: the increment UPDATE is evaluated on the
    /// stored values and takes the row lock until its transaction ends (a second UPDATE waits, then sees the committed
    /// values: Oracle's write consistency); the reset takes and releases it at once (autocommit). Any other statement fails,
    /// so a read-modify-write with a counter bound from C# cannot pass. <see cref="SinColumnas"/> answers ORA-00904 to a
    /// SELECT naming the lockout columns (F9-T2 not applied).
    /// </summary>
    internal sealed class FilaUsuario
    {
        private readonly SemaphoreSlim bloqueoFila = new(1, 1);
        private readonly object estado = new();
        private int locksPendientes;

        public int Intentos { get; set; }
        public int Bloqueado { get; set; }
        public DateTime? FechaBloqueo { get; set; }
        public int Estado { get; set; } = 1;
        public bool SinColumnas { get; set; }
        public int Escrituras { get; private set; }
        public int LecturasConBloqueo { get; private set; }
        public int LocksPendientes => Volatile.Read(ref locksPendientes);

        internal void Bloquear()
        {
            bloqueoFila.Wait();
            Interlocked.Increment(ref locksPendientes);
        }

        internal void Liberar()
        {
            Interlocked.Decrement(ref locksPendientes);
            bloqueoFila.Release();
        }

        internal DataTable Leer(string sql)
        {
            lock (estado)
            {
                if (sql.Contains("WHERE LOWER(SISU_CORREO) = LOWER(:correo)", StringComparison.Ordinal))
                {
                    if (sql.Contains("SISU_BLOQUEADO", StringComparison.Ordinal))
                    {
                        LecturasConBloqueo++;
                        if (SinColumnas) throw SuperAdminRepositoryFailClosedTests.MakeOra(904);
                        return Tabla(["SISU_ID", "SISU_NOMBRE", "SISU_APELLIDO", "SISU_CORREO", "SISU_PASS", "SISU_ESTADO", "SISU_DOBLEFACTOR", "SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"],
                            [(decimal)AnaId, "Ana", "Pérez", Correo, Hash, (decimal)Estado, 0m, (decimal)Intentos, (decimal)Bloqueado]);
                    }

                    return Tabla(["SISU_ID", "SISU_NOMBRE", "SISU_APELLIDO", "SISU_CORREO", "SISU_PASS", "SISU_ESTADO", "SISU_DOBLEFACTOR"],
                        [(decimal)AnaId, "Ana", "Pérez", Correo, Hash, (decimal)Estado, 0m]);
                }

                if (sql == LeerContadorSql)
                {
                    return Tabla(["SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"], [(decimal)Intentos, (decimal)Bloqueado]);
                }

                if (sql.Contains("FROM AUGE_USUASISTEMA", StringComparison.Ordinal))
                {
                    return Tabla(["SIST_ID", "SIST_NOMBRE"], [1m, "Regulator"]);
                }

                throw new InvalidOperationException($"SQL no esperado: {sql}");
            }
        }

        internal int Ejecutar(string sql, Dictionary<string, object?> binds)
        {
            lock (estado)
            {
                if (sql == RegistrarFalloSql)
                {
                    if (Bloqueado != 0) return 0;
                    Escrituras++;
                    Intentos++;
                    if (Intentos >= Convert.ToInt32(binds["maximo"]))
                    {
                        Bloqueado = 1;
                        FechaBloqueo = DateTime.Now;
                    }

                    return 1;
                }

                if (sql == ReiniciarSql)
                {
                    if (Bloqueado != 0) return 0;
                    Escrituras++;
                    Intentos = 0;
                    return 1;
                }

                throw new InvalidOperationException($"SQL no esperado: {sql}");
            }
        }
    }

    private sealed class FilaFactory(FilaUsuario fila) : IOracleConnectionFactory
    {
        public IDbConnection CreateConnection() => new FilaConnection(fila);
    }

    private sealed class FilaConnection(FilaUsuario fila) : DbConnection
    {
        private ConnectionState state = ConnectionState.Closed;
        internal FilaUsuario Fila => fila;

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "t2";
        public override string DataSource => "t2";
        public override string ServerVersion => "1";
        public override ConnectionState State => state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => state = ConnectionState.Closed;
        public override void Open() => state = ConnectionState.Open;
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new FilaTransaction(this);
        protected override DbCommand CreateDbCommand() => new FilaCommand(this);
    }

    private sealed class FilaTransaction(FilaConnection owner) : DbTransaction
    {
        private bool fin;
        internal bool TieneLock { get; set; }

        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => owner;
        public override void Commit() => Terminar();
        public override void Rollback() => Terminar();

        protected override void Dispose(bool disposing)
        {
            Terminar();
            base.Dispose(disposing);
        }

        private void Terminar()
        {
            if (fin) return;
            fin = true;
            if (TieneLock) owner.Fila.Liberar();
        }
    }

    private sealed class FilaCommand(FilaConnection owner) : DbCommand
    {
        private readonly SqliteCommand inner = new();

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => inner.Parameters;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => inner.CreateParameter();

        private string Sql => Regex.Replace(CommandText, @"\s+", " ").Trim();

        private Dictionary<string, object?> Binds => Parameters.Cast<DbParameter>()
            .ToDictionary(p => p.ParameterName, p => p.Value is DBNull ? null : p.Value);

        public override int ExecuteNonQuery()
        {
            // UPDATE takes the row lock: inside a transaction until it ends, otherwise just for the statement.
            if (Transaction is FilaTransaction tx)
            {
                if (!tx.TieneLock)
                {
                    owner.Fila.Bloquear();
                    tx.TieneLock = true;
                }

                return owner.Fila.Ejecutar(Sql, Binds);
            }

            owner.Fila.Bloquear();
            try
            {
                return owner.Fila.Ejecutar(Sql, Binds);
            }
            finally
            {
                owner.Fila.Liberar();
            }
        }

        public override object? ExecuteScalar() => throw new NotSupportedException();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => owner.Fila.Leer(Sql).CreateDataReader();
    }
}
