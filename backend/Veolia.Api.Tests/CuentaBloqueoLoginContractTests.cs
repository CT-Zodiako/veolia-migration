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

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2 (S4) through the public HTTP contract of validate-credentials and login.
/// A locked account gets 401 <c>{ status, message, codigo: "CUENTA_BLOQUEADA" }</c> with the same Spanish message whether
/// the typed password was right or wrong (nothing tells them apart), and no session or systems. The attempt that reaches
/// the limit gets that same answer and writes two access events: LOGIN FALLIDO CLAVE_INCORRECTA and BLOQUEO_CUENTA
/// FALLIDO CUENTA_BLOQUEADA. Every attempt on a locked account is LOGIN FALLIDO CUENTA_BLOQUEADA. A wrong password below
/// the limit keeps the generic 401 "Correo o contraseña inválida" (no codigo), as before.
/// </summary>
public sealed class CuentaBloqueoLoginContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Bloqueada = "bloqueada@veolia.com";
    private const long BloqueadaId = 77;
    private const string Limite = "limite@veolia.com";
    private const long LimiteId = 78;
    private const string Ana = "ana@veolia.com";
    private const long AnaId = TestJwt.AdminSisuId;
    private const string ClientIp = "10.4.5.9";
    private const string CredencialesInvalidas = "Correo o contraseña inválida";
    private const string CuentaBloqueadaMessage = "Su cuenta está bloqueada por intentos fallidos de contraseña. Solicite a un administrador que la desbloquee.";
    private static readonly string Pass = TestPasswords.Compliant();

    [Theory]
    [InlineData("/api/v1/auth/validate-credentials")]
    [InlineData("/api/v1/auth/login")]
    public async Task LockedAccount_CorrectAndWrongPassword_GetTheSameLockedAnswer(string url)
    {
        var (client, log) = Build();

        var correcta = await PostAsync(client, url, new { correo = Bloqueada, pass = Pass, idSistema = 1 });
        var incorrecta = await PostAsync(client, url, new { correo = Bloqueada, pass = "otra", idSistema = 1 });

        var textoCorrecta = await correcta.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, correcta.StatusCode);
        Assert.Equal((correcta.StatusCode, textoCorrecta), (incorrecta.StatusCode, await incorrecta.Content.ReadAsStringAsync()));
        await AssertBloqueadaAsync(textoCorrecta);
        int? sistema = url.EndsWith("/login", StringComparison.Ordinal) ? 1 : null;
        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.CuentaBloqueada, BloqueadaId, Bloqueada, false, sistema, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.CuentaBloqueada, BloqueadaId, Bloqueada, false, sistema, ClientIp, null)
        ], log.Registros.ToArray());
    }

    // The attempt that reaches IntentosBloqueo: the locked answer and the lockout event after the failed login.
    [Theory]
    [InlineData("/api/v1/auth/validate-credentials")]
    [InlineData("/api/v1/auth/login")]
    public async Task TheLockingAttempt_GetsTheLockedAnswer_AndLogsTheLockout(string url)
    {
        var (client, log) = Build();

        var respuesta = await PostAsync(client, url, new { correo = Limite, pass = "otra", idSistema = 1 });

        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        await AssertBloqueadaAsync(await respuesta.Content.ReadAsStringAsync());
        int? sistema = url.EndsWith("/login", StringComparison.Ordinal) ? 1 : null;
        Assert.Equal(
        [
            new RegistroAcceso(LogAccesoEventos.Login, LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveIncorrecta, LimiteId, Limite, false, sistema, ClientIp, null),
            new RegistroAcceso(LogAccesoEventos.BloqueoCuenta, LogAccesoResultados.Fallido, LogAccesoMotivos.CuentaBloqueada, LimiteId, Limite, false, sistema, ClientIp, null)
        ], log.Registros.ToArray());
    }

    // PRESERVE: a wrong password below the limit keeps the generic answer (no codigo) and the single failed event.
    [Theory]
    [InlineData("/api/v1/auth/validate-credentials")]
    [InlineData("/api/v1/auth/login")]
    public async Task WrongPasswordBelowTheLimit_KeepsTheGenericAnswer(string url)
    {
        var (client, log) = Build();

        var respuesta = await PostAsync(client, url, new { correo = Ana, pass = "otra", idSistema = 1 });

        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        var cuerpo = await JsonAsync(respuesta);
        Assert.Equal(["message", "status"], cuerpo.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal((401, CredencialesInvalidas), (cuerpo.GetProperty("status").GetInt32(), cuerpo.GetProperty("message").GetString()));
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

    private static async Task AssertBloqueadaAsync(string texto)
    {
        using var doc = JsonDocument.Parse(texto);
        var cuerpo = doc.RootElement;
        Assert.Equal(["codigo", "message", "status"], cuerpo.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal((401, CuentaBloqueadaMessage, "CUENTA_BLOQUEADA"),
            (cuerpo.GetProperty("status").GetInt32(), cuerpo.GetProperty("message").GetString(), cuerpo.GetProperty("codigo").GetString()));
        Assert.DoesNotContain("auth_token", texto);
        Assert.DoesNotContain("sistemas", texto);
        await Task.CompletedTask;
    }

    private (HttpClient Client, StubLogAccesoRepository Log) Build()
    {
        var log = new StubLogAccesoRepository();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new IpFija(ClientIp));
            services.RemoveAll<ILoginRepository>();
            services.AddSingleton<ILoginRepository>(new LoginConBloqueo());
            services.RemoveAll<ILogAccesoRepository>();
            services.AddSingleton<ILogAccesoRepository>(log);
        })).CreateClient();
        return (client, log);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body) => client.PostAsJsonAsync(url, body);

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
    /// The outcomes LoginRepository reports (CuentaBloqueoLoginRepositoryTests): <see cref="Bloqueada"/> is locked (any
    /// password), a wrong password for <see cref="Limite"/> is the attempt that locks it, and a wrong password for anyone
    /// else is a plain failure below the limit.
    /// </summary>
    private sealed class LoginConBloqueo : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository
    {
        private static (LoginMotivoFallo? Motivo, long Id, bool Bloqueo) Fallo(string correo, string pass) => correo switch
        {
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
