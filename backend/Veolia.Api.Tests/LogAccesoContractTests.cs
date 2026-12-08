using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Tests;

/// <summary>
/// F4 Logs de acceso (docs/requerimientos-seguridad-accesos.md §6, odd/tasks/seguridad.md S3) and
/// F6 RF-F6-7/RF-F6-8 (S1): login ok/fail and logout write an access event with date, user or typed
/// e-mail, result, reason, IP and user agent, never a password; a failed write never changes the
/// login/logout response (RF-F4-10); only superadmins query and export (RF-F4-9) and there is no
/// update or delete route (insert-only).
/// </summary>
public sealed class LogAccesoContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string InvalidCredentialsMessage = "Correo o contraseña inválida";
    private const string ClientIp = "10.1.2.3";
    private const string UserAgent = "VeoliaTest/1.0 (contract)";
    private static readonly string Pass = TestPasswords.Compliant();

    // T4 (doble-factor): host of each client built here, to give its login a second-factor proof.
    private readonly ConcurrentDictionary<HttpClient, IServiceProvider> hosts = new();

    // ---------- Writes (RF-F4-1, -2, -3, -5, -6, RF-F6-7) ----------

    // Criterio: login correcto -> registro "exitoso" con fecha-hora, usuario, IP y user-agent.
    [Fact]
    public async Task Login_Success_WritesExitoso_WithUserIpAndUserAgent()
    {
        var (client, log, _) = Build();

        var response = await PostAsync(client, "/api/v1/auth/login", Login(client, "ok@veolia.com", TestJwt.AdminSisuId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var registro = Assert.Single(log.Registros);
        Assert.Equal(new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Exitoso, null, TestJwt.AdminSisuId,
            "ok@veolia.com", false, 1, ClientIp, UserAgent), registro);
    }

    // RF-F6-7: a superadmin login is in the access log, flagged.
    [Fact]
    public async Task Login_SuperAdmin_WritesExitosoFlaggedSuperAdmin()
    {
        var (client, log, _) = Build();

        var response = await PostAsync(client, "/api/v1/auth/login", Login(client, AuthApiSmokeFactory.SuperAdminCorreo, TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var registro = Assert.Single(log.Registros);
        Assert.Equal((LogAccesoResultados.Exitoso, TestJwt.SuperAdminSisuId, true), (registro.Resultado, registro.SisuId, registro.SuperAdmin));
    }

    // RF-F4-2 + criterios: each failure reason is logged; the response never reveals which one.
    [Theory]
    [InlineData("/api/v1/auth/login", "noexiste@veolia.com", LogAccesoMotivos.UsuarioInexistente, null)]
    [InlineData("/api/v1/auth/login", "clave@veolia.com", LogAccesoMotivos.ClaveIncorrecta, 202L)]
    [InlineData("/api/v1/auth/login", "inactivo@veolia.com", LogAccesoMotivos.UsuarioInactivo, 202L)]
    [InlineData("/api/v1/auth/validate-credentials", "noexiste@veolia.com", LogAccesoMotivos.UsuarioInexistente, null)]
    [InlineData("/api/v1/auth/validate-credentials", "clave@veolia.com", LogAccesoMotivos.ClaveIncorrecta, 202L)]
    [InlineData("/api/v1/auth/validate-credentials", "inactivo@veolia.com", LogAccesoMotivos.UsuarioInactivo, 202L)]
    public async Task FailedCredentials_WriteFallidoWithReason_AndSame401Response(string url, string correo, string motivo, long? sisuId)
    {
        var (client, log, _) = Build();

        var response = await PostAsync(client, url, new { correo, pass = Pass, idSistema = 1 });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(InvalidCredentialsMessage, body.GetProperty("message").GetString());
        var registro = Assert.Single(log.Registros);
        Assert.Equal(new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, motivo, sisuId, correo, false,
            url.EndsWith("/login", StringComparison.Ordinal) ? 1 : null, ClientIp, UserAgent), registro);
    }

    // The three credential failures answer byte-for-byte the same body (no user enumeration).
    [Fact]
    public async Task FailedCredentials_ResponsesAreIdenticalAcrossReasons()
    {
        var (client, _, _) = Build();
        var bodies = new List<string>();
        foreach (var correo in new[] { "noexiste@veolia.com", "clave@veolia.com", "inactivo@veolia.com" })
        {
            var response = await PostAsync(client, "/api/v1/auth/login", new { correo, pass = Pass, idSistema = 1 });
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.Single(bodies.Distinct());
    }

    [Fact]
    public async Task Login_SystemNotAssigned_WritesFallidoSistemaNoAsignado_Keeps404()
    {
        var (client, log, _) = Build();

        var response = await PostAsync(client, "/api/v1/auth/login", Login(client, "sinsistema@veolia.com", 202, idSistema: 9));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var registro = Assert.Single(log.Registros);
        Assert.Equal((LogAccesoResultados.Fallido, LogAccesoMotivos.SistemaNoAsignado, 202L, 9),
            (registro.Resultado, registro.Motivo, registro.SisuId, registro.IdSistema));
    }

    // A login repository that cannot tell the reason (no ILoginMotivoRepository) still gets the failure logged, without reason.
    [Fact]
    public async Task ValidateCredentials_RepositoryWithoutReasons_WritesFallidoWithoutReason()
    {
        var (client, log, _) = Build(loginRepository: new RejectingLoginRepository());

        var response = await PostAsync(client, "/api/v1/auth/validate-credentials", new { correo = "x@veolia.com", pass = Pass });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(InvalidCredentialsMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, null, null, "x@veolia.com", false, null, ClientIp, UserAgent),
            Assert.Single(log.Registros));
    }

    // validate-credentials is only the first step: a success there is not a login and writes nothing.
    [Fact]
    public async Task ValidateCredentials_Success_WritesNothing()
    {
        var (client, log, _) = Build();

        var response = await PostAsync(client, "/api/v1/auth/validate-credentials", new { correo = "ok@veolia.com", pass = Pass });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(log.Registros);
    }

    // Criterio: cierre de sesión queda registrado (user from the token; e-mail filled by the insert).
    [Fact]
    public async Task Logout_WritesLogoutExitoso_AndKeepsResponse()
    {
        var (client, log, _) = Build();

        var response = await PostAsync(client, "/api/v1/auth/logout", new { }, TestJwt.Build(777, idSistema: 3));
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, body.GetProperty("rowsAffected").GetInt32());
        Assert.Equal(new RegistroAcceso(LogAccesoEventos.Logout, LogAccesoResultados.Exitoso, null, 777, null, false, 3, ClientIp, UserAgent),
            Assert.Single(log.Registros));
    }

    // RF-F4-6 / criterio: no event ever contains the password.
    [Fact]
    public async Task Events_NeverContainThePassword()
    {
        var (client, log, _) = Build();

        foreach (var correo in new[] { "ok@veolia.com", "noexiste@veolia.com", "clave@veolia.com", "inactivo@veolia.com" })
        {
            await PostAsync(client, "/api/v1/auth/login", new { correo, pass = Pass, idSistema = 1 });
            await PostAsync(client, "/api/v1/auth/validate-credentials", new { correo, pass = Pass });
        }

        Assert.Equal(7, log.Registros.Count);
        Assert.DoesNotContain(Pass, JsonSerializer.Serialize(log.Registros));
        Assert.DoesNotContain(typeof(RegistroAcceso).GetProperties(), p => p.Name.Contains("pass", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("clave", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("codigo", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Events_TruncateUserAgentToColumnSize_AndMapIpv4MappedAddress()
    {
        var (client, log, _) = Build(ip: "::ffff:10.9.8.7");
        var userAgent = new string('u', 600);

        await PostAsync(client, "/api/v1/auth/login", new { correo = "  ok@veolia.com  ", pass = Pass, idSistema = 1 }, userAgent: userAgent);

        var registro = Assert.Single(log.Registros);
        Assert.Equal(512, registro.UserAgent!.Length);
        Assert.Equal("10.9.8.7", registro.Ip);
        Assert.Equal("ok@veolia.com", registro.Correo);
    }

    // ---------- Client IP behind a reverse proxy (IIS ARR / nginx add X-Forwarded-For) ----------

    // A trusted local proxy (default: loopback only) forwards the client IP: the event records it, not the
    // proxy. ARR appends the client it saw (with port) to whatever the client sent, so only the last entry
    // counts (ForwardLimit 1): a client-sent value in front of it is ignored.
    [Theory]
    [InlineData("127.0.0.1", "203.0.113.7", "203.0.113.7")]
    [InlineData("::1", "203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:127.0.0.1", "203.0.113.7", "203.0.113.7")]
    [InlineData("::1", "1.2.3.4, 203.0.113.7:51234", "203.0.113.7")]
    [InlineData("127.0.0.1", "::ffff:203.0.113.8", "203.0.113.8")]
    public async Task Events_FromTrustedLoopbackProxy_RecordForwardedClientIp(string proxyIp, string forwardedFor, string expectedIp)
    {
        var (client, log, _) = Build(ip: proxyIp);

        await PostAsync(client, "/api/v1/auth/login", new { correo = "clave@veolia.com", pass = Pass, idSistema = 1 }, forwardedFor: forwardedFor);

        Assert.Equal(expectedIp, Assert.Single(log.Registros).Ip);
    }

    // Anyone else can write X-Forwarded-For: from a non-trusted address it is ignored (no spoofing).
    [Fact]
    public async Task Events_FromUntrustedAddress_IgnoreForwardedFor()
    {
        var (client, log, _) = Build();

        await PostAsync(client, "/api/v1/auth/login", new { correo = "clave@veolia.com", pass = Pass, idSistema = 1 }, forwardedFor: "203.0.113.7");

        Assert.Equal(ClientIp, Assert.Single(log.Registros).Ip);
    }

    // A load balancer or the docker network is added through ForwardedHeaders:KnownProxies / KnownNetworks.
    [Theory]
    [InlineData("ForwardedHeaders:KnownProxies:0", "10.1.2.3", "10.1.2.3")]
    [InlineData("ForwardedHeaders:KnownNetworks:0", "172.16.0.0/12", "172.18.0.5")]
    public async Task Events_FromConfiguredProxy_RecordForwardedClientIp(string key, string value, string proxyIp)
    {
        var (client, log, _) = Build(ip: proxyIp, settings: new() { [key] = value });

        await PostAsync(client, "/api/v1/auth/login", new { correo = "clave@veolia.com", pass = Pass, idSistema = 1 }, forwardedFor: "203.0.113.7");

        Assert.Equal("203.0.113.7", Assert.Single(log.Registros).Ip);
    }

    // Configuring a proxy keeps the loopback default and still ignores everyone else.
    [Fact]
    public async Task Events_ConfiguredProxy_KeepsLoopback_AndIgnoresOthers()
    {
        var settings = new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies:0"] = "10.9.9.9" };
        var (loopback, loopbackLog, _) = Build(ip: "127.0.0.1", settings: settings);
        var (other, otherLog, _) = Build(settings: settings);

        await PostAsync(loopback, "/api/v1/auth/login", new { correo = "clave@veolia.com", pass = Pass, idSistema = 1 }, forwardedFor: "203.0.113.7");
        await PostAsync(other, "/api/v1/auth/login", new { correo = "clave@veolia.com", pass = Pass, idSistema = 1 }, forwardedFor: "203.0.113.7");

        Assert.Equal("203.0.113.7", Assert.Single(loopbackLog.Registros).Ip);
        Assert.Equal(ClientIp, Assert.Single(otherLog.Registros).Ip);
    }

    // Two hops (load balancer -> ARR on the same server -> API): X-Forwarded-For is walked from the right
    // through every trusted proxy and stops at the first untrusted address. Without the balancer configured
    // its address is the client; client-sent entries to the left of the first untrusted one never win.
    [Theory]
    [InlineData("10.0.0.5", "1.2.3.4, 203.0.113.7, 10.0.0.5", "203.0.113.7")]
    [InlineData(null, "1.2.3.4, 203.0.113.7, 10.0.0.5", "10.0.0.5")]
    [InlineData("10.0.0.5", "10.0.0.5, 203.0.113.7, 10.0.0.5", "203.0.113.7")]
    [InlineData(null, "10.0.0.5, 127.0.0.1, 203.0.113.7", "203.0.113.7")]
    public async Task Events_ThroughBalancerAndLoopbackProxy_RecordFirstUntrustedAddress(string? balancer, string forwardedFor, string expectedIp)
    {
        var settings = balancer is null ? null : new Dictionary<string, string?> { ["ForwardedHeaders:KnownProxies:0"] = balancer };
        var (client, log, _) = Build(ip: "::1", settings: settings);

        await PostAsync(client, "/api/v1/auth/login", new { correo = "clave@veolia.com", pass = Pass, idSistema = 1 }, forwardedFor: forwardedFor);

        Assert.Equal(expectedIp, Assert.Single(log.Registros).Ip);
    }

    // A misspelt proxy would silently log the proxy address again: the API refuses to start instead.
    // A single value without __0 (env var ForwardedHeaders__KnownProxies) is not a list and would be ignored.
    [Theory]
    [InlineData("ForwardedHeaders:KnownProxies:0", "10.1.2", "ForwardedHeaders:KnownProxies contains an invalid IP address: '10.1.2'.")]
    [InlineData("ForwardedHeaders:KnownNetworks:0", "172.16.0.0", "ForwardedHeaders:KnownNetworks contains an invalid network (expected CIDR such as 10.0.0.0/8): '172.16.0.0'.")]
    [InlineData("ForwardedHeaders:KnownProxies", "10.0.0.5", "ForwardedHeaders:KnownProxies must be a list: set ForwardedHeaders__KnownProxies__0, __1, ... (one value each), not ForwardedHeaders__KnownProxies.")]
    [InlineData("ForwardedHeaders:KnownNetworks", "10.0.0.0/8", "ForwardedHeaders:KnownNetworks must be a list: set ForwardedHeaders__KnownNetworks__0, __1, ... (one value each), not ForwardedHeaders__KnownNetworks.")]
    public void Startup_InvalidTrustedProxySetting_Fails(string key, string value, string message)
    {
        var error = Assert.ThrowsAny<Exception>(() => Build(settings: new() { [key] = value }));
        var mensajes = new List<string>();
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            mensajes.Add(e.Message);
        }

        Assert.Contains(message, mensajes);
    }

    // ---------- RF-F4-10: a failed write never blocks or changes login/logout ----------

    [Fact]
    public async Task Login_LogWriteFails_ResponseUnchanged_AndWarningLogged()
    {
        var (normal, _, _) = Build();
        var (failing, _, logs) = Build(new ThrowingLogAccesoRepository());

        var expected = await PostAsync(normal, "/api/v1/auth/login", Login(normal, "ok@veolia.com", TestJwt.AdminSisuId));
        var actual = await PostAsync(failing, "/api/v1/auth/login", Login(failing, "ok@veolia.com", TestJwt.AdminSisuId));

        Assert.Equal(HttpStatusCode.OK, actual.StatusCode);
        Assert.Equal(await expected.Content.ReadAsStringAsync(), await actual.Content.ReadAsStringAsync());
        var warning = Assert.Single(RegistradorWarnings(logs));
        Assert.IsType<InvalidOperationException>(warning.Exception);
        Assert.DoesNotContain("ok@veolia.com", warning.Message);
    }

    [Theory]
    [InlineData("/api/v1/auth/login", HttpStatusCode.Unauthorized)]
    [InlineData("/api/v1/auth/validate-credentials", HttpStatusCode.Unauthorized)]
    public async Task FailedLogin_LogWriteFails_ResponseUnchanged(string url, HttpStatusCode status)
    {
        var (normal, _, _) = Build();
        var (failing, _, logs) = Build(new ThrowingLogAccesoRepository());

        var expected = await PostAsync(normal, url, new { correo = "clave@veolia.com", pass = Pass, idSistema = 1 });
        var actual = await PostAsync(failing, url, new { correo = "clave@veolia.com", pass = Pass, idSistema = 1 });

        Assert.Equal(status, actual.StatusCode);
        Assert.Equal(await expected.Content.ReadAsStringAsync(), await actual.Content.ReadAsStringAsync());
        Assert.Single(RegistradorWarnings(logs));
    }

    [Fact]
    public async Task Logout_LogWriteFails_ResponseUnchanged()
    {
        var (failing, _, logs) = Build(new ThrowingLogAccesoRepository());

        var response = await PostAsync(failing, "/api/v1/auth/logout", new { }, TestJwt.Build(778));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await ReadJsonAsync(response)).GetProperty("rowsAffected").GetInt32());
        Assert.Single(RegistradorWarnings(logs));
    }

    // ---------- Query (RF-F4-7, RF-F4-9, RF-F6-8) ----------

    [Fact]
    public async Task Query_SuperAdmin_Returns200WithPage()
    {
        var client = factory.CreateClient();

        var response = await GetAsync(client, "/api/v1/auth/logsAcceso", TestJwt.BuildModoSuperAdmin());
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(42, body.GetProperty("total").GetInt64());
        Assert.Equal(1, body.GetProperty("pagina").GetInt32());
        Assert.Equal(10, body.GetProperty("tamanoPagina").GetInt32());
        var fila = body.GetProperty("filas")[0];
        Assert.Equal(2, fila.GetProperty("id").GetInt64());
        Assert.Equal("2026-11-20T09:30:05", fila.GetProperty("fecha").GetString());
        Assert.Equal("LOGIN", fila.GetProperty("evento").GetString());
        Assert.Equal("FALLIDO", fila.GetProperty("resultado").GetString());
        Assert.Equal("CLAVE_INCORRECTA", fila.GetProperty("motivo").GetString());
        Assert.Equal("Contraseña incorrecta", fila.GetProperty("motivoEtiqueta").GetString());
        Assert.Equal(202, fila.GetProperty("sisuId").GetInt64());
        Assert.False(fila.GetProperty("superAdmin").GetBoolean());
        Assert.Equal("10.0.0.7", fila.GetProperty("ip").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("filas")[1].GetProperty("motivoEtiqueta").ValueKind);
    }

    // RF-F4-9 / RF-F6-8 / criterio: an admin (menu 204) or a plain user gets access denied; nothing is read.
    [Theory]
    [InlineData("/api/v1/auth/logsAcceso", TestJwt.AdminSisuId)]
    [InlineData("/api/v1/auth/logsAcceso", TestJwt.NonAdminSisuId)]
    [InlineData("/api/v1/auth/logsAcceso/exportar", TestJwt.AdminSisuId)]
    [InlineData("/api/v1/auth/logsAcceso/exportar", TestJwt.NonAdminSisuId)]
    [InlineData("/api/v1/auth/logsAcceso/resumen", TestJwt.AdminSisuId)]
    [InlineData("/api/v1/auth/logsAcceso/resumen", TestJwt.NonAdminSisuId)]
    public async Task QueryAndExport_NonSuperAdmin_Returns403_AndNeverReadsTheLog(string url, long sisuId)
    {
        var client = factory.CreateClient();
        var before = factory.LogAccesoRepository.Calls.Count;

        var response = await GetAsync(client, url + "?resultado=NADA&pagina=abc", TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(before, factory.LogAccesoRepository.Calls.Count);
    }

    // Without a token the existing token middleware answers first (403 "No existe token de verificacion");
    // an invalid or expired token is 401. Neither reaches the log.
    [Theory]
    [InlineData("/api/v1/auth/logsAcceso")]
    [InlineData("/api/v1/auth/logsAcceso/exportar")]
    [InlineData("/api/v1/auth/logsAcceso/resumen")]
    public async Task QueryAndExport_WithoutOrWithBadToken_AreRejected(string url)
    {
        var client = factory.CreateClient();
        var before = factory.LogAccesoRepository.Calls.Count;

        var sinToken = await GetAsync(client, url, token: null);
        var expirado = await GetAsync(client, url, TestJwt.BuildExpired(TestJwt.SuperAdminSisuId));
        var sinFirma = await GetAsync(client, url, TestJwt.BuildUnsigned(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, sinToken.StatusCode);
        Assert.Equal("No existe token de verificacion", (await ReadJsonAsync(sinToken)).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, expirado.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, sinFirma.StatusCode);
        Assert.Equal(before, factory.LogAccesoRepository.Calls.Count);
    }

    [Fact]
    public async Task Query_PassesFiltersAndPagination()
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        var response = await GetAsync(client,
            "/api/v1/auth/logsAcceso?desde=2026-11-01&hasta=2026-11-20&usuario=%20Ana@Veolia.com%20&resultado=fallido&pagina=3&tamanoPagina=20",
            TestJwt.BuildModoSuperAdmin());
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var (filtro, pagina, tamano) = Assert.Single(log.Consultas);
        Assert.Equal(new LogAccesoFiltro(new DateTime(2026, 11, 1), new DateTime(2026, 11, 21), "Ana@Veolia.com", "FALLIDO"), filtro);
        Assert.Equal((3, 20), (pagina, tamano));
        Assert.Equal((3, 20), (body.GetProperty("pagina").GetInt32(), body.GetProperty("tamanoPagina").GetInt32()));
    }

    [Fact]
    public async Task Query_WithoutFilters_UsesFirstPageOf10()
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        await GetAsync(client, "/api/v1/auth/logsAcceso?usuario=%20%20", TestJwt.BuildModoSuperAdmin());

        Assert.Equal((new LogAccesoFiltro(null, null, null, null), 1, 10), Assert.Single(log.Consultas));
    }

    [Theory]
    [InlineData("desde=2026-13-01", "Las fechas deben tener el formato AAAA-MM-DD")]
    [InlineData("hasta=20-11-2026", "Las fechas deben tener el formato AAAA-MM-DD")]
    [InlineData("desde=2026-11-21&hasta=2026-11-20", "La fecha desde no puede ser posterior a la fecha hasta")]
    [InlineData("hasta=9999-12-31", "La fecha hasta está fuera del rango permitido")]
    [InlineData("desde=2026-01-01&hasta=9999-12-31", "La fecha hasta está fuera del rango permitido")]
    [InlineData("resultado=OTRO", "El resultado debe ser EXITOSO o FALLIDO")]
    [InlineData("pagina=0", "La página debe ser un número mayor o igual a 1")]
    [InlineData("pagina=abc", "La página debe ser un número mayor o igual a 1")]
    [InlineData("tamanoPagina=0", "El tamaño de página debe estar entre 1 y 100")]
    [InlineData("tamanoPagina=101", "El tamaño de página debe estar entre 1 y 100")]
    public async Task Query_InvalidFilters_Return400_AndNeverReadTheLog(string query, string message)
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        var response = await GetAsync(client, "/api/v1/auth/logsAcceso?" + query, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(log.Calls);
    }

    // superadmin-panel T2 (S5 "Lista de accesos"): the panel's filters reach the repository; omitted ones keep
    // the previous behaviour (see Query_WithoutFilters_UsesFirstPageOf10).
    [Fact]
    public async Task Query_PanelFilters_ArePassedToTheRepository()
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        var response = await GetAsync(client,
            "/api/v1/auth/logsAcceso?desde=2026-11-20&hasta=2026-11-26&horaDesde=8&horaHasta=17&sistema=2&tipoUsuario=SUPERADMIN&evento=logout&ip=%2010.0%20&sisuId=202&orden=usuario",
            TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var (filtro, pagina, tamano) = Assert.Single(log.Consultas);
        Assert.Equal(new LogAccesoFiltro(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27), null, null,
            HoraDesde: 8, HoraHasta: 17, Sistema: 2, TipoUsuario: TiposUsuario.SuperAdmin, Evento: LogAccesoEventos.Logout, Ip: "10.0",
            SisuId: 202, Orden: LogAccesoOrden.Usuario, Ascendente: true), filtro);
        Assert.Equal((1, 10), (pagina, tamano));
    }

    [Theory]
    [InlineData("orden=fecha", "fecha", false)]
    [InlineData("orden=fecha&direccion=ASC", "fecha", true)]
    [InlineData("orden=sistema", "sistema", true)]
    [InlineData("orden=resultado&direccion=desc", "resultado", false)]
    [InlineData("horaDesde=0&horaHasta=23&tipoUsuario=todos", null, false)]
    public async Task Query_SortAndWholeDay_AreNormalized(string query, string? orden, bool ascendente)
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        await GetAsync(client, "/api/v1/auth/logsAcceso?" + query, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(new LogAccesoFiltro(null, null, null, null, Orden: orden, Ascendente: ascendente), Assert.Single(log.Consultas).Filtro);
    }

    [Theory]
    [InlineData("horaDesde=24", "Las horas deben ser números entre 0 y 23")]
    [InlineData("horaDesde=9&horaHasta=8", "La hora inicial debe ser anterior o igual a la hora final")]
    [InlineData("sistema=0", "El sistema debe ser un número entero positivo")]
    [InlineData("tipoUsuario=admin", "El tipo de usuario debe ser todos, superadmin o normal")]
    [InlineData("evento=BORRADO", "El evento debe ser LOGIN, LOGOUT, SEGUNDO_FACTOR, SEGUNDO_FACTOR_ACTIVADO, SEGUNDO_FACTOR_DESACTIVADO, SEGUNDO_FACTOR_RESTABLECIDO, CODIGOS_REGENERADOS, CODIGO_RECUPERACION, BLOQUEO_SEGUNDO_FACTOR, BLOQUEO_CUENTA o CAMBIO_CLAVE_OBLIGATORIO")]
    [InlineData("sisuId=abc", "El usuario debe ser un número entero positivo")]
    [InlineData("sisuId=0", "El usuario debe ser un número entero positivo")]
    [InlineData("orden=ip", "El orden debe ser fecha, sistema, usuario o resultado")]
    [InlineData("orden=fecha&direccion=arriba", "La dirección debe ser asc o desc")]
    public async Task QueryAndExport_InvalidPanelFilters_Return400_AndNeverReadTheLog(string query, string message)
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        foreach (var url in new[] { "/api/v1/auth/logsAcceso?", "/api/v1/auth/logsAcceso/exportar?", "/api/v1/auth/logsAcceso/resumen?" })
        {
            var response = await GetAsync(client, url + query, TestJwt.BuildModoSuperAdmin());

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        }

        Assert.Empty(log.Calls);
    }

    [Fact]
    public async Task Export_PassesThePanelFiltersToo()
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        await GetAsync(client, "/api/v1/auth/logsAcceso/exportar?sistema=3&tipoUsuario=normal&horaDesde=7", TestJwt.BuildModoSuperAdmin());

        Assert.Equal(new LogAccesoFiltro(null, null, null, null, HoraDesde: 7, HoraHasta: 23, Sistema: 3, TipoUsuario: TiposUsuario.Normal),
            Assert.Single(log.Exportaciones).Filtro);
    }

    // ---------- KPI cards (GET logsAcceso/resumen) ----------

    // The cards summarize exactly what the list shows: the same query string gives the repository the same filter.
    [Fact]
    public async Task Resumen_SuperAdmin_ReturnsTheKpis_OfTheListFilter()
    {
        var log = new StubLogAccesoRepository { Resumen = new LogAccesoResumen(120, 80, 25, 2, 31, 17) };
        var (client, _, _) = Build(log);
        const string query = "?desde=2026-11-20&hasta=2026-11-26&usuario=%20Ana%20&resultado=fallido&horaDesde=8&horaHasta=17&sistema=2"
            + "&tipoUsuario=SUPERADMIN&evento=logout&ip=%2010.0%20&sisuId=202&orden=usuario";

        await GetAsync(client, "/api/v1/auth/logsAcceso" + query, TestJwt.BuildModoSuperAdmin());
        var response = await GetAsync(client, "/api/v1/auth/logsAcceso/resumen" + query, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"total\":120,\"ingresosExitosos\":80,\"fallidos\":25,\"bloqueos\":2,\"usuarios\":31,\"ips\":17}",
            await response.Content.ReadAsStringAsync());
        Assert.Equal(Assert.Single(log.Consultas).Filtro, Assert.Single(log.Resumenes));
        Assert.Equal(["Consultar", "Resumir"], log.Calls.ToArray());
    }

    [Fact]
    public async Task Resumen_WithoutFilters_SummarizesTheWholeLog()
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        var response = await GetAsync(client, "/api/v1/auth/logsAcceso/resumen", TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new LogAccesoFiltro(null, null, null, null), Assert.Single(log.Resumenes));
    }

    [Theory]
    [InlineData("desde=2026-13-01", "Las fechas deben tener el formato AAAA-MM-DD")]
    [InlineData("desde=2026-11-21&hasta=2026-11-20", "La fecha desde no puede ser posterior a la fecha hasta")]
    [InlineData("hasta=9999-12-31", "La fecha hasta está fuera del rango permitido")]
    [InlineData("resultado=OTRO", "El resultado debe ser EXITOSO o FALLIDO")]
    public async Task Resumen_InvalidFilters_Return400_AndNeverReadTheLog(string query, string message)
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        var response = await GetAsync(client, "/api/v1/auth/logsAcceso/resumen?" + query, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(log.Calls);
    }

    // ---------- Export (RF-F4-8) ----------

    [Fact]
    public async Task Export_SuperAdmin_ReturnsCsvOfFilteredRows_SafeForExcel()
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        var response = await GetAsync(client, "/api/v1/auth/logsAcceso/exportar?desde=2026-11-01&resultado=FALLIDO&usuario=ana",
            TestJwt.BuildModoSuperAdmin());
        var bytes = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("logs-acceso.csv", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.False(response.Headers.Contains("X-Logs-Truncado"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal([
            "\"Fecha-hora\";\"Evento\";\"Resultado\";\"Motivo\";\"Usuario / correo\";\"SISU_ID\";\"Superadministrador\";\"Sistema\";\"IP\"",
            "\"2026-11-20 09:30:05\";\"LOGIN\";\"FALLIDO\";\"Contraseña incorrecta\";\"'=HYPERLINK(\"\"x\"\")\";\"202\";\"No\";\"1\";\"10.0.0.7\"",
            "\"2026-11-20 09:00:00\";\"LOGIN\";\"EXITOSO\";\"\";\"superadmin@veolia.com\";\"303\";\"Sí\";\"1\";\"10.0.0.8\""
        ], lines);
        var (filtro, max) = Assert.Single(log.Exportaciones);
        Assert.Equal(new LogAccesoFiltro(new DateTime(2026, 11, 1), null, "ana", "FALLIDO"), filtro);
        Assert.Equal(10001, max);
    }

    [Fact]
    public async Task Export_MoreThanLimit_Returns10000RowsAndTruncationHeader()
    {
        var fila = new LogAccesoFila(1, new DateTime(2026, 1, 1), "LOGIN", "EXITOSO", null, 1, "a@b.c", false, 1, null, null);
        var log = new StubLogAccesoRepository { Filas = Enumerable.Repeat(fila, 10001).ToList() };
        var (client, _, _) = Build(log);

        var response = await GetAsync(client, "/api/v1/auth/logsAcceso/exportar", TestJwt.BuildModoSuperAdmin());
        var text = Encoding.UTF8.GetString((await response.Content.ReadAsByteArrayAsync())[3..]);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("true", response.Headers.GetValues("X-Logs-Truncado").Single());
        Assert.Equal(10001, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task Export_InvalidFilter_Returns400()
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        var response = await GetAsync(client, "/api/v1/auth/logsAcceso/exportar?resultado=X", TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(log.Calls);
    }

    [Fact]
    public async Task Export_HastaAtTheCalendarEnd_Returns400()
    {
        var log = new StubLogAccesoRepository();
        var (client, _, _) = Build(log);

        var response = await GetAsync(client, "/api/v1/auth/logsAcceso/exportar?hasta=9999-12-31", TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("La fecha hasta está fuera del rango permitido", (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(log.Calls);
    }

    // T3b (L12): a write that blocks synchronously cannot hold the login past the budget; same response.
    [Fact]
    public async Task Login_LogWriteBlocksSynchronously_ReturnsWithinBudget_ResponseUnchanged()
    {
        using var liberar = new ManualResetEventSlim(false);
        try
        {
            var (normal, _, _) = Build();
            var (blocking, _, logs) = Build(new BlockingLogAccesoRepository(liberar), budget: TimeSpan.FromMilliseconds(100));

            var expected = await PostAsync(normal, "/api/v1/auth/login", Login(normal, "ok@veolia.com", TestJwt.AdminSisuId));
            var comprobante = Login(blocking, "ok@veolia.com", TestJwt.AdminSisuId);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var actual = await PostAsync(blocking, "/api/v1/auth/login", comprobante);
            watch.Stop();

            Assert.Equal(HttpStatusCode.OK, actual.StatusCode);
            Assert.Equal(await expected.Content.ReadAsStringAsync(), await actual.Content.ReadAsStringAsync());
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
            Assert.Single(RegistradorWarnings(logs));
        }
        finally
        {
            liberar.Set();
        }
    }

    // ---------- Insert-only: no update or delete ----------

    [Fact]
    public void Routes_OnlyGet_NoUpdateOrDelete()
    {
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.Contains("logsAcceso", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();

        Assert.Equal(3, endpoints.Count);
        Assert.All(endpoints, e => Assert.Equal(["GET"], e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
        Assert.Equal(["ConsultarAsync", "ExportarAsync", "InsertarAsync", "ResumirAsync"],
            typeof(ILogAccesoRepository).GetMethods().Select(m => m.Name).Order().ToArray());
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("POST")]
    [InlineData("PATCH")]
    public async Task WriteMethods_OnLogsRoute_AreNotServed(string method)
    {
        var client = factory.CreateClient();
        var before = factory.LogAccesoRepository.Calls.Count;
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/v1/auth/logsAcceso/1")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-access-token", TestJwt.BuildModoSuperAdmin());

        var response = await client.SendAsync(request);
        using var root = new HttpRequestMessage(new HttpMethod(method), "/api/v1/auth/logsAcceso")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        root.Headers.Add("x-access-token", TestJwt.BuildModoSuperAdmin());
        var rootResponse = await client.SendAsync(root);

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Contains(rootResponse.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal(before, factory.LogAccesoRepository.Calls.Count);
    }

    // ---------- helpers ----------

    private (HttpClient Client, StubLogAccesoRepository Log, CapturingLoggerProvider Logs) Build(
        ILogAccesoRepository? logRepository = null, string ip = ClientIp, ILoginRepository? loginRepository = null, TimeSpan? budget = null,
        Dictionary<string, string?>? settings = null)
    {
        var stub = logRepository as StubLogAccesoRepository ?? new StubLogAccesoRepository();
        var repository = logRepository ?? stub;
        var logs = new CapturingLoggerProvider();
        var app = factory.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings ?? [])
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureLogging(logging => logging.AddProvider(logs));
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new FixedRemoteIpStartupFilter(ip));
                services.RemoveAll<ILoginRepository>();
                services.AddSingleton(loginRepository ?? new ScriptedLoginRepository());
                services.RemoveAll<ILogAccesoRepository>();
                services.AddSingleton(repository);
                if (budget is { } tiempo)
                {
                    services.RemoveAll<ILogAccesoRegistrador>();
                    services.AddScoped<ILogAccesoRegistrador>(sp => new LogAccesoRegistrador(
                        sp.GetRequiredService<ILogAccesoRepository>(), sp.GetRequiredService<ILogger<LogAccesoRegistrador>>(), tiempo));
                }
            });
        });
        var client = app.CreateClient();
        hosts[client] = app.Services;

        return (client, stub, logs);
    }

    /// <summary>Login body with a second-factor proof of <paramref name="sisuId"/> from that client's host (T4).</summary>
    private object Login(HttpClient client, string correo, long sisuId, int idSistema = 1)
        => new { correo, pass = Pass, idSistema, segundoFactorToken = SegundoFactorPrueba.Comprobante(hosts[client], sisuId) };

    private static IReadOnlyList<LogEntry> RegistradorWarnings(CapturingLoggerProvider logs)
        => logs.Entries.Where(e => e.Category == typeof(LogAccesoRegistrador).FullName && e.Level >= LogLevel.Warning).ToList();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body, string? token = null, string userAgent = UserAgent,
        string? forwardedFor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        if (forwardedFor is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        }

        if (token is not null)
        {
            request.Headers.Add("x-access-token", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null)
        {
            request.Headers.Add("x-access-token", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    internal sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

    internal sealed class CapturingLoggerProvider : ILoggerProvider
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

    private sealed class FixedRemoteIpStartupFilter(string ip) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
                await nextMiddleware();
            });
            next(app);
        };
    }

    /// <summary>Blocks the calling thread (a synchronous driver prefix) until released, then completes.</summary>
    private sealed class BlockingLogAccesoRepository(ManualResetEventSlim liberar) : ILogAccesoRepository
    {
        public Task InsertarAsync(RegistroAcceso registro, CancellationToken cancellationToken)
        {
            liberar.Wait(TimeSpan.FromSeconds(10));
            return Task.CompletedTask;
        }

        public Task<LogAccesoPagina> ConsultarAsync(LogAccesoFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken)
            => throw new InvalidOperationException("unused");

        public Task<IReadOnlyList<LogAccesoFila>> ExportarAsync(LogAccesoFiltro filtro, int maxFilas, CancellationToken cancellationToken)
            => throw new InvalidOperationException("unused");

        public Task<LogAccesoResumen> ResumirAsync(LogAccesoFiltro filtro, CancellationToken cancellationToken)
            => throw new InvalidOperationException("unused");
    }

    private sealed class ThrowingLogAccesoRepository : ILogAccesoRepository
    {
        public Task InsertarAsync(RegistroAcceso registro, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Simulated AUGE_LOGACCESO insert failure");

        public Task<LogAccesoPagina> ConsultarAsync(LogAccesoFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken)
            => throw new InvalidOperationException("unused");

        public Task<IReadOnlyList<LogAccesoFila>> ExportarAsync(LogAccesoFiltro filtro, int maxFilas, CancellationToken cancellationToken)
            => throw new InvalidOperationException("unused");

        public Task<LogAccesoResumen> ResumirAsync(LogAccesoFiltro filtro, CancellationToken cancellationToken)
            => throw new InvalidOperationException("unused");
    }

    private sealed class RejectingLoginRepository : ILoginRepository
    {
        public Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<object>?>(null);

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    /// <summary>Login outcomes by e-mail, as LoginRepository reports them (reason only for the log).</summary>
    private sealed class ScriptedLoginRepository : ILoginRepository, ILoginMotivoRepository
    {
        private static (LoginMotivoFallo? Motivo, long? SisuId) Outcome(string correo) => correo.Trim().ToLowerInvariant() switch
        {
            "noexiste@veolia.com" => (LoginMotivoFallo.UsuarioInexistente, null),
            "clave@veolia.com" => (LoginMotivoFallo.ClaveIncorrecta, 202),
            "inactivo@veolia.com" => (LoginMotivoFallo.UsuarioInactivo, 202),
            _ => (null, null)
        };

        // T4 (doble-factor): a success also says who passed (the second-factor step is bound to that user).
        public Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            var (motivo, sisuId) = Outcome(correo);
            return Task.FromResult(motivo is null
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1, ["SIST_NOMBRE"] = "Regulator" }], null, TestJwt.AdminSisuId)
                : new ValidacionCredencialesResult(null, motivo, sisuId));
        }

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            var (motivo, sisuId) = Outcome(correo);
            if (motivo is not null)
            {
                return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, InvalidCredentialsMessage,
                    Motivo: motivo, SisuIdIntento: sisuId));
            }

            if (correo.Trim().Equals("sinsistema@veolia.com", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.InvalidSystem, "Sistema no encontrado para el usuario",
                    Motivo: LoginMotivoFallo.SistemaNoAsignado, SisuIdIntento: 202));
            }

            var id = correo.Trim().Equals(AuthApiSmokeFactory.SuperAdminCorreo, StringComparison.OrdinalIgnoreCase)
                ? TestJwt.SuperAdminSisuId
                : TestJwt.AdminSisuId;
            return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.Success, "OK",
                new Dictionary<string, object?> { ["SISU_ID"] = id, ["SISU_NOMBRE"] = "Ada", ["SISU_CORREO"] = correo },
                new Dictionary<string, object> { ["SIST_ID"] = idSistema, ["SIST_NOMBRE"] = "Regulator" },
                "header.payload.signature"));
        }

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken)
            => Task.FromResult<object?>(new { rowsAffected = 1 });

        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
