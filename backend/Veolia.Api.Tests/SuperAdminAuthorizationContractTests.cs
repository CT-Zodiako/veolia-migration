using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Tests;

/// <summary>
/// F6 Perfil Superadmin base (odd/tasks/seguridad.md S1, S5; RF-F6-1, RF-F6-4, RF-F6-8).
/// The superadmin profile is the SISU_SUPERADMIN flag of AUGE_SISUSUARIO and nothing else:
/// holding menu 204 "Usuarios" (user admin) never grants it, and holding it grants no admin
/// rights. The guard is server-side; rejected callers get 403 with a clear Spanish message.
/// </summary>
public sealed class SuperAdminAuthorizationContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";

    private readonly HttpClient client = factory.CreateClient();

    // superadmin-multisistema T2 (S4): allowed only in the superadmin mode; the same superadmin in a normal system is denied.
    [Fact]
    public async Task RequireSuperAdmin_SuperAdmin_IsAllowedOnlyInTheSuperAdminMode()
    {
        Assert.Null(await RequireSuperAdminAsync(TestJwt.BuildModoSuperAdmin()));
        AssertForbidden(await RequireSuperAdminAsync(TestJwt.Build(TestJwt.SuperAdminSisuId)));
    }

    // RF-F6-4 / S5: an admin (menu 204 of system 1) without the flag is denied.
    [Fact]
    public async Task RequireSuperAdmin_AdminWithMenu204WithoutFlag_Returns403WithMessage()
    {
        var result = await RequireSuperAdminAsync(TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        AssertForbidden(result);
    }

    [Fact]
    public async Task RequireSuperAdmin_PlainUser_Returns403WithMessage()
    {
        var result = await RequireSuperAdminAsync(TestJwt.Build(TestJwt.NonAdminSisuId));

        AssertForbidden(result);
    }

    [Fact]
    public async Task RequireSuperAdmin_WithoutToken_Returns401()
    {
        var result = await RequireSuperAdminAsync(token: null);

        var unauthorized = Assert.IsType<UnauthorizedObjectResult>(result);
        Assert.Equal("No Autorizado!", ReadMessage(unauthorized.Value));
    }

    // RF-F6-1: the check reads only the flag; menus are never consulted, so no menu grants it.
    [Fact]
    public async Task IsSuperAdmin_ReadsOnlyTheFlag_NotTheMenus()
    {
        var guard = Resolve();
        var menuCallsBefore = factory.MenuRepository.Calls.Count;

        Assert.True(await guard.IsSuperAdminAsync(TestJwt.SuperAdminSisuId, CancellationToken.None));
        Assert.False(await guard.IsSuperAdminAsync(TestJwt.AdminSisuId, CancellationToken.None));
        Assert.False(await guard.IsSuperAdminAsync(TestJwt.NonAdminSisuId, CancellationToken.None));

        Assert.Equal(menuCallsBefore, factory.MenuRepository.Calls.Count);
        Assert.Contains($"IsSuperAdmin:{TestJwt.AdminSisuId}", factory.SuperAdminRepository.Calls);
    }

    // S5 and superadmin-multisistema S3: being superadmin grants no admin rights. In a normal system the admin check
    // answers (no menu 204); in the superadmin mode the exclusive 403 answers first. Nothing reaches the repository.
    [Theory]
    [InlineData(false, "No tiene permisos para administrar usuarios")]
    [InlineData(true, "El perfil superadministrador solo puede acceder a la sección de superadministración.")]
    public async Task AdminOnlyEndpoint_SuperAdminWithoutMenu204_Returns403(bool modoSuperAdmin, string mensaje)
    {
        var callsBefore = factory.UsuariosRepository.Calls.Count(call => call == "GetAllUsers");

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/getAllUsers");
        request.Headers.Add("x-access-token", modoSuperAdmin ? TestJwt.BuildModoSuperAdmin() : TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 1));
        var response = await client.SendAsync(request);
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(mensaje, payload.GetProperty("message").GetString());
        Assert.Equal(callsBefore, factory.UsuariosRepository.Calls.Count(call => call == "GetAllUsers"));
    }

    // The login response tells the frontend whether the user is superadmin (additive field).
    [Fact]
    public async Task Login_SuperAdmin_ReturnsEsSuperAdminTrue()
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { correo = AuthApiSmokeFactory.SuperAdminCorreo, pass = TestPasswords.Compliant(), idSistema = 10, // T3b: login re-checks the policy
                segundoFactorToken = SegundoFactorPrueba.Comprobante(factory.Services, TestJwt.SuperAdminSisuId) });
        var usuario = (await ReadJsonAsync(response)).GetProperty("usuario");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TestJwt.SuperAdminSisuId, usuario.GetProperty("SISU_ID").GetInt64());
        Assert.True(usuario.GetProperty("esSuperAdmin").GetBoolean());
    }

    // PRESERVE: an admin logs in exactly as before (existing fields kept) and is not superadmin.
    [Fact]
    public async Task Login_AdminWithoutFlag_KeepsExistingFieldsAndEsSuperAdminFalse()
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { correo = "ada@veolia.com", pass = TestPasswords.Compliant(), idSistema = 10, // T3b: login re-checks the policy
                segundoFactorToken = SegundoFactorPrueba.Comprobante(factory.Services, TestJwt.AdminSisuId) });
        var payload = await ReadJsonAsync(response);
        var usuario = payload.GetProperty("usuario");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(200, payload.GetProperty("status").GetInt32());
        Assert.Equal("header.payload.signature", payload.GetProperty("auth_token").GetString());
        Assert.Equal(TestJwt.AdminSisuId, usuario.GetProperty("SISU_ID").GetInt64());
        Assert.Equal("Ada", usuario.GetProperty("SISU_NOMBRE").GetString());
        Assert.Equal("Lovelace", usuario.GetProperty("SISU_APELLIDO").GetString());
        Assert.Equal("ada@veolia.com", usuario.GetProperty("SISU_CORREO").GetString());
        Assert.True(usuario.TryGetProperty("esSoporte", out _));
        Assert.False(usuario.GetProperty("esSuperAdmin").GetBoolean());
    }

    // RF-F6-1 / RF-F6-2: the versioned scripts add the same column the guard reads, default "not
    // superadmin", and the seed takes the user id as a substitution variable (no hardcoded person).
    [Fact]
    public void Scripts_AddFlagColumnWithSafeDefault_AndSeedByVariable()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");
        var ddl = File.ReadAllText(Path.Combine(folder, "F6-T1-SISU_SUPERADMIN.sql"));
        var seed = File.ReadAllText(Path.Combine(folder, "F6-T1-SEED_SUPERADMIN.sql"));

        Assert.Equal("SISU_SUPERADMIN", SuperAdminRepository.FlagColumn);
        Assert.Contains("'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (SISU_SUPERADMIN NUMBER(1,0) DEFAULT 0 NOT NULL)'", ddl);
        Assert.Contains("&&SUPERADMIN_SISU_ID", seed);
        Assert.Contains("UPDATE TARIFICADOR.AUGE_SISUSUARIO SET SISU_SUPERADMIN = 1", System.Text.RegularExpressions.Regex.Replace(seed, @"\s+", " "));
        // ALTER TABLE on the live AUGE_SISUSUARIO waits up to 30 s for in-flight transactions (ORA-00054 otherwise).
        Assert.Contains("WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", System.Text.RegularExpressions.Regex.Replace(ddl, @"\s+", " "));
    }

    private ISuperAdminAuthorization Resolve()
    {
        var scope = factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ISuperAdminAuthorization>();
    }

    private async Task<IActionResult?> RequireSuperAdminAsync(string? token)
    {
        var context = new DefaultHttpContext();
        if (token is not null)
        {
            context.Request.Headers["x-access-token"] = token;
        }

        return await Resolve().RequireSuperAdminAsync(context.Request, CancellationToken.None);
    }

    private static void AssertForbidden(IActionResult? result)
    {
        var forbidden = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Equal(NotSuperAdminMessage, ReadMessage(forbidden.Value));
    }

    private static string? ReadMessage(object? value)
        => JsonSerializer.SerializeToElement(value).GetProperty("message").GetString();

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
