using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Tests;

/// <summary>
/// Verifier probes, odd/tasks/politica-clave-parametrizable.md T3 (S6), kept as tests by T3b (L10 item 10; the observation-only
/// P6 is covered by CambioClaveObligatorioContractTests.Login_WithAProofIssuedBeforeThePolicyTightened_OpensNoSession_AndDropsTheProof).
/// </summary>
public sealed class CambioClaveVerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Ana = "ana@veolia.com";
    private const long AnaId = TestJwt.AdminSisuId;
    private const string Ruta = "/api/v1/auth/cambioClaveObligatorio";
    private static readonly string NoCumple = TestPasswords.LettersOnly(12);
    private static readonly string Nueva = TestPasswords.Compliant(18);
    private static readonly DateTime Inicio = new(2026, 12, 7, 12, 0, 0);

    private static CambioClaveSesiones Sesiones(SegundoFactorReloj reloj) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build(), reloj);

    // S6 single use under concurrency: exactly one of many parallel claims wins.
    [Fact]
    public async Task P1_ParallelClaims_OnlyOneWins()
    {
        var cambios = Sesiones(new SegundoFactorReloj(Inicio));
        var token = cambios.Emitir(AnaId);
        var ganadores = (await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => cambios.Consumir(token, AnaId))))).Count(g => g);
        Assert.Equal(1, ganadores);
        Assert.Null(cambios.Leer(token));
    }

    // S6 bound to the user: a correctly signed token naming another user over a live record is refused and spends nothing.
    [Fact]
    public void P2_SignedTokenWithForeignSub_OverALiveRecord_IsRefused()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var cambios = Sesiones(reloj);
        var real = cambios.Emitir(AnaId);
        var jti = JsonDocument.Parse(B64(real.Split('.')[1])).RootElement.GetProperty("jti").GetString()!;
        var ajeno = AuthJwtProposito.Emitir(TestJwt.Secret, CambioClaveSesiones.Proposito,
            new Dictionary<string, object> { ["sub"] = TestJwt.NonAdminSisuId, ["jti"] = jti }, reloj.GetUtcNow(), TimeSpan.FromMinutes(5));
        Assert.Null(cambios.Leer(ajeno));
        Assert.False(cambios.Consumir(ajeno, TestJwt.NonAdminSisuId));
        Assert.True(cambios.Consumir(real, AnaId));
    }

    // S6: a failed write during the change is a 5xx, stores nothing, does not spend the token, and neither the token nor the
    // passwords reach the technical log. T3b adaptation (L10 item 2): a policy that cannot be read is no longer a 5xx; the
    // change checks the most lenient policy (like validate-credentials), so the 5xx here comes from the write, during the
    // same outage, and the retry succeeds while the policy is still unreadable.
    [Fact]
    public async Task P3_PolicyReadFailsDuringChange_LenientCheck_FailedWrite5xx_TokenKept_NothingLogged()
    {
        var e = Entorno();
        var token = await TokenAsync(e);
        e.Politica.Falla = true;
        e.Usuarios.FallarSinEscribir = true;

        var r = await e.Client.PostAsJsonAsync(Ruta, new { cambioClaveToken = token, newPass = Nueva, confirmPass = Nueva });

        Assert.True((int)r.StatusCode >= 500, $"got {(int)r.StatusCode}"); // global handler: Oracle connection errors map to 502
        Assert.Empty(e.Usuarios.Cambios);
        var logs = string.Join("\n", e.Logs.Lineas);
        Assert.Contains("cambioClaveToken", logs); // the error log did capture the (masked) body
        Assert.DoesNotContain(token, logs);
        Assert.DoesNotContain(Nueva, logs);
        Assert.DoesNotContain(token.Split('.')[1], logs);
        Assert.Equal(HttpStatusCode.OK, (await e.Client.PostAsJsonAsync(Ruta, new { cambioClaveToken = token, newPass = Nueva, confirmPass = Nueva })).StatusCode);
        Assert.DoesNotContain(token, string.Join("\n", e.Logs.Lineas));
    }

    // S6: missing new password and confirmation is a policy 400, never a 500, nothing stored, token kept.
    [Fact]
    public async Task P4_MissingPasswords_Are400_NotA500()
    {
        var e = Entorno();
        var token = await TokenAsync(e);
        var r = await e.Client.PostAsJsonAsync(Ruta, new { cambioClaveToken = token });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("CLAVE_NO_CUMPLE_POLITICA", JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("codigo").GetString());
        Assert.Empty(e.Usuarios.Cambios);
        Assert.Equal(HttpStatusCode.OK, (await e.Client.PostAsJsonAsync(Ruta, new { cambioClaveToken = token, newPass = Nueva, confirmPass = Nueva })).StatusCode);
    }

    // Program.cs: only the exact path is anonymous; a trailing-slash variant still needs a session token (fail closed).
    [Fact]
    public async Task P5_RouteVariants_FailClosed()
    {
        var e = Entorno();
        var token = await TokenAsync(e);
        var conBarra = await e.Client.PostAsJsonAsync(Ruta + "/", new { cambioClaveToken = token, newPass = Nueva, confirmPass = Nueva });
        Console.WriteLine($"P5 trailing slash: {(int)conBarra.StatusCode}");
        Assert.NotEqual(HttpStatusCode.OK, conBarra.StatusCode);
        Assert.Empty(e.Usuarios.Cambios);
    }

    private static byte[] B64(string s) { s = s.Replace('-', '+').Replace('_', '/'); return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=')); }

    private static async Task<string> TokenAsync(Contexto e)
    {
        var r = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = Ana, pass = NoCumple });
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("cambioClave").GetProperty("token").GetString()!;
    }

    private sealed record Contexto(HttpClient Client, PoliticaConmutable Politica, CambioClaveObligatorioContractTests.UsuariosConClave Usuarios, Captura Logs);

    private Contexto Entorno(string? clave = null)
    {
        var claves = new ConcurrentDictionary<long, string> { [AnaId] = clave ?? NoCumple };
        var usuarios = new CambioClaveObligatorioContractTests.UsuariosConClave(claves);
        var politica = new PoliticaConmutable();
        var captura = new Captura();
        var host = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureLogging(l => l.AddProvider(captura).SetMinimumLevel(LogLevel.Trace));
            b.ConfigureServices(s =>
            {
                s.RemoveAll<ILoginRepository>();
                s.AddSingleton<ILoginRepository>(new LoginSimple(claves));
                s.RemoveAll<IUsuariosRepository>();
                s.AddSingleton<IUsuariosRepository>(usuarios);
                s.RemoveAll<IPoliticaClaveRepository>();
                s.AddSingleton<IPoliticaClaveRepository>(politica);
                s.RemoveAll<ILogAccesoRepository>();
                s.AddSingleton<ILogAccesoRepository>(new StubLogAccesoRepository());
            });
        });
        return new Contexto(host.CreateClient(), politica, usuarios, captura);
    }

    private sealed class PoliticaConmutable : IPoliticaClaveRepository
    {
        public volatile bool Falla;
        public PoliticaClave Politica { get; set; } = PoliticaClave.PorDefecto;
        public Task<PoliticaClave> GetAsync(CancellationToken cancellationToken)
            => Falla ? throw SuperAdminRepositoryFailClosedTests.MakeOra(3135) : Task.FromResult(Politica);
        public Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    internal sealed class Captura : ILoggerProvider
    {
        public ConcurrentQueue<string> Lineas { get; } = new();
        public ILogger CreateLogger(string categoryName) => new L(this);
        public void Dispose() { }
        private sealed class L(Captura c) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var props = state is IEnumerable<KeyValuePair<string, object?>> kv ? string.Join(";", kv.Select(p => $"{p.Key}={p.Value}")) : "";
                c.Lineas.Enqueue($"{formatter(state, exception)} | {props} | {exception}");
            }
        }
    }

    private sealed class LoginSimple(ConcurrentDictionary<long, string> claves) : ILoginRepository, ILoginDobleFactorRepository
    {
        private LoginRepositoryResult Validar(string pass) => pass != claves[AnaId]
            ? new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: AnaId)
            : new LoginRepositoryResult(LoginOutcomeKind.Success, "OK", new Dictionary<string, object?> { ["SISU_ID"] = AnaId }, SisuIdIntento: AnaId, DobleFactorRequerido: false);

        public Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            var r = Validar(pass);
            return Task.FromResult(new ValidacionDobleFactorResult(r.Kind == LoginOutcomeKind.Success
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1 }], null, AnaId, correo)
                : new ValidacionCredencialesResult(null, r.Motivo, AnaId), false));
        }

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion.Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            var r = Validar(pass);
            return Task.FromResult<object?>(r.Kind != LoginOutcomeKind.Success ? r
                : r with { Sistema = new Dictionary<string, object> { ["SIST_ID"] = 1 }, AuthToken = "header.payload.signature" });
        }

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
