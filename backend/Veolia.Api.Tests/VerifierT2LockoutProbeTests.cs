using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.Usuarios;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// Verifier probes, odd/tasks/politica-clave-parametrizable.md T2 (S4, S5): the superadmin mode of POST login
/// (idSistema -1) gives the same answer as the other paths; boundary inputs on a locked account; the password
/// reset statements never touch the lockout columns.
/// T2b adaptation (L8, "Nunca mostrarlo (siempre genérico)"): the locked answer is now exactly the generic wrong-password
/// 401 (no locked message, no codigo), so the first two probes compare it with a plain wrong password (<see cref="Otra"/>).
/// </summary>
public sealed class VerifierT2LockoutProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Bloqueada = "sa-bloqueada@veolia.com";
    private const string Limite = "sa-limite@veolia.com";
    private const string Otra = "sa-otra@veolia.com";
    private const string Mensaje = "Correo o contraseña inválida";
    private static readonly string Pass = TestPasswords.Compliant();

    // S4 (L8): superadmin mode, locked account, correct vs wrong password -> the generic 401 of a plain wrong password.
    [Fact]
    public async Task S4_SuperAdminMode_LockedAccount_SameAnswerWhateverThePassword()
    {
        var (client, log) = Build();

        var generica = await client.PostAsJsonAsync("/api/v1/auth/login", new { correo = Otra, pass = "otra", idSistema = AuthJwt.IdSistemaSuperAdmin });
        var correcta = await client.PostAsJsonAsync("/api/v1/auth/login", new { correo = Bloqueada, pass = Pass, idSistema = AuthJwt.IdSistemaSuperAdmin });
        var incorrecta = await client.PostAsJsonAsync("/api/v1/auth/login", new { correo = Bloqueada, pass = "otra", idSistema = AuthJwt.IdSistemaSuperAdmin });

        var texto = await correcta.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, correcta.StatusCode);
        Assert.Equal((correcta.StatusCode, texto), (incorrecta.StatusCode, await incorrecta.Content.ReadAsStringAsync()));
        Assert.Equal((generica.StatusCode, await generica.Content.ReadAsStringAsync()), (correcta.StatusCode, texto));
        using var doc = JsonDocument.Parse(texto);
        Assert.Equal(Mensaje, doc.RootElement.GetProperty("message").GetString());
        Assert.False(doc.RootElement.TryGetProperty("codigo", out _));
        var bloqueada = log.Registros.Where(r => r.Correo == Bloqueada).ToArray();
        Assert.All(bloqueada, r => Assert.Equal((LogAccesoEventos.Login, LogAccesoMotivos.CuentaBloqueada, (int?)null), (r.Evento, r.Motivo, r.IdSistema)));
        Assert.Equal(2, bloqueada.Length);
    }

    // S4 (L8): superadmin mode, the locking attempt -> the generic answer, LOGIN + BLOQUEO_CUENTA, no system stored.
    [Fact]
    public async Task S4_SuperAdminMode_LockingAttempt_LogsTheLockout()
    {
        var (client, log) = Build();

        var respuesta = await client.PostAsJsonAsync("/api/v1/auth/login", new { correo = Limite, pass = "otra", idSistema = AuthJwt.IdSistemaSuperAdmin });

        Assert.Equal(HttpStatusCode.Unauthorized, respuesta.StatusCode);
        var texto = await respuesta.Content.ReadAsStringAsync();
        Assert.DoesNotContain("CUENTA_BLOQUEADA", texto);
        using var doc = JsonDocument.Parse(texto);
        Assert.Equal(Mensaje, doc.RootElement.GetProperty("message").GetString());
        Assert.Equal(
            [(LogAccesoEventos.Login, LogAccesoMotivos.ClaveIncorrecta, (int?)null), (LogAccesoEventos.BloqueoCuenta, LogAccesoMotivos.CuentaBloqueada, (int?)null)],
            log.Registros.Select(r => (r.Evento, r.Motivo, r.IdSistema)).ToArray());
    }

    // S4 boundaries: a locked account is refused as locked with an empty password, with an unusable stored hash and when
    // also inactive; nothing is written and the policy is not read.
    [Theory]
    [InlineData("", "HASH", 1)]
    [InlineData("PASS", null, 1)]
    [InlineData("PASS", "HASH", 0)]
    public async Task S4_LockedAccount_BoundaryInputs_RefusedAsLocked_NoWrite(string pass, string? hash, int estado)
    {
        var real = BCrypt.Net.BCrypt.HashPassword(Pass, workFactor: 4);
        var db = new AudRecConnection().Responder("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO)",
            Tabla(["SISU_ID", "SISU_NOMBRE", "SISU_APELLIDO", "SISU_CORREO", "SISU_PASS", "SISU_ESTADO", "SISU_DOBLEFACTOR", "SISU_INTENTOS_FALLIDOS", "SISU_BLOQUEADO"],
                [9m, "A", "B", "x@veolia.com", hash is null ? "" : real, (decimal)estado, 0m, 3m, 1m]));
        var politica = new StubPoliticaClaveRepository();
        var repo = new LoginRepository(new AudRecFactory(db), Config(), new BcryptVerificadorClave(), politica,
            NullLogger<LoginRepository>.Instance, new OnceWarningLatch());

        var r = await repo.ValidarCredencialesDobleFactorAsync("x@veolia.com", pass == "PASS" ? Pass : pass, default);

        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.CuentaBloqueada, 9), r.Validacion);
        Assert.DoesNotContain(db.Sqls, q => q.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.TransactionEvents);
        Assert.Empty(politica.Calls);
    }

    // S5: a password reset never unlocks; the unlock clears all three columns and only on a locked row.
    [Fact]
    public void S5_ResetDoesNotTouchLockout_UnlockClearsAll()
    {
        Assert.DoesNotContain("SISU_BLOQUEADO", UsuarioEscritura.RestablecerClaveSql);
        Assert.DoesNotContain("SISU_INTENTOS_FALLIDOS", UsuarioEscritura.RestablecerClaveSql);
        var sql = System.Text.RegularExpressions.Regex.Replace(UsuarioEscritura.DesbloquearSql, @"\s+", " ").Trim();
        Assert.Contains("SISU_BLOQUEADO = 0, SISU_INTENTOS_FALLIDOS = 0, SISU_FECHA_BLOQUEO = NULL", sql);
        Assert.EndsWith("WHERE SISU_ID = :id AND SISU_BLOQUEADO = 1", sql);
    }

    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build();

    private (HttpClient, StubLogAccesoRepository) Build()
    {
        var log = new StubLogAccesoRepository();
        var client = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
        {
            services.RemoveAll<ILoginRepository>();
            services.AddSingleton<ILoginRepository>(new ModoConBloqueo());
            services.RemoveAll<ILogAccesoRepository>();
            services.AddSingleton<ILogAccesoRepository>(log);
        })).CreateClient();
        return (client, log);
    }

    private sealed class ModoConBloqueo : ILoginRepository, ILoginModoSuperAdminRepository
    {
        public Task<LoginRepositoryResult> ValidarUsuarioAsync(string correo, string pass, CancellationToken cancellationToken)
            => Task.FromResult(correo switch
            {
                Bloqueada => new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: LoginMotivoFallo.CuentaBloqueada, SisuIdIntento: 90),
                Otra => new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: 92),
                _ => new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: LoginMotivoFallo.ClaveIncorrecta, SisuIdIntento: 91, BloqueoAplicado: true)
            });

        public Task<bool> CorreoDelUsuarioAsync(long sisuId, string correo, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
