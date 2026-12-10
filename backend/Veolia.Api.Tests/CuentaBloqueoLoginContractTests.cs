using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2 (S4) through the public HTTP contract of validate-credentials and login.
/// L8 ("Nunca mostrarlo (siempre genérico)"): a locked account gets exactly the generic wrong-credentials 401 — the same
/// bytes as a wrong password or an unknown e-mail, whether the typed password was right or wrong — and no session or
/// systems. Only the access log tells them apart: the attempt that reaches the limit writes LOGIN FALLIDO CLAVE_INCORRECTA
/// and BLOQUEO_CUENTA FALLIDO CUENTA_BLOQUEADA; every attempt on a locked account is LOGIN FALLIDO CUENTA_BLOQUEADA.
/// T2b (L7): a wrong password when the policy cannot be read still gets that 401 and its LOGIN FALLIDO.
/// </summary>
public sealed class CuentaBloqueoLoginContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Bloqueada = "bloqueada@veolia.com";
    private const long BloqueadaId = 77;
    private const string Limite = "limite@veolia.com";
    private const long LimiteId = 78;
    private const string Ana = "ana@veolia.com";
    private const long AnaId = TestJwt.AdminSisuId;
    private const string Nadie = "nadie@veolia.com";
    private const string ClientIp = "10.4.5.9";
    private const string CredencialesInvalidas = "Correo o contraseña inválida";
    private static readonly string Pass = TestPasswords.Compliant();

    // L8: the locked answer is byte for byte the wrong-password answer (and the unknown e-mail one), with either password.
    [Theory]
    [InlineData("/api/v1/auth/validate-credentials")]
    [InlineData("/api/v1/auth/login")]
    public async Task LockedAccount_CorrectAndWrongPassword_GetExactlyTheWrongPasswordAnswer(string url)
    {
        var (client, log) = Build();

        var generica = await RespuestaAsync(client, url, Ana, "otra");
        var desconocido = await RespuestaAsync(client, url, Nadie, "otra");
        var correcta = await RespuestaAsync(client, url, Bloqueada, Pass);
        var incorrecta = await RespuestaAsync(client, url, Bloqueada, "otra");

        AssertGenerica(generica);
        Assert.Equal(generica, desconocido);
        Assert.Equal(generica, correcta);
        Assert.Equal(generica, incorrecta);
        int? sistema = url.EndsWith("/login", StringComparison.Ordinal) ? 1 : null;
        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.CuentaBloqueada, BloqueadaId, Bloqueada, false, sistema, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.CuentaBloqueada, BloqueadaId, Bloqueada, false, sistema, ClientIp, null)
        ], log.Registros.Where(r => r.Correo == Bloqueada).ToArray());
    }

    // The attempt that reaches IntentosBloqueo: the generic answer and the lockout event after the failed login.
    [Theory]
    [InlineData("/api/v1/auth/validate-credentials")]
    [InlineData("/api/v1/auth/login")]
    public async Task TheLockingAttempt_GetsTheGenericAnswer_AndLogsTheLockout(string url)
    {
        var (client, log) = Build();

        var generica = await RespuestaAsync(client, url, Ana, "otra");
        var bloqueo = await RespuestaAsync(client, url, Limite, "otra");

        AssertGenerica(bloqueo);
        Assert.Equal(generica, bloqueo);
        int? sistema = url.EndsWith("/login", StringComparison.Ordinal) ? 1 : null;
        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveIncorrecta, LimiteId, Limite, false, sistema, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.BloqueoCuenta, LogAccesoResultados.Fallido, LogAccesoMotivos.CuentaBloqueada, LimiteId, Limite, false, sistema, ClientIp, null)
        ], log.Registros.Where(r => r.Correo == Limite).ToArray());
    }

    // PRESERVE: a wrong password below the limit keeps the generic answer (no codigo) and the single failed event.
    [Theory]
    [InlineData("/api/v1/auth/validate-credentials")]
    [InlineData("/api/v1/auth/login")]
    public async Task WrongPasswordBelowTheLimit_KeepsTheGenericAnswer(string url)
    {
        var (client, log) = Build();

        AssertGenerica(await RespuestaAsync(client, url, Ana, "otra"));
        int? sistema = url.EndsWith("/login", StringComparison.Ordinal) ? 1 : null;
        Assert.Equal(
            [new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveIncorrecta, AnaId, Ana, false, sistema, ClientIp, null)],
            log.Registros.ToArray());
    }

    // T2b (L7): the real LoginRepository with a policy that cannot be read: the wrong password is counted against the
    // most lenient limit (10, T3 L9) and answered with the generic 401 plus LOGIN FALLIDO CLAVE_INCORRECTA (never a 500).
    [Theory]
    [InlineData("/api/v1/auth/validate-credentials")]
    [InlineData("/api/v1/auth/login")]
    public async Task WrongPassword_PolicyReadFails_StillTheGeneric401_AndLoginFallido(string url)
    {
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO)", AudRecConnection.Tabla(
                ["SISU_ID", "SISU_NOMBRE", "SISU_APELLIDO", "SISU_CORREO", "SISU_PASS", "SISU_ESTADO", "SISU_DOBLEFACTOR", "SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"],
                [(decimal)AnaId, "Ana", "Pérez", Ana, BCrypt.Net.BCrypt.HashPassword(Pass, workFactor: 4), 1m, 0m, 0m, 0m]))
            .Responder("SELECT SISU_INTENTOS_FALLIDOS, SISU_BLOQUEADO FROM AUGE_SISUSUARIO WHERE SISU_ID", AudRecConnection.Tabla(
                ["SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"], [1m, 0m]));
        var repositorio = new LoginRepository(new AudRecFactory(db), new ConfigurationBuilder().Build(), new BcryptVerificadorClave(),
            new PoliticaQueFalla(), NullLogger<LoginRepository>.Instance, new OnceWarningLatch());
        var (client, log) = Build(repositorio);

        var respuesta = await RespuestaAsync(client, url, Ana, "otra");

        AssertGenerica(respuesta);
        Assert.Contains(db.Commands, c => c.Sql.StartsWith("UPDATE AUGE_SISUSUARIO SET SISU_INTENTOS_FALLIDOS = SISU_INTENTOS_FALLIDOS + 1", StringComparison.Ordinal)
            && Equals(c.Binds["maximo"], PoliticaClave.MasPermisiva.IntentosBloqueo));
        int? sistema = url.EndsWith("/login", StringComparison.Ordinal) ? 1 : null;
        Assert.Equal(
            [new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveIncorrecta, AnaId, Ana, false, sistema, ClientIp, null)],
            log.Registros.ToArray());
    }

    // The new event and reason have their own Spanish labels (access list, exports, panel).
    [Fact]
    public void LockoutEventAndReason_HaveTheirLabels_AndTheReasonIsAFailedLoginReason()
    {
        Assert.Equal("BLOQUEO_CUENTA", LogAccesoEventos.BloqueoCuenta);
        Assert.Equal("CUENTA_BLOQUEADA", LogAccesoMotivos.CuentaBloqueada);
        Assert.Equal("Cuenta bloqueada por contraseñas fallidas", LogAccesoEventos.Etiqueta(LogAccesoEventos.BloqueoCuenta));
        Assert.Equal("Cuenta bloqueada por intentos fallidos", LogAccesoMotivos.Etiqueta(LogAccesoMotivos.CuentaBloqueada));
        Assert.Contains(LogAccesoEventos.BloqueoCuenta, LogAccesoEventos.Todos);
        Assert.Contains(LogAccesoMotivos.CuentaBloqueada, LogAccesoMotivos.Todos);
        Assert.Equal(LogAccesoMotivos.CuentaBloqueada, LogAccesoMotivos.Desde(LoginMotivoFallo.CuentaBloqueada));
    }

    // The generic wrong-credentials 401 of both routes: { status, message } and nothing else (no codigo, session or systems).
    private static void AssertGenerica((HttpStatusCode Status, string Cuerpo) respuesta)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.Status);
        using var doc = JsonDocument.Parse(respuesta.Cuerpo);
        var cuerpo = doc.RootElement;
        Assert.Equal(["message", "status"], cuerpo.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal((401, CredencialesInvalidas), (cuerpo.GetProperty("status").GetInt32(), cuerpo.GetProperty("message").GetString()));
    }

    private static async Task<(HttpStatusCode Status, string Cuerpo)> RespuestaAsync(HttpClient client, string url, string correo, string pass)
    {
        var respuesta = await PostAsync(client, url, new { correo, pass, idSistema = 1 });
        return (respuesta.StatusCode, await respuesta.Content.ReadAsStringAsync());
    }

    private (HttpClient Client, StubLogAccesoRepository Log) Build(ILoginRepository? repositorio = null)
    {
        var log = new StubLogAccesoRepository();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new IpFija(ClientIp));
            services.RemoveAll<ILoginRepository>();
            services.AddSingleton(repositorio ?? new LoginConBloqueo());
            services.RemoveAll<ILogAccesoRepository>();
            services.AddSingleton<ILogAccesoRepository>(log);
        })).CreateClient();
        return (client, log);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body) => client.PostAsJsonAsync(url, body);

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
    /// The outcomes LoginRepository reports (CuentaBloqueoLoginRepositoryTests): <see cref="Bloqueada"/> is locked (any
    /// password), a wrong password for <see cref="Limite"/> is the attempt that locks it, <see cref="Nadie"/> does not
    /// exist, and a wrong password for anyone else is a plain failure below the limit.
    /// </summary>
    private sealed class PoliticaQueFalla : IPoliticaClaveRepository
    {
        public Task<PoliticaClave> GetAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("AUGE_POLITICACLAVE no disponible");

        public Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class LoginConBloqueo : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository
    {
        private static (LoginMotivoFallo? Motivo, long? Id, bool Bloqueo) Fallo(string correo, string pass) => correo switch
        {
            Nadie => (LoginMotivoFallo.UsuarioInexistente, null, false),
            Bloqueada => (LoginMotivoFallo.CuentaBloqueada, BloqueadaId, false),
            Limite when pass != Pass => (LoginMotivoFallo.ClaveIncorrecta, LimiteId, true),
            _ when pass != Pass => (LoginMotivoFallo.ClaveIncorrecta, AnaId, false),
            _ => (null, AnaId, false)
        };

        public Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            var (motivo, id, bloqueo) = Fallo(correo, pass);
            var validacion = motivo is null
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1, ["SIST_NOMBRE"] = "Regulator" }], null, id, correo)
                : new ValidacionCredencialesResult(null, motivo, id, BloqueoAplicado: bloqueo);
            return Task.FromResult(new ValidacionDobleFactorResult(validacion, false));
        }

        public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion;

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            var (motivo, id, bloqueo) = Fallo(correo, pass);
            return Task.FromResult<object?>(motivo is null
                ? throw new NotSupportedException("these tests only send failed logins")
                : new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, CredencialesInvalidas, Motivo: motivo, SisuIdIntento: id, BloqueoAplicado: bloqueo));
        }

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
