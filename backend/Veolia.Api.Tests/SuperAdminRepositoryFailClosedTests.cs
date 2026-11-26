using System.Collections.Concurrent;
using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Tests;

/// <summary>
/// F6 Perfil Superadmin (odd/tasks/seguridad.md T1, S1, S5) regression tests ported from the
/// independent verifier's probes:
/// - the flag lookup fails closed only on ORA-00904 (column script not applied yet); every other
///   Oracle or non-Oracle error propagates, so login fails instead of hiding a broken database;
/// - login adds usuario.esSuperAdmin for every SISU_ID shape Oracle/Dapper can return, and skips
///   the lookup when there is no SISU_ID;
/// - the guard decides on the flag alone, whatever system the caller is logged into.
/// </summary>
public sealed class SuperAdminRepositoryFailClosedTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const int InvalidIdentifier = 904;
    private const int TableOrViewDoesNotExist = 942;

    [Fact]
    public async Task IsSuperAdmin_Ora904MissingColumn_FailsClosed()
    {
        var repository = new SuperAdminRepository(new ThrowingFactory(MakeOra(InvalidIdentifier)));

        Assert.False(await repository.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
    }

    [Theory]
    [InlineData(942)]
    [InlineData(1017)]
    [InlineData(3135)]
    public async Task IsSuperAdmin_OtherOracleErrors_Propagate(int number)
    {
        var repository = new SuperAdminRepository(new ThrowingFactory(MakeOra(number)));

        var ex = await Assert.ThrowsAsync<OracleException>(() => repository.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
        Assert.Equal(number, ex.Number);
    }

    [Fact]
    public async Task IsSuperAdmin_NonOracleError_Propagates()
    {
        var repository = new SuperAdminRepository(new ThrowingFactory(new InvalidOperationException("boom")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
    }

    [Fact]
    public async Task Login_Ora904MissingColumn_SucceedsWithEsSuperAdminFalse()
    {
        var response = await PostLoginAsync(
            new FixedLoginRepository(TestJwt.SuperAdminSisuId, includeSisuId: true),
            new SuperAdminRepository(new ThrowingFactory(MakeOra(InvalidIdentifier))));
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
    }

    [Fact]
    public async Task Login_OtherOracleError_Returns500()
    {
        var response = await PostLoginAsync(
            new FixedLoginRepository(TestJwt.SuperAdminSisuId, includeSisuId: true),
            new SuperAdminRepository(new ThrowingFactory(MakeOra(TableOrViewDoesNotExist))));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("auth_token", await response.Content.ReadAsStringAsync());
    }

    // Oracle NUMBER reaches the controller as decimal via Dapper; the other shapes keep it robust.
    [Theory]
    [InlineData("decimal")]
    [InlineData("long")]
    [InlineData("int")]
    [InlineData("string")]
    public async Task Login_SisuIdShapes_ReturnEsSuperAdminTrue_AndKeepExistingFields(string kind)
    {
        object sisuId = kind switch
        {
            "decimal" => (decimal)TestJwt.SuperAdminSisuId,
            "long" => TestJwt.SuperAdminSisuId,
            "int" => (int)TestJwt.SuperAdminSisuId,
            _ => TestJwt.SuperAdminSisuId.ToString()
        };
        var superAdmin = new RecordingSuperAdminRepository(id => id == TestJwt.SuperAdminSisuId);

        var response = await PostLoginAsync(new FixedLoginRepository(sisuId, includeSisuId: true), superAdmin);
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
        Assert.Equal(["status", "message", "usuario", "auth_token", "sistema"], json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(["SISU_NOMBRE", "SISU_CORREO", "SISU_ID", "esSoporte", "esSuperAdmin"],
            json.GetProperty("usuario").EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal([TestJwt.SuperAdminSisuId], superAdmin.Calls.ToArray());
    }

    [Fact]
    public async Task Login_WithoutSisuId_ReturnsEsSuperAdminFalse_WithoutLookup()
    {
        var superAdmin = new RecordingSuperAdminRepository(_ => true);

        var response = await PostLoginAsync(new FixedLoginRepository(null, includeSisuId: false), superAdmin);
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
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

    private async Task<HttpResponseMessage> PostLoginAsync(ILoginRepository login, ISuperAdminRepository superAdmin)
    {
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ILoginRepository>();
            services.AddSingleton(login);
            services.RemoveAll<ISuperAdminRepository>();
            services.AddSingleton(superAdmin);
        })).CreateClient();

        return await client.PostAsJsonAsync("/api/v1/auth/login", new { correo = "probe@veolia.com", pass = "p", idSistema = 1 });
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private sealed class ThrowingFactory(Exception ex) : IOracleConnectionFactory
    {
        public IDbConnection CreateConnection() => new ThrowingConnection(ex);
    }

    private sealed class ThrowingConnection(Exception ex) : IDbConnection
    {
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
        public void Dispose() { }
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
    }
}
