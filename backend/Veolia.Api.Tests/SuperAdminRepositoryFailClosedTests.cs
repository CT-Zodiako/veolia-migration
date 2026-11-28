using System.Collections.Concurrent;
using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Tests;

/// <summary>
/// F6 Perfil Superadmin (odd/tasks/seguridad.md T1, T1b, S1, S5) regression tests, started from
/// the independent verifier's probes:
/// - the flag lookup fails closed only on ORA-00904 (column script not applied yet), with a
///   warning log; every other Oracle or non-Oracle error propagates from the repository and the
///   server-side guard, so a superadmin endpoint never opens on a broken database;
/// - login treats esSuperAdmin as UI-only: when the lookup fails it logs a warning and logs the
///   user in with esSuperAdmin = false (T1b, review advisory R3-001), unless the request itself
///   was cancelled;
/// - login reads every numeric SISU_ID shape without overflow, skips the lookup when there is no
///   SISU_ID, and logs unknown shapes (R3-002); since odd/tasks/doble-factor.md T4 a login whose SISU_ID
///   cannot be read is refused (401), because the second-factor proof cannot be bound to the user;
/// - the connection is disposed when opening it fails (R3-003);
/// - the guard decides on the flag alone, whatever system the caller is logged into.
/// </summary>
public sealed class SuperAdminRepositoryFailClosedTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string LoginCorreo = "probe@veolia.com";
    private const string LoginCategory = "Veolia.Api.Modules.Auth.Login.LoginController";
    private const int InvalidIdentifier = 904;
    private const int TableOrViewDoesNotExist = 942;

    [Fact]
    public async Task IsSuperAdmin_Ora904MissingColumn_FailsClosed_AndLogsWarning()
    {
        var logger = new CapturingLogger<SuperAdminRepository>();
        var repository = new SuperAdminRepository(new ThrowingFactory(MakeOra(InvalidIdentifier)), logger, new OnceWarningLatch());

        Assert.False(await repository.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));

        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("SISU_SUPERADMIN", warning.Message);
        Assert.Contains("F6-T1-SISU_SUPERADMIN.sql", warning.Message);
    }

    // T2b (L7, L9 R4-003): still fails closed on every call, but warns once per latch; the scoped
    // repositories share a process-wide latch, so the warning is logged once per process.
    [Fact]
    public async Task IsSuperAdmin_Ora904_WarnsOncePerLatch_AcrossRepositoryInstances()
    {
        var latch = new OnceWarningLatch();
        var first = new CapturingLogger<SuperAdminRepository>();
        var second = new CapturingLogger<SuperAdminRepository>();
        var connectionFactory = new ThrowingFactory(MakeOra(InvalidIdentifier));

        Assert.False(await new SuperAdminRepository(connectionFactory, first, latch).IsSuperAdminAsync(1, CancellationToken.None));
        Assert.False(await new SuperAdminRepository(connectionFactory, first, latch).IsSuperAdminAsync(2, CancellationToken.None));
        Assert.False(await new SuperAdminRepository(connectionFactory, second, latch).IsSuperAdminAsync(3, CancellationToken.None));

        Assert.Single(first.Entries);
        Assert.Empty(second.Entries);
    }

    [Fact]
    public async Task IsSuperAdmin_Ora904_DefaultConstructor_SharesProcessWideLatch()
    {
        var connectionFactory = new ThrowingFactory(MakeOra(InvalidIdentifier));
        var first = new CapturingLogger<SuperAdminRepository>();
        var second = new CapturingLogger<SuperAdminRepository>();

        Assert.False(await new SuperAdminRepository(connectionFactory, first).IsSuperAdminAsync(1, CancellationToken.None));
        Assert.False(await new SuperAdminRepository(connectionFactory, second).IsSuperAdminAsync(2, CancellationToken.None));

        Assert.True(first.Entries.Count <= 1);
        Assert.Empty(second.Entries);
    }

    [Theory]
    [InlineData(942)]
    [InlineData(1017)]
    [InlineData(3135)]
    public async Task IsSuperAdmin_OtherOracleErrors_Propagate(int number)
    {
        var logger = new CapturingLogger<SuperAdminRepository>();
        var repository = new SuperAdminRepository(new ThrowingFactory(MakeOra(number)), logger);

        var ex = await Assert.ThrowsAsync<OracleException>(() => repository.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
        Assert.Equal(number, ex.Number);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task IsSuperAdmin_NonOracleError_Propagates()
    {
        var repository = new SuperAdminRepository(new ThrowingFactory(new InvalidOperationException("boom")), new CapturingLogger<SuperAdminRepository>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
    }

    // T8d: the exclusive-profile lookup reads the flag whatever SISU_ESTADO is; the guard lookup keeps requiring estado 1.
    [Fact]
    public async Task EsCuentaSuperAdmin_ReadsTheFlagRegardlessOfEstado_GuardLookupStillRequiresActive()
    {
        var db = new AudRecConnection()
            .Responder("SISU_SUPERADMIN = 1", AudRecConnection.Tabla(["N"], [1m]), AudRecConnection.Tabla(["N"], [0m]));
        var repository = new SuperAdminRepository(new AudRecFactory(db), new CapturingLogger<SuperAdminRepository>(), new OnceWarningLatch());

        Assert.True(await repository.EsCuentaSuperAdminAsync(616, CancellationToken.None));
        Assert.False(await repository.IsSuperAdminAsync(616, CancellationToken.None));

        Assert.Equal("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId AND SISU_SUPERADMIN = 1", db.Commands[0].Sql);
        Assert.Equal("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId AND SISU_ESTADO = 1 AND SISU_SUPERADMIN = 1", db.Commands[1].Sql);
        Assert.All(db.Commands, command => Assert.Equal(616L, Convert.ToInt64(command.Binds["sisuId"])));
    }

    // T8d keeps the ORA-00904 rule: column missing means nobody is a superadmin account (warned once per latch).
    [Fact]
    public async Task EsCuentaSuperAdmin_Ora904MissingColumn_FailsClosed_AndLogsWarningOnce()
    {
        var logger = new CapturingLogger<SuperAdminRepository>();
        var latch = new OnceWarningLatch();
        var connectionFactory = new ThrowingFactory(MakeOra(InvalidIdentifier));

        Assert.False(await new SuperAdminRepository(connectionFactory, logger, latch).EsCuentaSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
        Assert.False(await new SuperAdminRepository(connectionFactory, logger, latch).IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));

        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("F6-T1-SISU_SUPERADMIN.sql", warning.Message);
    }

    // Any other failure propagates, so the exclusive filter answers 503 instead of letting the caller through.
    [Theory]
    [InlineData(942)]
    [InlineData(3135)]
    public async Task EsCuentaSuperAdmin_OtherOracleErrors_Propagate(int number)
    {
        var repository = new SuperAdminRepository(new ThrowingFactory(MakeOra(number)), new CapturingLogger<SuperAdminRepository>());

        var ex = await Assert.ThrowsAsync<OracleException>(() => repository.EsCuentaSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
        Assert.Equal(number, ex.Number);
    }

    // Per-request cache across both lookups: an active superadmin is a superadmin account and a non-account is not an
    // active superadmin, so the second question is answered without another read.
    [Fact]
    public async Task Authorization_BothLookups_ShareTheRequestCache()
    {
        var normal = new RecordingSuperAdminRepository(_ => false);
        var normalGuard = new SuperAdminAuthorization(normal);
        Assert.False(await normalGuard.EsCuentaSuperAdminAsync(TestJwt.AdminSisuId, CancellationToken.None));
        Assert.False(await normalGuard.IsSuperAdminAsync(TestJwt.AdminSisuId, CancellationToken.None));
        Assert.Single(normal.Calls);

        var activo = new RecordingSuperAdminRepository(_ => true);
        var activoGuard = new SuperAdminAuthorization(activo);
        Assert.True(await activoGuard.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
        Assert.True(await activoGuard.EsCuentaSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
        Assert.Single(activo.Calls);
    }

    // R3-003: a connection whose Open() throws is disposed, not leaked.
    [Theory]
    [InlineData(InvalidIdentifier)]
    [InlineData(TableOrViewDoesNotExist)]
    public async Task IsSuperAdmin_OpenFails_DisposesConnection(int number)
    {
        var connectionFactory = new ThrowingFactory(MakeOra(number));
        var repository = new SuperAdminRepository(connectionFactory, new CapturingLogger<SuperAdminRepository>());

        try
        {
            await repository.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None);
        }
        catch (OracleException)
        {
            // ORA-942 propagates; ORA-904 fails closed. Either way the connection must be disposed.
        }

        var connection = Assert.Single(connectionFactory.Connections);
        Assert.True(connection.Disposed);
    }

    // The server-side guard keeps propagating non-ORA-00904 errors (only login degrades).
    [Fact]
    public async Task Guard_FlagLookupError_Propagates()
    {
        var guard = new SuperAdminAuthorization(
            new SuperAdminRepository(new ThrowingFactory(MakeOra(TableOrViewDoesNotExist)), new CapturingLogger<SuperAdminRepository>()));
        var context = new DefaultHttpContext();
        context.Request.Headers["x-access-token"] = TestJwt.Build(TestJwt.SuperAdminSisuId);

        var ex = await Assert.ThrowsAsync<OracleException>(() => guard.RequireSuperAdminAsync(context.Request, CancellationToken.None));
        Assert.Equal(TableOrViewDoesNotExist, ex.Number);
    }

    [Fact]
    public async Task Login_Ora904MissingColumn_SucceedsWithEsSuperAdminFalse()
    {
        var (response, _) = await PostLoginAsync(
            new FixedLoginRepository(TestJwt.SuperAdminSisuId, includeSisuId: true),
            new SuperAdminRepository(new ThrowingFactory(MakeOra(InvalidIdentifier)), new CapturingLogger<SuperAdminRepository>()));
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
    }

    // T1b / R3-001: a failing UI-only flag lookup no longer blocks login; it logs a warning with
    // the SISU_ID only (no e-mail) and returns the normal login with esSuperAdmin = false.
    [Fact]
    public async Task Login_OtherOracleError_SucceedsWithEsSuperAdminFalse_AndLogsWarning()
    {
        var (response, logs) = await PostLoginAsync(
            new FixedLoginRepository(TestJwt.SuperAdminSisuId, includeSisuId: true),
            new SuperAdminRepository(new ThrowingFactory(MakeOra(TableOrViewDoesNotExist)), new CapturingLogger<SuperAdminRepository>()));
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(200, json.GetProperty("status").GetInt32());
        Assert.Equal("h.p.s", json.GetProperty("auth_token").GetString());
        Assert.False(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
        var warning = Assert.Single(LoginWarnings(logs));
        Assert.Contains(TestJwt.SuperAdminSisuId.ToString(), warning.Message);
        Assert.DoesNotContain(LoginCorreo, warning.Message);
        Assert.Equal(TableOrViewDoesNotExist, Assert.IsType<OracleException>(warning.Exception).Number);
    }

    [Fact]
    public async Task Login_NonOracleLookupError_SucceedsWithEsSuperAdminFalse_AndLogsWarning()
    {
        var (response, logs) = await PostLoginAsync(
            new FixedLoginRepository(TestJwt.SuperAdminSisuId, includeSisuId: true),
            new RecordingSuperAdminRepository(_ => throw new TimeoutException("pool exhausted")));
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("h.p.s", json.GetProperty("auth_token").GetString());
        Assert.False(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
        Assert.IsType<TimeoutException>(Assert.Single(LoginWarnings(logs)).Exception);
    }

    // A cancelled request is not degraded: the cancellation propagates.
    [Fact]
    public async Task Login_LookupCancelledByRequestToken_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var controller = BuildController(new RecordingSuperAdminRepository(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        }), out var logger, out var comprobante);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => controller.Login(new LoginRequest(LoginCorreo, "p", 1, comprobante), cts.Token));
        Assert.Empty(logger.Entries);
    }

    // A cancellation that does not come from the request (e.g. a driver timeout) degrades like any error.
    [Fact]
    public async Task Login_LookupCancelledNotByRequest_SucceedsWithEsSuperAdminFalse()
    {
        var controller = BuildController(new RecordingSuperAdminRepository(_ => throw new OperationCanceledException()), out var logger, out var comprobante);

        var result = await controller.Login(new LoginRequest(LoginCorreo, "p", 1, comprobante), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var usuario = JsonSerializer.SerializeToElement(ok.Value).GetProperty("usuario");
        Assert.False(usuario.GetProperty("esSuperAdmin").GetBoolean());
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Entries).Level);
    }

    // Oracle NUMBER reaches the controller as decimal via Dapper; every integral numeric shape works (R3-002).
    [Theory]
    [InlineData("decimal")]
    [InlineData("decimal-scaled")]
    [InlineData("long")]
    [InlineData("int")]
    [InlineData("short")]
    [InlineData("ushort")]
    [InlineData("uint")]
    [InlineData("ulong")]
    [InlineData("double")]
    [InlineData("float")]
    [InlineData("string")]
    public async Task Login_SisuIdShapes_ReturnEsSuperAdminTrue_AndKeepExistingFields(string kind)
    {
        object sisuId = kind switch
        {
            "decimal" => (decimal)TestJwt.SuperAdminSisuId,
            "decimal-scaled" => 303.00m,
            "long" => TestJwt.SuperAdminSisuId,
            "int" => (int)TestJwt.SuperAdminSisuId,
            "short" => (short)TestJwt.SuperAdminSisuId,
            "ushort" => (ushort)TestJwt.SuperAdminSisuId,
            "uint" => (uint)TestJwt.SuperAdminSisuId,
            "ulong" => (ulong)TestJwt.SuperAdminSisuId,
            "double" => (double)TestJwt.SuperAdminSisuId,
            "float" => (float)TestJwt.SuperAdminSisuId,
            _ => TestJwt.SuperAdminSisuId.ToString()
        };
        var superAdmin = new RecordingSuperAdminRepository(id => id == TestJwt.SuperAdminSisuId);

        var (response, logs) = await PostLoginAsync(new FixedLoginRepository(sisuId, includeSisuId: true), superAdmin);
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
        Assert.Equal(["status", "message", "usuario", "auth_token", "sistema"], json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(["SISU_NOMBRE", "SISU_CORREO", "SISU_ID", "esSoporte", "esSuperAdmin"],
            json.GetProperty("usuario").EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal([TestJwt.SuperAdminSisuId], superAdmin.Calls.ToArray());
        Assert.Empty(LoginWarnings(logs));
    }

    // Unknown, fractional, non-positive or out-of-range SISU_ID shapes never throw (no
    // OverflowException): no lookup and a warning. T4 (doble-factor): the second-factor proof cannot be bound
    // to an unreadable SISU_ID, so the login is refused with 401 instead of succeeding with esSuperAdmin = false.
    [Theory]
    [InlineData("double-fraction")]
    [InlineData("double-huge")]
    [InlineData("decimal-fraction")]
    [InlineData("ulong-max")]
    [InlineData("zero")]
    [InlineData("negative")]
    [InlineData("bool")]
    [InlineData("guid")]
    [InlineData("text")]
    public async Task Login_UnknownSisuIdShapes_ReturnEsSuperAdminFalse_WithoutLookup_AndLogWarning(string kind)
    {
        object sisuId = kind switch
        {
            "double-fraction" => 303.5d,
            "double-huge" => 1e30d,
            "decimal-fraction" => 303.25m,
            "ulong-max" => ulong.MaxValue,
            "zero" => 0L,
            "negative" => -303L,
            "bool" => true,
            "guid" => Guid.NewGuid(),
            _ => "trescientos"
        };
        var superAdmin = new RecordingSuperAdminRepository(_ => true);

        var (response, logs) = await PostLoginAsync(new FixedLoginRepository(sisuId, includeSisuId: true), superAdmin);
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("SEGUNDO_FACTOR_REQUERIDO", json.GetProperty("codigo").GetString());
        Assert.False(json.TryGetProperty("auth_token", out _));
        Assert.Empty(superAdmin.Calls);
        var warning = Assert.Single(LoginWarnings(logs));
        Assert.Contains(sisuId.GetType().Name, warning.Message);
        Assert.DoesNotContain(LoginCorreo, warning.Message);
    }

    // NaN cannot be serialized in the JSON response, so the controller is exercised directly. T4: refused (401).
    [Fact]
    public async Task Login_NaNSisuId_IsRefused_WithoutLookup_AndLogsWarning()
    {
        var superAdmin = new RecordingSuperAdminRepository(_ => true);
        var controller = BuildController(superAdmin, out var logger, out var comprobante, sisuId: double.NaN);

        var result = await controller.Login(new LoginRequest(LoginCorreo, "p", 1, comprobante), CancellationToken.None);

        var rechazo = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, rechazo.StatusCode);
        Assert.Empty(superAdmin.Calls);
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains(nameof(Double), warning.Message);
    }

    // T4 (doble-factor): without SISU_ID the second-factor proof cannot be bound to the user: refused, no lookup.
    [Fact]
    public async Task Login_WithoutSisuId_IsRefused_WithoutLookup()
    {
        var superAdmin = new RecordingSuperAdminRepository(_ => true);

        var (response, _) = await PostLoginAsync(new FixedLoginRepository(null, includeSisuId: false), superAdmin);
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("SEGUNDO_FACTOR_REQUERIDO", json.GetProperty("codigo").GetString());
        Assert.Empty(superAdmin.Calls);
    }

    // S5 / RF-F6-1: admin 101 holds menu 204 but is denied on every system; superadmin 303 is
    // allowed on every system. The guard depends on the flag repository only (never on menus).
    [Fact]
    public async Task Guard_FlagAloneDecides_OnAnySystem()
    {
        var guard = new SuperAdminAuthorization(new RecordingSuperAdminRepository(id => id == TestJwt.SuperAdminSisuId));
        (long SisuId, int IdSistema, bool Allowed)[] cases =
        [
            (TestJwt.AdminSisuId, 1, false),
            (TestJwt.AdminSisuId, 10, false),
            (TestJwt.SuperAdminSisuId, 1, true),
            (TestJwt.SuperAdminSisuId, 10, true),
            (TestJwt.NonAdminSisuId, 1, false)
        ];

        foreach (var (sisuId, idSistema, allowed) in cases)
        {
            var context = new DefaultHttpContext();
            context.Request.Headers["x-access-token"] = TestJwt.Build(sisuId, idSistema);

            var result = await guard.RequireSuperAdminAsync(context.Request, CancellationToken.None);

            if (allowed)
            {
                Assert.Null(result);
            }
            else
            {
                var forbidden = Assert.IsType<ObjectResult>(result);
                Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
                Assert.Equal(NotSuperAdminMessage, JsonSerializer.SerializeToElement(forbidden.Value).GetProperty("message").GetString());
            }
        }

        var dependencies = typeof(SuperAdminAuthorization).GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToArray();
        Assert.Equal([typeof(ISuperAdminRepository)], dependencies);
    }

    /// <summary>Builds an <see cref="OracleException"/> with the given ORA number (its constructors are not public).</summary>
    internal static OracleException MakeOra(int number)
    {
        var constructors = typeof(OracleException).GetConstructors(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
        foreach (var constructor in constructors.OrderBy(c => c.GetParameters().Length))
        {
            var parameters = constructor.GetParameters();
            if (parameters.Length == 5 && parameters[0].ParameterType == typeof(int) && parameters[4].ParameterType == typeof(int))
            {
                var args = new object?[parameters.Length];
                args[0] = number;
                for (var i = 1; i < 4; i++)
                {
                    args[i] = "ORA-" + number;
                }

                args[4] = 0;
                var ex = (OracleException)constructor.Invoke(args);
                if (ex.Number == number)
                {
                    return ex;
                }
            }
        }

        throw new InvalidOperationException("No usable OracleException constructor: " + string.Join(" | ",
            constructors.Select(c => string.Join(",", c.GetParameters().Select(p => p.ParameterType.Name)))));
    }

    private async Task<(HttpResponseMessage Response, CapturingLoggerProvider Logs)> PostLoginAsync(ILoginRepository login, ISuperAdminRepository superAdmin)
    {
        var logs = new CapturingLoggerProvider();
        var app = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ILoginRepository>();
                services.AddSingleton(login);
                services.RemoveAll<ISuperAdminRepository>();
                services.AddSingleton(superAdmin);
            });
        });
        var client = app.CreateClient();

        // T4: the user completed the second factor (proof of SISU_ID 303, the id every readable shape here means).
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            correo = LoginCorreo, pass = "p", idSistema = 1, segundoFactorToken = SegundoFactorPrueba.Comprobante(app.Services, TestJwt.SuperAdminSisuId)
        });
        return (response, logs);
    }

    private static IReadOnlyList<LogEntry> LoginWarnings(CapturingLoggerProvider logs)
        => logs.Entries.Where(entry => entry.Category == LoginCategory && entry.Level >= LogLevel.Warning).ToList();

    private static LoginController BuildController(ISuperAdminRepository superAdmin, out CapturingLogger<LoginController> logger,
        out string comprobante, object? sisuId = null)
    {
        logger = new CapturingLogger<LoginController>();
        // T4: second-factor attempts of this controller; the proof is for SISU_ID 303.
        var sesiones = new SegundoFactorSesiones(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build(), TimeProvider.System);
        comprobante = SegundoFactorPrueba.Comprobante(sesiones, TestJwt.SuperAdminSisuId);
        return new LoginController(
            new FixedLoginRepository(sisuId ?? TestJwt.SuperAdminSisuId, includeSisuId: true),
            new AuthContractMapper(),
            new ConfigurationBuilder().Build(),
            new SuperAdminAuthorization(superAdmin),
            new NoOpLogAccesoRegistrador(),
            logger,
            new SegundoFactorService(new SegundoFactorRepositorioMemoria(), new SegundoFactorCifrado(SegundoFactorTestHost.Clave), TimeProvider.System,
                Microsoft.Extensions.Options.Options.Create(new SegundoFactorOpciones())),
            sesiones,
            new Veolia.Api.Modules.Auth.Presencia.PresenciaUsuarios(TimeProvider.System))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    internal sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CategoryLogger(categoryName, Entries);

        public void Dispose()
        {
        }

        private sealed class CategoryLogger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => entries.Enqueue(new LogEntry(category, logLevel, formatter(state, exception), exception));
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue(new LogEntry(typeof(T).FullName!, logLevel, formatter(state, exception), exception));
    }

    private sealed class ThrowingFactory(Exception ex) : IOracleConnectionFactory
    {
        public ConcurrentQueue<ThrowingConnection> Connections { get; } = new();

        public IDbConnection CreateConnection()
        {
            var connection = new ThrowingConnection(ex);
            Connections.Enqueue(connection);
            return connection;
        }
    }

    private sealed class ThrowingConnection(Exception ex) : IDbConnection
    {
        public bool Disposed { get; private set; }

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public string ConnectionString { get; set; } = "";
        public int ConnectionTimeout => 0;
        public string Database => "";
        public ConnectionState State => ConnectionState.Closed;
        public IDbTransaction BeginTransaction() => throw ex;
        public IDbTransaction BeginTransaction(IsolationLevel il) => throw ex;
        public void ChangeDatabase(string databaseName) { }
        public void Close() { }
        public IDbCommand CreateCommand() => throw ex;
        public void Open() => throw ex;
        public void Dispose() => Disposed = true;
    }

    private sealed class FixedLoginRepository(object? sisuId, bool includeSisuId) : ILoginRepository
    {
        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            var usuario = new Dictionary<string, object?> { ["SISU_NOMBRE"] = "X", ["SISU_CORREO"] = correo };
            if (includeSisuId)
            {
                usuario["SISU_ID"] = sisuId;
            }

            return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.Success, "OK", usuario,
                new Dictionary<string, object> { ["SIST_ID"] = idSistema }, "h.p.s"));
        }

        public Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    private sealed class RecordingSuperAdminRepository(Func<long, bool> isSuperAdmin) : ISuperAdminRepository
    {
        public ConcurrentQueue<long> Calls { get; } = new();

        public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue(sisuId);
            return Task.FromResult(isSuperAdmin(sisuId));
        }

        public Task<bool> EsCuentaSuperAdminAsync(long sisuId, CancellationToken cancellationToken) => IsSuperAdminAsync(sisuId, cancellationToken);
    }

    // F4 access log writes are covered by LogAccesoContractTests; these tests only need a no-op writer.
    private sealed class NoOpLogAccesoRegistrador : Veolia.Api.Modules.Auth.LogAcceso.ILogAccesoRegistrador
    {
        public Task RegistrarAsync(Veolia.Api.Modules.Auth.LogAcceso.RegistroAcceso registro, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
