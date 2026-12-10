using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/seguridad.md T8b (S1, S4, S6; L57 user decision "Desde Superadministradores (recomendado)"): from the
/// Superadministradores screen a superadmin resets the password of another superadmin account (active F2 policy) and
/// deactivates or reactivates superadmin accounts (audited, last active superadmin kept, RF-F6-5). Contract:
///   POST api/v1/auth/superadmin/restablecerClave { sisuId, password }
///   POST api/v1/auth/superadmin/desactivar { sisuId }
///   POST api/v1/auth/superadmin/reactivar { sisuId }
/// Only a superadmin may call them (403 before anything is read, RF-F6-4); normal accounts stay with the admins in
/// Usuarios (400), and the rest of Usuarios stays closed to superadmins (S6).
/// </summary>
public sealed class SuperAdminCuentasContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string ExclusivoMessage = "El perfil superadministrador solo puede acceder a la sección de superadministración.";
    private const string ObjetivoNoSuperAdminMessage = "El usuario no es superadministrador: su cuenta se administra desde Usuarios.";
    private const string MismaCuentaMessage = "Para su propia cuenta use Cambiar contraseña, que pide la contraseña actual.";
    private const string UltimaDesactivacionMessage = "No se puede desactivar al último superadministrador activo: otorgue el perfil a otro usuario antes de desactivarlo.";

    // ---------- Authorization (RF-F6-4) ----------

    [Theory]
    [InlineData(TestJwt.AdminSisuId, "/api/v1/auth/superadmin/restablecerClave")]
    [InlineData(TestJwt.AdminSisuId, "/api/v1/auth/superadmin/desactivar")]
    [InlineData(TestJwt.AdminSisuId, "/api/v1/auth/superadmin/reactivar")]
    [InlineData(TestJwt.NonAdminSisuId, "/api/v1/auth/superadmin/restablecerClave")]
    [InlineData(TestJwt.NonAdminSisuId, "/api/v1/auth/superadmin/desactivar")]
    [InlineData(TestJwt.NonAdminSisuId, "/api/v1/auth/superadmin/reactivar")]
    public async Task NonSuperAdmin_IsDenied_AndNothingIsTouched(long sisuId, string url)
    {
        var (client, perfil) = Build();

        var response = await PostAsync(client, url, new { sisuId = 44, password = TestPasswords.Compliant() }, TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, await MessageAsync(response));
        Assert.Empty(perfil.Calls);
    }

    [Theory]
    [InlineData("/api/v1/auth/superadmin/restablecerClave")]
    [InlineData("/api/v1/auth/superadmin/desactivar")]
    [InlineData("/api/v1/auth/superadmin/reactivar")]
    public async Task MissingSisuId_Returns400_AndNothingIsTouched(string url)
    {
        var (client, perfil) = Build();

        var response = await PostAsync(client, url, new { password = TestPasswords.Compliant() }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SuperAdminMensajes.UsuarioObligatorio, await MessageAsync(response));
        Assert.Empty(perfil.Calls);
    }

    // S6 unchanged: the Usuarios endpoints stay closed to a superadmin, also on a superadmin target.
    [Theory]
    [InlineData("/api/v1/auth/resetPass")]
    [InlineData("/api/v1/auth/updateUsuario")]
    public async Task SuperAdmin_UsuariosWrites_StayDenied(string url)
    {
        var (client, _) = Build();
        factory.Actores.Clear();

        var response = await PostAsync(client, url,
            new { id = 304, nombre = "Sol", apellido = "Admin", correo = "sol@veolia.com", estado = 0 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ExclusivoMessage, await MessageAsync(response));
        Assert.Empty(factory.Actores);
    }

    // ---------- Restablecer contraseña (F2 policy, RF-F2-5/8) ----------

    [Fact]
    public async Task RestablecerClave_SuperAdmin_AppliesWithTheActingUser_AndNeverEchoesThePassword()
    {
        var (client, perfil) = Build();
        var clave = TestPasswords.Compliant();

        var response = await PostAsync(client, "/api/v1/auth/superadmin/restablecerClave", new { sisuId = 304, password = clave }, TestJwt.BuildModoSuperAdmin());
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Contraseña restablecida", JsonDocument.Parse(body).RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain(clave, body);
        Assert.Equal($"Clave:304:{clave}:{TestJwt.SuperAdminSisuId}", Assert.Single(perfil.Calls));
    }

    // Criteria F2: a direct API call with a non-compliant password is rejected with the unmet rules; nothing stored.
    // Default policy (odd/tasks/politica-clave-parametrizable.md S1-S3): 15 characters, 3 numbers, 3 specials.
    [Theory]
    [InlineData("aaaaaaaa123#$%", "La contraseña no cumple la política de seguridad: debe tener al menos 15 caracteres.")]
    [InlineData("aaaaaaaaaa12#$%", "La contraseña no cumple la política de seguridad: debe incluir al menos 3 números.")]
    [InlineData("aaaaaaaaaa123#$", "La contraseña no cumple la política de seguridad: debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número).")]
    [InlineData(null, "La contraseña no cumple la política de seguridad: debe tener al menos 15 caracteres; debe incluir al menos 3 números; debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número).")]
    public async Task RestablecerClave_PolicyViolation_Returns400WithTheRules_AndNothingIsStored(string? clave, string message)
    {
        var (client, perfil) = Build();

        var response = await PostAsync(client, "/api/v1/auth/superadmin/restablecerClave", new { sisuId = 304, password = clave }, TestJwt.BuildModoSuperAdmin());
        var json = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, json.GetProperty("message").GetString());
        Assert.NotEqual(0, json.GetProperty("incumplimientos").GetArrayLength());
        Assert.Empty(perfil.Calls);
    }

    [Theory]
    [InlineData(CuentaSuperAdminResultado.UsuarioNoEncontrado, HttpStatusCode.NotFound, SuperAdminMensajes.UsuarioNoEncontrado)]
    [InlineData(CuentaSuperAdminResultado.ObjetivoNoSuperAdmin, HttpStatusCode.BadRequest, ObjetivoNoSuperAdminMessage)]
    [InlineData(CuentaSuperAdminResultado.MismaCuenta, HttpStatusCode.BadRequest, MismaCuentaMessage)]
    [InlineData(CuentaSuperAdminResultado.ActorNoSuperAdmin, HttpStatusCode.Forbidden, NotSuperAdminMessage)]
    public async Task RestablecerClave_RepositoryOutcome_IsMapped(CuentaSuperAdminResultado resultado, HttpStatusCode status, string message)
    {
        var (client, perfil) = Build();
        perfil.Resultado = resultado;

        var response = await PostAsync(client, "/api/v1/auth/superadmin/restablecerClave", new { sisuId = 44, password = TestPasswords.Compliant() }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, await MessageAsync(response));
    }

    // ---------- Desactivar / reactivar (RF-F5-3..5, RF-F6-5) ----------

    [Theory]
    [InlineData("desactivar", false, "Superadministrador desactivado")]
    [InlineData("reactivar", true, "Superadministrador reactivado")]
    public async Task CambiarEstado_SuperAdmin_AppliesWithTheActingUser(string accion, bool activo, string message)
    {
        var (client, perfil) = Build();

        var response = await PostAsync(client, "/api/v1/auth/superadmin/" + accion, new { sisuId = 304 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(message, await MessageAsync(response));
        Assert.Equal($"Estado:304:{activo}:{TestJwt.SuperAdminSisuId}", Assert.Single(perfil.Calls));
    }

    // Criterio RF-F6-5: with a single active superadmin, deactivating it is refused with a clear message (409).
    [Theory]
    [InlineData("desactivar", CuentaSuperAdminResultado.UltimoSuperAdmin, HttpStatusCode.Conflict, UltimaDesactivacionMessage)]
    [InlineData("desactivar", CuentaSuperAdminResultado.SinCambio, HttpStatusCode.OK, "El superadministrador ya estaba inactivo")]
    [InlineData("reactivar", CuentaSuperAdminResultado.SinCambio, HttpStatusCode.OK, "El superadministrador ya estaba activo")]
    [InlineData("desactivar", CuentaSuperAdminResultado.UsuarioNoEncontrado, HttpStatusCode.NotFound, SuperAdminMensajes.UsuarioNoEncontrado)]
    [InlineData("reactivar", CuentaSuperAdminResultado.ObjetivoNoSuperAdmin, HttpStatusCode.BadRequest, ObjetivoNoSuperAdminMessage)]
    [InlineData("desactivar", CuentaSuperAdminResultado.ObjetivoNoSuperAdmin, HttpStatusCode.BadRequest, ObjetivoNoSuperAdminMessage)]
    [InlineData("desactivar", CuentaSuperAdminResultado.ActorNoSuperAdmin, HttpStatusCode.Forbidden, NotSuperAdminMessage)]
    public async Task CambiarEstado_RepositoryOutcome_IsMapped(string accion, CuentaSuperAdminResultado resultado, HttpStatusCode status, string message)
    {
        var (client, perfil) = Build();
        perfil.Resultado = resultado;

        var response = await PostAsync(client, "/api/v1/auth/superadmin/" + accion, new { sisuId = 44 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, await MessageAsync(response));
    }

    // ---------- Audit rows through the real repository (RF-F5-8, RNF seguridad) ----------

    [Fact]
    public async Task RestablecerClave_EndToEnd_WritesTheAuditRowWithFieldNameOnly()
    {
        var db = new AudRecConnection()
            .Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", TestJwt.SuperAdminSisuId, 304))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));
        var client = BuildReal(db);
        var clave = TestPasswords.Compliant();

        var response = await PostAsync(client, "/api/v1/auth/superadmin/restablecerClave", new { sisuId = 304, password = clave }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.ClaveRestablecida, TestJwt.SuperAdminSisuId, 304, "Contraseña", null, null), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        var audit = Assert.Single(db.Commands, c => c.Sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal));
        Assert.All(audit.Binds.Values.OfType<string>(), v => Assert.False(v.Contains(clave) || v.Contains("$2"), v));
    }

    [Theory]
    [InlineData("desactivar", 1, AuditoriaTipos.UsuarioDesactivado, "Activo", "Inactivo")]
    [InlineData("reactivar", 0, AuditoriaTipos.UsuarioActivado, "Inactivo", "Activo")]
    public async Task CambiarEstado_EndToEnd_WritesTheAuditRow(string accion, int estado, string tipo, string anterior, string nuevo)
    {
        var db = new AudRecConnection()
            .Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", TestJwt.SuperAdminSisuId, 304))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [(decimal)estado, 1m]));
        var client = BuildReal(db);

        var response = await PostAsync(client, "/api/v1/auth/superadmin/" + accion, new { sisuId = 304 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new RegistroAuditoria(tipo, TestJwt.SuperAdminSisuId, 304, "Estado", anterior, nuevo), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    [Fact]
    public async Task Desactivar_EndToEnd_LastActiveSuperAdmin_Returns409_AndWritesNothing()
    {
        var db = new AudRecConnection()
            .Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", TestJwt.SuperAdminSisuId))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));
        var client = BuildReal(db);

        var response = await PostAsync(client, "/api/v1/auth/superadmin/desactivar", new { sisuId = TestJwt.SuperAdminSisuId }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(UltimaDesactivacionMessage, await MessageAsync(response));
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // ---------- helpers ----------

    private (HttpClient Client, StubCuentasRepository Perfil) Build()
    {
        var perfil = new StubCuentasRepository();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(perfil);
        })).CreateClient();
        return (client, perfil);
    }

    private HttpClient BuildReal(AudRecConnection db)
        => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(new SuperAdminPerfilRepository(new AudRecFactory(db)));
        })).CreateClient();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }

    private static async Task<string?> MessageAsync(HttpResponseMessage response)
        => (await ReadJsonAsync(response)).GetProperty("message").GetString();

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement.Clone();
    }

    private sealed class StubCuentasRepository : ISuperAdminPerfilRepository
    {
        internal ConcurrentQueue<string> Calls { get; } = new();
        internal CuentaSuperAdminResultado Resultado { get; set; } = CuentaSuperAdminResultado.Aplicado;

        public Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken)
        {
            Calls.Enqueue("Listar");
            return Task.FromResult<IReadOnlyList<UsuarioPerfil>>([]);
        }

        public Task<CambioPerfilResultado> CambiarPerfilAsync(long objetivoSisuId, bool superAdmin, long actorSisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"Cambiar:{objetivoSisuId}:{superAdmin}:{actorSisuId}");
            return Task.FromResult(CambioPerfilResultado.Aplicado);
        }

        public Task<CuentaSuperAdminResultado> RestablecerClaveAsync(long objetivoSisuId, string nuevaClave, long actorSisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"Clave:{objetivoSisuId}:{nuevaClave}:{actorSisuId}");
            return Task.FromResult(Resultado);
        }

        public Task<CuentaSuperAdminResultado> CambiarEstadoAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"Estado:{objetivoSisuId}:{activo}:{actorSisuId}");
            return Task.FromResult(Resultado);
        }

        public Task<CambioDobleFactorResultado> CambiarDobleFactorAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
