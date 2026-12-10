using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Tests;

// Verifier probe (L11 item 4, concurrency): validate-credentials read the flag as off, the admin turns the second factor on
// while that request is still in flight, then the change token is issued: does it survive and rotate the password?
// politica-clave-parametrizable T3d (L12): it must not (401 CAMBIO_CLAVE_VENCIDO, nothing stored).
public sealed class CambioClaveActivacionDobleFactorRaceTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const long AnaId = TestJwt.AdminSisuId;
    private static readonly string Pass = TestPasswords.Compliant();

    [Fact]
    public async Task TokenIssuedByARequestInFlightDuringActivation_IsRefused_AndRotatesNothing()
    {
        var politica = new PoliticaBloqueante(PoliticaClave.PorDefecto with { LongitudMinima = 40 });
        var claves = new ConcurrentDictionary<long, string> { [AnaId] = Pass };
        var usuarios = new CambioClaveObligatorioContractTests.UsuariosConClave(claves);
        using var app = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
        {
            services.RemoveAll<ILoginRepository>();
            services.AddSingleton<ILoginRepository>(new LoginAnaSinFactor());
            services.RemoveAll<IPoliticaClaveRepository>();
            services.AddSingleton<IPoliticaClaveRepository>(politica);
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(new PerfilAplicado());
            services.RemoveAll<IUsuariosRepository>();
            services.AddSingleton<IUsuariosRepository>(usuarios);
        }));
        var client = app.CreateClient();

        var validar = client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = "ana@veolia.com", pass = Pass });
        await politica.Entro.Task.WaitAsync(TimeSpan.FromSeconds(10)); // flag already read as 0

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/superadmin/activarDobleFactor") { Content = JsonContent.Create(new { sisuId = AnaId }) };
        req.Headers.Add("x-access-token", TestJwt.BuildModoSuperAdmin());
        var activar = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, activar.StatusCode);

        politica.Soltar.SetResult();
        var respuesta = await validar;
        var texto = await respuesta.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        using var doc = JsonDocument.Parse(texto);
        var token = doc.RootElement.GetProperty("cambioClave").GetProperty("token").GetString();

        var nueva = TestPasswords.Compliant(40);
        var cambio = await client.PostAsJsonAsync("/api/v1/auth/cambioClaveObligatorio", new { cambioClaveToken = token, newPass = nueva, confirmPass = nueva });
        var cuerpo = await cambio.Content.ReadAsStringAsync();
        // Desired (L11 item 4): 401 CAMBIO_CLAVE_VENCIDO.
        Assert.True(cambio.StatusCode == HttpStatusCode.Unauthorized, $"expected 401, got {(int)cambio.StatusCode}: {cuerpo}");
        Assert.Equal("CAMBIO_CLAVE_VENCIDO", JsonDocument.Parse(cuerpo).RootElement.GetProperty("codigo").GetString());
        Assert.Empty(usuarios.Cambios);
        Assert.Equal(Pass, claves[AnaId]);

        // The token was dropped: a second try is refused too and still stores nothing.
        var otra = await client.PostAsJsonAsync("/api/v1/auth/cambioClaveObligatorio", new { cambioClaveToken = token, newPass = nueva, confirmPass = nueva });
        Assert.Equal(HttpStatusCode.Unauthorized, otra.StatusCode);
        Assert.Empty(usuarios.Cambios);
    }

    private sealed class PoliticaBloqueante(PoliticaClave p) : IPoliticaClaveRepository
    {
        internal TaskCompletionSource Entro { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Soltar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int llamadas;

        public async Task<PoliticaClave> GetAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref llamadas) == 1)
            {
                Entro.SetResult();
                await Soltar.Task;
            }
            return p;
        }

        public Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class PerfilAplicado : ISuperAdminPerfilRepository
    {
        public Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UsuarioPerfil>>([]);
        public Task<CambioDobleFactorResultado> CambiarDobleFactorAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
            => Task.FromResult(new CambioDobleFactorResultado(CuentaSuperAdminResultado.Aplicado));
        public Task<CambioPerfilResultado> CambiarPerfilAsync(long objetivoSisuId, bool superAdmin, long actorSisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CuentaSuperAdminResultado> RestablecerClaveAsync(long objetivoSisuId, string nuevaClave, long actorSisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CuentaSuperAdminResultado> CambiarEstadoAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class LoginAnaSinFactor : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository
    {
        public Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
            => Task.FromResult(new ValidacionDobleFactorResult(pass == Pass
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1, ["SIST_NOMBRE"] = "Regulator" }], null, AnaId, correo)
                : new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, AnaId), false));
        public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion;
        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;
        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
