using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor-por-usuario.md T2 (S6): the per-user flag SISU_DOBLEFACTOR decides the login.
/// Flag 0: a correct password makes validate-credentials return a server-minted, single-use, short-lived proof and no
/// second-factor step; POST login spends it exactly as before. Flag 1: the second-factor step as today. The flag is
/// read on the server only; nothing the client sends changes it, and POST login still refuses a missing, forged,
/// spent, expired or foreign proof. All through the public HTTP contract.
/// </summary>
public sealed class DobleFactorUsuarioLoginContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Ana = "ana@veolia.com";          // flag 0
    private const long AnaId = TestJwt.AdminSisuId;
    private const string Beto = "beto@veolia.com";        // flag 1
    private const long BetoId = 202;
    private const string ClientIp = "10.4.5.7";
    private const string CredencialesInvalidas = "Correo o contraseña inválida";
    private const string SegundoFactorRequerido = "Complete la verificación en dos pasos para iniciar sesión.";
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly DateTime Inicio = new(2026, 11, 30, 12, 0, 0);

    // ---------- Flag 0: no step, server-minted proof ----------

    [Fact]
    public async Task FlagOff_ValidateCredentials_ReturnsProofAndNoStep_LoginSucceedsOnce()
    {
        var e = Entorno();

        var validar = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = Pass });

        Assert.Equal(HttpStatusCode.OK, validar.StatusCode);
        Assert.Equal("no-store", validar.Headers.CacheControl?.ToString());
        var cuerpo = await JsonAsync(validar);
        Assert.Equal(["segundoFactor", "sistemas"], cuerpo.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(1, cuerpo.GetProperty("sistemas")[0].GetProperty("SIST_ID").GetInt32());
        var sf = cuerpo.GetProperty("segundoFactor");
        Assert.Equal(["expiraEnSegundos", "requerido", "segundoFactorToken"],
            sf.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.False(sf.GetProperty("requerido").GetBoolean());
        Assert.Equal(300, sf.GetProperty("expiraEnSegundos").GetInt32());
        var comprobante = sf.GetProperty("segundoFactorToken").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(comprobante));

        // No second-factor state was read or written, and nothing is logged before the session.
        Assert.Empty(e.Db.Filas);
        Assert.Equal(0, e.Db.Transacciones);
        Assert.Empty(e.Log.Registros);

        // The proof is not a pending step token: the step routes refuse it.
        var estado = await EnviarPasoAsync(e, "GET", "estado", comprobante);
        Assert.Equal(HttpStatusCode.Unauthorized, estado.StatusCode);
        Assert.Equal("PASO_VENCIDO", (await JsonAsync(estado)).GetProperty("codigo").GetString());

        var login = await LoginAsync(e, Ana, comprobante);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginJson = await JsonAsync(login);
        Assert.Equal("header.payload.signature", loginJson.GetProperty("auth_token").GetString());
        Assert.False(loginJson.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());

        // Single use.
        await AssertRequeridoAsync(await LoginAsync(e, Ana, comprobante));

        // Access log: the session and the refused replay, and no second-factor event (none happened).
        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, 1, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, 1, ClientIp, null)
        ], e.Log.Registros.ToArray());
        Assert.Empty(e.Db.Filas);
    }

    [Fact]
    public async Task FlagOff_Login_WithoutProofForgedForeignOrWithWrongPassword_IsRejected()
    {
        var e = Entorno();
        var ahora = new DateTimeOffset(DateTime.SpecifyKind(Inicio, DateTimeKind.Utc)).ToUnixTimeSeconds();

        // Omitting the field cannot skip the proof, even for a flag-0 user.
        var sinCampo = await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = Pass, idSistema = 1 });
        await AssertRequeridoAsync(sinCampo);

        foreach (var falso in new[]
                 {
                     "",
                     "no-es-un-token",
                     TestJwt.Build(AnaId, idSistema: 1),
                     TestJwt.SignPayload($"{{\"proposito\":\"segundo_factor_completado\",\"sub\":{AnaId},\"jti\":\"abc\",\"iat\":{ahora},\"exp\":{ahora + 300}}}")
                 })
        {
            await AssertRequeridoAsync(await LoginAsync(e, Ana, falso));
        }

        // A proof minted for another flag-0 account is useless for Ana.
        var ajeno = await ComprobanteAsync(e, AuthApiSmokeFactory.SuperAdminCorreo);
        await AssertRequeridoAsync(await LoginAsync(e, Ana, ajeno));

        // Wrong password keeps its 401 and does not spend the proof.
        var comprobante = await ComprobanteAsync(e, Ana);
        var malaClave = await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = "otra", idSistema = 1, segundoFactorToken = comprobante });
        Assert.Equal(HttpStatusCode.Unauthorized, malaClave.StatusCode);
        Assert.Equal(CredencialesInvalidas, (await JsonAsync(malaClave)).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, Ana, comprobante)).StatusCode);

        // The foreign proof still works for its owner (it was never spent by the refusals).
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, AuthApiSmokeFactory.SuperAdminCorreo, ajeno)).StatusCode);
    }

    [Fact]
    public async Task FlagOff_Proof_ExpiresAfterFiveMinutes()
    {
        var e = Entorno();

        var vencido = await ComprobanteAsync(e, Ana);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(300));
        await AssertRequeridoAsync(await LoginAsync(e, Ana, vencido));

        var vigente = await ComprobanteAsync(e, Ana);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(299));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, Ana, vigente)).StatusCode);
    }

    [Fact]
    public async Task FlagOff_WrongPassword_GetsNoProof()
    {
        var e = Entorno();

        var respuesta = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = "otra" });

        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        var cuerpo = await JsonAsync(respuesta);
        Assert.Equal(["status", "message"], cuerpo.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(CredencialesInvalidas, cuerpo.GetProperty("message").GetString());
        Assert.Equal(new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveIncorrecta,
            AnaId, Ana, false, null, ClientIp, null), Assert.Single(e.Log.Registros));
    }

    // ---------- T3b: flag switched on between the proof and the login ----------

    // Native review R1-001/R3-002 of T3: activarDobleFactor commits after validate-credentials read the flag as 0 and the
    // revocation runs before the proof is minted, so the proof survives. POST login reads the flag again with the
    // password: not exactly 0 → a proof minted without second factor is refused (401 SEGUNDO_FACTOR_REQUERIDO, no
    // session, also on a wrong system) and dropped, so it stays useless even if the flag reads 0 again.
    [Fact]
    public async Task FlagSwitchedOnAfterTheProofWasMinted_LoginIsRefused_AndTheProofIsDropped()
    {
        var e = Entorno();
        var comprobante = await ComprobanteAsync(e, Ana);
        var otro = await ComprobanteAsync(e, Ana);
        e.Login.Banderas[AnaId] = true;

        await AssertRequeridoAsync(await LoginAsync(e, Ana, comprobante));
        await AssertRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = Pass, idSistema = 9, segundoFactorToken = otro }));

        e.Login.Banderas[AnaId] = false;
        await AssertRequeridoAsync(await LoginAsync(e, Ana, comprobante));
        await AssertRequeridoAsync(await LoginAsync(e, Ana, otro));

        // Flag still 0: a new proof opens the session as before.
        var vigente = await ComprobanteAsync(e, Ana);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, Ana, vigente)).StatusCode);

        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, 1, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, 9, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, 1, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, 1, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, 1, ClientIp, null)
        ], e.Log.Registros.ToArray());
    }

    // ---------- Flag 1: today's step, whatever the client claims ----------

    [Fact]
    public async Task FlagOn_ValidateCredentials_StartsTheStep_EvenWhenTheClientClaimsOtherwise()
    {
        var e = Entorno();

        var validar = await PostAsync(e, "/api/v1/auth/validate-credentials",
            new { correo = Beto, pass = Pass, dobleFactor = false, segundoFactor = new { requerido = false }, requerido = false });

        Assert.Equal(HttpStatusCode.OK, validar.StatusCode);
        Assert.Equal("no-store", validar.Headers.CacheControl?.ToString());
        var sf = (await JsonAsync(validar)).GetProperty("segundoFactor");
        Assert.Equal(["estado", "expiraEnSegundos", "requerido", "requiereEnrolamiento", "token"],
            sf.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.True(sf.GetProperty("requerido").GetBoolean());
        Assert.Equal(("SIN_ENROLAR", true, 300), (sf.GetProperty("estado").GetString(), sf.GetProperty("requiereEnrolamiento").GetBoolean(),
            sf.GetProperty("expiraEnSegundos").GetInt32()));

        // The pending token is not a proof: login still needs the second factor.
        await AssertRequeridoAsync(await LoginAsync(e, Beto, sf.GetProperty("token").GetString()));
        var estado = await EnviarPasoAsync(e, "GET", "estado", sf.GetProperty("token").GetString()!);
        Assert.Equal(HttpStatusCode.OK, estado.StatusCode);
        await AssertRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Beto, pass = Pass, idSistema = 1 }));
    }

    // ---------- helpers ----------

    private sealed record Contexto(HttpClient Client, SegundoFactorReloj Reloj, SegundoFactorRepositorioMemoria Db, StubLogAccesoRepository Log, LoginConBandera Login);

    private Contexto Entorno()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var db = new SegundoFactorRepositorioMemoria();
        var log = new StubLogAccesoRepository();
        var login = new LoginConBandera();
        var client = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new IpFija(ClientIp));
                services.RemoveAll<ILoginRepository>();
                services.AddSingleton<ILoginRepository>(login);
                services.RemoveAll<ISegundoFactorRepository>();
                services.AddSingleton<ISegundoFactorRepository>(db);
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(reloj);
                services.RemoveAll<ILogAccesoRepository>();
                services.AddSingleton<ILogAccesoRepository>(log);
            });
        }).CreateClient();
        return new Contexto(client, reloj, db, log, login);
    }

    private static async Task<string> ComprobanteAsync(Contexto e, string correo)
    {
        var respuesta = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo, pass = Pass });
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        var sf = (await JsonAsync(respuesta)).GetProperty("segundoFactor");
        Assert.False(sf.GetProperty("requerido").GetBoolean());
        return sf.GetProperty("segundoFactorToken").GetString()!;
    }

    private static Task<HttpResponseMessage> LoginAsync(Contexto e, string correo, string? comprobante)
        => PostAsync(e, "/api/v1/auth/login", new { correo, pass = Pass, idSistema = 1, segundoFactorToken = comprobante });

    private static Task<HttpResponseMessage> PostAsync(Contexto e, string url, object body)
        => e.Client.PostAsJsonAsync(url, body);

    private static async Task<HttpResponseMessage> EnviarPasoAsync(Contexto e, string metodo, string ruta, string paso)
    {
        using var request = new HttpRequestMessage(new HttpMethod(metodo), $"/api/v1/auth/segundoFactor/{ruta}");
        request.Headers.TryAddWithoutValidation("x-segundo-factor-token", paso);
        return await e.Client.SendAsync(request);
    }

    private static async Task AssertRequeridoAsync(HttpResponseMessage respuesta)
    {
        var texto = await respuesta.Content.ReadAsStringAsync();
        Assert.True(respuesta.StatusCode == HttpStatusCode.Unauthorized, $"expected 401, got {(int)respuesta.StatusCode}: {texto}");
        using var doc = JsonDocument.Parse(texto);
        Assert.Equal((401, SegundoFactorRequerido, "SEGUNDO_FACTOR_REQUERIDO"), (doc.RootElement.GetProperty("status").GetInt32(),
            doc.RootElement.GetProperty("message").GetString(), doc.RootElement.GetProperty("codigo").GetString()));
        Assert.DoesNotContain("auth_token", texto);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var texto = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(texto.Length == 0 ? "{}" : texto);
        return doc.RootElement.Clone();
    }

    private sealed class IpFija(string ip) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, siguiente) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
                await siguiente();
            });
            next(app);
        };
    }

    /// <summary>
    /// Login outcomes plus SISU_DOBLEFACTOR, as LoginRepository reports them on validate-credentials and on login: Ana and
    /// the superadmin 0, Beto 1 (<see cref="Banderas"/>, changeable by a test); only system 1 is assigned.
    /// </summary>
    private sealed class LoginConBandera : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository
    {
        internal Dictionary<long, bool> Banderas { get; } = new() { [AnaId] = false, [BetoId] = true, [TestJwt.SuperAdminSisuId] = false };

        private (long Id, bool DobleFactor) Usuario(string correo)
        {
            var id = correo.Trim().ToLowerInvariant() switch
            {
                Beto => BetoId,
                AuthApiSmokeFactory.SuperAdminCorreo => TestJwt.SuperAdminSisuId,
                _ => AnaId
            };
            return (id, Banderas[id]);
        }

        public Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            var (id, dobleFactor) = Usuario(correo);
            var validacion = pass == Pass
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1, ["SIST_NOMBRE"] = "Regulator" }], null, id, correo)
                : new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, id);
            return Task.FromResult(new ValidacionDobleFactorResult(validacion, dobleFactor));
        }

        public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion;

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            var (id, dobleFactor) = Usuario(correo);
            return Task.FromResult<object?>(pass != Pass
                ? new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, CredencialesInvalidas, Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: id)
                : idSistema != 1
                    ? new LoginRepositoryResult(LoginOutcomeKind.InvalidSystem, "Sistema no encontrado para el usuario",
                        Motivo: LoginMotivoFallo.SistemaNoAsignado, SisuIdIntento: id, DobleFactorRequerido: dobleFactor)
                    : new LoginRepositoryResult(LoginOutcomeKind.Success, "OK",
                        new Dictionary<string, object?> { ["SISU_ID"] = id, ["SISU_NOMBRE"] = "Ana", ["SISU_CORREO"] = correo },
                        new Dictionary<string, object> { ["SIST_ID"] = idSistema, ["SIST_NOMBRE"] = "Regulator" },
                        "header.payload.signature", DobleFactorRequerido: dobleFactor));
        }

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
