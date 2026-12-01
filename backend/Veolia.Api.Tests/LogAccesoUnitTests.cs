using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Tests;

/// <summary>
/// SQL behind the F4 access log (Database/SeguridadAccesos/F4-T3-LOGACCESO.sql): insert-only writes,
/// filtered and paginated reads newest first, and the fallback while the script is not applied
/// (ORA-00942: writes are dropped and reads are empty, warned once per process).
/// </summary>
public sealed class LogAccesoRepositoryTests
{
    private const string Columns = "LOAC_ID, LOAC_FECHA, LOAC_EVENTO, LOAC_RESULTADO, LOAC_MOTIVO, LOAC_SISU_ID, LOAC_CORREO, LOAC_SUPERADMIN, LOAC_SIST_ID, LOAC_IP, LOAC_USERAGENT";

    [Fact]
    public async Task Insert_WritesOneRowWithAllFields_AndFillsLogoutEmailFromTheUser()
    {
        var db = new F4RecConnection();

        await Repository(db).InsertarAsync(new RegistroAcceso("LOGIN", "FALLIDO", "CLAVE_INCORRECTA", 202, "ana@veolia.com", true, 1, "10.0.0.1", "UA"), default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal(
            "INSERT INTO AUGE_LOGACCESO (" + Columns + ") VALUES (SAUGE_LOGACCESO.NEXTVAL, SYSTIMESTAMP, :evento, :resultado, :motivo, :sisuId, "
            + "NVL(:correo, (SELECT SISU_CORREO FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId)), :superAdmin, :idSistema, :ip, :userAgent)",
            sql);
        Assert.Equal("LOGIN", binds["evento"]);
        Assert.Equal("FALLIDO", binds["resultado"]);
        Assert.Equal("CLAVE_INCORRECTA", binds["motivo"]);
        Assert.Equal(202L, binds["sisuId"]);
        Assert.Equal("ana@veolia.com", binds["correo"]);
        Assert.Equal(1, binds["superAdmin"]);
        Assert.Equal(1, binds["idSistema"]);
        Assert.Equal("10.0.0.1", binds["ip"]);
        Assert.Equal("UA", binds["userAgent"]);
    }

    [Fact]
    public async Task Insert_Ora942_IsDroppedWithOneWarningPerLatch()
    {
        var latch = new OnceWarningLatch();
        var logger = new F4ListLogger<LogAccesoRepository>();
        var factory = new F4RecFactory(new F4RecConnection { OpenError = SuperAdminRepositoryFailClosedTests.MakeOra(942) });
        var registro = new RegistroAcceso("LOGIN", "EXITOSO", null, 1, "a@b.c", false, 1, null, null);

        await new LogAccesoRepository(factory, logger, latch).InsertarAsync(registro, default);
        await new LogAccesoRepository(factory, logger, latch).InsertarAsync(registro, default);

        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("F4-T3-LOGACCESO.sql", warning.Message);
    }

    [Theory]
    [InlineData(904)]
    [InlineData(1400)]
    public async Task Insert_OtherOracleErrors_Propagate(int number)
    {
        var factory = new F4RecFactory(new F4RecConnection { OpenError = SuperAdminRepositoryFailClosedTests.MakeOra(number) });

        var ex = await Assert.ThrowsAsync<OracleException>(() => new LogAccesoRepository(factory, new F4ListLogger<LogAccesoRepository>(), new OnceWarningLatch())
            .InsertarAsync(new RegistroAcceso("LOGIN", "EXITOSO", null, 1, null, false, null, null, null), default));

        Assert.Equal(number, ex.Number);
    }

    [Fact]
    public async Task Consultar_WithoutFilters_CountsThenReadsThePageNewestFirst()
    {
        var db = new F4RecConnection { Scalar = 42m };
        db.Results.Enqueue(Rows());

        var pagina = await Repository(db).ConsultarAsync(new LogAccesoFiltro(null, null, null, null), 3, 20, default);

        Assert.Equal(2, db.Commands.Count);
        Assert.Equal("SELECT COUNT(*) FROM AUGE_LOGACCESO", db.Commands[0].Sql);
        Assert.Empty(db.Commands[0].Binds);
        Assert.Equal("SELECT " + Columns + " FROM AUGE_LOGACCESO ORDER BY LOAC_FECHA DESC, LOAC_ID DESC OFFSET :offset ROWS FETCH NEXT :tamano ROWS ONLY", db.Commands[1].Sql);
        Assert.Equal(40L, db.Commands[1].Binds["offset"]);
        Assert.Equal(20, db.Commands[1].Binds["tamano"]);
        Assert.Equal(42, pagina.Total);
        Assert.Equal(new LogAccesoFila(7, new DateTime(2026, 11, 20, 9, 30, 5), "LOGIN", "FALLIDO", "CLAVE_INCORRECTA", 202, "ana@veolia.com", false, 1, "10.0.0.1", "UA"),
            pagina.Filas[0]);
        Assert.Equal(new LogAccesoFila(6, new DateTime(2026, 11, 20, 9, 0, 0), "LOGIN", "FALLIDO", "USUARIO_INEXISTENTE", null, "x@y.z", false, null, null, null),
            pagina.Filas[1]);
    }

    [Fact]
    public async Task Consultar_WithAllFilters_BindsEachOne_AndEscapesLikeWildcards()
    {
        var db = new F4RecConnection { Scalar = 0m };

        await Repository(db).ConsultarAsync(new LogAccesoFiltro(new DateTime(2026, 11, 1), new DateTime(2026, 11, 21), "Ana_100%", "FALLIDO"), 1, 10, default);

        const string where = " WHERE LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta AND LOWER(LOAC_CORREO) LIKE :usuario ESCAPE '\\' AND LOAC_RESULTADO = :resultado";
        Assert.Equal("SELECT COUNT(*) FROM AUGE_LOGACCESO" + where, db.Commands[0].Sql);
        Assert.StartsWith("SELECT " + Columns + " FROM AUGE_LOGACCESO" + where + " ORDER BY", db.Commands[1].Sql);
        foreach (var (_, binds) in db.Commands)
        {
            Assert.Equal(new DateTime(2026, 11, 1), binds["desde"]);
            Assert.Equal(new DateTime(2026, 11, 21), binds["hasta"]);
            Assert.Equal("%ana\\_100\\%%", binds["usuario"]);
            Assert.Equal("FALLIDO", binds["resultado"]);
        }
        Assert.Equal(0L, db.Commands[1].Binds["offset"]);
    }

    [Fact]
    public async Task Exportar_ReadsFilteredRowsNewestFirst_UpToTheLimit()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(Rows());

        var filas = await Repository(db).ExportarAsync(new LogAccesoFiltro(null, null, null, "EXITOSO"), 10001, default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal("SELECT " + Columns + " FROM AUGE_LOGACCESO WHERE LOAC_RESULTADO = :resultado ORDER BY LOAC_FECHA DESC, LOAC_ID DESC FETCH FIRST :maxFilas ROWS ONLY", sql);
        Assert.Equal(10001, binds["maxFilas"]);
        Assert.Equal(2, filas.Count);
    }

    [Fact]
    public async Task Reads_Ora942_ReturnEmpty_WithOneWarning()
    {
        var logger = new F4ListLogger<LogAccesoRepository>();
        var latch = new OnceWarningLatch();
        var factory = new F4RecFactory(new F4RecConnection { OpenError = SuperAdminRepositoryFailClosedTests.MakeOra(942) });
        var repository = new LogAccesoRepository(factory, logger, latch);

        var pagina = await repository.ConsultarAsync(new LogAccesoFiltro(null, null, null, null), 1, 10, default);
        var filas = await repository.ExportarAsync(new LogAccesoFiltro(null, null, null, null), 10, default);

        Assert.Empty(pagina.Filas);
        Assert.Equal(0, pagina.Total);
        Assert.Empty(filas);
        Assert.Single(logger.Entries);
    }

    private static LogAccesoRepository Repository(F4RecConnection db)
        => new(new F4RecFactory(db), new F4ListLogger<LogAccesoRepository>(), new OnceWarningLatch());

    private static DataTable Rows()
    {
        var table = new DataTable();
        table.Columns.Add("LOAC_ID", typeof(decimal));
        table.Columns.Add("LOAC_FECHA", typeof(DateTime));
        table.Columns.Add("LOAC_EVENTO", typeof(string));
        table.Columns.Add("LOAC_RESULTADO", typeof(string));
        table.Columns.Add("LOAC_MOTIVO", typeof(string));
        table.Columns.Add("LOAC_SISU_ID", typeof(decimal));
        table.Columns.Add("LOAC_CORREO", typeof(string));
        table.Columns.Add("LOAC_SUPERADMIN", typeof(decimal));
        table.Columns.Add("LOAC_SIST_ID", typeof(decimal));
        table.Columns.Add("LOAC_IP", typeof(string));
        table.Columns.Add("LOAC_USERAGENT", typeof(string));
        table.Rows.Add(7m, new DateTime(2026, 11, 20, 9, 30, 5), "LOGIN", "FALLIDO", "CLAVE_INCORRECTA", 202m, "ana@veolia.com", 0m, 1m, "10.0.0.1", "UA");
        table.Rows.Add(6m, new DateTime(2026, 11, 20, 9, 0, 0), "LOGIN", "FALLIDO", "USUARIO_INEXISTENTE", DBNull.Value, "x@y.z", 0m, DBNull.Value, DBNull.Value, DBNull.Value);
        return table;
    }
}

/// <summary>
/// RF-F4-10: the writer never throws and never makes login/logout wait more than its time budget;
/// a failed or slow write becomes one warning in the technical log (no e-mail in it).
/// </summary>
public sealed class LogAccesoRegistradorTests
{
    private static readonly RegistroAcceso Registro = new("LOGIN", "EXITOSO", null, 101, "ana@veolia.com", false, 1, "10.0.0.1", "UA");

    [Fact]
    public async Task Registrar_WritesTheEvent()
    {
        var repository = new FuncRepository((_, _) => Task.CompletedTask);

        await new LogAccesoRegistrador(repository, new F4ListLogger<LogAccesoRegistrador>(), TimeSpan.FromSeconds(5)).RegistrarAsync(Registro, default);

        Assert.Equal(Registro, Assert.Single(repository.Received));
    }

    [Fact]
    public async Task Registrar_RepositoryThrows_DoesNotThrow_AndWarnsWithoutEmail()
    {
        var logger = new F4ListLogger<LogAccesoRegistrador>();

        await new LogAccesoRegistrador(new FuncRepository((_, _) => throw new TimeoutException("pool")), logger, TimeSpan.FromSeconds(5))
            .RegistrarAsync(Registro, default);

        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.IsType<TimeoutException>(warning.Exception);
        Assert.Contains("101", warning.Message);
        Assert.DoesNotContain("ana@veolia.com", warning.Message);
    }

    [Fact]
    public async Task Registrar_RepositoryFaultsAsync_DoesNotThrow()
    {
        var logger = new F4ListLogger<LogAccesoRegistrador>();

        await new LogAccesoRegistrador(new FuncRepository(async (_, _) => { await Task.Yield(); throw new InvalidOperationException("x"); }), logger, TimeSpan.FromSeconds(5))
            .RegistrarAsync(Registro, default);

        Assert.Single(logger.Entries);
    }

    // Even a write that ignores cancellation cannot hold the login longer than the budget.
    [Fact]
    public async Task Registrar_SlowRepository_ReturnsWithinTheBudget_AndWarns()
    {
        var logger = new F4ListLogger<LogAccesoRegistrador>();
        var never = new TaskCompletionSource();
        var watch = Stopwatch.StartNew();

        await new LogAccesoRegistrador(new FuncRepository((_, _) => never.Task), logger, TimeSpan.FromMilliseconds(100)).RegistrarAsync(Registro, default);

        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Entries).Level);
    }

    [Fact]
    public async Task Registrar_SlowRepositoryHonouringToken_IsCancelledAtTheBudget()
    {
        CancellationToken received = default;
        var repository = new FuncRepository(async (_, token) => { received = token; await Task.Delay(Timeout.Infinite, token); });

        await new LogAccesoRegistrador(repository, new F4ListLogger<LogAccesoRegistrador>(), TimeSpan.FromMilliseconds(50)).RegistrarAsync(Registro, default);

        Assert.True(received.IsCancellationRequested);
    }

    // A request the client already abandoned is not an error worth a warning, and never throws.
    [Fact]
    public async Task Registrar_RequestCancelled_DoesNotThrowNorWarn()
    {
        var logger = new F4ListLogger<LogAccesoRegistrador>();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await new LogAccesoRegistrador(new FuncRepository((_, token) => Task.FromCanceled(token)), logger, TimeSpan.FromSeconds(5))
            .RegistrarAsync(Registro, cts.Token);

        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Registrar_NormalizesToColumnSizes()
    {
        var repository = new FuncRepository((_, _) => Task.CompletedTask);
        var largo = new RegistroAcceso("LOGIN", "FALLIDO", "USUARIO_INEXISTENTE", null, "  " + new string('c', 300) + "  ", false, null,
            new string('9', 60), new string('u', 600));

        await new LogAccesoRegistrador(repository, new F4ListLogger<LogAccesoRegistrador>(), TimeSpan.FromSeconds(5)).RegistrarAsync(largo, default);

        var escrito = Assert.Single(repository.Received);
        Assert.Equal((254, 45, 512), (escrito.Correo!.Length, escrito.Ip!.Length, escrito.UserAgent!.Length));
        Assert.StartsWith("ccc", escrito.Correo);
    }

    [Fact]
    public async Task Registrar_BlankEmail_IsStoredAsNull()
    {
        var repository = new FuncRepository((_, _) => Task.CompletedTask);

        await new LogAccesoRegistrador(repository, new F4ListLogger<LogAccesoRegistrador>(), TimeSpan.FromSeconds(5))
            .RegistrarAsync(Registro with { Correo = "   " }, default);

        Assert.Null(Assert.Single(repository.Received).Correo);
    }

    // T3b (L12): a repository that blocks synchronously before returning its Task (a synchronous driver
    // prefix) is also bounded by the budget, because the write is offloaded.
    [Fact]
    public async Task Registrar_RepositoryBlockingSynchronously_ReturnsWithinTheBudget_AndWarns()
    {
        var logger = new F4ListLogger<LogAccesoRegistrador>();
        using var liberar = new ManualResetEventSlim(false);
        var repository = new FuncRepository((_, _) =>
        {
            liberar.Wait(TimeSpan.FromSeconds(10));
            return Task.CompletedTask;
        });
        var watch = Stopwatch.StartNew();

        try
        {
            await new LogAccesoRegistrador(repository, logger, TimeSpan.FromMilliseconds(100)).RegistrarAsync(Registro, default);
            watch.Stop();
        }
        finally
        {
            liberar.Set();
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"took {watch.Elapsed}");
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Entries).Level);
    }

    // T3b (L12): AUGE_LOGACCESO columns are VARCHAR2 with BYTE semantics, so a multi-byte e-mail or user
    // agent is cut by UTF-8 bytes (never splitting a character) instead of failing with ORA-12899.
    [Fact]
    public async Task Registrar_TruncatesMultiByteTextByUtf8Bytes_WithoutSplittingCharacters()
    {
        var repository = new FuncRepository((_, _) => Task.CompletedTask);
        var registro = Registro with
        {
            Correo = new string('a', 253) + "ñ" + "zz",
            UserAgent = string.Concat(Enumerable.Repeat("😀", 200)),
            Ip = new string('ñ', 40)
        };

        await new LogAccesoRegistrador(repository, new F4ListLogger<LogAccesoRegistrador>(), TimeSpan.FromSeconds(5)).RegistrarAsync(registro, default);

        var escrito = Assert.Single(repository.Received);
        Assert.Equal(new string('a', 253), escrito.Correo);
        Assert.Equal(string.Concat(Enumerable.Repeat("😀", 128)), escrito.UserAgent);
        Assert.Equal(512, Encoding.UTF8.GetByteCount(escrito.UserAgent!));
        Assert.Equal(new string('ñ', 22), escrito.Ip);
    }

    [Fact]
    public async Task Registrar_MultiByteEmailOf200Enes_FitsIn254Bytes()
    {
        var repository = new FuncRepository((_, _) => Task.CompletedTask);

        await new LogAccesoRegistrador(repository, new F4ListLogger<LogAccesoRegistrador>(), TimeSpan.FromSeconds(5))
            .RegistrarAsync(Registro with { Correo = new string('ñ', 200) }, default);

        Assert.Equal(new string('ñ', 127), Assert.Single(repository.Received).Correo);
    }

    private sealed class FuncRepository(Func<RegistroAcceso, CancellationToken, Task> insert) : ILogAccesoRepository
    {
        public ConcurrentQueue<RegistroAcceso> Received { get; } = new();

        public Task InsertarAsync(RegistroAcceso registro, CancellationToken cancellationToken)
        {
            Received.Enqueue(registro);
            return insert(registro, cancellationToken);
        }

        public Task<LogAccesoPagina> ConsultarAsync(LogAccesoFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<LogAccesoFila>> ExportarAsync(LogAccesoFiltro filtro, int maxFilas, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<LogAccesoResumen> ResumirAsync(LogAccesoFiltro filtro, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>
/// RF-F4-2: LoginRepository reports why a login failed (only for the access log). PRESERVE: an
/// inactive user still cannot log in or validate credentials, and an active duplicate e-mail wins.
/// </summary>
public sealed class LoginRepositoryMotivoTests
{
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly string Hash = BCrypt.Net.BCrypt.HashPassword(Pass, workFactor: 4);
    private static readonly string WrongPass = TestPasswords.Compliant(14);

    [Fact]
    public async Task Login_UnknownEmail_InvalidCredentials_UsuarioInexistente_NoUser()
    {
        var db = new F4RecConnection();

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("nadie@veolia.com", Pass, 1, default));

        Assert.Equal((LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", LoginMotivoFallo.UsuarioInexistente, (long?)null),
            (result.Kind, result.Message, result.Motivo, result.SisuIdIntento));
    }

    [Fact]
    public async Task Login_WrongPassword_ClaveIncorrecta_WithUser()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(estado: 1));

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("ana@veolia.com", WrongPass, 1, default));

        Assert.Equal((LoginOutcomeKind.InvalidCredentials, LoginMotivoFallo.ClaveIncorrecta, (long?)55), (result.Kind, result.Motivo, result.SisuIdIntento));
    }

    [Fact]
    public async Task Login_InactiveUserRightPassword_UsuarioInactivo_StillRejected()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(estado: 0));

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("ana@veolia.com", Pass, 1, default));

        Assert.Equal((LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", LoginMotivoFallo.UsuarioInactivo, (long?)55),
            (result.Kind, result.Message, result.Motivo, result.SisuIdIntento));
        Assert.Null(result.AuthToken);
    }

    // T3 verifier A1: a non-integral or zero SISU_ESTADO of any numeric type is never treated as active.
    [Theory]
    [InlineData(typeof(short), 0.0)]
    [InlineData(typeof(byte), 0.0)]
    [InlineData(typeof(double), 1.5)]
    [InlineData(typeof(double), 0.0)]
    public async Task Login_NonActiveEstadoOfAnyNumericType_UsuarioInactivo(Type tipo, double estado)
    {
        var db = new F4RecConnection();
        var table = new DataTable();
        table.Columns.Add("SISU_ID", typeof(decimal));
        table.Columns.Add("SISU_PASS", typeof(string));
        table.Columns.Add("SISU_ESTADO", tipo);
        table.Rows.Add(55m, Hash, Convert.ChangeType(estado, tipo));
        db.Results.Enqueue(table);

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("ana@veolia.com", Pass, 1, default));

        Assert.Equal((LoginOutcomeKind.InvalidCredentials, LoginMotivoFallo.UsuarioInactivo), (result.Kind, result.Motivo));
    }

    [Fact]
    public async Task Login_InactiveUserWrongPassword_ClaveIncorrecta()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(estado: 0));

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("ana@veolia.com", WrongPass, 1, default));

        Assert.Equal(LoginMotivoFallo.ClaveIncorrecta, result.Motivo);
    }

    [Fact]
    public async Task Login_NoSystem_InvalidSystem_SistemaNoAsignado()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(estado: 1));

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("ana@veolia.com", Pass, 9, default));

        Assert.Equal((LoginOutcomeKind.InvalidSystem, LoginMotivoFallo.SistemaNoAsignado, (long?)55), (result.Kind, result.Motivo, result.SisuIdIntento));
    }

    // PRESERVE: a valid login still succeeds with a token and without the stored hash.
    [Fact]
    public async Task Login_Valid_SucceedsWithoutReason()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(estado: 1));
        db.Results.Enqueue(Sistema());

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("ana@veolia.com", Pass, 1, default));

        Assert.Equal(LoginOutcomeKind.Success, result.Kind);
        Assert.Null(result.Motivo);
        Assert.False(string.IsNullOrWhiteSpace(result.AuthToken));
        Assert.False(Assert.IsType<Dictionary<string, object?>>(result.Usuario).ContainsKey("SISU_PASS"));
    }

    // The user lookup no longer hides inactive users (to tell "inactivo" from "inexistente") but
    // prefers the active row when an e-mail is duplicated, as the old SISU_ESTADO = 1 filter did.
    [Fact]
    public async Task UserLookup_ReadsAnyStateButPrefersTheActiveRow()
    {
        var db = new F4RecConnection();

        await Repository(db).LoginAsync("ana@veolia.com", Pass, 1, default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Contains("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO) = LOWER(:correo)", sql);
        Assert.DoesNotContain("AND SISU_ESTADO = 1", sql);
        Assert.EndsWith("ORDER BY CASE WHEN SISU_ESTADO = 1 THEN 0 ELSE 1 END", sql);
        Assert.Equal("ana@veolia.com", binds["correo"]);
    }

    [Theory]
    [InlineData("", LoginMotivoFallo.UsuarioInexistente)]
    [InlineData("   ", LoginMotivoFallo.UsuarioInexistente)]
    public async Task Login_BlankEmail_UsuarioInexistente_WithoutQuery(string correo, LoginMotivoFallo motivo)
    {
        var db = new F4RecConnection();

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync(correo, Pass, 1, default));

        Assert.Equal(motivo, result.Motivo);
        Assert.Empty(db.Commands);
    }

    [Fact]
    public async Task Login_EmptyPassword_ClaveIncorrecta()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(estado: 1));

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("ana@veolia.com", "", 1, default));

        Assert.Equal(LoginMotivoFallo.ClaveIncorrecta, result.Motivo);
    }

    [Fact]
    public async Task ValidarCredenciales_ReportsTheSameReasons()
    {
        var inexistente = await Repository(new F4RecConnection()).ValidarCredencialesAsync("nadie@veolia.com", Pass, default);
        var dbInactivo = new F4RecConnection();
        dbInactivo.Results.Enqueue(User(estado: 0));
        var inactivo = await Repository(dbInactivo).ValidarCredencialesAsync("ana@veolia.com", Pass, default);
        var dbClave = new F4RecConnection();
        dbClave.Results.Enqueue(User(estado: 1));
        var clave = await Repository(dbClave).ValidarCredencialesAsync("ana@veolia.com", WrongPass, default);

        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.UsuarioInexistente, null), inexistente);
        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.UsuarioInactivo, 55), inactivo);
        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, 55), clave);
    }

    // PRESERVE: ValidateCredentialsAsync keeps its contract (null when rejected, systems when valid).
    [Fact]
    public async Task ValidateCredentials_KeepsContract()
    {
        var dbInactivo = new F4RecConnection();
        dbInactivo.Results.Enqueue(User(estado: 0));
        var dbValido = new F4RecConnection();
        dbValido.Results.Enqueue(User(estado: 1));
        dbValido.Results.Enqueue(Sistema());

        Assert.Null(await Repository(dbInactivo).ValidateCredentialsAsync("ana@veolia.com", Pass, default));
        var sistemas = await Repository(dbValido).ValidateCredentialsAsync("ana@veolia.com", Pass, default);
        Assert.Single(sistemas!);
    }

    private static LoginRepository Repository(F4RecConnection db)
        => new(new F4RecFactory(db), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret })
            .Build());

    private static DataTable User(int estado)
    {
        var table = new DataTable();
        table.Columns.Add("SISU_ID", typeof(decimal));
        table.Columns.Add("SISU_NOMBRE", typeof(string));
        table.Columns.Add("SISU_APELLIDO", typeof(string));
        table.Columns.Add("SISU_CORREO", typeof(string));
        table.Columns.Add("SISU_PASS", typeof(string));
        table.Columns.Add("SISU_ESTADO", typeof(decimal));
        table.Rows.Add(55m, "Ana", "Pérez", "ana@veolia.com", Hash, (decimal)estado);
        return table;
    }

    private static DataTable Sistema()
    {
        var table = new DataTable();
        table.Columns.Add("SIST_ID", typeof(decimal));
        table.Columns.Add("SIST_NOMBRE", typeof(string));
        table.Rows.Add(1m, "Regulator");
        return table;
    }
}

/// <summary>
/// T3b (L12): every rejected credential costs exactly one bcrypt verification, so an unknown or blank
/// e-mail cannot be told apart from an existing (or inactive) account by response time. Checked by
/// counting the verifications, not by timing. Responses and reasons are unchanged.
/// </summary>
public sealed class LoginRepositoryTimingTests
{
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly string Hash = BCrypt.Net.BCrypt.HashPassword(Pass, workFactor: 4);

    [Theory]
    [InlineData("nadie@veolia.com", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public async Task UnknownOrBlankEmail_RunsOneDummyVerification(string correo, bool _)
    {
        var verificador = new CountingVerificador();

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(new F4RecConnection(), verificador).LoginAsync(correo, Pass, 1, default));

        Assert.Equal(LoginMotivoFallo.UsuarioInexistente, result.Motivo);
        var (clave, hash) = Assert.Single(verificador.Calls);
        Assert.Equal(Pass, clave);
        Assert.Equal(LoginRepository.HashFicticio, hash);
        Assert.StartsWith("$2", hash);
        Assert.Contains("$10$", hash);
    }

    [Fact]
    public async Task ValidarCredenciales_UnknownEmail_RunsOneDummyVerification()
    {
        var verificador = new CountingVerificador();

        var result = await Repository(new F4RecConnection(), verificador).ValidarCredencialesAsync("nadie@veolia.com", Pass, default);

        Assert.Equal(LoginMotivoFallo.UsuarioInexistente, result.Motivo);
        Assert.Equal(LoginRepository.HashFicticio, Assert.Single(verificador.Calls).Hash);
    }

    [Theory]
    [InlineData(1, "wrong", LoginMotivoFallo.ClaveIncorrecta)]
    [InlineData(0, "right", LoginMotivoFallo.UsuarioInactivo)]
    [InlineData(1, "empty", LoginMotivoFallo.ClaveIncorrecta)]
    public async Task ExistingUserRejected_RunsOneVerificationWithTheStoredHash(int estado, string clave, LoginMotivoFallo motivo)
    {
        var verificador = new CountingVerificador();
        var db = new F4RecConnection();
        db.Results.Enqueue(User(Hash, estado));
        var pass = clave switch { "right" => Pass, "empty" => "", _ => TestPasswords.Compliant(14) };

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db, verificador).LoginAsync("ana@veolia.com", pass, 1, default));

        Assert.Equal(motivo, result.Motivo);
        Assert.Equal(Hash, Assert.Single(verificador.Calls).Hash);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-bcrypt-hash")]
    public async Task UnusableStoredHash_RunsOneVerification_AndRejects(string stored)
    {
        var verificador = new CountingVerificador();
        var db = new F4RecConnection();
        db.Results.Enqueue(User(stored, 1));

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db, verificador).LoginAsync("ana@veolia.com", Pass, 1, default));

        Assert.Equal(LoginMotivoFallo.ClaveIncorrecta, result.Motivo);
        Assert.Single(verificador.Calls);
    }

    [Fact]
    public async Task ValidLogin_RunsExactlyOneVerification()
    {
        var verificador = new CountingVerificador();
        var db = new F4RecConnection();
        db.Results.Enqueue(User(Hash, 1));
        var sistema = new DataTable();
        sistema.Columns.Add("SIST_ID", typeof(decimal));
        sistema.Columns.Add("SIST_NOMBRE", typeof(string));
        sistema.Rows.Add(1m, "Regulator");
        db.Results.Enqueue(sistema);

        var result = Assert.IsType<LoginRepositoryResult>(await Repository(db, verificador).LoginAsync("ana@veolia.com", Pass, 1, default));

        Assert.Equal(LoginOutcomeKind.Success, result.Kind);
        Assert.Single(verificador.Calls);
    }

    // The dummy hash has the production work factor (10) and never matches a real password check.
    [Fact]
    public void DummyHash_IsAValidBcryptHashOfWorkFactor10()
    {
        Assert.Matches(@"^\$2[abxy]?\$10\$.{53}$", LoginRepository.HashFicticio);
        Assert.False(new BcryptVerificadorClave().Verificar(Pass, LoginRepository.HashFicticio));
    }

    private static LoginRepository Repository(F4RecConnection db, IVerificadorClave verificador)
        => new(new F4RecFactory(db), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret })
            .Build(), verificador);

    private static DataTable User(string hash, int estado)
    {
        var table = new DataTable();
        table.Columns.Add("SISU_ID", typeof(decimal));
        table.Columns.Add("SISU_CORREO", typeof(string));
        table.Columns.Add("SISU_PASS", typeof(string));
        table.Columns.Add("SISU_ESTADO", typeof(decimal));
        table.Rows.Add(55m, "ana@veolia.com", hash, (decimal)estado);
        return table;
    }

    private sealed class CountingVerificador : IVerificadorClave
    {
        private readonly BcryptVerificadorClave real = new();

        public ConcurrentQueue<(string Clave, string Hash)> Calls { get; } = new();

        public bool Verificar(string clave, string hash)
        {
            Calls.Enqueue((clave, hash));
            return real.Verificar(clave, hash);
        }
    }
}

/// <summary>Versioned F4 scripts (never executed by the tests).</summary>
public sealed class SeguridadAccesosF4ScriptTests
{
    private static string Read(string name)
        => Regex.Replace(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos", name)), @"\s+", " ");

    [Fact]
    public void Table_HasTheRequiredFields_AndNoSecretColumn()
    {
        var script = Read("F4-T3-LOGACCESO.sql");

        Assert.Contains("CREATE TABLE VEOLIA_SEG.AUGE_LOGACCESO (", script);
        foreach (var column in new[] { "LOAC_ID NUMBER NOT NULL", "LOAC_FECHA TIMESTAMP DEFAULT SYSTIMESTAMP NOT NULL", "LOAC_EVENTO VARCHAR2(30) NOT NULL",
                     "LOAC_RESULTADO VARCHAR2(10) NOT NULL", "LOAC_MOTIVO VARCHAR2(40)", "LOAC_SISU_ID NUMBER", "LOAC_CORREO VARCHAR2(254)",
                     "LOAC_SUPERADMIN NUMBER(1,0) DEFAULT 0 NOT NULL", "LOAC_SIST_ID NUMBER", "LOAC_IP VARCHAR2(45)", "LOAC_USERAGENT VARCHAR2(512)" })
        {
            Assert.Contains(column, script);
        }

        var create = script[script.IndexOf("CREATE TABLE VEOLIA_SEG.AUGE_LOGACCESO", StringComparison.Ordinal)..script.IndexOf("COMMENT ON TABLE", StringComparison.Ordinal)];
        Assert.DoesNotContain("PASS", create);
        Assert.DoesNotContain("CODIGO", create);
        // T7 (L35): the sequence is created in VEOLIA_SEG with CACHE 20 from the start, so no ALTER branch is needed.
        Assert.Contains("CREATE SEQUENCE VEOLIA_SEG.SAUGE_LOGACCESO START WITH 1 INCREMENT BY 1 CACHE 20 NOCYCLE", script);
        Assert.DoesNotContain("ALTER SEQUENCE", script);
        Assert.DoesNotContain("NOCACHE", script);
    }

    [Fact]
    public void Table_IsIndexedByDateAndUser()
    {
        var script = Read("F4-T3-LOGACCESO.sql");

        Assert.Contains("CREATE INDEX VEOLIA_SEG.IX_LOAC_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOAC_FECHA)", script);
        Assert.Contains("CREATE INDEX VEOLIA_SEG.IX_LOAC_SISU_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOAC_SISU_ID, LOAC_FECHA)", script);
        Assert.Contains("CREATE INDEX VEOLIA_SEG.IX_LOAC_CORREO_FECHA ON VEOLIA_SEG.AUGE_LOGACCESO (LOWER(LOAC_CORREO), LOAC_FECHA)", script);
    }

    // Insert-only: the trigger rejects every UPDATE and any DELETE younger than the 12-month retention.
    [Fact]
    public void Table_IsInsertOnly_ByTrigger()
    {
        var script = Read("F4-T3-LOGACCESO.sql");

        Assert.Contains("CREATE OR REPLACE TRIGGER VEOLIA_SEG.TRG_LOGACCESO_SOLO_INSERCION BEFORE UPDATE OR DELETE ON VEOLIA_SEG.AUGE_LOGACCESO FOR EACH ROW", script);
        Assert.Contains("IF UPDATING THEN RAISE_APPLICATION_ERROR(-20401", script);
        Assert.Contains("IF DELETING AND :OLD.LOAC_FECHA >= ADD_MONTHS(SYSTIMESTAMP, -12) THEN RAISE_APPLICATION_ERROR(-20402", script);
        // T7 (L35): TARIFICADOR only gets SELECT/INSERT through a same-name synonym (never UPDATE or DELETE).
        Assert.Contains("GRANT SELECT, INSERT ON VEOLIA_SEG.AUGE_LOGACCESO TO TARIFICADOR;", script);
        Assert.Contains("CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_LOGACCESO FOR VEOLIA_SEG.AUGE_LOGACCESO;", script);
    }

    // D9 default: 12 months; the purge is a documented manual process and its job is not created.
    [Fact]
    public void Purge_Removes12MonthOldRowsInBatches_AndCreatesNoJob()
    {
        var script = Read("F4-T3-LOGACCESO_PURGA.sql");

        Assert.Contains("c_meses_retencion CONSTANT PLS_INTEGER := 12;", script);
        Assert.Contains("DELETE FROM VEOLIA_SEG.AUGE_LOGACCESO WHERE LOAC_FECHA < v_corte AND ROWNUM <= c_lote;", script);
        Assert.Contains("NO se ejecuta solo", script);
        Assert.DoesNotMatch(@"(?m)^\s*BEGIN\s+DBMS_SCHEDULER", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos", "F4-T3-LOGACCESO_PURGA.sql")));
    }
}

internal sealed class F4ListLogger<T> : ILogger<T>
{
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Entries.Enqueue((logLevel, formatter(state, exception), exception));
}

internal sealed class F4RecFactory(F4RecConnection connection) : IOracleConnectionFactory
{
    public IDbConnection CreateConnection() => connection;
}

/// <summary>Records SQL (whitespace-collapsed) and named binds; readers dequeue <see cref="Results"/> (empty table when none).</summary>
internal sealed class F4RecConnection : DbConnection
{
    private ConnectionState state = ConnectionState.Closed;
    internal List<(string Sql, Dictionary<string, object?> Binds)> Commands { get; } = [];
    internal Queue<DataTable> Results { get; } = new();
    internal object? Scalar { get; set; }
    internal Exception? OpenError { get; init; }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string ConnectionString { get; set; } = string.Empty;
    public override string Database => "f4";
    public override string DataSource => "f4";
    public override string ServerVersion => "1";
    public override ConnectionState State => state;
    public override void ChangeDatabase(string databaseName) { }
    public override void Close() => state = ConnectionState.Closed;

    public override void Open()
    {
        if (OpenError is not null)
        {
            throw OpenError;
        }

        state = ConnectionState.Open;
    }

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
    protected override DbCommand CreateDbCommand() => new F4RecCommand(this);

    internal void Record(DbCommand command)
        => Commands.Add((Regex.Replace(command.CommandText, @"\s+", " ").Trim(),
            command.Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value is DBNull ? null : p.Value)));
}

internal sealed class F4RecCommand(F4RecConnection owner) : DbCommand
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

    public override int ExecuteNonQuery()
    {
        owner.Record(this);
        return 1;
    }

    public override object? ExecuteScalar()
    {
        owner.Record(this);
        return owner.Scalar;
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        owner.Record(this);
        return (owner.Results.Count > 0 ? owner.Results.Dequeue() : new DataTable()).CreateDataReader();
    }
}
