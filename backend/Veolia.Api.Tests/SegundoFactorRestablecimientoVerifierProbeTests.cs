using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>odd/tasks/doble-factor.md T5 (S7) independent verifier probes: authorization edges, refusals write nothing.</summary>
public sealed class SegundoFactorRestablecimientoVerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string UrlUsuarios = "/api/v1/auth/restablecerSegundoFactor";
    private const string UrlEstados = "/api/v1/auth/getSegundoFactorUsuarios";
    private const string UrlSuperAdmin = "/api/v1/auth/superadmin/restablecerSegundoFactor";
    private const string UrlListaSuperAdmin = "/api/v1/auth/superadmin/usuarios";
    private const string ExclusivoMessage = "El perfil superadministrador solo puede acceder a la sección de superadministración.";
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string ProtegidoMessage = "Esta cuenta es de superadministrador: se gestiona desde Superadministradores, en el modo Superadministrador. Desde Usuarios solo se le pueden asignar sistemas, menús y roles.";
    private const string SinSegundoFactorMessage = "El usuario no tiene doble factor activo ni pendiente: no hay nada que restablecer.";
    private const long Normal = 4501;

    private SegundoFactorRepositorioMemoria Db => factory.SegundoFactorRepository;

    [Theory] // S7: no token never reaches the reset or the list
    [InlineData("GET", UrlEstados)]
    [InlineData("POST", UrlUsuarios)]
    [InlineData("POST", UrlSuperAdmin)]
    public async Task NoToken_Is403LegacyParity_AndNothingChanges(string method, string url)
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST") request.Content = JsonContent.Create(new { id = Normal, sisuId = TestJwt.AdminSuperAdminSisuId });

        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); // AuthJwtParityMiddleware: missing token = 403 (legacy parity)
        SinCambios(antesLog);
    }

    [Fact] // S7/T8b: a deactivated superadmin (live token) cannot use the superadmin reset
    public async Task InactiveSuperAdmin_SuperAdminRoute_Is403_AndNothingChanges()
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        var response = await Send(HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.AdminSuperAdminSisuId }, TestJwt.BuildModoSuperAdmin(TestJwt.InactiveSuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, await Message(response));
        Assert.True(Db.Filas.ContainsKey(TestJwt.AdminSuperAdminSisuId));
        SinCambios(antesLog);
    }

    [Theory] // superadmin-multisistema T2 (S4): the superadmin mode never reaches Usuarios, deactivated account with menu 204 included
    [InlineData("GET", UrlEstados)]
    [InlineData("POST", UrlUsuarios)]
    public async Task InactiveSuperAdmin_WithMenu204_UsuariosRoutes_Are403Exclusivo(string method, string url)
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        var response = await Send(new HttpMethod(method), url, method == "POST" ? new { id = Normal } : null, TestJwt.BuildModoSuperAdmin(TestJwt.InactiveSuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ExclusivoMessage, await Message(response));
        SinCambios(antesLog);
    }

    public static TheoryData<string> CuerposInvalidos => new() { "{\"id\":0}", "{\"id\":-5}", "{}", "{\"sisuId\":4501}", "{\"id\":null}" };

    [Theory] // boundary ids on the admin route: 400 and nothing written
    [MemberData(nameof(CuerposInvalidos))]
    public async Task Admin_InvalidId_Is400_AndNothingChanges(string json)
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        using var request = new HttpRequestMessage(HttpMethod.Post, UrlUsuarios) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Add("x-access-token", TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, Db.Transacciones);
        SinCambios(antesLog);
    }

    [Theory] // admins never reset a superadmin account, also one that holds menu 204, nor one without a row (no 409 leak)
    [InlineData(TestJwt.AdminSuperAdminSisuId, true)]
    [InlineData(TestJwt.SuperAdminSisuId, false)]
    public async Task Admin_SuperAdminTarget_Is403_EvenWithoutRow_AndWritesNothing(long objetivo, bool conFila)
    {
        Sembrar();
        if (!conFila) { Db.Filas.Remove(objetivo); Db.Codigos.Remove(objetivo); }
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await Send(HttpMethod.Post, UrlUsuarios, new { id = objetivo }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ProtegidoMessage, await Message(response));
        Assert.Equal(conFila, Db.Filas.ContainsKey(objetivo));
        SinCambios(antesLog);
    }

    [Fact] // nothing to reset on the superadmin route: 409, no audit, no access-log event
    public async Task SuperAdmin_NothingToReset_Is409_AndLogsNothing()
    {
        Sembrar();
        Db.Filas.Remove(TestJwt.AdminSuperAdminSisuId);
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await Send(HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.AdminSuperAdminSisuId }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(SinSegundoFactorMessage, await Message(response));
        SinCambios(antesLog);
    }

    [Fact] // the T8b rule covers deactivated superadmin accounts too (same as password reset)
    public async Task SuperAdmin_DeactivatedSuperAdminTarget_IsReset()
    {
        Sembrar();
        Db.Filas[TestJwt.InactiveSuperAdminSisuId] = new SegundoFactorFila(TestJwt.InactiveSuperAdminSisuId, "v1:x", 1, null, 0, null, null);

        var response = await Send(HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.InactiveSuperAdminSisuId }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(Db.Filas.ContainsKey(TestJwt.InactiveSuperAdminSisuId));
    }

    [Fact] // lists never carry the secret; the Usuarios rows have exactly sisuId, estado, activoDesde
    public async Task Lists_NeverCarryTheSecret()
    {
        Sembrar();
        var estados = await (await Send(HttpMethod.Get, UrlEstados, null, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1))).Content.ReadAsStringAsync();
        var lista = await (await Send(HttpMethod.Get, UrlListaSuperAdmin, null, TestJwt.BuildModoSuperAdmin())).Content.ReadAsStringAsync();

        Assert.DoesNotContain("v1:", estados, StringComparison.Ordinal);
        Assert.DoesNotContain("v1:", lista, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", estados + lista, StringComparison.OrdinalIgnoreCase);
        Assert.All(JsonDocument.Parse(estados).RootElement.EnumerateArray(),
            e => Assert.Equal(["activoDesde", "estado", "sisuId"], e.EnumerateObject().Select(p => p.Name).Order()));
        Assert.DoesNotContain("SEFA_SECRETO", SegundoFactorRepository.EstadosSql, StringComparison.Ordinal);
    }

    [Fact] // real repository: a failing audit insert rolls the delete back and writes no access-log event
    public async Task RealRepo_AuditFailure_RollsBack_AndNoAccessLog()
    {
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SEGUNDOFACTOR", FilaSefa(Normal, 1m))
            .Responder("SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO", Tabla(["SISU_SUPERADMIN"], [0m]));
        db.FailWith = sql => sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal) ? new InvalidOperationException("audit down") : null;

        var response = await Send(Real(db), HttpMethod.Post, UrlUsuarios, new { id = Normal }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
    }

    [Fact] // real repository: admin on a superadmin target without enrolment row is still 403 (protection before 409), rolled back
    public async Task RealRepo_Admin_SuperAdminTargetWithoutRow_Is403()
    {
        var db = new AudRecConnection()
            .Responder("SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO", Tabla(["SISU_SUPERADMIN"], [1m]));

        var response = await Send(Real(db), HttpMethod.Post, UrlUsuarios, new { id = TestJwt.SuperAdminSisuId }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ProtegidoMessage, await Message(response));
        Assert.DoesNotContain(db.Sqls, s => !s.StartsWith("SELECT", StringComparison.Ordinal));
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact] // real repository: actor no longer in the locked active superadmin set → 403, target never locked, nothing written
    public async Task RealRepo_SuperAdmin_ActorDroppedFromLockedSet_Is403_TargetNotLocked()
    {
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SEGUNDOFACTOR", FilaSefa(TestJwt.AdminSuperAdminSisuId, 1m))
            .Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", TestJwt.AdminSuperAdminSisuId));

        var response = await Send(Real(db), HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.AdminSuperAdminSisuId }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, await Message(response));
        Assert.Equal(2, db.Sqls.Count());
        Assert.Empty(db.Auditorias);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
    }

    private void Sembrar()
    {
        Db.Reiniciar();
        foreach (var id in new[] { TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId, Normal })
        {
            Db.Filas[id] = new SegundoFactorFila(id, "v1:secreto-cifrado", 1, 37037037, 0, null, null);
            Db.Codigos[id] = [new CodigoRecuperacionFila(id * 10, "$2a$10$hash", false)];
        }
    }

    private void SinCambios(int antesLog)
    {
        Assert.Empty(Db.Auditorias);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
        Assert.True(Db.Filas.ContainsKey(Normal));
        Assert.True(Db.Codigos.ContainsKey(Normal));
    }

    private HttpClient Real(AudRecConnection db)
        => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISegundoFactorRepository>();
            services.AddSingleton<ISegundoFactorRepository>(new SegundoFactorRepository(new AudRecFactory(db), NullLogger<SegundoFactorRepository>.Instance));
        })).CreateClient();

    private static System.Data.DataTable FilaSefa(long sisuId, decimal estado)
        => Tabla(["SISU_ID", "SEFA_SECRETO", "SEFA_ESTADO", "SEFA_ULTIMO_PASO", "SEFA_INTENTOS_FALLIDOS", "SEFA_FECHA_ULTIMO_FALLO", "SEFA_BLOQUEADO_HASTA"],
            [(decimal)sisuId, "v1:c2VjcmV0bw==", estado, null, 0m, null, null]);

    private Task<HttpResponseMessage> Send(HttpMethod method, string url, object? body, string token) => Send(factory.CreateClient(), method, url, body, token);

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, object? body, string token)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }

    private static async Task<string?> Message(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement.GetProperty("message").GetString();
    }
}
