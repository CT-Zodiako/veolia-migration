using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Presencia;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/conectados.md T2, contract S7: POST api/v1/auth/presencia (any authenticated session, superadmins
/// included, 204 whatever the body), logout removes the user, GET api/v1/auth/panel/conectados (active superadmins
/// only) with the exact payload, ordering and estado rule. No table, no Oracle load beyond one lookup per presence.
/// </summary>
public sealed class PresenciaContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero);

    // ---------- POST presencia: authentication ----------

    [Fact]
    public async Task Presencia_WithoutToken_Returns403MissingToken_AndRecordsNothing()
    {
        var (client, _, presencia, _) = Build();

        var response = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("No existe token de verificacion", (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(presencia.Listar().Usuarios);
    }

    [Theory]
    [InlineData("invalido")]
    [InlineData("vencido")]
    [InlineData("sinFirma")]
    public async Task Presencia_InvalidToken_Returns401_AndRecordsNothing(string tipo)
    {
        var (client, _, presencia, repositorio) = Build();
        var token = tipo switch
        {
            "vencido" => TestJwt.BuildExpired(TestJwt.AdminSisuId),
            "sinFirma" => TestJwt.BuildUnsigned(TestJwt.AdminSisuId),
            _ => "no.es.jwt"
        };

        var response = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("No Autorizado!", (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(presencia.Listar().Usuarios);
        Assert.Empty(repositorio.Llamadas);
    }

    // ---------- POST presencia: users and superadmins ----------

    [Theory]
    [InlineData(TestJwt.AdminSisuId, false)]
    [InlineData(TestJwt.NonAdminSisuId, false)]
    [InlineData(TestJwt.SuperAdminSisuId, true)]
    [InlineData(TestJwt.AdminSuperAdminSisuId, true)]
    public async Task Presencia_AnyAuthenticatedSession_Returns204WithoutBody_AndTheUserIsConnected(long sisuId, bool esSuperAdmin)
    {
        var (client, _, presencia, repositorio) = Build();

        var response = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(sisuId, idSistema: 10));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        var usuario = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(sisuId, usuario.SisuId);
        Assert.Equal(esSuperAdmin, usuario.EsSuperAdmin);
        Assert.Equal("Operaciones", usuario.Sistema);
        Assert.Equal([$"Leer:{sisuId}:10"], repositorio.Llamadas.ToArray());
    }

    // A deactivated superadmin keeps a live token (T8d); the exclusive filter lets presencia through, the lookup
    // sees the deactivated account and nothing is shown.
    [Fact]
    public async Task Presencia_DeactivatedUser_Returns204_ButIsNotShown()
    {
        var (client, _, presencia, _) = Build();

        var response = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.InactiveSuperAdminSisuId));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(presencia.Listar().Usuarios);
    }

    // A1 (verifier follow-up): the deactivated account's null lookup is remembered for 20 s, so repeated heartbeats
    // answer 204 without reading the database each time; after 20 s the next heartbeat looks up again.
    [Fact]
    public async Task Presencia_DeactivatedUser_RepeatedHeartbeats_LookUpOncePer20s()
    {
        var (client, reloj, presencia, repositorio) = Build();
        var token = TestJwt.Build(TestJwt.InactiveSuperAdminSisuId);

        var respuestas = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            respuestas.Add((await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token)).StatusCode);
            reloj.Avanzar(TimeSpan.FromSeconds(4)); // the 5th heartbeat is at 16 s
        }

        Assert.All(respuestas, codigo => Assert.Equal(HttpStatusCode.NoContent, codigo));
        Assert.Single(repositorio.Llamadas);

        reloj.Avanzar(TimeSpan.FromSeconds(4)); // 24 s
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);

        Assert.Equal(2, repositorio.Llamadas.Count);
        Assert.Empty(presencia.Listar().Usuarios);
    }

    // A2 (verifier follow-up): after switchSistema (new token, other system) the Panel shows the new system right
    // away, even within 20 s of the last processed heartbeat.
    [Fact]
    public async Task Presencia_SystemSwitchWithin20s_PanelShowsTheNewSystemAtOnce()
    {
        var (client, reloj, _, repositorio) = Build();
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.AdminSisuId, idSistema: 10));
        reloj.Avanzar(TimeSpan.FromSeconds(5));

        var cambio = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.AdminSisuId, idSistema: 20));
        var response = await GetAsync(client, "/api/v1/auth/panel/conectados", TestJwt.BuildModoSuperAdmin());
        var usuario = Assert.Single((await ReadJsonAsync(response)).GetProperty("usuarios").EnumerateArray());

        Assert.Equal(HttpStatusCode.NoContent, cambio.StatusCode);
        Assert.Equal("Comercial", usuario.GetProperty("sistema").GetString());
        Assert.Equal("2026-11-28T15:00:00Z", usuario.GetProperty("desde").GetString());
        Assert.Equal("2026-11-28T15:00:05Z", usuario.GetProperty("ultimaSenal").GetString());
        Assert.Equal([$"Leer:{TestJwt.AdminSisuId}:10", $"Leer:{TestJwt.AdminSisuId}:20"], repositorio.Llamadas.ToArray());
    }

    public static TheoryData<string?, string> CuerposInvalidos => new()
    {
        { null, "application/json" },
        { "", "application/json" },
        { "null", "application/json" },
        { "{}", "application/json" },
        { "{\"activo\":", "application/json" },
        { "{\"activo\":\"si\"}", "application/json" },
        { "{\"activo\":1}", "application/json" },
        { "[true]", "application/json" },
        { "activo=true", "text/plain" }
    };

    // Body missing or invalid → heartbeat with activo=false: 204, ultimaSenal moves, ultimaActividad does not.
    [Theory]
    [MemberData(nameof(CuerposInvalidos))]
    public async Task Presencia_MissingOrInvalidBody_Returns204_AsActivoFalse(string? cuerpo, string tipo)
    {
        var (client, reloj, presencia, _) = Build();
        var token = TestJwt.Build(TestJwt.AdminSisuId);
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);
        reloj.Avanzar(TimeSpan.FromSeconds(30));

        var response = await PostAsync(client, "/api/v1/auth/presencia", cuerpo, token, tipo);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var usuario = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(T0.AddSeconds(30), usuario.UltimaSenal);
        Assert.Equal(T0, usuario.UltimaActividad);
    }

    [Fact]
    public async Task Presencia_OversizedBody_Returns204_AsActivoFalse()
    {
        var (client, reloj, presencia, _) = Build();
        var token = TestJwt.Build(TestJwt.AdminSisuId);
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);
        reloj.Avanzar(TimeSpan.FromSeconds(30));

        var response = await PostAsync(client, "/api/v1/auth/presencia",
            "{\"activo\":true,\"relleno\":\"" + new string('x', 70 * 1024) + "\"}", token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(T0, Assert.Single(presencia.Listar().Usuarios).UltimaActividad);
    }

    // The heartbeat must never fail the user's session: a failing lookup still answers 204 (logged) and the next
    // heartbeat retries.
    [Fact]
    public async Task Presencia_LookupFails_Returns204_AndTheNextHeartbeatRetries()
    {
        var (client, reloj, presencia, repositorio) = Build();
        var token = TestJwt.Build(TestJwt.AdminSisuId);
        repositorio.Fallar = true;

        var fallida = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);
        repositorio.Fallar = false;
        reloj.Avanzar(TimeSpan.FromSeconds(60));
        var siguiente = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);

        Assert.Equal(HttpStatusCode.NoContent, fallida.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, siguiente.StatusCode);
        Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal(2, repositorio.Llamadas.Count);
    }

    // One cheap lookup per presence start, never one per heartbeat; heartbeats within 20 s are not re-processed.
    [Fact]
    public async Task Presencia_ManyHeartbeats_OneLookup_AndThrottleWithin20s()
    {
        var (client, reloj, presencia, repositorio) = Build();
        var token = TestJwt.Build(TestJwt.AdminSisuId);

        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":false}", token);
        reloj.Avanzar(TimeSpan.FromSeconds(10));
        var limitada = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);
        var tras = Assert.Single(presencia.Listar().Usuarios);
        for (var i = 0; i < 5; i++)
        {
            reloj.Avanzar(TimeSpan.FromSeconds(60));
            await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":false}", token);
        }

        Assert.Equal(HttpStatusCode.NoContent, limitada.StatusCode);
        Assert.Equal(T0, tras.UltimaSenal);
        Assert.Equal(T0.AddSeconds(10), tras.UltimaActividad);
        Assert.Equal(T0.AddSeconds(310), Assert.Single(presencia.Listar().Usuarios).UltimaSenal);
        Assert.Single(repositorio.Llamadas);
    }

    // ---------- Logout ----------

    [Fact]
    public async Task Logout_RemovesTheUserImmediately_KeepingItsResponse()
    {
        var (client, _, presencia, _) = Build();
        var token = TestJwt.Build(TestJwt.AdminSisuId);
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.NonAdminSisuId));

        var logout = await PostAsync(client, "/api/v1/auth/logout", "{}", token);
        var payload = await ReadJsonAsync(logout);
        var despues = await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);

        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        Assert.Equal(1, payload.GetProperty("rowsAffected").GetInt32());
        Assert.Equal(HttpStatusCode.Unauthorized, despues.StatusCode);
        Assert.Equal([TestJwt.NonAdminSisuId], presencia.Listar().Usuarios.Select(u => u.SisuId).ToArray());
    }

    [Fact]
    public async Task Logout_OfASuperAdmin_RemovesIt_AndLogoutWithoutPresenceStillWorks()
    {
        var (client, _, presencia, _) = Build();
        var token = TestJwt.Build(TestJwt.SuperAdminSisuId);
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", token);

        var logout = await PostAsync(client, "/api/v1/auth/logout", "{}", token);
        var sinPresencia = await PostAsync(client, "/api/v1/auth/logout", "{}", TestJwt.Build(TestJwt.AdminSisuId));

        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        Assert.Equal(HttpStatusCode.OK, sinPresencia.StatusCode);
        Assert.Equal(1, (await ReadJsonAsync(sinPresencia)).GetProperty("rowsAffected").GetInt32());
        Assert.Empty(presencia.Listar().Usuarios);
    }

    // ---------- GET panel/conectados: authorization ----------

    [Fact]
    public async Task Conectados_WithoutToken_Returns403MissingToken()
    {
        var (client, _, _, _) = Build();

        var response = await GetAsync(client, "/api/v1/auth/panel/conectados", token: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("No existe token de verificacion", (await ReadJsonAsync(response)).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Conectados_InvalidToken_Returns401()
    {
        var (client, _, _, _) = Build();

        var response = await GetAsync(client, "/api/v1/auth/panel/conectados", TestJwt.BuildExpired(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(TestJwt.AdminSisuId)]
    [InlineData(TestJwt.NonAdminSisuId)]
    [InlineData(TestJwt.InactiveSuperAdminSisuId)]
    public async Task Conectados_NotAnActiveSuperAdmin_Returns403(long sisuId)
    {
        var (client, _, _, _) = Build();
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.AdminSisuId));

        var response = await GetAsync(client, "/api/v1/auth/panel/conectados",
            sisuId == TestJwt.InactiveSuperAdminSisuId ? TestJwt.BuildModoSuperAdmin(sisuId) : TestJwt.Build(sisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, payload.GetProperty("message").GetString());
        Assert.False(payload.TryGetProperty("usuarios", out _));
    }

    // ---------- GET panel/conectados: payload ----------

    [Fact]
    public async Task Conectados_Empty_ReturnsZeros()
    {
        var (client, _, _, _) = Build();

        var response = await GetAsync(client, "/api/v1/auth/panel/conectados", TestJwt.BuildModoSuperAdmin());
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(5, payload.GetProperty("ventanaMinutos").GetInt32());
        Assert.Equal("2026-11-28T15:00:00Z", payload.GetProperty("generadoEn").GetString());
        Assert.Equal(0, payload.GetProperty("total").GetInt32());
        Assert.Equal(0, payload.GetProperty("activos").GetInt32());
        Assert.Equal(0, payload.GetProperty("inactivos").GetInt32());
        Assert.Equal(0, payload.GetProperty("porSistema").GetArrayLength());
        Assert.Equal(0, payload.GetProperty("usuarios").GetArrayLength());
    }

    [Fact]
    public async Task Conectados_ReturnsTheExactShape_OrderingEstadoAndCountsPerSystem()
    {
        var (client, reloj, _, _) = Build();

        // 202 (Operaciones) active at T0, then only idle heartbeats: INACTIVO at T0+6 but still connected.
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.NonAdminSisuId, idSistema: 10));
        reloj.Avanzar(TimeSpan.FromMinutes(1));
        // 101 (Operaciones) active at T0+1.
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.AdminSisuId, idSistema: 10));
        reloj.Avanzar(TimeSpan.FromMinutes(1));
        // 303 superadmin (Comercial) active at T0+2.
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 20));
        reloj.Avanzar(TimeSpan.FromMinutes(3));
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":false}", TestJwt.Build(TestJwt.NonAdminSisuId, idSistema: 10));
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":false}", TestJwt.Build(TestJwt.AdminSisuId, idSistema: 10));
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":false}", TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 20));
        reloj.Avanzar(TimeSpan.FromMinutes(1)); // T0+6

        var response = await GetAsync(client, "/api/v1/auth/panel/conectados", TestJwt.BuildModoSuperAdmin());
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["ventanaMinutos", "generadoEn", "total", "activos", "inactivos", "porSistema", "usuarios"],
            payload.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(5, payload.GetProperty("ventanaMinutos").GetInt32());
        Assert.Equal("2026-11-28T15:06:00Z", payload.GetProperty("generadoEn").GetString());
        Assert.Equal(3, payload.GetProperty("total").GetInt32());
        Assert.Equal(2, payload.GetProperty("activos").GetInt32());
        Assert.Equal(1, payload.GetProperty("inactivos").GetInt32());

        var porSistema = payload.GetProperty("porSistema").EnumerateArray().ToArray();
        Assert.Equal(["sistema", "cantidad"], porSistema[0].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal([("Operaciones", 2), ("Comercial", 1)],
            porSistema.Select(s => (s.GetProperty("sistema").GetString()!, s.GetProperty("cantidad").GetInt32())).ToArray());

        var usuarios = payload.GetProperty("usuarios").EnumerateArray().ToArray();
        Assert.Equal(
            ["sisuId", "correo", "nombre", "sistema", "desde", "ultimaSenal", "ultimaActividad", "estado", "esSuperAdmin"],
            usuarios[0].EnumerateObject().Select(p => p.Name).ToArray());
        // ACTIVO first, then ultimaActividad descending.
        Assert.Equal([TestJwt.SuperAdminSisuId, TestJwt.AdminSisuId, TestJwt.NonAdminSisuId],
            usuarios.Select(u => u.GetProperty("sisuId").GetInt64()).ToArray());
        Assert.Equal(["ACTIVO", "ACTIVO", "INACTIVO"], usuarios.Select(u => u.GetProperty("estado").GetString()!).ToArray());

        var superAdmin = usuarios[0];
        Assert.Equal("u303@veolia.com", superAdmin.GetProperty("correo").GetString());
        Assert.Equal("Usuario 303", superAdmin.GetProperty("nombre").GetString());
        Assert.Equal("Comercial", superAdmin.GetProperty("sistema").GetString());
        Assert.Equal("2026-11-28T15:02:00Z", superAdmin.GetProperty("desde").GetString());
        Assert.Equal("2026-11-28T15:05:00Z", superAdmin.GetProperty("ultimaSenal").GetString());
        Assert.Equal("2026-11-28T15:02:00Z", superAdmin.GetProperty("ultimaActividad").GetString());
        Assert.True(superAdmin.GetProperty("esSuperAdmin").GetBoolean());

        var inactivo = usuarios[2];
        Assert.Equal("2026-11-28T15:00:00Z", inactivo.GetProperty("desde").GetString());
        Assert.Equal("2026-11-28T15:05:00Z", inactivo.GetProperty("ultimaSenal").GetString());
        Assert.Equal("2026-11-28T15:00:00Z", inactivo.GetProperty("ultimaActividad").GetString());
        Assert.False(inactivo.GetProperty("esSuperAdmin").GetBoolean());
    }

    [Fact]
    public async Task Conectados_DropsUsersFiveMinutesAfterTheirLastHeartbeat()
    {
        var (client, reloj, _, _) = Build();
        await PostAsync(client, "/api/v1/auth/presencia", "{\"activo\":true}", TestJwt.Build(TestJwt.AdminSisuId));
        reloj.Avanzar(TimeSpan.FromMinutes(5));
        var enElLimite = await ReadJsonAsync(await GetAsync(client, "/api/v1/auth/panel/conectados", TestJwt.BuildModoSuperAdmin()));
        reloj.Avanzar(TimeSpan.FromSeconds(1));
        var despues = await ReadJsonAsync(await GetAsync(client, "/api/v1/auth/panel/conectados", TestJwt.BuildModoSuperAdmin()));

        Assert.Equal(1, enElLimite.GetProperty("total").GetInt32());
        Assert.Equal(0, despues.GetProperty("total").GetInt32());
        Assert.Equal(0, despues.GetProperty("usuarios").GetArrayLength());
    }

    // ---------- Helpers ----------

    private (HttpClient Client, RelojManual Reloj, PresenciaUsuarios Presencia, PresenciaRepositorioFalso Repositorio) Build()
    {
        var reloj = new RelojManual(T0);
        var repositorio = new PresenciaRepositorioFalso();
        var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(reloj);
            services.RemoveAll<IPresenciaRepository>();
            services.AddSingleton<IPresenciaRepository>(repositorio);
        }));
        var client = app.CreateClient();
        return (client, reloj, app.Services.GetRequiredService<PresenciaUsuarios>(), repositorio);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string? cuerpo, string? token, string tipo = "application/json")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (cuerpo is not null)
        {
            request.Content = new StringContent(cuerpo, Encoding.UTF8, tipo);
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

    /// <summary>
    /// AUGE_SISUSUARIO + AUGE_SISTEMA as the presence lookup sees them: systems 10 "Operaciones" and 20 "Comercial";
    /// 303 and 515 are superadmins, 616 is the deactivated superadmin account (not returned).
    /// </summary>
    internal sealed class PresenciaRepositorioFalso : IPresenciaRepository
    {
        public ConcurrentQueue<string> Llamadas { get; } = new();

        public bool Fallar { get; set; }

        public Task<PresenciaDatosUsuario?> LeerAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
        {
            Llamadas.Enqueue($"Leer:{sisuId}:{idSistema}");
            if (Fallar)
            {
                throw new InvalidOperationException("ORA-03113: end-of-file on communication channel");
            }

            if (sisuId == TestJwt.InactiveSuperAdminSisuId)
            {
                return Task.FromResult<PresenciaDatosUsuario?>(null);
            }

            var sistema = idSistema switch { 10 => "Operaciones", 20 => "Comercial", _ => null };
            return Task.FromResult<PresenciaDatosUsuario?>(new PresenciaDatosUsuario(
                $"u{sisuId}@veolia.com", $"Usuario {sisuId}", sistema, StubSuperAdminRepository.EsSuperAdmin(sisuId)));
        }
    }
}
