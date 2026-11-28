using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Errors;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>odd/tasks/doble-factor.md T4 independent verifier probes (S3, S5, S6, S7; RF-F3-5).</summary>
public sealed class SegundoFactorT4VerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Base = "/api/v1/auth/segundoFactor";
    private const string Cabecera = "x-segundo-factor-token";
    private const string Ana = "ana@veolia.com";
    private const long AnaId = TestJwt.AdminSisuId;
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly DateTime Inicio = new(2026, 11, 27, 12, 0, 0);

    // ---------- S7: per-purpose key derivation, claims, expiry ----------

    private static string Firmado(string proposito, string payloadJson)
    {
        var clave = HMACSHA256.HashData(Encoding.UTF8.GetBytes(TestJwt.Secret), Encoding.UTF8.GetBytes("veolia:auth:proposito:v1:" + proposito));
        var h = B64("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"u8.ToArray());
        var p = B64(Encoding.UTF8.GetBytes(payloadJson));
        return $"{h}.{p}.{B64(HMACSHA256.HashData(clave, Encoding.UTF8.GetBytes($"{h}.{p}")))}";
    }

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (SegundoFactorSesiones, SegundoFactorReloj) Nuevas()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build();
        return (new SegundoFactorSesiones(cfg, reloj), reloj);
    }

    [Fact]
    public void P1_KeySeparation_SessionAndPurposeSignaturesNeverCross()
    {
        var (s, reloj) = Nuevas();
        var paso = s.IniciarPaso(AnaId, Ana, false);
        var comprobante = s.Completar(s.LeerPaso(s.IniciarPaso(AnaId, Ana, false))!)!;
        var ahora = reloj.GetUtcNow();

        Assert.False(AuthJwt.HasValidSignature(paso, TestJwt.Secret));
        Assert.False(AuthJwt.HasValidSignature(comprobante, TestJwt.Secret));
        var sesion = TestJwt.Build(AnaId, 1);
        Assert.Null(AuthJwtProposito.Leer(sesion, TestJwt.Secret, SegundoFactorSesiones.PropositoPaso, ahora));
        Assert.Null(AuthJwtProposito.Leer(sesion, TestJwt.Secret, SegundoFactorSesiones.PropositoComprobante, ahora));
        // Pending key + proof claim (and vice versa): refused by both readers.
        var exp = ahora.AddMinutes(5).ToUnixTimeSeconds();
        var cruzado1 = Firmado(SegundoFactorSesiones.PropositoPaso, $"{{\"proposito\":\"segundo_factor_completado\",\"sub\":{AnaId},\"jti\":\"x\",\"exp\":{exp}}}");
        var cruzado2 = Firmado(SegundoFactorSesiones.PropositoComprobante, $"{{\"proposito\":\"segundo_factor_pendiente\",\"sub\":{AnaId},\"jti\":\"x\",\"correo\":\"a\",\"sa\":false,\"exp\":{exp}}}");
        foreach (var t in new[] { cruzado1, cruzado2 })
        {
            Assert.Null(AuthJwtProposito.Leer(t, TestJwt.Secret, SegundoFactorSesiones.PropositoPaso, ahora));
            Assert.Null(AuthJwtProposito.Leer(t, TestJwt.Secret, SegundoFactorSesiones.PropositoComprobante, ahora));
        }
        // No session claims in either token.
        foreach (var t in new[] { paso, comprobante })
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(Pad(t.Split('.')[1].Replace('-', '+').Replace('_', '/'))));
            Assert.DoesNotContain("SISU_ID", json);
            Assert.DoesNotContain("idSistema", json);
            Assert.False(AuthTokenContextAccessor.TryRead(t, out _));
        }
    }

    [Theory]
    [InlineData("{\"proposito\":\"segundo_factor_pendiente\",\"sub\":101,\"jti\":\"J\",\"correo\":\"a\",\"sa\":false}")] // no exp
    [InlineData("{\"proposito\":\"segundo_factor_pendiente\",\"sub\":101,\"jti\":\"J\",\"correo\":\"a\",\"sa\":false,\"exp\":\"99999999999\"}")] // exp string
    [InlineData("{\"proposito\":\"segundo_factor_pendiente\",\"sub\":\"101\",\"jti\":\"J\",\"correo\":\"a\",\"sa\":false,\"exp\":99999999999}")] // sub string
    [InlineData("{\"proposito\":\"segundo_factor_pendiente\",\"sub\":101,\"jti\":\"\",\"correo\":\"a\",\"sa\":false,\"exp\":99999999999}")] // empty jti
    [InlineData("[1,2]")]
    public void P2_PendingKeySigned_MalformedOrUnknownAttempt_IsRefused(string payload)
    {
        var (s, _) = Nuevas();
        Assert.Null(s.LeerPaso(Firmado(SegundoFactorSesiones.PropositoPaso, payload)));
    }

    [Fact]
    public void P3_Restart_FailsClosed_ForPendingAndProof()
    {
        var (a, _) = Nuevas();
        var paso = a.IniciarPaso(AnaId, Ana, false);
        var comprobante = a.Completar(a.LeerPaso(a.IniciarPaso(AnaId, Ana, false))!)!;
        var (b, _) = Nuevas();
        Assert.Null(b.LeerPaso(paso));
        Assert.False(b.ComprobanteValido(comprobante, AnaId));
        Assert.False(b.ConsumirComprobante(comprobante, AnaId));
    }

    [Fact]
    public async Task P4_Completar_Concurrently_YieldsExactlyOneProof()
    {
        var (s, _) = Nuevas();
        var paso = s.LeerPaso(s.IniciarPaso(AnaId, Ana, false))!;
        var r = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => s.Completar(paso))));
        Assert.Single(r, x => x is not null);
    }

    [Fact]
    public void P5_Proof_ExpiresAt300s_AndIsBoundToUser()
    {
        var (s, reloj) = Nuevas();
        var c = s.Completar(s.LeerPaso(s.IniciarPaso(AnaId, Ana, false))!)!;
        Assert.False(s.ComprobanteValido(c, TestJwt.NonAdminSisuId));
        reloj.Avanzar(TimeSpan.FromSeconds(299));
        Assert.True(s.ComprobanteValido(c, AnaId));
        reloj.Avanzar(TimeSpan.FromSeconds(1));
        Assert.False(s.ConsumirComprobante(c, AnaId));
    }

    // ---------- Masking (RF-F4-6) ----------

    [Fact]
    public async Task P6_RequestBodyCapture_MasksCodeAndProof()
    {
        var ctx = new DefaultHttpContext();
        var body = "{\"codigoSecreto\":\"123456\",\"correo\":\"a@b.co\",\"pass\":\"x\",\"idSistema\":1,\"segundoFactorToken\":\"PROOF.ABC.DEF\"}";
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Request.ContentType = "application/json";
        ctx.Request.ContentLength = bytes.Length;
        ctx.Request.Body = new MemoryStream(bytes);
        var red = await RequestBodyCapture.ReadRedactedAsync(ctx.Request);
        Assert.DoesNotContain("123456", red);
        Assert.DoesNotContain("PROOF.ABC.DEF", red);
        Assert.Contains("a@b.co", red);
    }

    // ---------- HTTP: lockout (S5), mandatory enrolment (S3), no bypass ----------

    [Fact]
    public async Task P7_LockedActiveUser_ValidRecoveryCode_And_ValidTotp_GiveNoProof()
    {
        var e = Entorno();
        var (clave, codigos) = await EnrolarAsync(e);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var paso = await PasoAsync(e);
        for (var i = 0; i < 5; i++)
        {
            await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = Otro(Codigo(clave, e.Reloj)) });
        }

        var rec = await EnviarAsync(e, "POST", "recuperacion", paso, new { codigoSecreto = codigos[0] });
        Assert.Equal(HttpStatusCode.TooManyRequests, rec.StatusCode);
        Assert.NotNull(rec.Headers.RetryAfter);
        Assert.DoesNotContain("segundoFactorToken", await rec.Content.ReadAsStringAsync());
        var conf = await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) });
        Assert.Equal(HttpStatusCode.Conflict, conf.StatusCode);
        var ini = await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso);
        Assert.Equal(HttpStatusCode.Conflict, ini.StatusCode);
        // A fresh password step does not reset the lock.
        var paso2 = await PasoAsync(e);
        var ver = await EnviarAsync(e, "POST", "verificar", paso2, new { codigoSecreto = Codigo(clave, e.Reloj) });
        Assert.Equal(HttpStatusCode.TooManyRequests, ver.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(e, null)).StatusCode);
        // The recovery code offered while locked was not consumed.
        Assert.DoesNotContain(e.Db.Codigos[AnaId], c => c.Usado);
    }

    [Fact]
    public async Task P8_LockedPendingUser_ReEnrolmentDoesNotResetTheLock()
    {
        var e = Entorno();
        var paso = await PasoAsync(e);
        var clave = (await JsonAsync(await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;
        for (var i = 0; i < 5; i++)
        {
            await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = Otro(Codigo(clave, e.Reloj)) });
        }

        var paso2 = await PasoAsync(e);
        var clave2 = (await JsonAsync(await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso2))).GetProperty("claveManual").GetString()!;
        var conf = await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso2, new { codigoSecreto = Codigo(clave2, e.Reloj) });
        Assert.Equal(HttpStatusCode.TooManyRequests, conf.StatusCode);
        Assert.Equal(0, e.Db.Filas[AnaId].Estado);
    }

    [Fact]
    public async Task P9_PendingUser_CannotGetProofThroughVerifyOrRecovery_AndActiveUserCannotReEnrol()
    {
        var e = Entorno();
        var paso = await PasoAsync(e);
        await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso);
        foreach (var ruta in new[] { "verificar", "recuperacion" })
        {
            var r = await EnviarAsync(e, "POST", ruta, paso, new { codigoSecreto = "123456" });
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        }

        var e2 = Entorno();
        await EnrolarAsync(e2);
        var p2 = await PasoAsync(e2);
        var ini = await EnviarAsync(e2, "POST", "enrolamiento/iniciar", p2);
        Assert.Equal(HttpStatusCode.Conflict, ini.StatusCode);
        Assert.Equal(1, e2.Db.Filas[AnaId].Estado);
    }

    [Fact]
    public async Task P10_PurposeTokens_OnSwitchSistemaAndAsSegundoFactorHeaderOnNormalRoutes_Return401()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var paso = await PasoAsync(e);
        var verif = await JsonAsync(await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) }));
        var comprobante = verif.GetProperty("segundoFactorToken").GetString()!;
        var paso2 = await PasoAsync(e);
        foreach (var t in new[] { paso2, comprobante })
        {
            using var sw = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/switchSistema") { Content = JsonContent.Create(new { idSistema = 1 }) };
            sw.Headers.Add("x-access-token", t);
            Assert.Equal(HttpStatusCode.Unauthorized, (await e.Client.SendAsync(sw)).StatusCode);
            using var menu = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/allSistemas");
            menu.Headers.Add(Cabecera, t);
            Assert.Equal(HttpStatusCode.Forbidden, (await e.Client.SendAsync(menu)).StatusCode); // no session token: legacy 403
        }

        // Proof sent as the pending header on a step route: refused.
        var r = await EnviarAsync(e, "POST", "verificar", comprobante, new { codigoSecreto = "123456" });
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        // Proof still usable once, then dead.
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, comprobante)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(e, comprobante)).StatusCode);
    }

    [Fact]
    public async Task P11_ConcurrentLogins_WithOneProof_ExactlyOneSession()
    {
        var e = Entorno();
        var (clave, _) = await EnrolarAsync(e);
        e.Reloj.Avanzar(TimeSpan.FromSeconds(30));
        var paso = await PasoAsync(e);
        var comprobante = (await JsonAsync(await EnviarAsync(e, "POST", "verificar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) })))
            .GetProperty("segundoFactorToken").GetString()!;
        var r = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => LoginAsync(e, comprobante)));
        Assert.Single(r, x => x.StatusCode == HttpStatusCode.OK);
        Assert.All(r.Where(x => x.StatusCode != HttpStatusCode.OK), x => Assert.Equal(HttpStatusCode.Unauthorized, x.StatusCode));
    }

    [Fact]
    public async Task P12_NonStringCode_IsNot200_AndGivesNoProof()
    {
        var e = Entorno();
        await EnrolarAsync(e);
        var paso = await PasoAsync(e);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Base}/verificar") { Content = new StringContent("{\"codigoSecreto\":123456}", Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation(Cabecera, paso);
        var r = await e.Client.SendAsync(req);
        Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
        Assert.True((int)r.StatusCode < 500, $"got {(int)r.StatusCode}");
        Assert.DoesNotContain("segundoFactorToken", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task P13_StepEvents_CarryIpAndUserAgent_NoSystem()
    {
        var e = Entorno();
        await EnrolarAsync(e, iniciarSesion: false);
        var ev = Assert.Single(e.Log.Registros, r => r.Evento == LogAccesoEventos.SegundoFactorActivado);
        Assert.Equal("VerifierProbe/1", ev.UserAgent);
        Assert.Null(ev.IdSistema);
    }

    // ---------- helpers ----------

    private sealed record Ctx(HttpClient Client, SegundoFactorReloj Reloj, SegundoFactorRepositorioMemoria Db, StubLogAccesoRepository Log);

    private Ctx Entorno()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var db = new SegundoFactorRepositorioMemoria();
        var log = new StubLogAccesoRepository();
        var client = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
        {
            services.RemoveAll<ILoginRepository>();
            services.AddSingleton<ILoginRepository>(new LoginSimple());
            services.RemoveAll<ISegundoFactorRepository>();
            services.AddSingleton<ISegundoFactorRepository>(db);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(reloj);
            services.RemoveAll<ILogAccesoRepository>();
            services.AddSingleton<ILogAccesoRepository>(log);
        })).CreateClient();
        return new Ctx(client, reloj, db, log);
    }

    private static async Task<string> PasoAsync(Ctx e)
    {
        var r = await PostAsync(e, "/api/v1/auth/validate-credentials", new { correo = Ana, pass = Pass });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await JsonAsync(r)).GetProperty("segundoFactor").GetProperty("token").GetString()!;
    }

    private static async Task<(string, IReadOnlyList<string>)> EnrolarAsync(Ctx e, bool iniciarSesion = true)
    {
        var paso = await PasoAsync(e);
        var clave = (await JsonAsync(await EnviarAsync(e, "POST", "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;
        var conf = await EnviarAsync(e, "POST", "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) });
        Assert.Equal(HttpStatusCode.OK, conf.StatusCode);
        var json = await JsonAsync(conf);
        if (iniciarSesion)
        {
            Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, json.GetProperty("segundoFactorToken").GetString())).StatusCode);
        }

        return (clave, json.GetProperty("codigosRecuperacion").EnumerateArray().Select(c => c.GetString()!).ToList());
    }

    private static Task<HttpResponseMessage> LoginAsync(Ctx e, string? comprobante)
        => PostAsync(e, "/api/v1/auth/login", new { correo = Ana, pass = Pass, idSistema = 1, segundoFactorToken = comprobante });

    private static async Task<HttpResponseMessage> EnviarAsync(Ctx e, string metodo, string ruta, string? paso, object? cuerpo = null)
    {
        using var req = new HttpRequestMessage(new HttpMethod(metodo), $"{Base}/{ruta}");
        req.Headers.TryAddWithoutValidation("User-Agent", "VerifierProbe/1");
        if (metodo != "GET")
        {
            req.Content = JsonContent.Create(cuerpo ?? new { });
        }

        if (paso is not null)
        {
            req.Headers.TryAddWithoutValidation(Cabecera, paso);
        }

        return await e.Client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> PostAsync(Ctx e, string url, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.TryAddWithoutValidation("User-Agent", "VerifierProbe/1");
        return await e.Client.SendAsync(req);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage r)
    {
        var t = await r.Content.ReadAsStringAsync();
        using var d = JsonDocument.Parse(t.Length == 0 ? "{}" : t);
        return d.RootElement.Clone();
    }

    private static string Pad(string s) => s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');

    private static string Codigo(string clave, SegundoFactorReloj reloj) => Totp.Generar(Base32(clave), Totp.Paso(reloj.GetUtcNow()));

    private static string Otro(string c) => ((int.Parse(c) + 1) % 1_000_000).ToString("D6");

    private static byte[] Base32(string texto)
    {
        const string a = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buf = 0, bits = 0;
        foreach (var c in texto.TrimEnd('='))
        {
            buf = (buf << 5) | a.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buf >> (bits - 8)));
                bits -= 8;
            }
        }

        return bytes.ToArray();
    }

    private sealed class LoginSimple : ILoginRepository, ILoginMotivoRepository
    {
        public Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken ct)
            => Task.FromResult(pass == Pass
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1 }], null, AnaId)
                : new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, AnaId));

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken ct)
            => (await ValidarCredencialesAsync(correo, pass, ct)).Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken ct)
            => Task.FromResult<object?>(pass != Pass
                ? new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: AnaId)
                : new LoginRepositoryResult(LoginOutcomeKind.Success, "OK",
                    new Dictionary<string, object?> { ["SISU_ID"] = AnaId, ["SISU_CORREO"] = correo },
                    new Dictionary<string, object> { ["SIST_ID"] = idSistema }, "h.p.s"));

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken ct) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken ct)
            => Task.FromResult(new SwitchSistemaRepositoryResult(LoginOutcomeKind.Success, "OK", Sistema: new Dictionary<string, object> { ["SIST_ID"] = idSistema }, AuthToken: "LEAK"));
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<object>>([]);
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken ct) => throw new NotImplementedException();
    }
}
