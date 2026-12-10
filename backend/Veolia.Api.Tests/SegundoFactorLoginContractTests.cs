using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T4 (S3, S5, S6, S7; RF-F3-4, RF-F3-5, RF-F4-4): the second factor is mandatory for
/// every user and there is no trusted device. Correct password → short-lived single-purpose pending token →
/// forced enrolment (QR key + first code → 10 recovery codes once) or code / recovery code → single-use proof
/// bound to the user and the attempt → session token from POST login. Covers lockout messages, expired / forged /
/// replayed pending and proof tokens, pending and proof tokens refused as session tokens on every protected
/// endpoint, RF-F4-4 access-log events and the superadmin flow. All through the public HTTP contract.
/// </summary>
public sealed class SegundoFactorLoginContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Base = "/api/v1/auth/segundoFactor";
    private const string Cabecera = "x-segundo-factor-token";
    private const string Ana = "ana@veolia.com";
    private const long AnaId = TestJwt.AdminSisuId;
    private const string ClientIp = "10.4.5.6";
    private const string UserAgent = "VeoliaTest/2FA";
    private const string CredencialesInvalidas = "Correo o contraseña inválida";
    private const string PasoVencido = "La verificación venció. Vuelva a ingresar su contraseña.";
    private const string SegundoFactorRequerido = "Complete la verificación en dos pasos para iniciar sesión.";
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly DateTime Inicio = new(2026, 11, 27, 12, 0, 0);

    private static readonly string[] RutasPaso =
    [
        "GET estado", "POST enrolamiento/iniciar", "POST enrolamiento/confirmar", "POST verificar", "POST recuperacion"
    ];

    // ---------- Forced enrolment (S3): password → QR key → first code → recovery codes once → session ----------

    [Fact]
    public async Task Enrolment_FirstLogin_ShowsKeyThenTenCodesOnce_ThenSession()
    {
        var e = Entorno();

        var (validar, cuerpo) = await ValidarAsync(e, Ana);
        Assert.Equal(HttpStatusCode.OK, validar.StatusCode);
        Assert.Equal("no-store", validar.Headers.CacheControl?.ToString());
        Assert.Equal(1, cuerpo.GetProperty("sistemas")[0].GetProperty("SIST_ID").GetInt32());
        var sf = cuerpo.GetProperty("segundoFactor");
        Assert.Equal(("SIN_ENROLAR", true, 300), (sf.GetProperty("estado").GetString(), sf.GetProperty("requiereEnrolamiento").GetBoolean(),
            sf.GetProperty("expiraEnSegundos").GetInt32()));
        var paso = sf.GetProperty("token").GetString()!;

        var estado = await EnviarAsync(e, "GET", "estado", paso);
        Assert.Equal(HttpStatusCode.OK, estado.StatusCode);
        var estadoJson = await JsonAsync(estado);
        Assert.Equal(("SIN_ENROLAR", true), (estadoJson.GetProperty("estado").GetString(), estadoJson.GetProperty("requiereEnrolamiento").GetBoolean()));

        var iniciar = await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso);
        Assert.Equal(HttpStatusCode.OK, iniciar.StatusCode);
        Assert.Equal("no-store", iniciar.Headers.CacheControl?.ToString());
        var iniciarJson = await JsonAsync(iniciar);
        var clave = iniciarJson.GetProperty("claveManual").GetString()!;
        Assert.Equal(32, clave.Length);
        Assert.Equal($"otpauth://totp/Veolia:{Ana}?secret={clave}&issuer=Veolia&algorithm=SHA1&digits=6&period=30",
            iniciarJson.GetProperty("otpauthUri").GetString());
        Assert.Equal(0, e.Db.Filas[AnaId].Estado);

        var confirmar = await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) });
        Assert.Equal(HttpStatusCode.OK, confirmar.StatusCode);
        Assert.Equal("no-store", confirmar.Headers.CacheControl?.ToString());
        var confirmarJson = await JsonAsync(confirmar);
        var codigos = confirmarJson.GetProperty("codigosRecuperacion").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Equal(10, codigos.Distinct().Count());
        Assert.All(codigos, c => Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}$", c));
        Assert.Equal(300, confirmarJson.GetProperty("expiraEnSegundos").GetInt32());
        var comprobante = confirmarJson.GetProperty("segundoFactorToken").GetString()!;
        Assert.Equal(1, e.Db.Filas[AnaId].Estado);
        Assert.Equal(AuditoriaTipos.SegundoFactorActivado, Assert.Single(e.Db.Auditorias).Tipo);

        var login = await LoginAsync(e, Ana, comprobante);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginJson = await JsonAsync(login);
        Assert.Equal("header.payload.signature", loginJson.GetProperty("auth_token").GetString());
        Assert.False(loginJson.GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());

        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.SegundoFactorActivado, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, null, ClientIp, UserAgent),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, 1, ClientIp, UserAgent)
        ], e.Log.Registros.ToArray());
    }

    [Fact]
    public async Task Enrolment_PendingOrMissing_AsksToEnrol_AndRefusesVerification()
    {
        var e = Entorno();
        var paso = await PasoAsync(e, Ana);

        var confirmarSinIniciar = await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = "123456" });
        await AssertErrorAsync(confirmarSinIniciar, HttpStatusCode.Conflict, "ENROLAMIENTO_NO_INICIADO",
            "Primero inicie la activación de la verificación en dos pasos.");

        foreach (var ruta in new[] { "verificar", "recuperacion" })
        {
            var respuesta = await EnviarAsync(e, "POST", ruta, paso, new { codigoSecreto = "123456" });
            await AssertErrorAsync(respuesta, HttpStatusCode.Conflict, "ENROLAMIENTO_REQUERIDO", "Primero active la verificación en dos pasos.");
        }

        var clave = (await JsonAsync(await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;
        // Started but not confirmed: still mandatory enrolment (S3), never a code step.
        var otro = await ValidarAsync(e, Ana);
        Assert.Equal(("PENDIENTE", true), (otro.Cuerpo.GetProperty("segundoFactor").GetProperty("estado").GetString(),
            otro.Cuerpo.GetProperty("segundoFactor").GetProperty("requiereEnrolamiento").GetBoolean()));

        var malo = await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = Otro(Codigo(clave, e.Reloj)) });
        await AssertErrorAsync(malo, HttpStatusCode.BadRequest, "CODIGO_INVALIDO", "El código no es correcto. Le quedan 4 intentos.", intentos: 4);
        Assert.Equal(0, e.Db.Filas[AnaId].Estado);
        Assert.Equal(new RegistroAcceso(LogAccesoEventos.SegundoFactor, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido,
            AnaId, Ana, false, null, ClientIp, UserAgent), Assert.Single(e.Log.Registros));
        Assert.Empty(e.Db.Auditorias);
    }

    // ---------- Code step (RF-F3-4, S6: asked at every login) ----------

    [Fact]
    public async Task Code_ActiveUser_EveryLoginAsksTheCode_ThenSession_AndReplayIsRefused()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e, Ana);
        e.Log.Registros.Clear();
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));

        var (_, cuerpo) = await ValidarAsync(e, Ana);
        var sf = cuerpo.GetProperty("segundoFactor");
        Assert.Equal(("ACTIVO", false), (sf.GetProperty("estado").GetString(), sf.GetProperty("requiereEnrolamiento").GetBoolean()));
        var paso = sf.GetProperty("token").GetString()!;

        var yaActivo = await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso);
        await AssertErrorAsync(yaActivo, HttpStatusCode.Conflict, "YA_ACTIVO", "La verificación en dos pasos ya está activa. Ingrese el código de la app.");

        var codigo = Codigo(clave, e.Reloj);
        var verificar = await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = codigo });
        Assert.Equal(HttpStatusCode.OK, verificar.StatusCode);
        Assert.Equal("no-store", verificar.Headers.CacheControl?.ToString());
        var verificarJson = await JsonAsync(verificar);
        Assert.Equal(300, verificarJson.GetProperty("expiraEnSegundos").GetInt32());
        var login = await LoginAsync(e, Ana, verificarJson.GetProperty("segundoFactorToken").GetString()!);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        // Same TOTP step again in a new login attempt: replay (RF-F3-11), counted.
        var paso2 = await PasoAsync(e, Ana);
        var repetido = await EnviarAsync(e, "POST", "verificar", paso2, new { codigoSecreto = codigo });
        await AssertErrorAsync(repetido, HttpStatusCode.BadRequest, "CODIGO_YA_USADO",
            "Ese código ya fue usado. Espere el siguiente código de la app. Le quedan 4 intentos.", intentos: 4);

        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.SegundoFactor, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, null, ClientIp, UserAgent),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, 1, ClientIp, UserAgent),
            new RegistroAcceso(LogAccesoEventos.SegundoFactor, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, null, ClientIp, UserAgent)
        ], e.Log.Registros.ToArray());
    }

    // ---------- Recovery code (RF-F3-6) ----------

    [Fact]
    public async Task Recovery_ValidCodeGivesSession_OnceOnly()
    {
        var e = Entorno();
        var (_, codigos) = await EnrolarAsync(e, Ana);
        e.Log.Registros.Clear();

        var paso = await PasoAsync(e, Ana);
        var recuperacion = await EnviarAsync(e, "POST", "recuperacion", paso, new { codigoSecreto = codigos[0].ToLowerInvariant() });
        Assert.Equal(HttpStatusCode.OK, recuperacion.StatusCode);
        Assert.Equal("no-store", recuperacion.Headers.CacheControl?.ToString());
        var json = await JsonAsync(recuperacion);
        Assert.Equal(9, json.GetProperty("codigosRecuperacionRestantes").GetInt32());
        Assert.Equal(300, json.GetProperty("expiraEnSegundos").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, Ana, json.GetProperty("segundoFactorToken").GetString()!)).StatusCode);

        var paso2 = await PasoAsync(e, Ana);
        var usado = await EnviarAsync(e, "POST", "recuperacion", paso2, new { codigoSecreto = codigos[0] });
        await AssertErrorAsync(usado, HttpStatusCode.BadRequest, "CODIGO_YA_USADO",
            "Ese código de recuperación ya fue usado. Le quedan 4 intentos.", intentos: 4);
        var malo = await EnviarAsync(e, "POST", "recuperacion", paso2, new { codigoSecreto = "ZZZZ-ZZZZ" });
        await AssertErrorAsync(malo, HttpStatusCode.BadRequest, "CODIGO_INVALIDO",
            "El código de recuperación no es correcto. Le quedan 3 intentos.", intentos: 3);

        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.CodigoRecuperacion, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, null, ClientIp, UserAgent),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Exitoso, null, AnaId, Ana, false, 1, ClientIp, UserAgent),
            new RegistroAcceso(LogAccesoEventos.CodigoRecuperacion, LogAccesoResultados.Fallido, LogAccesoMotivos.CodigoRecuperacionInvalido, AnaId, Ana, false, null, ClientIp, UserAgent),
            new RegistroAcceso(LogAccesoEventos.CodigoRecuperacion, LogAccesoResultados.Fallido, LogAccesoMotivos.CodigoRecuperacionInvalido, AnaId, Ana, false, null, ClientIp, UserAgent)
        ], e.Log.Registros.ToArray());
    }

    // ---------- Lockout (S5, RF-F3-10) ----------

    [Fact]
    public async Task WrongCodes_FiveAttemptsLockTheStep_WithAttemptsLeftThenRemainingTime()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e, Ana);
        e.Log.Registros.Clear();
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var paso = await PasoAsync(e, Ana);
        var malo = Otro(Codigo(clave, e.Reloj));

        foreach (var (restantes, mensaje) in new[] { (4, "Le quedan 4 intentos."), (3, "Le quedan 3 intentos."), (2, "Le quedan 2 intentos."), (1, "Le queda 1 intento.") })
        {
            var respuesta = await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = malo });
            await AssertErrorAsync(respuesta, HttpStatusCode.BadRequest, "CODIGO_INVALIDO", "El código no es correcto. " + mensaje, intentos: restantes);
        }

        var quinto = await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = malo });
        await AssertErrorAsync(quinto, HttpStatusCode.TooManyRequests, "BLOQUEADO",
            "Demasiados intentos fallidos. Podrá intentar de nuevo en 5 minutos.", segundos: 300);
        Assert.Equal(TimeSpan.FromSeconds(300), quinto.Headers.RetryAfter?.Delta);

        // While locked even the right code is not checked; the remaining time goes down.
        e.Reloj.Avanzar(TimeSpan.FromSeconds(130));
        var correcto = await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) });
        await AssertErrorAsync(correcto, HttpStatusCode.TooManyRequests, "BLOQUEADO",
            "Demasiados intentos fallidos. Podrá intentar de nuevo en 3 minutos.", segundos: 170);
        var recuperacion = await EnviarAsync(e, "POST", "recuperacion", paso, new { codigoSecreto = "ZZZZ-ZZZZ" });
        await AssertErrorAsync(recuperacion, HttpStatusCode.TooManyRequests, "BLOQUEADO",
            "Demasiados intentos fallidos. Podrá intentar de nuevo en 3 minutos.", segundos: 170);

        var fallo = new RegistroAcceso(LogAccesoEventos.SegundoFactor, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, AnaId, Ana, false, null, ClientIp, UserAgent);
        var bloqueo = new RegistroAcceso(LogAccesoEventos.BloqueoSegundoFactor, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorBloqueado, AnaId, Ana, false, null, ClientIp, UserAgent);
        Assert.Equal([fallo, fallo, fallo, fallo, bloqueo, bloqueo, bloqueo], e.Log.Registros.ToArray());
    }

    [Fact]
    public async Task Lockout_LastSecondsAreShownAsOneMinute()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e, Ana);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var paso = await PasoAsync(e, Ana);
        for (var i = 0; i < 5; i++)
        {
            await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = Otro(Codigo(clave, e.Reloj)) });
        }

        e.Reloj.Avanzar(TimeSpan.FromSeconds(250));
        var respuesta = await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = "000000" });

        await AssertErrorAsync(respuesta, HttpStatusCode.TooManyRequests, "BLOQUEADO",
            "Demasiados intentos fallidos. Podrá intentar de nuevo en 1 minuto.", segundos: 50);
    }

    // ---------- Pending token: expired, forged, replayed (S7 single purpose) ----------

    [Fact]
    public async Task PendingToken_MissingForgedOrSessionToken_Returns401PasoVencido_OnEveryStepRoute_AndChangesNothing()
    {
        var e = Entorno();
        var ahora = new DateTimeOffset(DateTime.SpecifyKind(Inicio, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var falsos = new[]
        {
            (string?)null,
            "",
            "no-es-un-token",
            TestJwt.Build(AnaId, idSistema: 1),
            // Right claims, signed with the session key: a session-key signature is never a pending token.
            TestJwt.SignPayload($"{{\"proposito\":\"segundo_factor_pendiente\",\"sub\":{AnaId},\"jti\":\"abc\",\"correo\":\"{Ana}\",\"sa\":false,\"iat\":{ahora},\"exp\":{ahora + 300}}}"),
            TestJwt.BuildUnsigned(AnaId)
        };

        foreach (var falso in falsos)
        {
            foreach (var ruta in RutasPaso)
            {
                var (metodo, url) = (ruta.Split(' ')[0], ruta.Split(' ')[1]);
                var respuesta = await EnviarAsync(e, metodo, url, falso, new { codigoSecreto = "123456" });
                await AssertErrorAsync(respuesta, HttpStatusCode.Unauthorized, "PASO_VENCIDO", PasoVencido);
            }
        }

        Assert.Empty(e.Db.Filas);
        Assert.Equal(0, e.Db.Transacciones);
        Assert.Empty(e.Log.Registros);
    }

    [Fact]
    public async Task PendingToken_ExpiresAfterFiveMinutes()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e, Ana);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var paso = await PasoAsync(e, Ana);

        e.Reloj.Avanzar(TimeSpan.FromSeconds(299));
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(e, "GET", "estado", paso)).StatusCode);

        e.Reloj.Avanzar(TimeSpan.FromSeconds(1));
        foreach (var ruta in RutasPaso)
        {
            var (metodo, url) = (ruta.Split(' ')[0], ruta.Split(' ')[1]);
            var respuesta = await EnviarAsync(e, metodo, url, paso, new { codigoSecreto = Codigo(clave, e.Reloj) });
            await AssertErrorAsync(respuesta, HttpStatusCode.Unauthorized, "PASO_VENCIDO", PasoVencido);
        }

        Assert.Equal(0, e.Db.Filas[AnaId].IntentosFallidos);
    }

    [Fact]
    public async Task PendingToken_AfterTheStepIsCompleted_CannotBeReused()
    {
        var e = Entorno();
        var (clave, codigos) = await EnrolarAsync(e, Ana);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var paso = await PasoAsync(e, Ana);
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) })).StatusCode);

        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        foreach (var ruta in RutasPaso)
        {
            var (metodo, url) = (ruta.Split(' ')[0], ruta.Split(' ')[1]);
            var codigo = url == "recuperacion" ? codigos[1] : Codigo(clave, e.Reloj);
            var respuesta = await EnviarAsync(e, metodo, url, paso, new { codigoSecreto = codigo });
            await AssertErrorAsync(respuesta, HttpStatusCode.Unauthorized, "PASO_VENCIDO", PasoVencido);
        }

        // The recovery code offered with the spent pending token was never checked nor used.
        var paso2 = await PasoAsync(e, Ana);
        Assert.Equal(HttpStatusCode.OK, (await EnviarAsync(e, "POST", "recuperacion", paso2, new { codigoSecreto = codigos[1] })).StatusCode);
    }

    // ---------- Proof: login only after the second factor (RF-F3-5) ----------

    [Fact]
    public async Task Login_WithoutProof_Returns401_LogsSegundoFactorInvalido_AndIssuesNoToken()
    {
        var e = Entorno();

        var respuesta = await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = Pass, idSistema = 1 });

        await AssertErrorAsync(respuesta, HttpStatusCode.Unauthorized, "SEGUNDO_FACTOR_REQUERIDO", SegundoFactorRequerido);
        Assert.DoesNotContain("auth_token", await respuesta.Content.ReadAsStringAsync());
        Assert.Equal(new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido,
            AnaId, Ana, false, 1, ClientIp, UserAgent), Assert.Single(e.Log.Registros));
    }

    [Fact]
    public async Task Login_ProofReplayedExpiredForgedOrOfAnotherUser_IsRejected()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e, Ana, iniciarSesion: false);
        var ahora = new DateTimeOffset(DateTime.SpecifyKind(e.Reloj.Ahora, DateTimeKind.Utc)).ToUnixTimeSeconds();

        var paso = await PasoAsync(e, Ana);
        var rechazados = new List<string?>
        {
            "",
            "no-es-un-token",
            paso, // a pending token is not a proof
            TestJwt.Build(AnaId, idSistema: 1),
            TestJwt.SignPayload($"{{\"proposito\":\"segundo_factor_completado\",\"sub\":{AnaId},\"jti\":\"abc\",\"iat\":{ahora},\"exp\":{ahora + 300}}}")
        };
        foreach (var falso in rechazados)
        {
            await AssertErrorAsync(await LoginAsync(e, Ana, falso), HttpStatusCode.Unauthorized, "SEGUNDO_FACTOR_REQUERIDO", SegundoFactorRequerido);
        }

        // A proof of Ana is useless for another account, and wrong credentials never spend it.
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var comprobante = await ComprobanteAsync(e, Ana, clave);
        await AssertErrorAsync(await LoginAsync(e, AuthApiSmokeFactory.SuperAdminCorreo, comprobante), HttpStatusCode.Unauthorized,
            "SEGUNDO_FACTOR_REQUERIDO", SegundoFactorRequerido);
        var malaClave = await PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = "otra", idSistema = 1, segundoFactorToken = comprobante });
        Assert.Equal(HttpStatusCode.Unauthorized, malaClave.StatusCode);
        Assert.Equal(CredencialesInvalidas, (await JsonAsync(malaClave)).GetProperty("message").GetString());

        // Single use.
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, Ana, comprobante)).StatusCode);
        await AssertErrorAsync(await LoginAsync(e, Ana, comprobante), HttpStatusCode.Unauthorized, "SEGUNDO_FACTOR_REQUERIDO", SegundoFactorRequerido);

        // Short-lived: 5 minutes.
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var vencido = await ComprobanteAsync(e, Ana, clave);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(300));
        await AssertErrorAsync(await LoginAsync(e, Ana, vencido), HttpStatusCode.Unauthorized, "SEGUNDO_FACTOR_REQUERIDO", SegundoFactorRequerido);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var vigente = await ComprobanteAsync(e, Ana, clave);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(299));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, Ana, vigente)).StatusCode);
    }

    // RF-F3-5: no session token may come out of the pending or proof tokens on any protected route.
    [Fact]
    public async Task PendingAndProofTokens_AreRefusedAsSessionTokens_OnEveryProtectedEndpoint()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e, Ana, iniciarSesion: false);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var paso = await PasoAsync(e, Ana);
        var comprobante = await ComprobanteAsync(e, Ana, clave);
        // politica-clave-parametrizable T3 (S6): the forced password change is anonymous too (its credential is the change
        // token, never these: CambioClaveObligatorioContractTests).
        var anonimas = new[] { "api/v1/auth/login", "api/v1/auth/validate-credentials", "api/v1/auth/cambioClaveObligatorio" };

        var rutas = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(r => r.RoutePattern.RawText is { } t && t.StartsWith("api/v1/", StringComparison.OrdinalIgnoreCase)
                && !anonimas.Contains(t, StringComparer.OrdinalIgnoreCase)
                && !t.StartsWith("api/v1/auth/segundoFactor/", StringComparison.OrdinalIgnoreCase))
            .SelectMany(r => (r.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(m => (Metodo: m, Url: "/" + Regex.Replace(r.RoutePattern.RawText!, "\\{[^}]+\\}", "1"))))
            .Distinct()
            .ToList();
        Assert.True(rutas.Count > 100, $"only {rutas.Count} routes found");

        foreach (var token in new[] { paso, comprobante })
        {
            foreach (var (metodo, url) in rutas)
            {
                using var request = new HttpRequestMessage(new HttpMethod(metodo), url);
                if (metodo != "GET")
                {
                    request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                }

                request.Headers.Add("x-access-token", token);
                var respuesta = await e.Client.SendAsync(request);
                Assert.True(respuesta.StatusCode == HttpStatusCode.Unauthorized, $"{metodo} {url} answered {(int)respuesta.StatusCode}");
                Assert.Equal("No Autorizado!", (await JsonAsync(respuesta)).GetProperty("message").GetString());
            }
        }

        // The proof was not spent by those calls.
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, Ana, comprobante)).StatusCode);
    }

    // ---------- Existing login protections (PRESERVE) ----------

    [Theory]
    [InlineData("inactivo@veolia.com", LoginMotivoFallo.UsuarioInactivo)]
    [InlineData("noexiste@veolia.com", LoginMotivoFallo.UsuarioInexistente)]
    public async Task ValidateCredentials_RejectedUser_GetsNoPendingToken_SameMessage(string correo, LoginMotivoFallo motivo)
    {
        var e = Entorno();

        var (respuesta, cuerpo) = await ValidarAsync(e, correo);

        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        Assert.Equal(CredencialesInvalidas, cuerpo.GetProperty("message").GetString());
        Assert.False(cuerpo.TryGetProperty("segundoFactor", out _));
        Assert.Equal((LogAccesoResultados.Fallido, LogAccesoMotivos.Desde(motivo)), (Assert.Single(e.Log.Registros).Resultado, e.Log.Registros.Single().Motivo));
        Assert.Equal(0, e.Db.Transacciones);
    }

    [Fact]
    public async Task ValidateCredentials_WrongPassword_GetsNoPendingToken()
    {
        var e = Entorno();

        var respuesta = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = "otra" });

        var cuerpo = await JsonAsync(respuesta);
        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        Assert.Equal(["status", "message"], cuerpo.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(CredencialesInvalidas, cuerpo.GetProperty("message").GetString());
        Assert.Equal(LogAccesoMotivos.ClaveIncorrecta, Assert.Single(e.Log.Registros).Motivo);
    }

    [Fact]
    public async Task Login_SystemNotAssigned_StillAnswers404_OnlyAfterTheSecondFactor()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e, "sinsistema@veolia.com", iniciarSesion: false);

        var sinComprobante = await PostAsync(e, "/api/v1/auth/login", new { correo = "sinsistema@veolia.com", pass = Pass, idSistema = 9 });
        await AssertErrorAsync(sinComprobante, HttpStatusCode.Unauthorized, "SEGUNDO_FACTOR_REQUERIDO", SegundoFactorRequerido);

        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        e.Log.Registros.Clear();
        var comprobante = await ComprobanteAsync(e, "sinsistema@veolia.com", clave);
        e.Log.Registros.Clear();
        var respuesta = await PostAsync(e, "/api/v1/auth/login", new { correo = "sinsistema@veolia.com", pass = Pass, idSistema = 9, segundoFactorToken = comprobante });

        Assert.Equal(HttpStatusCode.NotFound, respuesta.StatusCode);
        Assert.Equal("Sistema no encontrado para el usuario", (await JsonAsync(respuesta)).GetProperty("message").GetString());
        Assert.Equal((LogAccesoResultados.Fallido, LogAccesoMotivos.SistemaNoAsignado, 202L, 9),
            (e.Log.Registros.Single().Resultado, e.Log.Registros.Single().Motivo, e.Log.Registros.Single().SisuId, e.Log.Registros.Single().IdSistema));
    }

    // ---------- Superadmin (S3 applies to superadmins; exclusive profile and flag kept) ----------

    [Fact]
    public async Task SuperAdmin_EnrolsAndLogsIn_WithFlag_AndEventsFlagged()
    {
        var e = Entorno();
        var correo = AuthApiSmokeFactory.SuperAdminCorreo;

        var (clave, _) = await EnrolarAsync(e, correo, iniciarSesion: false);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var comprobante = await ComprobanteAsync(e, correo, clave);
        var login = await LoginAsync(e, correo, comprobante);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True((await JsonAsync(login)).GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
        Assert.Equal(
        [
            (LogAccesoEventos.SegundoFactorActivado, TestJwt.SuperAdminSisuId, true),
            (LogAccesoEventos.SegundoFactor, TestJwt.SuperAdminSisuId, true),
            (LogAccesoEventos.Login, TestJwt.SuperAdminSisuId, true)
        ], e.Log.Registros.Select(r => (r.Evento, r.SisuId!.Value, r.SuperAdmin)).ToArray());
    }

    // ---------- RF-F4-6 / point 5: no code, secret or token in the access log or the technical log ----------

    [Fact]
    public async Task NoCodeSecretOrToken_IsWrittenToTheAccessLogOrTheTechnicalLog()
    {
        var e = Entorno();
        var paso = await PasoAsync(e, Ana);
        var iniciar = await JsonAsync(await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso));
        var clave = iniciar.GetProperty("claveManual").GetString()!;
        var primero = Codigo(clave, e.Reloj);
        var malo = Otro(primero);
        await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = malo });
        var confirmar = await JsonAsync(await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = primero }));
        var codigos = confirmar.GetProperty("codigosRecuperacion").EnumerateArray().Select(c => c.GetString()!).ToList();
        var comprobante = confirmar.GetProperty("segundoFactorToken").GetString()!;
        await LoginAsync(e, Ana, comprobante);
        var paso2 = await PasoAsync(e, Ana);
        await EnviarAsync(e, "POST", "recuperacion", paso2, new { codigoSecreto = codigos[3] });
        await EnviarAsync(e, "POST", "verificar", "x.y.z", new { codigoSecreto = "654321" });

        var textos = JsonSerializer.Serialize(e.Log.Registros) + string.Join("\n", e.Logs.Entries.Select(l => l.Message + l.Exception));
        foreach (var secreto in new[] { clave, primero, malo, comprobante, paso, paso2, codigos[3], "654321", Pass })
        {
            Assert.DoesNotContain(secreto, textos);
        }

        Assert.NotEmpty(e.Log.Registros);
    }

    // ---------- F3 events in the access-log filter (RF-F4-4, RF-F4-7) ----------

    [Fact]
    public async Task LogsAcceso_FilterAcceptsTheSecondFactorEvents_AndTheMessageListsThem()
    {
        var e = Entorno();
        foreach (var evento in LogAccesoEventos.SegundoFactorTodos)
        {
            var respuesta = await GetAsync(e, "/api/v1/auth/logsAcceso?evento=" + evento.ToLowerInvariant(), TestJwt.BuildModoSuperAdmin());
            Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        }

        var invalido = await GetAsync(e, "/api/v1/auth/logsAcceso?evento=BORRADO", TestJwt.BuildModoSuperAdmin());
        Assert.Equal(HttpStatusCode.BadRequest, invalido.StatusCode);
        Assert.Equal(
            "El evento debe ser LOGIN, LOGOUT, SEGUNDO_FACTOR, SEGUNDO_FACTOR_ACTIVADO, SEGUNDO_FACTOR_DESACTIVADO, SEGUNDO_FACTOR_RESTABLECIDO, CODIGOS_REGENERADOS, CODIGO_RECUPERACION, BLOQUEO_SEGUNDO_FACTOR, BLOQUEO_CUENTA o CAMBIO_CLAVE_OBLIGATORIO",
            (await JsonAsync(invalido)).GetProperty("message").GetString());
        Assert.Equal(LogAccesoEventos.SegundoFactorTodos.Select(ev => (string?)ev).ToArray(),
            e.Log.Consultas.Select(c => c.Filtro.Evento).ToArray());
    }

    // ---------- helpers ----------

    private sealed record Contexto(
        HttpClient Client,
        SegundoFactorReloj Reloj,
        SegundoFactorRepositorioMemoria Db,
        StubLogAccesoRepository Log,
        LogAccesoContractTests.CapturingLoggerProvider Logs);

    private Contexto Entorno()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var db = new SegundoFactorRepositorioMemoria();
        var log = new StubLogAccesoRepository();
        var logs = new LogAccesoContractTests.CapturingLoggerProvider();
        var client = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new IpFija(ClientIp));
                services.RemoveAll<ILoginRepository>();
                services.AddSingleton<ILoginRepository>(new LoginGuionado());
                services.RemoveAll<ISegundoFactorRepository>();
                services.AddSingleton<ISegundoFactorRepository>(db);
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(reloj);
                services.RemoveAll<ILogAccesoRepository>();
                services.AddSingleton<ILogAccesoRepository>(log);
            });
        }).CreateClient();
        return new Contexto(client, reloj, db, log, logs);
    }

    private static async Task<(HttpResponseMessage Respuesta, JsonElement Cuerpo)> ValidarAsync(Contexto e, string correo)
    {
        var respuesta = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo, pass = Pass });
        return (respuesta, await JsonAsync(respuesta));
    }

    private static async Task<string> PasoAsync(Contexto e, string correo)
    {
        var (respuesta, cuerpo) = await ValidarAsync(e, correo);
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        return cuerpo.GetProperty("segundoFactor").GetProperty("token").GetString()!;
    }

    /// <summary>Full forced enrolment; returns the manual key and the recovery codes.</summary>
    private static async Task<(string Clave, IReadOnlyList<string> Codigos)> EnrolarAsync(Contexto e, string correo, bool iniciarSesion = true)
    {
        var paso = await PasoAsync(e, correo);
        var clave = (await JsonAsync(await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;
        var confirmar = await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) });
        Assert.Equal(HttpStatusCode.OK, confirmar.StatusCode);
        var json = await JsonAsync(confirmar);
        if (iniciarSesion)
        {
            Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, correo, json.GetProperty("segundoFactorToken").GetString()!)).StatusCode);
        }

        return (clave, json.GetProperty("codigosRecuperacion").EnumerateArray().Select(c => c.GetString()!).ToList());
    }

    /// <summary>Password + current TOTP code → proof (the caller moves the clock between uses of one step).</summary>
    private static async Task<string> ComprobanteAsync(Contexto e, string correo, string clave)
    {
        var paso = await PasoAsync(e, correo);
        var verificar = await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) });
        Assert.Equal(HttpStatusCode.OK, verificar.StatusCode);
        return (await JsonAsync(verificar)).GetProperty("segundoFactorToken").GetString()!;
    }

    private static Task<HttpResponseMessage> LoginAsync(Contexto e, string correo, string? comprobante)
        => PostAsync(e, "/api/v1/auth/login", new { correo, pass = Pass, idSistema = 1, segundoFactorToken = comprobante });

    private static async Task<HttpResponseMessage> EnviarAsync(Contexto e, string metodo, string ruta, string? paso, object? cuerpo = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(metodo), $"{Base}/{ruta}");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (metodo != "GET")
        {
            request.Content = JsonContent.Create(cuerpo ?? new { });
        }

        if (paso is not null)
        {
            request.Headers.TryAddWithoutValidation(Cabecera, paso);
        }

        return await e.Client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostAsync(Contexto e, string url, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        return await e.Client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> GetAsync(Contexto e, string url, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-access-token", token);
        return await e.Client.SendAsync(request);
    }

    private static async Task AssertErrorAsync(HttpResponseMessage respuesta, HttpStatusCode status, string codigo, string mensaje,
        int? intentos = null, int? segundos = null)
    {
        var texto = await respuesta.Content.ReadAsStringAsync();
        Assert.True(respuesta.StatusCode == status, $"expected {(int)status}, got {(int)respuesta.StatusCode}: {texto}");
        using var doc = JsonDocument.Parse(texto);
        var json = doc.RootElement;
        Assert.Equal(((int)status, mensaje, codigo), (json.GetProperty("status").GetInt32(), json.GetProperty("message").GetString(), json.GetProperty("codigo").GetString()));
        Assert.Equal(intentos, json.TryGetProperty("intentosRestantes", out var i) ? i.GetInt32() : null);
        Assert.Equal(segundos, json.TryGetProperty("segundosRestantes", out var s) ? s.GetInt32() : null);
        Assert.DoesNotContain("segundoFactorToken", texto);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var texto = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(texto.Length == 0 ? "{}" : texto);
        return doc.RootElement.Clone();
    }

    private static string Codigo(string claveBase32, SegundoFactorReloj reloj)
        => Totp.Generar(Base32Decodificar(claveBase32), Totp.Paso(reloj.GetUtcNow()));

    /// <summary>A different 6-digit code.</summary>
    private static string Otro(string codigo) => ((int.Parse(codigo) + 1) % 1_000_000).ToString("D6");

    private static byte[] Base32Decodificar(string texto)
    {
        const string alfabeto = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in texto.TrimEnd('='))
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

    /// <summary>Login outcomes by e-mail with a password check, as LoginRepository reports them.</summary>
    private sealed class LoginGuionado : ILoginRepository, ILoginMotivoRepository
    {
        private static (LoginMotivoFallo? Motivo, long? SisuId) Resultado(string correo, string pass)
        {
            (LoginMotivoFallo? motivo, long? id) = correo.Trim().ToLowerInvariant() switch
            {
                "noexiste@veolia.com" => ((LoginMotivoFallo?)LoginMotivoFallo.UsuarioInexistente, (long?)null),
                "inactivo@veolia.com" => (LoginMotivoFallo.UsuarioInactivo, 202L),
                "sinsistema@veolia.com" => (null, 202L),
                AuthApiSmokeFactory.SuperAdminCorreo => (null, TestJwt.SuperAdminSisuId),
                _ => ((LoginMotivoFallo?)null, (long?)AnaId)
            };
            if (motivo is null && pass != Pass)
            {
                return (LoginMotivoFallo.ClaveIncorrecta, id);
            }

            return (motivo, id);
        }

        public Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            var (motivo, id) = Resultado(correo, pass);
            return Task.FromResult(motivo is null
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1, ["SIST_NOMBRE"] = "Regulator" }], null, id)
                : new ValidacionCredencialesResult(null, motivo, id));
        }

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            var (motivo, id) = Resultado(correo, pass);
            if (motivo is not null)
            {
                return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, CredencialesInvalidas, Motivo: motivo, SisuIdIntento: id));
            }

            if (idSistema == 9)
            {
                return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.InvalidSystem, "Sistema no encontrado para el usuario",
                    Motivo: LoginMotivoFallo.SistemaNoAsignado, SisuIdIntento: id));
            }

            return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.Success, "OK",
                new Dictionary<string, object?> { ["SISU_ID"] = id, ["SISU_NOMBRE"] = "Ana", ["SISU_CORREO"] = correo },
                new Dictionary<string, object> { ["SIST_ID"] = idSistema, ["SIST_NOMBRE"] = "Regulator" },
                "header.payload.signature"));
        }

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
