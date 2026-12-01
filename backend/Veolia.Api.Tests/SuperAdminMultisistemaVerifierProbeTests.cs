using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/superadmin-multisistema.md verifier probes (S4, S6): mixed-form signed tokens never act as either mode over
/// HTTP; the superadmin mode never reaches assignment writes even for an admin+superadmin; a normal-mode admin+superadmin
/// is refused by every superadmin-section family; switching into the mode re-checks the flag.
/// </summary>
public sealed class SuperAdminMultisistemaVerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string ExclusivoMessage = "El perfil superadministrador solo puede acceder a la sección de superadministración.";
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private readonly HttpClient client = factory.CreateClient();

    private static string Exp => DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString();

    public static TheoryData<string> TokensMixtos => new()
    {
        // -1 without the claim, the claim with a real system, wrong claim values, claim on another casing.
        $"{{\"SISU_ID\":{TestJwt.AdminSuperAdminSisuId},\"idSistema\":-1,\"exp\":EXP}}",
        $"{{\"SISU_ID\":{TestJwt.AdminSuperAdminSisuId},\"idSistema\":1,\"modo\":\"superadmin\",\"exp\":EXP}}",
        $"{{\"SISU_ID\":{TestJwt.AdminSuperAdminSisuId},\"idSistema\":-1,\"modo\":\"SUPERADMIN\",\"exp\":EXP}}",
        $"{{\"SISU_ID\":{TestJwt.AdminSuperAdminSisuId},\"idSistema\":-1,\"modo\":null,\"exp\":EXP}}",
    };

    // P1 (S6): a signed but inconsistent token is unreadable: 401 on normal, section and session routes alike.
    [Theory]
    [MemberData(nameof(TokensMixtos))]
    public async Task MixedFormToken_IsRejected_OnEveryRouteFamily(string payload)
    {
        var token = TestJwt.SignPayload(payload.Replace("EXP", Exp));
        var antes = factory.UsuariosRepository.Calls.Count + factory.MenuRepository.Calls.Count;

        foreach (var (method, url) in new[]
                 {
                     ("GET", "/api/v1/auth/getAllUsers"), ("GET", "/api/v1/auth/logsAcceso"),
                     ("POST", "/api/v1/auth/getUserMenu"), ("POST", "/api/v1/auth/switchSistema")
                 })
        {
            var response = await SendAsync(method, url, new { idSistema = -1 }, token);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{url}: {(int)response.StatusCode}");
            Assert.DoesNotContain("auth_token", await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(antes, factory.UsuariosRepository.Calls.Count + factory.MenuRepository.Calls.Count);
    }

    // P2 (S4): even a superadmin holding menu 204 cannot reach assignment / user writes from the superadmin mode.
    [Theory]
    [InlineData("POST", "/api/v1/auth/asignarSistema")]
    [InlineData("POST", "/api/v1/auth/uptUserMenu")]
    [InlineData("POST", "/api/v1/auth/setApsxUsuario")]
    [InlineData("POST", "/api/v1/auth/roles/usuarios/303/asignar")]
    [InlineData("POST", "/api/v1/auth/restablecerSegundoFactor")]
    [InlineData("POST", "/api/v1/auth/registro")]
    public async Task ModoSuperAdmin_AssignmentAndUserWrites_AreExclusive403(string method, string url)
    {
        var antes = factory.UsuariosRepository.Calls.Count + factory.MenuRepository.Calls.Count
            + factory.AsignacionesRepository.Calls.Count + factory.RolesRepository.Calls.Count;

        var response = await SendAsync(method, url, new { id = 303, sisuId = 303, idSistema = 1 },
            TestJwt.BuildModoSuperAdmin(TestJwt.AdminSuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ExclusivoMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(antes, factory.UsuariosRepository.Calls.Count + factory.MenuRepository.Calls.Count
            + factory.AsignacionesRepository.Calls.Count + factory.RolesRepository.Calls.Count);
    }

    // P3 (S4): normal mode, admin+superadmin: every superadmin-section family answers the not-superadmin 403.
    [Theory]
    [InlineData("GET", "/api/v1/auth/logsAcceso")]
    [InlineData("GET", "/api/v1/auth/auditoria")]
    [InlineData("GET", "/api/v1/auth/panel/resumen")]
    [InlineData("GET", "/api/v1/auth/panel/conectados")]
    [InlineData("GET", "/api/v1/auth/superadmin/usuarios")]
    [InlineData("POST", "/api/v1/auth/superadmin/restablecerClave")]
    [InlineData("GET", "/api/v1/auth/seguridad/politicaClave")]
    [InlineData("GET", "/api/v1/auth/apikeys")]
    public async Task ModoNormal_AdminSuperAdmin_SuperAdminSection_Is403(string method, string url)
    {
        var response = await SendAsync(method, url, new { sisuId = 303 }, TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
    }

    // P4 (S6): switching into the mode from a normal session: superadmin gets a mode token, admin (non-superadmin) 404.
    [Fact]
    public async Task SwitchIntoMode_OnlyForAnActiveSuperAdmin()
    {
        var si = await SendAsync("POST", "/api/v1/auth/switchSistema", new { idSistema = -1 }, TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));
        var no = await SendAsync("POST", "/api/v1/auth/switchSistema", new { idSistema = -1 }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));
        var inactivo = await SendAsync("POST", "/api/v1/auth/switchSistema", new { idSistema = -1 }, TestJwt.Build(TestJwt.InactiveSuperAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, si.StatusCode);
        var token = (await ReadJsonAsync(si)).GetProperty("auth_token").GetString()!;
        var payload = JsonDocument.Parse(Convert.FromBase64String(Pad(token.Split('.')[1]))).RootElement;
        Assert.Equal(-1, payload.GetProperty("idSistema").GetInt32());
        Assert.Equal("superadmin", payload.GetProperty("modo").GetString());
        Assert.Equal(HttpStatusCode.NotFound, no.StatusCode);
        Assert.DoesNotContain("auth_token", await no.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, inactivo.StatusCode);
    }

    private static string Pad(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
    }

    private async Task<HttpResponseMessage> SendAsync(string method, string url, object? body, string token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Headers.Add("x-access-token", token);
        if (body is not null && method != "GET")
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement.Clone();
    }
}
