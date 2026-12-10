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
/// T3b (L10): an account with the second factor on gets the normal second-factor step and only a valid code (first
/// enrolment code, login code or recovery code) yields the change token, instead of the proof; the change uses the same
/// policy-read fallback as validate-credentials; the token is spent only when the password is stored, and a retry after a
/// lost answer succeeds without writing again; POST login re-checks the policy, so a proof issued before a tightening opens
/// no session.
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

    // ---------- T3b (L10 item 1): second factor on ----------

    // The non-compliant password of an account with the second factor on gets exactly the normal second-factor step: no change
    // token, so a holder of the password alone cannot rotate it. A wrong code gives nothing either.
    [Fact]
    public async Task SecondFactorOn_NonCompliantPassword_GetsTheNormalStep_AndNoChangeTokenWithoutAValidCode()
    {
        var e = Entorno(clave: NoCumple);

        var validar = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Beto, pass = NoCumple });

        Assert.Equal(HttpStatusCode.OK, validar.StatusCode);
        var texto = await validar.Content.ReadAsStringAsync();
        Assert.DoesNotContain("cambioClave", texto);
        var cuerpo = await JsonAsync(validar);
        Assert.Equal(["segundoFactor", "sistemas"], Claves(cuerpo));
        var sf = cuerpo.GetProperty("segundoFactor");
        Assert.Equal(["estado", "expiraEnSegundos", "requerido", "requiereEnrolamiento", "token"], Claves(sf));
        Assert.True(sf.GetProperty("requiereEnrolamiento").GetBoolean());
        var paso = sf.GetProperty("token").GetString()!;

        // The step token is no change token, and a wrong first code yields neither a change token nor a proof.
        await AssertVencidoAsync(await CambiarAsync(e, paso, Nueva, Nueva));
        var clave = (await JsonAsync(await PasoAsync(e, "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;
        var malo = await PasoAsync(e, "enrolamiento/confirmar", paso, new { codigoSecreto = Otro(Codigo(clave, e.Reloj)) });
        Assert.Equal(HttpStatusCode.BadRequest, malo.StatusCode);
        var maloTexto = await malo.Content.ReadAsStringAsync();
        Assert.DoesNotContain("cambioClave", maloTexto);
        Assert.DoesNotContain("segundoFactorToken", maloTexto);
        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Beto, pass = NoCumple, idSistema = 1 }));

        Assert.Empty(e.Usuarios.Cambios);
        Assert.Equal(NoCumple, e.Claves[BetoId]);
        Assert.Contains(new RegistroAcceso(LogAccesoEventos.CambioClaveObligatorio, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveNoCumplePolitica,
            BetoId, Beto, false, null, ClientIp, null), e.Log.Registros);
        Assert.DoesNotContain(e.Log.Registros, r => r.Evento == LogAccesoEventos.CambioClaveObligatorio && r.Resultado == LogAccesoResultados.Exitoso);
    }

    // The first valid code (enrolment) answers the recovery codes plus the change token instead of the proof; the change then
    // works and the normal flow (step, code, proof, session) follows with the new password.
    [Fact]
    public async Task SecondFactorOn_AfterAValidCode_GetsTheChangeTokenInsteadOfTheProof_ThenChanges_ThenTheSession()
    {
        var e = Entorno(clave: NoCumple);
        var paso = (await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Beto, pass = NoCumple })))
            .GetProperty("segundoFactor").GetProperty("token").GetString()!;
        var clave = (await JsonAsync(await PasoAsync(e, "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;

        var confirmar = await PasoAsync(e, "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) });

        Assert.Equal(HttpStatusCode.OK, confirmar.StatusCode);
        Assert.Equal("no-store", confirmar.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("segundoFactorToken", await confirmar.Content.ReadAsStringAsync());
        var cuerpo = await JsonAsync(confirmar);
        Assert.Equal(["cambioClave", "codigosRecuperacion"], Claves(cuerpo));
        Assert.Equal(10, cuerpo.GetProperty("codigosRecuperacion").GetArrayLength());
        var cambio = cuerpo.GetProperty("cambioClave");
        Assert.Equal(["expiraEnSegundos", "politica", "requerido", "token"], Claves(cambio));
        Assert.Equal(300, cambio.GetProperty("expiraEnSegundos").GetInt32());
        Assert.Equal(15, cambio.GetProperty("politica").GetProperty("longitudMinima").GetInt32());
        // The step is spent: it gives nothing more.
        Assert.Equal(HttpStatusCode.Unauthorized, (await PasoAsync(e, "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await CambiarAsync(e, cambio.GetProperty("token").GetString(), Nueva, Nueva)).StatusCode);
        Assert.Equal(Nueva, e.Claves[BetoId]);

        var validar = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Beto, pass = Nueva }));
        Assert.Equal(["segundoFactor", "sistemas"], Claves(validar));
        var nuevoPaso = validar.GetProperty("segundoFactor").GetProperty("token").GetString()!;
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30)); // the next code of the app (the previous one was already used)
        var verificar = await JsonAsync(await PasoAsync(e, "verificar", nuevoPaso, new { codigoSecreto = Codigo(clave, e.Reloj) }));
        Assert.Equal(["expiraEnSegundos", "segundoFactorToken"], Claves(verificar));
        var login = await PostAsync(e, "/api/v1/auth/login",
            new { correo = Beto, pass = Nueva, idSistema = 1, segundoFactorToken = verificar.GetProperty("segundoFactorToken").GetString() });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // An enrolled account: the login code and the recovery code also answer the change token instead of the proof (the
    // recovery code keeps its remaining count). PRESERVE: with a compliant password the same codes give the proof.
    [Fact]
    public async Task SecondFactorOn_LoginCodeOrRecoveryCode_GiveTheChangeToken_WhenThePasswordNoLongerComplies()
    {
        var e = Entorno(clave: Cumple);
        var paso = (await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Beto, pass = Cumple })))
            .GetProperty("segundoFactor").GetProperty("token").GetString()!;
        var clave = (await JsonAsync(await PasoAsync(e, "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;
        var activado = await JsonAsync(await PasoAsync(e, "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) }));
        Assert.Equal(["codigosRecuperacion", "expiraEnSegundos", "segundoFactorToken"], Claves(activado));
        var recuperacion = activado.GetProperty("codigosRecuperacion")[0].GetString()!;

        e.Politica.Politica = PoliticaClave.PorDefecto with { LongitudMinima = 40 };
        var activo = (await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Beto, pass = Cumple }))).GetProperty("segundoFactor");
        Assert.False(activo.GetProperty("requiereEnrolamiento").GetBoolean());
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var porCodigo = await PasoAsync(e, "verificar", activo.GetProperty("token").GetString(), new { codigoSecreto = Codigo(clave, e.Reloj) });
        Assert.Equal(HttpStatusCode.OK, porCodigo.StatusCode);
        var porCodigoCuerpo = await JsonAsync(porCodigo);
        Assert.Equal(["cambioClave"], Claves(porCodigoCuerpo));
        Assert.Equal(40, porCodigoCuerpo.GetProperty("cambioClave").GetProperty("politica").GetProperty("longitudMinima").GetInt32());

        var otroPaso = (await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Beto, pass = Cumple })))
            .GetProperty("segundoFactor").GetProperty("token").GetString();
        var porRecuperacion = await JsonAsync(await PasoAsync(e, "recuperacion", otroPaso, new { codigoSecreto = recuperacion }));
        Assert.Equal(["cambioClave", "codigosRecuperacionRestantes"], Claves(porRecuperacion));
        Assert.Equal(9, porRecuperacion.GetProperty("codigosRecuperacionRestantes").GetInt32());

        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Beto, pass = Cumple, idSistema = 1 }));
        Assert.Empty(e.Usuarios.Cambios);
    }

    // ---------- T3b (L10 items 2, 3): the change itself ----------

    // Item 2: the change reads the policy like validate-credentials: during an outage it checks the most lenient policy
    // instead of failing.
    [Fact]
    public async Task Change_DuringAPolicyReadOutage_ChecksTheMostLenientPolicy_InsteadOfFailing()
    {
        var e = Entorno(clave: NoCumple);
        var token = await TokenCambioAsync(e, Ana, NoCumple);
        e.Falla.Activa = true;

        var corta = await CambiarAsync(e, token, TestPasswords.LettersOnly(9), TestPasswords.LettersOnly(9));
        Assert.Equal(HttpStatusCode.BadRequest, corta.StatusCode);
        Assert.Equal("La contraseña no cumple la política de seguridad: debe tener al menos 10 caracteres.",
            (await JsonAsync(corta)).GetProperty("message").GetString());

        Assert.Equal(HttpStatusCode.OK, (await CambiarAsync(e, token, TestPasswords.LettersOnly(11), TestPasswords.LettersOnly(11))).StatusCode);
        Assert.Equal(TestPasswords.LettersOnly(11), e.Claves[AnaId]);
    }

    // Item 3: a write that fails gives the token back, so the user retries in the same step.
    [Fact]
    public async Task Change_WriteFails_TheTokenStaysUsable()
    {
        var e = Entorno(clave: NoCumple);
        var token = await TokenCambioAsync(e, Ana, NoCumple);
        e.Usuarios.FallarSinEscribir = true;

        var fallo = await CambiarAsync(e, token, Nueva, Nueva);

        Assert.True((int)fallo.StatusCode >= 500, $"got {(int)fallo.StatusCode}");
        Assert.Equal(NoCumple, e.Claves[AnaId]);
        Assert.Equal(HttpStatusCode.OK, (await CambiarAsync(e, token, Nueva, Nueva)).StatusCode);
        Assert.Equal(Nueva, e.Claves[AnaId]);
    }

    // Item 3: the change was stored but its answer was lost (or the commit reported an error after storing it): the same
    // request again succeeds without writing twice, so the user is never sent back to type the old password (which would
    // count as a wrong password). Another password with the spent token is still refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Change_StoredButTheAnswerLost_TheSameRequestAgainSucceeds_WithoutWritingTwice(bool errorTrasEscribir)
    {
        var e = Entorno(clave: NoCumple);
        var token = await TokenCambioAsync(e, Ana, NoCumple);
        e.Usuarios.FallarTrasEscribir = errorTrasEscribir;

        var primero = await CambiarAsync(e, token, Nueva, Nueva);
        Assert.Equal(errorTrasEscribir, (int)primero.StatusCode >= 500);
        Assert.Equal(Nueva, e.Claves[AnaId]);

        var reintento = await CambiarAsync(e, token, Nueva, Nueva);

        Assert.Equal(HttpStatusCode.OK, reintento.StatusCode);
        var cuerpo = await JsonAsync(reintento);
        Assert.Equal((200, "Contraseña actualizada"), (cuerpo.GetProperty("status").GetInt32(), cuerpo.GetProperty("message").GetString()));
        Assert.Equal([AnaId], e.Usuarios.Cambios.ToArray());
        await AssertVencidoAsync(await CambiarAsync(e, token, TestPasswords.Compliant(20), TestPasswords.Compliant(20)));
        Assert.Equal(Nueva, e.Claves[AnaId]);

        Assert.Equal(["segundoFactor", "sistemas"], Claves(await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = Nueva }))));
        Assert.DoesNotContain(e.Log.Registros, r => r.Evento == LogAccesoEventos.Login && r.Resultado == LogAccesoResultados.Fallido);
    }

    // T3c (L11 item 1): a write that failed before storing (rolled back) leaves no replay mark: the current password typed
    // next is the plain 400 CLAVE_REPETIDA, never a 200 that would claim a change that did not happen; the token stays usable.
    [Fact]
    public async Task Change_WriteRolledBack_ThenTheCurrentPassword_Is400ClaveRepetida_NotA200()
    {
        var e = Entorno(clave: NoCumple);
        var actual = TestPasswords.Compliant(20);
        e.Claves[AnaId] = actual;
        e.Politica.Politica = PoliticaClave.PorDefecto with { LongitudMinima = 21 };
        var token = await TokenCambioAsync(e, Ana, actual);
        e.Politica.Politica = PoliticaClave.PorDefecto;
        e.Usuarios.FallarSinEscribir = true;

        var fallo = await CambiarAsync(e, token, Nueva, Nueva);
        Assert.True((int)fallo.StatusCode >= 500, $"got {(int)fallo.StatusCode}");

        var repetida = await CambiarAsync(e, token, actual, actual);

        Assert.Equal(HttpStatusCode.BadRequest, repetida.StatusCode);
        var cuerpo = await JsonAsync(repetida);
        Assert.Equal((400, "La nueva contraseña debe ser distinta de la actual.", "CLAVE_REPETIDA"),
            (cuerpo.GetProperty("status").GetInt32(), cuerpo.GetProperty("message").GetString(), cuerpo.GetProperty("codigo").GetString()));
        Assert.Empty(e.Usuarios.Cambios);
        Assert.Equal(actual, e.Claves[AnaId]);
        Assert.DoesNotContain(e.Log.Registros, r => r.Resultado == LogAccesoResultados.Exitoso);
        Assert.Equal(HttpStatusCode.OK, (await CambiarAsync(e, token, Nueva, Nueva)).StatusCode);
        Assert.Equal(Nueva, e.Claves[AnaId]);
    }

    // T3c (L11 item 2): the commit reported an error after storing (ambiguous): the token is not given back, so another
    // password is refused (401, nothing written); only the identical request gets the 200, idempotently (no second write).
    [Fact]
    public async Task Change_AmbiguousFailureAfterTheWrite_AnotherPasswordIsRefused_TheSameRequestIsIdempotent()
    {
        var e = Entorno(clave: NoCumple);
        var token = await TokenCambioAsync(e, Ana, NoCumple);
        e.Usuarios.FallarTrasEscribir = true;
        var otra = TestPasswords.Compliant(20);

        var fallo = await CambiarAsync(e, token, Nueva, Nueva);
        Assert.True((int)fallo.StatusCode >= 500, $"got {(int)fallo.StatusCode}");
        Assert.Equal(Nueva, e.Claves[AnaId]);

        await AssertVencidoAsync(await CambiarAsync(e, token, otra, otra));
        Assert.Equal(Nueva, e.Claves[AnaId]);
        Assert.Equal([AnaId], e.Usuarios.Cambios.ToArray());

        foreach (var _ in new[] { 1, 2 })
        {
            var replay = await CambiarAsync(e, token, Nueva, Nueva);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            var cuerpo = await JsonAsync(replay);
            Assert.Equal((200, "Contraseña actualizada"), (cuerpo.GetProperty("status").GetInt32(), cuerpo.GetProperty("message").GetString()));
        }

        Assert.Equal([AnaId], e.Usuarios.Cambios.ToArray());
        Assert.Equal(Nueva, e.Claves[AnaId]);
        await AssertVencidoAsync(await CambiarAsync(e, token, otra, otra));
        Assert.Equal(Nueva, e.Claves[AnaId]);
    }

    // ---------- T3b (L10 item 7): POST login re-checks the policy ----------

    // A proof minted while the password complied, then the policy tightened: no session (normal system or superadmin mode);
    // the proof is dropped and the access log says why. The answer is SEGUNDO_FACTOR_REQUERIDO, so the screen goes back to
    // the password, whose validate-credentials then asks for the change.
    [Fact]
    public async Task Login_WithAProofIssuedBeforeThePolicyTightened_OpensNoSession_AndDropsTheProof()
    {
        var e = Entorno(clave: Cumple);
        var comprobante = (await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = Cumple })))
            .GetProperty("segundoFactor").GetProperty("segundoFactorToken").GetString();
        var comprobanteSara = (await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Sara, pass = Cumple })))
            .GetProperty("segundoFactor").GetProperty("segundoFactorToken").GetString();
        e.Politica.Politica = PoliticaClave.PorDefecto with { LongitudMinima = 40 };

        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = Cumple, idSistema = 1, segundoFactorToken = comprobante }));
        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login",
            new { correo = Sara, pass = Cumple, idSistema = AuthJwt.IdSistemaSuperAdmin, segundoFactorToken = comprobanteSara }));

        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveNoCumplePolitica, AnaId, Ana, false, 1, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveNoCumplePolitica, SaraId, Sara, false, null, ClientIp, null)
        ], e.Log.Registros.ToArray());
        e.Politica.Politica = PoliticaClave.PorDefecto;
        await AssertSegundoFactorRequeridoAsync(await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = Cumple, idSistema = 1, segundoFactorToken = comprobante }));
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
        e.Claves[AnaId] = corta;

        var normal = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Sara, pass = TestPasswords.LettersOnly(10) }));
        var forzado = await JsonAsync(await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = corta }));

        Assert.Equal(["segundoFactor", "sistemas"], Claves(normal));
        Assert.Equal(["cambioClave"], Claves(forzado));
        var politica = forzado.GetProperty("cambioClave").GetProperty("politica");
        Assert.Equal((10, 0, 0, 10), (politica.GetProperty("longitudMinima").GetInt32(), politica.GetProperty("minimoNumeros").GetInt32(),
            politica.GetProperty("minimoEspeciales").GetInt32(), politica.GetProperty("intentosBloqueo").GetInt32()));
    }

    // ---------- helpers ----------

    private sealed record Contexto(HttpClient Client, WebApplicationFactory<Program> Host, SegundoFactorReloj Reloj, StubLogAccesoRepository Log,
        ConcurrentDictionary<long, string> Claves, UsuariosConClave Usuarios, StubPoliticaClaveRepository Politica, PoliticaConFalla Falla);

    private Contexto Entorno(string clave, bool politicaQueFalla = false)
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var log = new StubLogAccesoRepository();
        var claves = new ConcurrentDictionary<long, string> { [AnaId] = clave, [BetoId] = clave, [BloqueadaId] = clave, [SaraId] = clave };
        var usuarios = new UsuariosConClave(claves);
        var politica = new StubPoliticaClaveRepository();
        var falla = new PoliticaConFalla(politica) { Activa = politicaQueFalla };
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
                services.AddSingleton<IPoliticaClaveRepository>(falla);
            });
        });
        return new Contexto(host.CreateClient(), host, reloj, log, claves, usuarios, politica, falla);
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

    // A POST to a second-factor step with its pending token.
    private static async Task<HttpResponseMessage> PasoAsync(Contexto e, string ruta, string? paso, object? cuerpo = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/auth/segundoFactor/{ruta}") { Content = JsonContent.Create(cuerpo ?? new { }) };
        request.Headers.TryAddWithoutValidation(SegundoFactorController.CabeceraPaso, paso);
        return await e.Client.SendAsync(request);
    }

    private static string Codigo(string claveBase32, SegundoFactorReloj reloj)
        => Totp.Generar(Base32Decodificar(claveBase32), Totp.Paso(reloj.GetUtcNow()));

    private static string Otro(string codigo) => ((int.Parse(codigo) + 1) % 1_000_000).ToString("D6");

    private static byte[] Base32Decodificar(string texto)
    {
        const string alfabeto = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in texto)
        {
            buffer = (buffer << 5) | alfabeto.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }

        return bytes.ToArray();
    }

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

    /// <summary>The stub policy, or an Oracle connection error while <see cref="Activa"/> (an outage).</summary>
    internal sealed class PoliticaConFalla(StubPoliticaClaveRepository politica) : IPoliticaClaveRepository
    {
        private volatile bool activa;

        internal bool Activa
        {
            get => activa;
            set => activa = value;
        }

        public Task<PoliticaClave> GetAsync(CancellationToken cancellationToken)
            => activa ? throw SuperAdminRepositoryFailClosedTests.MakeOra(3135) : politica.GetAsync(cancellationToken);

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

    /// <summary>
    /// The forced change over the same store: same password refused, token claimed before the write. T3b: the next write can
    /// fail before storing (<see cref="FallarSinEscribir"/>, rolled back) or after storing (<see cref="FallarTrasEscribir"/>,
    /// a commit that reports an error after it took effect). T3c: the commit signal comes right before storing, as in
    /// UsuariosRepository.
    /// </summary>
    internal sealed class UsuariosConClave(ConcurrentDictionary<long, string> claves) : IUsuariosRepository
    {
        internal ConcurrentQueue<long> Cambios { get; } = new();
        internal bool FallarSinEscribir { get; set; }
        internal bool FallarTrasEscribir { get; set; }

        public Task<CambioClaveObligatorioResultado> CambiarClaveObligatoriaAsync(long sisuId, string newPass, Func<bool> reclamarCambio, Action alConfirmar,
            CancellationToken cancellationToken)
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

            if (FallarSinEscribir)
            {
                FallarSinEscribir = false;
                throw SuperAdminRepositoryFailClosedTests.MakeOra(3135);
            }

            alConfirmar();
            claves[sisuId] = newPass;
            Cambios.Enqueue(sisuId);
            if (FallarTrasEscribir)
            {
                FallarTrasEscribir = false;
                throw SuperAdminRepositoryFailClosedTests.MakeOra(3135);
            }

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
