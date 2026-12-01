using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.Presencia;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/superadmin-multisistema.md T1 (S2, S4, S6): login and system switch offer a superadmin their assigned
/// systems plus "Superadministrador" (reserved SIST_ID -1); the session token carries the mode (claim modo=superadmin,
/// idSistema -1) and the server re-checks the superadmin flag on every entry into that mode. A normal system still
/// needs the assignment, superadmins included; non-superadmins never see nor get the mode. Second factor, access log
/// (no system stored for the mode) and the Conectados presence ("Superadministrador") work for both modes.
/// </summary>
public sealed class SuperAdminModoTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Opcion = "{\"SIST_ID\":-1,\"SIST_NOMBRE\":\"Superadministrador\",\"esModoSuperAdmin\":true}";
    private const string Regulator = "{\"SIST_ID\":1,\"SIST_NOMBRE\":\"Regulator\"}";
    private const string Tarificador = "{\"SIST_ID\":2,\"SIST_NOMBRE\":\"Tarificador\"}";
    private const string SistemaNoEncontrado = "Sistema no encontrado para el usuario";

    // ---------- validate-credentials ----------

    [Fact]
    public async Task ValidateCredentials_SuperAdmin_SeesTheAssignedSystemsPlusSuperadministrador()
    {
        var e = Entorno();

        var sistemas = await SistemasValidadosAsync(e, LoginModoFalso.Sara);

        Assert.Equal([Regulator, Tarificador, Opcion], sistemas);
    }

    [Fact]
    public async Task ValidateCredentials_SuperAdminWithoutAssignedSystems_SeesOnlySuperadministrador()
    {
        var e = Entorno();

        Assert.Equal([Opcion], await SistemasValidadosAsync(e, LoginModoFalso.Cero));
    }

    [Fact]
    public async Task ValidateCredentials_NonSuperAdmin_NeverSeesSuperadministrador()
    {
        var e = Entorno();

        Assert.Equal([Regulator], await SistemasValidadosAsync(e, LoginModoFalso.Ana));
    }

    // Second factor on: same step as before (pending token, no proof), and the option is listed too.
    [Fact]
    public async Task ValidateCredentials_SuperAdminWithSecondFactor_KeepsTheStep_AndListsTheOption()
    {
        var e = Entorno();

        var respuesta = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = LoginModoFalso.Sara2Fa, pass = LoginModoFalso.Pass });
        var json = await JsonAsync(respuesta);

        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal([Regulator, Tarificador, Opcion], json.GetProperty("sistemas").EnumerateArray().Select(s => s.GetRawText()).ToArray());
        Assert.True(json.GetProperty("segundoFactor").GetProperty("requerido").GetBoolean());
        Assert.False(json.GetProperty("segundoFactor").TryGetProperty("segundoFactorToken", out _));
    }

    // ---------- login into the superadmin mode ----------

    [Fact]
    public async Task Login_SuperAdminMode_IssuesAModeToken_ReturnsTheOption_AndLogsNoSystem()
    {
        var e = Entorno();
        var comprobante = await ComprobanteAsync(e, LoginModoFalso.Sara);
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var respuesta = await LoginAsync(e, LoginModoFalso.Sara, AuthJwt.IdSistemaSuperAdmin, comprobante);
        var json = await JsonAsync(respuesta);

        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal(Opcion, json.GetProperty("sistema").GetRawText());
        Assert.True(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
        var token = json.GetProperty("auth_token").GetString()!;
        AssertTokenModoSuperAdmin(token, TestJwt.SuperAdminSisuId);
        Assert.DoesNotContain(e.Login.Llamadas, l => l.StartsWith("Login:", StringComparison.Ordinal));
        var evento = Assert.Single(factory.LogAccesoRepository.Registros.Skip(antesLog));
        Assert.Equal((LogAccesoEventos.Login, LogAccesoResultados.Exitoso, (string?)null, (long?)TestJwt.SuperAdminSisuId, true, (int?)null),
            (evento.Evento, evento.Resultado, evento.Motivo, evento.SisuId, evento.SuperAdmin, evento.IdSistema));

        // The issued token opens a session: the API accepts it and reads the mode from it.
        var presencia = await SendAsync(e.Client, HttpMethod.Post, "/api/v1/auth/presencia", new { activo = true }, token);
        Assert.Equal(HttpStatusCode.NoContent, presencia.StatusCode);
    }

    [Fact]
    public async Task Login_SuperAdminMode_WithZeroAssignedSystems_Succeeds()
    {
        var e = Entorno();
        var comprobante = await ComprobanteAsync(e, LoginModoFalso.Cero);

        var respuesta = await LoginAsync(e, LoginModoFalso.Cero, AuthJwt.IdSistemaSuperAdmin, comprobante);
        var json = await JsonAsync(respuesta);

        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal(Opcion, json.GetProperty("sistema").GetRawText());
        AssertTokenModoSuperAdmin(json.GetProperty("auth_token").GetString()!, TestJwt.AdminSuperAdminSisuId);
    }

    // S6: forcing the option as a non-superadmin is the same refusal as an unassigned system; the proof is not spent.
    [Fact]
    public async Task Login_SuperAdminMode_NonSuperAdmin_IsRejectedLikeAnUnassignedSystem()
    {
        var e = Entorno();
        var comprobante = await ComprobanteAsync(e, LoginModoFalso.Ana);
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var respuesta = await LoginAsync(e, LoginModoFalso.Ana, AuthJwt.IdSistemaSuperAdmin, comprobante);
        var texto = await respuesta.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, respuesta.StatusCode);
        Assert.Equal("{\"status\":404,\"message\":\"" + SistemaNoEncontrado + "\"}", texto);
        var evento = Assert.Single(factory.LogAccesoRepository.Registros.Skip(antesLog));
        Assert.Equal((LogAccesoResultados.Fallido, LogAccesoMotivos.SistemaNoAsignado, (long?)TestJwt.AdminSisuId, false, (int?)null),
            (evento.Resultado, evento.Motivo, evento.SisuId, evento.SuperAdmin, evento.IdSistema));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, LoginModoFalso.Ana, 1, comprobante)).StatusCode);
    }

    [Fact]
    public async Task Login_SuperAdminMode_WrongPassword_Is401_WithTheSameMessage()
    {
        var e = Entorno();
        var comprobante = await ComprobanteAsync(e, LoginModoFalso.Sara);

        var respuesta = await e.Client.PostAsJsonAsync("/api/v1/auth/login",
            new { correo = LoginModoFalso.Sara, pass = "otra", idSistema = AuthJwt.IdSistemaSuperAdmin, segundoFactorToken = comprobante });

        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        Assert.Equal("{\"status\":401,\"message\":\"Correo o contraseña inválida\"}", await respuesta.Content.ReadAsStringAsync());
    }

    // Second factor unchanged in the superadmin mode: no proof → 401 SEGUNDO_FACTOR_REQUERIDO; a real proof → session.
    [Fact]
    public async Task Login_SuperAdminMode_SecondFactorOn_NeedsTheProof()
    {
        var e = Entorno();

        var sinPrueba = await LoginAsync(e, LoginModoFalso.Sara2Fa, AuthJwt.IdSistemaSuperAdmin, null);
        var sinPruebaTexto = await sinPrueba.Content.ReadAsStringAsync();
        var conPrueba = await LoginAsync(e, LoginModoFalso.Sara2Fa, AuthJwt.IdSistemaSuperAdmin,
            SegundoFactorPrueba.Comprobante(e.Services, TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Unauthorized, sinPrueba.StatusCode);
        Assert.Contains("SEGUNDO_FACTOR_REQUERIDO", sinPruebaTexto);
        Assert.DoesNotContain("auth_token", sinPruebaTexto);
        Assert.Equal(HttpStatusCode.OK, conPrueba.StatusCode);
        AssertTokenModoSuperAdmin((await JsonAsync(conPrueba)).GetProperty("auth_token").GetString()!, TestJwt.SuperAdminSisuId);
    }

    // ---------- login into a normal system (S2): the assignment is still required, superadmins included ----------

    [Fact]
    public async Task Login_NormalSystem_SuperAdmin_StillNeedsTheAssignment_AndGetsANormalToken()
    {
        var e = Entorno();
        var comprobante = await ComprobanteAsync(e, LoginModoFalso.Sara);

        var noAsignado = await LoginAsync(e, LoginModoFalso.Sara, 7, comprobante);
        var asignado = await LoginAsync(e, LoginModoFalso.Sara, 2, comprobante);
        var json = await JsonAsync(asignado);

        Assert.Equal(HttpStatusCode.NotFound, noAsignado.StatusCode);
        Assert.Equal(HttpStatusCode.OK, asignado.StatusCode);
        Assert.Equal(Tarificador, json.GetProperty("sistema").GetRawText());
        Assert.True(json.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
        var payload = Payload(json.GetProperty("auth_token").GetString()!);
        Assert.Equal(2, payload.GetProperty("idSistema").GetInt32());
        Assert.False(payload.TryGetProperty(AuthJwt.ModoClaim, out _));
        Assert.True(AuthTokenContextAccessor.TryRead(json.GetProperty("auth_token").GetString(), out var contexto));
        Assert.Equal(new AuthTokenContext(TestJwt.SuperAdminSisuId, 2, ModoSuperAdmin: false), contexto);
    }

    // ---------- switchSistema ----------

    [Fact]
    public async Task Switch_SuperAdmin_FromANormalSystemToTheModeAndBack()
    {
        var e = Entorno();

        var aModo = await SwitchAsync(e, TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 1), AuthJwt.IdSistemaSuperAdmin);
        var modoJson = await JsonAsync(aModo);
        var tokenModo = modoJson.GetProperty("auth_token").GetString()!;
        var aNormal = await SwitchAsync(e, tokenModo, 2);
        var normalJson = await JsonAsync(aNormal);

        Assert.Equal(HttpStatusCode.OK, aModo.StatusCode);
        Assert.Equal(Opcion, modoJson.GetProperty("sistema").GetRawText());
        AssertTokenModoSuperAdmin(tokenModo, TestJwt.SuperAdminSisuId);
        Assert.Equal(HttpStatusCode.OK, aNormal.StatusCode);
        Assert.Equal(Tarificador, normalJson.GetProperty("sistema").GetRawText());
        Assert.True(AuthTokenContextAccessor.TryRead(normalJson.GetProperty("auth_token").GetString(), out var contexto));
        Assert.Equal(new AuthTokenContext(TestJwt.SuperAdminSisuId, 2, ModoSuperAdmin: false), contexto);
    }

    [Fact]
    public async Task Switch_SuperAdminMode_ToAnUnassignedSystem_Is404()
    {
        var e = Entorno();
        var tokenModo = AuthJwt.IssueModoSuperAdmin(TestJwt.Secret, TestJwt.SuperAdminSisuId, DateTimeOffset.UtcNow);

        var respuesta = await SwitchAsync(e, tokenModo, 7);

        Assert.Equal(HttpStatusCode.NotFound, respuesta.StatusCode);
        Assert.DoesNotContain("auth_token", await respuesta.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Switch_NonSuperAdmin_ToTheMode_Is404_WithoutToken()
    {
        var e = Entorno();

        var respuesta = await SwitchAsync(e, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1), AuthJwt.IdSistemaSuperAdmin);

        Assert.Equal(HttpStatusCode.NotFound, respuesta.StatusCode);
        Assert.Equal("{\"status\":404,\"message\":\"" + SistemaNoEncontrado + "\"}", await respuesta.Content.ReadAsStringAsync());
        Assert.DoesNotContain(e.Login.Llamadas, l => l.StartsWith("Switch:", StringComparison.Ordinal));
    }

    // ---------- getSistemasByCorreo (system selector of the layout) ----------

    [Fact]
    public async Task SistemasByCorreo_SuperAdminOwnAccount_ListsTheOption()
    {
        var e = Entorno();

        Assert.Equal([Regulator, Tarificador, Opcion], await SistemasPorCorreoAsync(e, LoginModoFalso.Sara, TestJwt.Build(TestJwt.SuperAdminSisuId, 1)));
        Assert.Equal([Opcion], await SistemasPorCorreoAsync(e, LoginModoFalso.Cero, TestJwt.Build(TestJwt.AdminSuperAdminSisuId, 1)));
    }

    // Never tells anyone else that an account is a superadmin, nor offers the option for another account.
    [Fact]
    public async Task SistemasByCorreo_OtherAccountOrNonSuperAdmin_NeverListsTheOption()
    {
        var e = Entorno();

        Assert.Equal([Regulator, Tarificador], await SistemasPorCorreoAsync(e, LoginModoFalso.Sara, TestJwt.Build(TestJwt.AdminSisuId, 1)));
        Assert.Equal([Regulator], await SistemasPorCorreoAsync(e, LoginModoFalso.Ana, TestJwt.Build(TestJwt.AdminSisuId, 1)));
        Assert.Equal([Regulator], await SistemasPorCorreoAsync(e, LoginModoFalso.Ana, TestJwt.Build(TestJwt.SuperAdminSisuId, 1)));
    }

    // ---------- session token ----------

    [Fact]
    public void Token_ModoSuperAdmin_RoundTrips_AndANormalTokenHasNoMode()
    {
        var ahora = DateTimeOffset.UtcNow;
        var modo = AuthJwt.IssueModoSuperAdmin(TestJwt.Secret, 303, ahora);
        var normal = AuthJwt.Issue(TestJwt.Secret, 303, 4, ahora);

        Assert.True(AuthJwt.HasValidSignature(modo, TestJwt.Secret));
        Assert.True(AuthJwt.IsLive(modo, ahora));
        Assert.True(AuthTokenContextAccessor.TryRead(modo, out var contextoModo));
        Assert.Equal(new AuthTokenContext(303, AuthJwt.IdSistemaSuperAdmin, ModoSuperAdmin: true), contextoModo);
        Assert.True(AuthTokenContextAccessor.TryRead(normal, out var contextoNormal));
        Assert.Equal(new AuthTokenContext(303, 4, ModoSuperAdmin: false), contextoNormal);
    }

    // The reserved id and the claim only go together; any other combination is not a session the API can read.
    [Theory]
    [InlineData("{\"SISU_ID\":303,\"idSistema\":5,\"modo\":\"superadmin\"}")]
    [InlineData("{\"SISU_ID\":303,\"idSistema\":-1}")]
    [InlineData("{\"SISU_ID\":303,\"idSistema\":-1,\"modo\":\"otro\"}")]
    [InlineData("{\"SISU_ID\":303,\"idSistema\":-1,\"modo\":true}")]
    public void Token_InconsistentMode_IsNotReadable(string payload)
    {
        Assert.False(AuthTokenContextAccessor.TryRead(TestJwt.SignPayload(payload), out _));
    }

    // ---------- presence (Conectados) and logout ----------

    [Fact]
    public async Task Presencia_SuperAdminMode_ShowsSuperadministrador_ThenTheNormalSystemAfterTheSwitch()
    {
        var e = Entorno();
        var presencia = e.Services.GetRequiredService<PresenciaUsuarios>();
        var tokenModo = AuthJwt.IssueModoSuperAdmin(TestJwt.Secret, TestJwt.SuperAdminSisuId, DateTimeOffset.UtcNow);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(e.Client, HttpMethod.Post, "/api/v1/auth/presencia", new { activo = true }, tokenModo)).StatusCode);
        var enModo = Assert.Single(presencia.Listar().Usuarios);
        Assert.Equal((TestJwt.SuperAdminSisuId, SistemaSuperAdmin.Nombre, true), (enModo.SisuId, enModo.Sistema, enModo.EsSuperAdmin));

        await SendAsync(e.Client, HttpMethod.Post, "/api/v1/auth/presencia", new { activo = true }, TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 10));
        Assert.Equal("Operaciones", Assert.Single(presencia.Listar().Usuarios).Sistema);
    }

    [Fact]
    public async Task Logout_SuperAdminMode_LogsNoSystem()
    {
        var e = Entorno();
        var tokenModo = AuthJwt.IssueModoSuperAdmin(TestJwt.Secret, TestJwt.SuperAdminSisuId, DateTimeOffset.UtcNow);
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var respuesta = await SendAsync(e.Client, HttpMethod.Post, "/api/v1/auth/logout", null, tokenModo);

        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        var evento = Assert.Single(factory.LogAccesoRepository.Registros.Skip(antesLog));
        Assert.Equal((LogAccesoEventos.Logout, (long?)TestJwt.SuperAdminSisuId, (int?)null), (evento.Evento, evento.SisuId, evento.IdSistema));
    }

    // PRESERVE: a normal-system logout still logs its system.
    [Fact]
    public async Task Logout_NormalSystem_StillLogsTheSystem()
    {
        var e = Entorno();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        await SendAsync(e.Client, HttpMethod.Post, "/api/v1/auth/logout", null, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        var evento = Assert.Single(factory.LogAccesoRepository.Registros.Skip(antesLog));
        Assert.Equal((LogAccesoEventos.Logout, (int?)1), (evento.Evento, evento.IdSistema));
    }

    // ---------- helpers ----------

    private sealed record Contexto(HttpClient Client, IServiceProvider Services, LoginModoFalso Login);

    private Contexto Entorno()
    {
        var login = new LoginModoFalso();
        var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ILoginRepository>();
            services.AddSingleton<ILoginRepository>(login);
            services.RemoveAll<ISegundoFactorRepository>();
            services.AddSingleton<ISegundoFactorRepository>(new SegundoFactorRepositorioMemoria());
            services.RemoveAll<IPresenciaRepository>();
            services.AddSingleton<IPresenciaRepository>(new PresenciaContractTests.PresenciaRepositorioFalso());
        }));
        return new Contexto(app.CreateClient(), app.Services, login);
    }

    private static void AssertTokenModoSuperAdmin(string token, long sisuId)
    {
        var payload = Payload(token);
        Assert.Equal((sisuId, AuthJwt.IdSistemaSuperAdmin, AuthJwt.ModoSuperAdmin),
            (payload.GetProperty("SISU_ID").GetInt64(), payload.GetProperty("idSistema").GetInt32(), payload.GetProperty(AuthJwt.ModoClaim).GetString()));
        Assert.True(AuthJwt.HasValidSignature(token, TestJwt.Secret));
        Assert.True(AuthTokenContextAccessor.TryRead(token, out var contexto));
        Assert.Equal(new AuthTokenContext(sisuId, AuthJwt.IdSistemaSuperAdmin, ModoSuperAdmin: true), contexto);
    }

    private static JsonElement Payload(string token)
    {
        var parte = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        parte = parte.PadRight(parte.Length + (4 - parte.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(parte)));
        return doc.RootElement.Clone();
    }

    private static async Task<string[]> SistemasValidadosAsync(Contexto e, string correo)
    {
        var respuesta = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo, pass = LoginModoFalso.Pass });
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        return (await JsonAsync(respuesta)).GetProperty("sistemas").EnumerateArray().Select(s => s.GetRawText()).ToArray();
    }

    private static async Task<string[]> SistemasPorCorreoAsync(Contexto e, string correo, string token)
    {
        var respuesta = await SendAsync(e.Client, HttpMethod.Get, "/api/v1/auth/getSistemasByCorreo?correo=" + Uri.EscapeDataString(correo), null, token);
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        return (await JsonAsync(respuesta)).EnumerateArray().Select(s => s.GetRawText()).ToArray();
    }

    private static async Task<string> ComprobanteAsync(Contexto e, string correo)
    {
        var respuesta = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo, pass = LoginModoFalso.Pass });
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        return (await JsonAsync(respuesta)).GetProperty("segundoFactor").GetProperty("segundoFactorToken").GetString()!;
    }

    private static Task<HttpResponseMessage> LoginAsync(Contexto e, string correo, int idSistema, string? comprobante)
        => e.Client.PostAsJsonAsync("/api/v1/auth/login", new { correo, pass = LoginModoFalso.Pass, idSistema, segundoFactorToken = comprobante });

    private static Task<HttpResponseMessage> SwitchAsync(Contexto e, string token, int idSistema)
        => SendAsync(e.Client, HttpMethod.Post, "/api/v1/auth/switchSistema", new { idSistema }, token);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object? body, string token)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var texto = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(texto) ? "{}" : texto);
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Accounts as LoginRepository would read them (the superadmin flag comes from the factory's StubSuperAdminRepository:
    /// 303 and 515 are superadmins, 101 is not). Login and switch emulate the AUGE_USUASISTEMA assignment check and
    /// issue real session tokens.
    /// </summary>
    internal sealed class LoginModoFalso : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository, ILoginModoSuperAdminRepository
    {
        internal const string Sara = "sara@veolia.com";
        internal const string Sara2Fa = "sara2fa@veolia.com";
        internal const string Cero = "cero@veolia.com";
        internal const string Ana = "ana@veolia.com";
        internal static readonly string Pass = TestPasswords.Compliant();

        private sealed record Cuenta(long Id, string Correo, bool DobleFactor, int[] Sistemas);

        private static readonly Cuenta[] Cuentas =
        [
            new(TestJwt.SuperAdminSisuId, Sara, false, [1, 2]),
            new(TestJwt.SuperAdminSisuId, Sara2Fa, true, [1, 2]),
            new(TestJwt.AdminSuperAdminSisuId, Cero, false, []),
            new(TestJwt.AdminSisuId, Ana, false, [1])
        ];

        internal ConcurrentQueue<string> Llamadas { get; } = new();

        private static Cuenta DeCorreo(string correo) => Cuentas.Single(c => c.Correo == correo.Trim().ToLowerInvariant());

        private static Dictionary<string, object?> Sistema(int id) => new() { ["SIST_ID"] = id, ["SIST_NOMBRE"] = id == 1 ? "Regulator" : "Tarificador" };

        private static Dictionary<string, object?> Usuario(Cuenta c) => new() { ["SISU_ID"] = c.Id, ["SISU_NOMBRE"] = "Sara", ["SISU_CORREO"] = c.Correo };

        private static string Token(long sisuId, int idSistema) => AuthJwt.Issue(TestJwt.Secret, sisuId, idSistema, DateTimeOffset.UtcNow);

        public Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            var c = DeCorreo(correo);
            var validacion = pass == Pass
                ? new ValidacionCredencialesResult(c.Sistemas.Select(id => (object)Sistema(id)).ToList(), null, c.Id, c.Correo)
                : new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, c.Id);
            return Task.FromResult(new ValidacionDobleFactorResult(validacion, c.DobleFactor));
        }

        public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion;

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;

        public Task<LoginRepositoryResult> ValidarUsuarioAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            Llamadas.Enqueue("ValidarUsuario:" + correo);
            var c = DeCorreo(correo);
            return Task.FromResult(pass == Pass
                ? new LoginRepositoryResult(LoginOutcomeKind.Success, "OK", Usuario(c), SisuIdIntento: c.Id, DobleFactorRequerido: c.DobleFactor)
                : new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: c.Id));
        }

        public Task<bool> CorreoDelUsuarioAsync(long sisuId, string correo, CancellationToken cancellationToken)
        {
            Llamadas.Enqueue($"CorreoDelUsuario:{sisuId}:{correo}");
            return Task.FromResult(Cuentas.Any(c => c.Id == sisuId && c.Correo == correo.Trim().ToLowerInvariant()));
        }

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            Llamadas.Enqueue($"Login:{correo}:{idSistema}");
            var c = DeCorreo(correo);
            if (pass != Pass)
            {
                return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida",
                    Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: c.Id));
            }

            return Task.FromResult<object?>(c.Sistemas.Contains(idSistema)
                ? new LoginRepositoryResult(LoginOutcomeKind.Success, "OK", Usuario(c), Sistema(idSistema), Token(c.Id, idSistema), DobleFactorRequerido: c.DobleFactor)
                : new LoginRepositoryResult(LoginOutcomeKind.InvalidSystem, SistemaNoEncontrado, Motivo: LoginMotivoFallo.SistemaNoAsignado,
                    SisuIdIntento: c.Id, DobleFactorRequerido: c.DobleFactor));
        }

        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
        {
            Llamadas.Enqueue($"Switch:{sisuId}:{idSistema}");
            return Task.FromResult(Cuentas.Any(c => c.Id == sisuId && c.Sistemas.Contains(idSistema))
                ? new SwitchSistemaRepositoryResult(LoginOutcomeKind.Success, "OK", Sistema(idSistema), Token(sisuId, idSistema))
                : new SwitchSistemaRepositoryResult(LoginOutcomeKind.InvalidSystem, SistemaNoEncontrado));
        }

        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<object>>(DeCorreo(correo).Sistemas.Select(id => (object)Sistema(id)).ToList());

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken)
            => Task.FromResult<object?>(new { rowsAffected = 1 });

        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
