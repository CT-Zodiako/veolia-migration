using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Tests;

/// <summary>Verifier probes, odd/tasks/politica-clave-parametrizable.md T3b (S6, S4, L10).</summary>
public sealed class CambioClaveT3bVerifierProbes(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Ana = "ana@veolia.com";                 // 2FA off
    private const long AnaId = TestJwt.AdminSisuId;
    private const string Beto = "beto@veolia.com";               // 2FA on
    private const long BetoId = TestJwt.NonAdminSisuId;
    private const string Sara = AuthApiSmokeFactory.SuperAdminCorreo; // superadmin, 2FA on (here)
    private const long SaraId = TestJwt.SuperAdminSisuId;
    private const string Ruta = "/api/v1/auth/cambioClaveObligatorio";
    private static readonly string NoCumple = TestPasswords.LettersOnly(12);
    private static readonly string Nueva = TestPasswords.Compliant(18);
    private static readonly DateTime Inicio = new(2026, 12, 7, 12, 0, 0);

    // L10 item 1, concurrency: a marked attempt never yields a proof, and many parallel completions end it exactly once.
    [Fact]
    public async Task Q1_MarkedAttempt_NeverAProof_CompletedOnceUnderConcurrency()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var sesiones = new SegundoFactorSesiones(Config(), reloj);
        var paso = sesiones.LeerPaso(sesiones.IniciarPaso(BetoId, Beto, false, cambioClave: true))!;
        Assert.True(paso.CambioClave);
        Assert.Null(sesiones.Completar(paso));
        var ok = (await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => sesiones.CompletarParaCambioClave(paso))))).Count(x => x);
        Assert.Equal(1, ok);
        Assert.Null(sesiones.Completar(paso));
        // An unmarked attempt is never completed for the change.
        var normal = sesiones.LeerPaso(sesiones.IniciarPaso(BetoId, Beto, false))!;
        Assert.False(sesiones.CompletarParaCambioClave(normal));
        // Expired marked attempt: no completion.
        var tarde = sesiones.LeerPaso(sesiones.IniciarPaso(BetoId, Beto, false, cambioClave: true))!;
        reloj.Avanzar(SegundoFactorSesiones.Vigencia);
        Assert.False(sesiones.CompletarParaCambioClave(tarde));
    }

    // S6 + L10 item 1: a superadmin with 2FA on and a non-compliant password gets no session in any mode, and no proof or change
    // token without a valid code; the marked step token and the change token are never accepted as a proof.
    [Fact]
    public async Task Q2_SuperAdmin2FA_NonCompliant_NoSessionNoTokenWithoutCode()
    {
        var e = Entorno();
        var validar = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = Sara, pass = NoCumple });
        var cuerpo = await Json(validar);
        Assert.Equal(HttpStatusCode.OK, validar.StatusCode);
        Assert.False(cuerpo.TryGetProperty("cambioClave", out _));
        var paso = cuerpo.GetProperty("segundoFactor").GetProperty("token").GetString()!;

        foreach (var sistema in new[] { 1, AuthJwt.IdSistemaSuperAdmin })
        {
            await AssertRequerido(await e.Client.PostAsJsonAsync("/api/v1/auth/login", new { correo = Sara, pass = NoCumple, idSistema = sistema }));
            await AssertRequerido(await e.Client.PostAsJsonAsync("/api/v1/auth/login", new { correo = Sara, pass = NoCumple, idSistema = sistema, segundoFactorToken = paso }));
        }

        var clave = (await Json(await Paso(e, "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;
        var malo = await Paso(e, "enrolamiento/confirmar", paso, new { codigoSecreto = "000000" == Codigo(clave, e.Reloj) ? "000001" : "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, malo.StatusCode);
        var confirmado = await Json(await Paso(e, "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) }));
        Assert.False(confirmado.TryGetProperty("segundoFactorToken", out _));
        var cambio = confirmado.GetProperty("cambioClave").GetProperty("token").GetString()!;

        foreach (var sistema in new[] { 1, AuthJwt.IdSistemaSuperAdmin })
        {
            await AssertRequerido(await e.Client.PostAsJsonAsync("/api/v1/auth/login", new { correo = Sara, pass = NoCumple, idSistema = sistema, segundoFactorToken = cambio }));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Paso(e, "verificar", cambio, new { codigoSecreto = Codigo(clave, e.Reloj) })).StatusCode);
        Assert.Equal(NoCumple, e.Claves[SaraId]);
    }

    // L10 item 3: after a successful change the token cannot store another password (replay with a different one is 401,
    // nothing written); the same request again answers 200 without writing or logging again.
    [Fact]
    public async Task Q3_TokenReuseAfterSuccess_OtherPasswordRefused_SameIsIdempotent()
    {
        var e = Entorno();
        var token = await TokenAna(e);
        Assert.Equal(HttpStatusCode.OK, (await Cambiar(e, token, Nueva)).StatusCode);
        var otra = TestPasswords.Compliant(20);
        var r = await Cambiar(e, token, otra);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("CAMBIO_CLAVE_VENCIDO", (await Json(r)).GetProperty("codigo").GetString());
        Assert.Equal(Nueva, e.Claves[AnaId]);
        Assert.Equal(HttpStatusCode.OK, (await Cambiar(e, token, Nueva)).StatusCode);
        Assert.Single(e.Usuarios.Cambios);
        Assert.Single(e.Log.Registros, x => x.Evento == LogAccesoEventos.CambioClaveObligatorio && x.Resultado == LogAccesoResultados.Exitoso);
        // ... and still not after the replay.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Cambiar(e, token, otra)).StatusCode);
        Assert.Equal(Nueva, e.Claves[AnaId]);
    }

    // L10 item 3, concurrency: parallel changes with one token and different passwords: exactly one 200, and the stored password is its.
    [Fact]
    public async Task Q4_ParallelChangesWithOneToken_ExactlyOneWins()
    {
        var e = Entorno();
        var token = await TokenAna(e);
        var claves = Enumerable.Range(0, 16).Select(i => TestPasswords.Compliant(16) + "z" + i.ToString("D2")).ToArray();
        var respuestas = await Task.WhenAll(claves.Select(c => Cambiar(e, token, c)));
        var ganadores = claves.Zip(respuestas).Where(p => p.Second.StatusCode == HttpStatusCode.OK).Select(p => p.First).ToArray();
        Assert.Single(ganadores);
        Assert.All(respuestas.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        Assert.Equal(ganadores[0], e.Claves[AnaId]);
        Assert.Single(e.Usuarios.Cambios);
    }

    // L10 item 4 + S4/L8: an account locked after the token was issued is refused (401 CAMBIO_CLAVE_VENCIDO), nothing stored;
    // its validate-credentials answer is byte-identical to a wrong password's.
    [Fact]
    public async Task Q5_LockedAfterIssue_Refused_AndGeneric401Unchanged()
    {
        var e = Entorno();
        var token = await TokenAna(e);
        var mala = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = Ana, pass = "x" + NoCumple });
        var malaTexto = await mala.Content.ReadAsStringAsync();
        e.Bloqueados[AnaId] = true;
        var r = await Cambiar(e, token, Nueva);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Equal("CAMBIO_CLAVE_VENCIDO", (await Json(r)).GetProperty("codigo").GetString());
        Assert.Equal(NoCumple, e.Claves[AnaId]);
        Assert.Empty(e.Usuarios.Cambios);
        var bloqueada = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = Ana, pass = NoCumple });
        Assert.Equal(HttpStatusCode.Unauthorized, bloqueada.StatusCode);
        Assert.Equal(malaTexto, await bloqueada.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, mala.StatusCode);
    }

    // L10 item 5: no trim anywhere: the change stores exactly what was typed and only that exact value logs in.
    [Fact]
    public async Task Q6_NoTrimMismatch()
    {
        var e = Entorno();
        var token = await TokenAna(e);
        var conEspacios = " " + Nueva + " ";
        Assert.Equal(HttpStatusCode.OK, (await Cambiar(e, token, conEspacios)).StatusCode);
        Assert.Equal(conEspacios, e.Claves[AnaId]);
        var ok = await Json(await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = Ana, pass = conEspacios }));
        var prueba = ok.GetProperty("segundoFactor").GetProperty("segundoFactorToken").GetString();
        Assert.Equal(HttpStatusCode.OK, (await e.Client.PostAsJsonAsync("/api/v1/auth/login", new { correo = Ana, pass = conEspacios, idSistema = 1, segundoFactorToken = prueba })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = Ana, pass = Nueva })).StatusCode);
    }

    // L10 items 1+2: during a policy outage the code step of a marked attempt still answers the change token (lenient policy),
    // and the change itself is checked against the lenient policy, not a 500.
    [Fact]
    public async Task Q7_PolicyOutage_MarkedStepAndChangeUseLenientPolicy()
    {
        var e = Entorno();
        var paso = (await Json(await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = Beto, pass = NoCumple })))
            .GetProperty("segundoFactor").GetProperty("token").GetString()!;
        var clave = (await Json(await Paso(e, "enrolamiento/iniciar", paso))).GetProperty("claveManual").GetString()!;
        e.Falla.Activa = true;
        var r = await Paso(e, "enrolamiento/confirmar", paso, new { codigoSecreto = Codigo(clave, e.Reloj) });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var cambio = (await Json(r)).GetProperty("cambioClave");
        Assert.Equal(10, cambio.GetProperty("politica").GetProperty("longitudMinima").GetInt32());
        var corta = TestPasswords.LettersOnly(11) + "b";
        Assert.Equal(HttpStatusCode.OK, (await Cambiar(e, cambio.GetProperty("token").GetString()!, corta)).StatusCode);
        Assert.Equal(corta, e.Claves[BetoId]);
    }

    // ---------- helpers ----------
    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build();

    private static async Task AssertRequerido(HttpResponseMessage r)
    {
        var t = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.Unauthorized, $"{(int)r.StatusCode} {t}");
        Assert.Equal("SEGUNDO_FACTOR_REQUERIDO", JsonDocument.Parse(t).RootElement.GetProperty("codigo").GetString());
    }

    private static async Task<string> TokenAna(Contexto e)
        => (await Json(await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = Ana, pass = NoCumple })))
            .GetProperty("cambioClave").GetProperty("token").GetString()!;

    private static Task<HttpResponseMessage> Cambiar(Contexto e, string token, string nueva)
        => e.Client.PostAsJsonAsync(Ruta, new { cambioClaveToken = token, newPass = nueva, confirmPass = nueva });

    private static async Task<HttpResponseMessage> Paso(Contexto e, string ruta, string? paso, object? cuerpo = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/auth/segundoFactor/{ruta}") { Content = JsonContent.Create(cuerpo ?? new { }) };
        request.Headers.TryAddWithoutValidation(SegundoFactorController.CabeceraPaso, paso);
        return await e.Client.SendAsync(request);
    }

    private static string Codigo(string b32, SegundoFactorReloj reloj)
    {
        const string a = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>(); int buf = 0, bits = 0;
        foreach (var c in b32) { buf = (buf << 5) | a.IndexOf(c); bits += 5; if (bits >= 8) { bytes.Add((byte)(buf >> (bits - 8))); bits -= 8; } }
        return Totp.Generar(bytes.ToArray(), Totp.Paso(reloj.GetUtcNow()));
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var t = await r.Content.ReadAsStringAsync();
        using var d = JsonDocument.Parse(t.Length == 0 ? "{}" : t);
        return d.RootElement.Clone();
    }

    private sealed record Contexto(HttpClient Client, SegundoFactorReloj Reloj, StubLogAccesoRepository Log, ConcurrentDictionary<long, string> Claves,
        ConcurrentDictionary<long, bool> Bloqueados, Usuarios Usuarios, CambioClaveObligatorioContractTests.PoliticaConFalla Falla);

    private Contexto Entorno()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var log = new StubLogAccesoRepository();
        var claves = new ConcurrentDictionary<long, string> { [AnaId] = NoCumple, [BetoId] = NoCumple, [SaraId] = NoCumple };
        var bloqueados = new ConcurrentDictionary<long, bool>();
        var usuarios = new Usuarios(claves, bloqueados);
        var falla = new CambioClaveObligatorioContractTests.PoliticaConFalla(new StubPoliticaClaveRepository());
        var host = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<ILoginRepository>();
            s.AddSingleton<ILoginRepository>(new Login(claves, bloqueados));
            s.RemoveAll<IUsuariosRepository>();
            s.AddSingleton<IUsuariosRepository>(usuarios);
            s.RemoveAll<ISegundoFactorRepository>();
            s.AddSingleton<ISegundoFactorRepository>(new SegundoFactorRepositorioMemoria());
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(reloj);
            s.RemoveAll<ILogAccesoRepository>();
            s.AddSingleton<ILogAccesoRepository>(log);
            s.RemoveAll<IPoliticaClaveRepository>();
            s.AddSingleton<IPoliticaClaveRepository>(falla);
        }));
        return new Contexto(host.CreateClient(), reloj, log, claves, bloqueados, usuarios, falla);
    }

    // Like UsuariosRepository: a locked account is "not found" (read and write filter SISU_BLOQUEADO = 0).
    private sealed class Usuarios(ConcurrentDictionary<long, string> claves, ConcurrentDictionary<long, bool> bloqueados) : IUsuariosRepository
    {
        internal ConcurrentQueue<long> Cambios { get; } = new();
        private readonly object escritura = new();

        public async Task<CambioClaveObligatorioResultado> CambiarClaveObligatoriaAsync(long sisuId, string newPass, Func<bool> reclamar, Action alConfirmar, CancellationToken ct)
        {
            if (bloqueados.ContainsKey(sisuId) || !claves.TryGetValue(sisuId, out var actual)) return CambioClaveObligatorioResultado.UsuarioNoEncontrado;
            if (actual == newPass) return CambioClaveObligatorioResultado.ClaveRepetida;
            await Task.Yield();
            if (!reclamar()) return CambioClaveObligatorioResultado.CambioNoVigente;
            lock (escritura)
            {
                if (bloqueados.ContainsKey(sisuId)) return CambioClaveObligatorioResultado.UsuarioNoEncontrado;
                alConfirmar();
                claves[sisuId] = newPass;
                Cambios.Enqueue(sisuId);
            }
            return CambioClaveObligatorioResultado.Cambiada;
        }

        public Task<(int Status, string Response, string Msg)> SetChangePassAsync(long sisuId, string oldPass, string newPass, string confirmPass, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetAllUsersAsync(bool marcarProtegidos, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<UserMutationRepositoryResult> RegistroAsync(string nombre, string apellido, string correo, string password, int estado, long actorSisuId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<UserMutationRepositoryResult> UpdateUsuarioAsync(long id, string nombre, string apellido, string correo, int estado, long actorSisuId, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetUserByIdAsync(long id, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task ResetPassAsync(long id, string newPass, long actorSisuId, CancellationToken cancellationToken) => throw new NotImplementedException();
    }

    private sealed class Login(ConcurrentDictionary<long, string> claves, ConcurrentDictionary<long, bool> bloqueados)
        : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository, ILoginModoSuperAdminRepository
    {
        private static (long Id, bool DobleFactor) Usuario(string correo) => correo.Trim().ToLowerInvariant() switch
        {
            Beto => (BetoId, true),
            Sara => (SaraId, true),
            _ => (AnaId, false)
        };

        private LoginRepositoryResult Validar(string correo, string pass)
        {
            var (id, df) = Usuario(correo);
            return bloqueados.ContainsKey(id)
                ? new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: LoginMotivoFallo.CuentaBloqueada, SisuIdIntento: id)
                : pass != claves[id]
                    ? new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: id)
                    : new LoginRepositoryResult(LoginOutcomeKind.Success, "OK", new Dictionary<string, object?> { ["SISU_ID"] = id, ["SISU_CORREO"] = correo },
                        SisuIdIntento: id, DobleFactorRequerido: df);
        }

        public Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken ct)
        {
            var r = Validar(correo, pass);
            return Task.FromResult(new ValidacionDobleFactorResult(r.Kind == LoginOutcomeKind.Success
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1 }], null, r.SisuIdIntento, correo)
                : new ValidacionCredencialesResult(null, r.Motivo, r.SisuIdIntento), r.DobleFactorRequerido));
        }

        public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken ct)
            => (await ValidarCredencialesDobleFactorAsync(correo, pass, ct)).Validacion;

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken ct)
            => (await ValidarCredencialesAsync(correo, pass, ct)).Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken ct)
        {
            var r = Validar(correo, pass);
            return Task.FromResult<object?>(r.Kind != LoginOutcomeKind.Success ? r
                : r with { Sistema = new Dictionary<string, object> { ["SIST_ID"] = idSistema }, AuthToken = "header.payload.signature" });
        }

        public Task<LoginRepositoryResult> ValidarUsuarioAsync(string correo, string pass, CancellationToken ct) => Task.FromResult(Validar(correo, pass));
        public Task<bool> CorreoDelUsuarioAsync(long sisuId, string correo, CancellationToken ct) => Task.FromResult(Usuario(correo).Id == sisuId);
        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken ct) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken ct) => throw new NotImplementedException();
    }
}
