using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T3 (S6, "Forzar cambio en el próximo login") through the public HTTP contract.
/// A correct password that does not comply with the current policy (unlocked, active account) gets no session, no systems
/// and no second-factor step from validate-credentials: only a short-lived, single-use change token bound to the user and
/// the policy to meet. POST cambioClaveObligatorio takes that token plus the new password and its confirmation, checks the
/// policy (exact validator message, nothing stored), refuses the same password, stores it and spends the token; then the
/// normal flow (second factor included) starts again from validate-credentials with the new password. Wrong passwords
/// and locked accounts keep the generic 401 (L8) and never reach the change. The access log records the requirement
/// (CAMBIO_CLAVE_OBLIGATORIO FALLIDO CLAVE_NO_CUMPLE_POLITICA) and the change (CAMBIO_CLAVE_OBLIGATORIO EXITOSO).
/// </summary>
public sealed class CambioClaveObligatorioContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Ana = "ana@veolia.com";            // second factor off
    private const long AnaId = TestJwt.AdminSisuId;
    private const string Beto = "beto@veolia.com";          // second factor on
    private const long BetoId = TestJwt.NonAdminSisuId;
    private const string Bloqueada = "bloqueada@veolia.com";
    private const long BloqueadaId = 77;
    private const string Sara = AuthApiSmokeFactory.SuperAdminCorreo; // superadmin, second factor off
    private const long SaraId = TestJwt.SuperAdminSisuId;
    private const string ClientIp = "10.4.5.11";
    private const string Ruta = "/api/v1/auth/cambioClaveObligatorio";
    private const string CredencialesInvalidas = "Correo o contraseña inválida";
    private const string Vencido = "El cambio de contraseña venció. Vuelva a ingresar su contraseña.";
    private static readonly string Cumple = TestPasswords.Compliant();
    private static readonly string NoCumple = TestPasswords.LettersOnly(12);
    private static readonly string Nueva = TestPasswords.Compliant(18);
    private static readonly DateTime Inicio = new(2026, 12, 7, 12, 0, 0);

    // ---------- PRESERVE: a compliant password logs in exactly as before ----------

    [Fact]
    public async Task CompliantPassword_ValidateCredentials_IsUnchanged_AndLogsIn()
    {
        var e = Entorno(clave: Cumple);

        var validar = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = Cumple });

        Assert.Equal(HttpStatusCode.OK, validar.StatusCode);
        var cuerpo = await JsonAsync(validar);
        Assert.Equal(["segundoFactor", "sistemas"], Claves(cuerpo));
        var comprobante = cuerpo.GetProperty("segundoFactor").GetProperty("segundoFactorToken").GetString();
        var login = await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = Cumple, idSistema = 1, segundoFactorToken = comprobante });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("header.payload.signature", (await JsonAsync(login)).GetProperty("auth_token").GetString());
        Assert.Equal([new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, 1, ClientIp, null)],
            e.Log.Registros.ToArray());
    }

    // ---------- S6: the forced-change answer ----------

    [Fact]
    public async Task NonCompliantCorrectPassword_GetsTheForcedChange_AndNoSessionSystemsOrProof()
    {
        var e = Entorno(clave: NoCumple);
        e.Politica.Politica = new PoliticaClave(16, MinimoNumeros: 2, MinimoEspeciales: 1, IntentosBloqueo: 4);

        var validar = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = NoCumple });

        Assert.Equal(HttpStatusCode.OK, validar.StatusCode);
        Assert.Equal("no-store", validar.Headers.CacheControl?.ToString());
        var texto = await validar.Content.ReadAsStringAsync();
        Assert.DoesNotContain("auth_token", texto);
        Assert.DoesNotContain("SIST_ID", texto);
        var cuerpo = await JsonAsync(validar);
        Assert.Equal(["cambioClave"], Claves(cuerpo));
        var cambio = cuerpo.GetProperty("cambioClave");
        Assert.Equal(["expiraEnSegundos", "politica", "requerido", "token"], Claves(cambio));
        Assert.True(cambio.GetProperty("requerido").GetBoolean());
        Assert.Equal(300, cambio.GetProperty("expiraEnSegundos").GetInt32());
        var politica = cambio.GetProperty("politica");
        Assert.Equal((16, 2, 1, 4, 10, 72, 1, 10), (politica.GetProperty("longitudMinima").GetInt32(), politica.GetProperty("minimoNumeros").GetInt32(),
            politica.GetProperty("minimoEspeciales").GetInt32(), politica.GetProperty("intentosBloqueo").GetInt32(),
            politica.GetProperty("longitudMinimaPiso").GetInt32(), politica.GetProperty("longitudMinimaTecho").GetInt32(),
            politica.GetProperty("intentosBloqueoMinimo").GetInt32(), politica.GetProperty("intentosBloqueoMaximo").GetInt32()));
        var token = cambio.GetProperty("token").GetString()!;

        // No session: login without a proof, or with the change token as proof, is refused; the token is no session token.
        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = NoCumple, idSistema = 1 }));
        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = NoCumple, idSistema = 1, segundoFactorToken = token }));
        using var protegido = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/politicaClave");
        protegido.Headers.TryAddWithoutValidation("x-access-token", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await e.Client.SendAsync(protegido)).StatusCode);
        using var paso = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/segundoFactor/estado");
        paso.Headers.TryAddWithoutValidation("x-segundo-factor-token", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await e.Client.SendAsync(paso)).StatusCode);

        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.CambioClaveObligatorio, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveNoCumplePolitica, AnaId, Ana, false, null, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, 1, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, 1, ClientIp, null)
        ], e.Log.Registros.ToArray());
        Assert.Empty(e.Usuarios.Cambios);
        Assert.Equal("CAMBIO_CLAVE_OBLIGATORIO", LogAccesoEventos.CambioClaveObligatorio);
        Assert.Equal("Cambio obligatorio de contraseña", LogAccesoEventos.Etiqueta(LogAccesoEventos.CambioClaveObligatorio));
        Assert.Equal("CLAVE_NO_CUMPLE_POLITICA", LogAccesoMotivos.ClaveNoCumplePolitica);
        Assert.Equal("La contraseña no cumple la política", LogAccesoMotivos.Etiqueta(LogAccesoMotivos.ClaveNoCumplePolitica));
    }

    // L8: a wrong password and a locked account (whatever the password) keep exactly the generic 401; never the change.
    [Fact]
    public async Task WrongPasswordAndLockedAccount_KeepTheGenericAnswer_AndNeverReachTheChange()
    {
        var e = Entorno(clave: NoCumple);

        var generica = await RespuestaAsync(e, Ana, TestPasswords.LettersOnly(13));
        var bloqueadaCorrecta = await RespuestaAsync(e, Bloqueada, NoCumple);
        var bloqueadaIncorrecta = await RespuestaAsync(e, Bloqueada, "otra");

        Assert.Equal(HttpStatusCode.Unauthorized, generica.Status);
        Assert.Equal(CredencialesInvalidas, JsonDocument.Parse(generica.Cuerpo).RootElement.GetProperty("message").GetString());
        Assert.Equal(generica, bloqueadaCorrecta);
        Assert.Equal(generica, bloqueadaIncorrecta);
        Assert.DoesNotContain(e.Log.Registros, r => r.Evento == LogAccesoEventos.CambioClaveObligatorio);
        Assert.Empty(e.Politica.Calls);
    }

    // ---------- S6: the change ----------

    // Second factor off: change, then the normal flow with the new password ends in a session. Token single use, bound to
    // its user; the old password stops working.
    [Fact]
    public async Task Change_StoresTheNewPassword_SpendsTheToken_ThenTheNormalFlowLogsIn()
    {
        var e = Entorno(clave: NoCumple);
        var token = await TokenCambioAsync(e, Ana, NoCumple);

        var cambio = await CambiarAsync(e, token, Nueva, Nueva);

        Assert.Equal(HttpStatusCode.OK, cambio.StatusCode);
        Assert.Equal("no-store", cambio.Headers.CacheControl?.ToString());
        var cuerpo = await JsonAsync(cambio);
        Assert.Equal((200, "Contraseña actualizada"), (cuerpo.GetProperty("status").GetInt32(), cuerpo.GetProperty("message").GetString()));
        Assert.Equal([AnaId], e.Usuarios.Cambios.ToArray());
        Assert.Equal(Nueva, e.Claves[AnaId]);
        Assert.Equal(NoCumple, e.Claves[BetoId]);

        // Single use: the same token again is refused and stores nothing.
        await AssertVencidoAsync(await CambiarAsync(e, token, TestPasswords.Compliant(20), TestPasswords.Compliant(20)));
        Assert.Equal(Nueva, e.Claves[AnaId]);

        // The old password is gone; the new one goes through the normal flow to a session.
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = NoCumple })).StatusCode);
        var validar = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = Nueva }));
        Assert.Equal(["segundoFactor", "sistemas"], Claves(validar));
        var comprobante = validar.GetProperty("segundoFactor").GetProperty("segundoFactorToken").GetString();
        var login = await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = Nueva, idSistema = 1, segundoFactorToken = comprobante });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("header.payload.signature", (await JsonAsync(login)).GetProperty("auth_token").GetString());

        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.CambioClaveObligatorio, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveNoCumplePolitica, AnaId, Ana, false, null, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.CambioClaveObligatorio, LogAccesoResultados.Exitoso, null, AnaId, null, false, null, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveIncorrecta, AnaId, Ana, false, null, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, 1, ClientIp, null)
        ], e.Log.Registros.ToArray());
    }

    // Second factor on: after the change, validate-credentials starts the second-factor step as usual and the session still
    // needs its proof.
    [Fact]
    public async Task Change_ThenTheSecondFactorStep_ThenTheSession()
    {
        var e = Entorno(clave: NoCumple);
        var token = await TokenCambioAsync(e, Beto, NoCumple);

        Assert.Equal(HttpStatusCode.OK, (await CambiarAsync(e, token, Nueva, Nueva)).StatusCode);

        var validar = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Beto, pass = Nueva }));
        Assert.Equal(["segundoFactor", "sistemas"], Claves(validar));
        var sf = validar.GetProperty("segundoFactor");
        Assert.True(sf.GetProperty("requerido").GetBoolean());
        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Beto, pass = Nueva, idSistema = 1 }));

        // The step completed (a valid code, as the second-factor routes do) gives the proof that opens the session.
        var sesiones = e.Host.Services.GetRequiredService<SegundoFactorSesiones>();
        var comprobante = sesiones.Completar(sesiones.LeerPaso(sf.GetProperty("token").GetString())!);
        var login = await PostAsync(e, "/api/v1/auth/login", new { correo = Beto, pass = Nueva, idSistema = 1, segundoFactorToken = comprobante });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // The new password must comply with the current policy: exact validator message, nothing stored, token kept.
    [Fact]
    public async Task NewPasswordBreakingThePolicy_GetsTheExactMessage_AndNothingIsStored()
    {
        var e = Entorno(clave: NoCumple);
        var token = await TokenCambioAsync(e, Ana, NoCumple);
        var mala = TestPasswords.WithoutSpecial(10);

        var respuesta = await CambiarAsync(e, token, mala, mala);

        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        var cuerpo = await JsonAsync(respuesta);
        Assert.Equal(400, cuerpo.GetProperty("status").GetInt32());
        Assert.Equal("CLAVE_NO_CUMPLE_POLITICA", cuerpo.GetProperty("codigo").GetString());
        Assert.Equal("La contraseña no cumple la política de seguridad: debe tener al menos 15 caracteres; "
            + "debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número).", cuerpo.GetProperty("message").GetString());
        Assert.Equal(["debe tener al menos 15 caracteres", "debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número)"],
            cuerpo.GetProperty("incumplimientos").EnumerateArray().Select(i => i.GetString()).ToArray());
        Assert.Empty(e.Usuarios.Cambios);
        Assert.Equal(NoCumple, e.Claves[AnaId]);

        // Confirmation mismatch: nothing stored either.
        var distinta = await CambiarAsync(e, token, Nueva, Nueva + "x");
        Assert.Equal(HttpStatusCode.BadRequest, distinta.StatusCode);
        var distintaCuerpo = await JsonAsync(distinta);
        Assert.Equal(("Las contraseñas no coinciden", "CLAVES_NO_COINCIDEN"),
            (distintaCuerpo.GetProperty("message").GetString(), distintaCuerpo.GetProperty("codigo").GetString()));
        Assert.Empty(e.Usuarios.Cambios);

        // The rejections did not spend the token.
        Assert.Equal(HttpStatusCode.OK, (await CambiarAsync(e, token, Nueva, Nueva)).StatusCode);
    }

    // The current password typed again as the new one is refused (here it complies again because the policy was relaxed
    // after the token was issued), nothing is stored and the token is kept.
    [Fact]
    public async Task SamePasswordAgain_IsRefused_AndNothingIsStored()
    {
        var e = Entorno(clave: NoCumple);
        e.Claves[AnaId] = TestPasswords.Compliant(20);
        e.Politica.Politica = PoliticaClave.PorDefecto with { LongitudMinima = 21 };
        var token = await TokenCambioAsync(e, Ana, TestPasswords.Compliant(20));
        e.Politica.Politica = PoliticaClave.PorDefecto;

        var respuesta = await CambiarAsync(e, token, TestPasswords.Compliant(20), TestPasswords.Compliant(20));

        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        var cuerpo = await JsonAsync(respuesta);
        Assert.Equal(("La nueva contraseña debe ser distinta de la actual.", "CLAVE_REPETIDA"),
            (cuerpo.GetProperty("message").GetString(), cuerpo.GetProperty("codigo").GetString()));
        Assert.Empty(e.Usuarios.Cambios);
        Assert.Equal(TestPasswords.Compliant(20), e.Claves[AnaId]);
        Assert.Equal(HttpStatusCode.OK, (await CambiarAsync(e, token, Nueva, Nueva)).StatusCode);
    }

    // Missing, forged, foreign-purpose and expired tokens: 401 CAMBIO_CLAVE_VENCIDO, nothing stored.
    [Fact]
    public async Task WrongOrExpiredToken_Is401_AndNothingIsStored()
    {
        var e = Entorno(clave: NoCumple);
        var ahora = new DateTimeOffset(DateTime.SpecifyKind(Inicio, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var sesiones = e.Host.Services.GetRequiredService<SegundoFactorSesiones>();

        await AssertVencidoAsync(await PostAsync(e, Ruta, new { newPass = Nueva, confirmPass = Nueva }));
        foreach (var falso in new[]
                 {
                     "",
                     "no-es-un-token",
                     TestJwt.Build(AnaId, idSistema: 1),
                     SegundoFactorPrueba.Comprobante(sesiones, AnaId),
                     TestJwt.SignPayload($"{{\"proposito\":\"cambio_clave_obligatorio\",\"sub\":{AnaId},\"jti\":\"abc\",\"iat\":{ahora},\"exp\":{ahora + 300}}}")
                 })
        {
            await AssertVencidoAsync(await CambiarAsync(e, falso, Nueva, Nueva));
        }

        var token = await TokenCambioAsync(e, Ana, NoCumple);
        e.Reloj.Avanzar(TimeSpan.FromMinutes(5));
        await AssertVencidoAsync(await CambiarAsync(e, token, Nueva, Nueva));

        Assert.Empty(e.Usuarios.Cambios);
        Assert.Equal(NoCumple, e.Claves[AnaId]);
        Assert.DoesNotContain(e.Log.Registros, r => r.Resultado == LogAccesoResultados.Exitoso);
    }

    // ---------- superadmin mode ----------

    [Fact]
    public async Task SuperAdmin_IsForcedToo_ThenGetsTheControlModeWithTheNewPassword()
    {
        var e = Entorno(clave: NoCumple);

        var forzado = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Sara, pass = NoCumple }));
        Assert.Equal(["cambioClave"], Claves(forzado));
        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login",
            new { correo = Sara, pass = NoCumple, idSistema = AuthJwt.IdSistemaSuperAdmin }));

        Assert.Equal(HttpStatusCode.OK, (await CambiarAsync(e, forzado.GetProperty("cambioClave").GetProperty("token").GetString(), Nueva, Nueva)).StatusCode);
        Assert.Equal([SaraId], e.Usuarios.Cambios.ToArray());

        var validar = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Sara, pass = Nueva }));
        Assert.Contains(validar.GetProperty("sistemas").EnumerateArray(), s => s.GetProperty("SIST_ID").GetInt32() == AuthJwt.IdSistemaSuperAdmin);
        var comprobante = validar.GetProperty("segundoFactor").GetProperty("segundoFactorToken").GetString();
        var login = await PostAsync(e, "/api/v1/auth/login",
            new { correo = Sara, pass = Nueva, idSistema = AuthJwt.IdSistemaSuperAdmin, segundoFactorToken = comprobante });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True((await JsonAsync(login)).GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
    }

    // ---------- L9: the policy cannot be read at login ----------

    // The check runs against the most lenient policy (10 characters, no counts): a password of 10+ characters goes on as
    // usual, a shorter one is forced to change with that policy shown.
    [Fact]
    public async Task PolicyReadFails_ChecksAgainstTheMostLenientPolicy()
    {
        var corta = TestPasswords.LettersOnly(9);
        var e = Entorno(clave: TestPasswords.LettersOnly(10), politicaQueFalla: true);
        e.Claves[BetoId] = corta;

        var normal = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = TestPasswords.LettersOnly(10) }));
        var forzado = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Beto, pass = corta }));

        Assert.Equal(["segundoFactor", "sistemas"], Claves(normal));
        Assert.Equal(["cambioClave"], Claves(forzado));
        var politica = forzado.GetProperty("cambioClave").GetProperty("politica");
        Assert.Equal((10, 0, 0, 10), (politica.GetProperty("longitudMinima").GetInt32(), politica.GetProperty("minimoNumeros").GetInt32(),
            politica.GetProperty("minimoEspeciales").GetInt32(), politica.GetProperty("intentosBloqueo").GetInt32()));
    }

    // ---------- helpers ----------

    private sealed record Contexto(HttpClient Client, WebApplicationFactory<Program> Host, SegundoFactorReloj Reloj, StubLogAccesoRepository Log,
        ConcurrentDictionary<long, string> Claves, UsuariosConClave Usuarios, StubPoliticaClaveRepository Politica);

    private Contexto Entorno(string clave, bool politicaQueFalla = false)
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var log = new StubLogAccesoRepository();
        var claves = new ConcurrentDictionary<long, string> { [AnaId] = clave, [BetoId] = clave, [BloqueadaId] = clave, [SaraId] = clave };
        var usuarios = new UsuariosConClave(claves);
        var politica = new StubPoliticaClaveRepository();
        var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new IpFija(ClientIp));
                services.RemoveAll<ILoginRepository>();
                services.AddSingleton<ILoginRepository>(new LoginConClave(claves));
                services.RemoveAll<IUsuariosRepository>();
                services.AddSingleton<IUsuariosRepository>(usuarios);
                services.RemoveAll<ISegundoFactorRepository>();
                services.AddSingleton<ISegundoFactorRepository>(new SegundoFactorRepositorioMemoria());
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(reloj);
                services.RemoveAll<ILogAccesoRepository>();
                services.AddSingleton<ILogAccesoRepository>(log);
                services.RemoveAll<IPoliticaClaveRepository>();
                services.AddSingleton<IPoliticaClaveRepository>(politicaQueFalla ? new PoliticaQueFalla() : politica);
            });
        });
        return new Contexto(host.CreateClient(), host, reloj, log, claves, usuarios, politica);
    }

    private static async Task<string> TokenCambioAsync(Contexto e, string correo, string pass)
    {
        var respuesta = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo, pass });
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        return (await JsonAsync(respuesta)).GetProperty("cambioClave").GetProperty("token").GetString()!;
    }

    private static Task<HttpResponseMessage> CambiarAsync(Contexto e, string? token, string newPass, string confirmPass)
        => PostAsync(e, Ruta, new { cambioClaveToken = token, newPass, confirmPass });

    private static Task<HttpResponseMessage> PostAsync(Contexto e, string url, object body) => e.Client.PostAsJsonAsync(url, body);

    private static async Task<(HttpStatusCode Status, string Cuerpo)> RespuestaAsync(Contexto e, string correo, string pass)
    {
        var respuesta = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo, pass });
        return (respuesta.StatusCode, await respuesta.Content.ReadAsStringAsync());
    }

    private static async Task AssertVencidoAsync(HttpResponseMessage respuesta)
    {
        var texto = await respuesta.Content.ReadAsStringAsync();
        Assert.True(respuesta.StatusCode == HttpStatusCode.Unauthorized, $"expected 401, got {(int)respuesta.StatusCode}: {texto}");
        using var doc = JsonDocument.Parse(texto);
        Assert.Equal((401, Vencido, "CAMBIO_CLAVE_VENCIDO"), (doc.RootElement.GetProperty("status").GetInt32(),
            doc.RootElement.GetProperty("message").GetString(), doc.RootElement.GetProperty("codigo").GetString()));
    }

    private static async Task AssertSegundoFactorRequeridoAsync(HttpResponseMessage respuesta)
    {
        var texto = await respuesta.Content.ReadAsStringAsync();
        Assert.True(respuesta.StatusCode == HttpStatusCode.Unauthorized, $"expected 401, got {(int)respuesta.StatusCode}: {texto}");
        Assert.Equal("SEGUNDO_FACTOR_REQUERIDO", JsonDocument.Parse(texto).RootElement.GetProperty("codigo").GetString());
        Assert.DoesNotContain("auth_token", texto);
    }

    private static string[] Claves(JsonElement objeto)
        => objeto.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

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

    private sealed class PoliticaQueFalla : IPoliticaClaveRepository
    {
        public Task<PoliticaClave> GetAsync(CancellationToken cancellationToken) => throw SuperAdminRepositoryFailClosedTests.MakeOra(3135);

        public Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>
    /// The password check of LoginRepository over a shared store (plain values, test only): Ana, Beto (second factor on),
    /// the superadmin and a locked account; only system 1 is assigned.
    /// </summary>
    private sealed class LoginConClave(ConcurrentDictionary<long, string> claves)
        : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository, ILoginModoSuperAdminRepository
    {
        private static (long Id, bool DobleFactor) Usuario(string correo) => correo.Trim().ToLowerInvariant() switch
        {
            Beto => (BetoId, true),
            Bloqueada => (BloqueadaId, false),
            Sara => (SaraId, false),
            _ => (AnaId, false)
        };

        private LoginRepositoryResult Validar(string correo, string pass)
        {
            var (id, dobleFactor) = Usuario(correo);
            return id == BloqueadaId
                ? new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, CredencialesInvalidas, Motivo: LoginMotivoFallo.CuentaBloqueada, SisuIdIntento: id)
                : pass != claves[id]
                    ? new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, CredencialesInvalidas, Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: id)
                    : new LoginRepositoryResult(LoginOutcomeKind.Success, "OK",
                        new Dictionary<string, object?> { ["SISU_ID"] = id, ["SISU_NOMBRE"] = "Ana", ["SISU_CORREO"] = correo },
                        SisuIdIntento: id, DobleFactorRequerido: dobleFactor);
        }

        public Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            var r = Validar(correo, pass);
            var validacion = r.Kind == LoginOutcomeKind.Success
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1, ["SIST_NOMBRE"] = "Regulator" }], null, r.SisuIdIntento, correo)
                : new ValidacionCredencialesResult(null, r.Motivo, r.SisuIdIntento);
            return Task.FromResult(new ValidacionDobleFactorResult(validacion, r.DobleFactorRequerido));
        }

        public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion;

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            var r = Validar(correo, pass);
            return Task.FromResult<object?>(r.Kind != LoginOutcomeKind.Success ? r
                : idSistema != 1
                    ? new LoginRepositoryResult(LoginOutcomeKind.InvalidSystem, "Sistema no encontrado para el usuario",
                        Motivo: LoginMotivoFallo.SistemaNoAsignado, SisuIdIntento: r.SisuIdIntento, DobleFactorRequerido: r.DobleFactorRequerido)
                    : r with { Sistema = new Dictionary<string, object> { ["SIST_ID"] = idSistema, ["SIST_NOMBRE"] = "Regulator" }, AuthToken = "header.payload.signature" });
        }

        public Task<LoginRepositoryResult> ValidarUsuarioAsync(string correo, string pass, CancellationToken cancellationToken) => Task.FromResult(Validar(correo, pass));

        public Task<bool> CorreoDelUsuarioAsync(long sisuId, string correo, CancellationToken cancellationToken) => Task.FromResult(Usuario(correo).Id == sisuId);

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    /// <summary>The forced change over the same store: same password refused, token claimed before the write.</summary>
    internal sealed class UsuariosConClave(ConcurrentDictionary<long, string> claves) : IUsuariosRepository
    {
        internal ConcurrentQueue<long> Cambios { get; } = new();

        public Task<CambioClaveObligatorioResultado> CambiarClaveObligatoriaAsync(long sisuId, string newPass, Func<bool> reclamarCambio, CancellationToken cancellationToken)
        {
            if (!claves.TryGetValue(sisuId, out var actual))
            {
                return Task.FromResult(CambioClaveObligatorioResultado.UsuarioNoEncontrado);
            }

            if (actual == newPass)
            {
                return Task.FromResult(CambioClaveObligatorioResultado.ClaveRepetida);
            }

            if (!reclamarCambio())
            {
                return Task.FromResult(CambioClaveObligatorioResultado.CambioNoVigente);
            }

            claves[sisuId] = newPass;
            Cambios.Enqueue(sisuId);
            return Task.FromResult(CambioClaveObligatorioResultado.Cambiada);
        }

        public Task<(int Status, string Response, string Msg)> SetChangePassAsync(long sisuId, string oldPass, string newPass, string confirmPass, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetAllUsersAsync(bool marcarProtegidos, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<UserMutationRepositoryResult> RegistroAsync(string nombre, string apellido, string correo, string password, int estado, long actorSisuId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<UserMutationRepositoryResult> UpdateUsuarioAsync(long id, string nombre, string apellido, string correo, int estado, long actorSisuId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetUserByIdAsync(long id, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task ResetPassAsync(long id, string newPass, long actorSisuId, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
