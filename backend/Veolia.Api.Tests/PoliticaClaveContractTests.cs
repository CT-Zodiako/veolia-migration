using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Tests;

/// <summary>
/// F2 Contraseñas seguras (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2, T2).
/// The policy lives in AUGE_POLITICACLAVE (stubbed here) and is enforced by the server on
/// registro, setChangePass and resetPass (RF-F2-5); a rejected password never reaches the users
/// repository, so the stored hash stays as it was. The "Módulo de Seguridad" endpoints are
/// admin-only (menu 204 of system 1, RF-F2-1) and keep the 10-character floor (RF-F2-2).
/// </summary>
public sealed class PoliticaClaveContractTests : IClassFixture<AuthApiSmokeFactory>, IDisposable
{
    private const string NotAdminMessage = "No tiene permisos para administrar usuarios";
    private const string Prefijo = "La contraseña no cumple la política de seguridad: ";
    private const string ReglaLongitud10 = "debe tener al menos 10 caracteres";
    private const string ReglaNumero = "debe incluir al menos un número";
    private const string ReglaEspecial = "debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número)";
    private const string PoliticaAdminUrl = "/api/v1/auth/seguridad/politicaClave";
    private const string PoliticaVigenteUrl = "/api/v1/auth/politicaClave";

    private readonly AuthApiSmokeFactory factory;
    private readonly HttpClient client;

    public PoliticaClaveContractTests(AuthApiSmokeFactory factory)
    {
        this.factory = factory;
        client = factory.CreateClient();
        // Each test starts from the doc defaults (tests in a class run sequentially).
        factory.PoliticaClaveRepository.Politica = PoliticaClave.PorDefecto;
    }

    public void Dispose() => factory.PoliticaClaveRepository.Politica = PoliticaClave.PorDefecto;

    // ---------- Criterio: "Dado longitud mínima 10, cuando un usuario cambia su contraseña a una de 9 caracteres,
    // entonces se rechaza con un mensaje que indica la longitud mínima."
    [Fact]
    public async Task SetChangePass_NineCharacters_Returns400WithLengthMessage_AndKeepsStoredHash()
    {
        var sisuId = 9101L;
        var storedBefore = SeedStoredHash(sisuId);

        var response = await SendAsync("POST", "/api/v1/auth/setChangePass",
            new { oldPass = "actual", newPass = TestPasswords.Compliant(9), confirmPass = TestPasswords.Compliant(9) }, TestJwt.Build(sisuId));
        var payload = await ReadJsonAsync(response);

        var expected = Prefijo + ReglaLongitud10 + ".";
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(400, payload.GetProperty("status").GetInt32());
        Assert.Equal(expected, payload.GetProperty("msg").GetString());
        Assert.Equal(expected, payload.GetProperty("response").GetString());
        Assert.DoesNotContain($"SetChangePass:{sisuId}", factory.UsuariosRepository.Calls);
        Assert.Equal(storedBefore, factory.UsuariosRepository.StoredHashes[sisuId]);
    }

    // ---------- Criterio: "exigir números" activo y la contraseña no contiene números.
    [Fact]
    public async Task SetChangePass_WithoutDigit_Returns400WithNumberMessage_AndKeepsStoredHash()
    {
        var sisuId = 9102L;
        var storedBefore = SeedStoredHash(sisuId);

        var response = await SendAsync("POST", "/api/v1/auth/setChangePass",
            new { oldPass = "actual", newPass = TestPasswords.WithoutDigit(12), confirmPass = TestPasswords.WithoutDigit(12) }, TestJwt.Build(sisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Prefijo + ReglaNumero + ".", payload.GetProperty("msg").GetString());
        Assert.DoesNotContain($"SetChangePass:{sisuId}", factory.UsuariosRepository.Calls);
        Assert.Equal(storedBefore, factory.UsuariosRepository.StoredHashes[sisuId]);
    }

    // ---------- Criterio: "exigir carácter especial" activo y la contraseña no contiene uno.
    [Fact]
    public async Task SetChangePass_WithoutSpecial_Returns400WithSpecialMessage_AndKeepsStoredHash()
    {
        var sisuId = 9103L;
        var storedBefore = SeedStoredHash(sisuId);

        var response = await SendAsync("POST", "/api/v1/auth/setChangePass",
            new { oldPass = "actual", newPass = TestPasswords.WithoutSpecial(12), confirmPass = TestPasswords.WithoutSpecial(12) }, TestJwt.Build(sisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Prefijo + ReglaEspecial + ".", payload.GetProperty("msg").GetString());
        Assert.DoesNotContain($"SetChangePass:{sisuId}", factory.UsuariosRepository.Calls);
        Assert.Equal(storedBefore, factory.UsuariosRepository.StoredHashes[sisuId]);
    }

    // RF-F2-8: every unmet rule is listed, in the order length, number, special character.
    [Fact]
    public async Task SetChangePass_EveryRuleUnmet_ListsAllRulesInOrder()
    {
        var response = await SendAsync("POST", "/api/v1/auth/setChangePass",
            new { oldPass = "actual", newPass = TestPasswords.LettersOnly(5), confirmPass = TestPasswords.LettersOnly(5) }, TestJwt.Build(9104));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Prefijo + ReglaLongitud10 + "; " + ReglaNumero + "; " + ReglaEspecial + ".", payload.GetProperty("msg").GetString());
        Assert.DoesNotContain("SetChangePass:9104", factory.UsuariosRepository.Calls);
    }

    [Fact]
    public async Task SetChangePass_CompliantPassword_ReachesRepository_AndStoresNewHash()
    {
        var sisuId = 9105L;
        var storedBefore = SeedStoredHash(sisuId);
        var nueva = TestPasswords.Compliant(10);

        var response = await SendAsync("POST", "/api/v1/auth/setChangePass",
            new { oldPass = "actual", newPass = nueva, confirmPass = nueva }, TestJwt.Build(sisuId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"SetChangePass:{sisuId}", factory.UsuariosRepository.Calls);
        Assert.NotEqual(storedBefore, factory.UsuariosRepository.StoredHashes[sisuId]);
        Assert.True(BCrypt.Net.BCrypt.Verify(nueva, factory.UsuariosRepository.StoredHashes[sisuId]));
    }

    // ---------- Criterio: "Dado una solicitud directa al API con una contraseña que incumple la política,
    // cuando se envía, entonces el servidor la rechaza." (registro by an admin)
    [Fact]
    public async Task Registro_NonCompliantPassword_Returns400WithRules_AndDoesNotStoreUser()
    {
        var correo = "politica-debil@veolia.com";

        var response = await SendAsync("POST", "/api/v1/auth/registro",
            new { nombre = "Ada", apellido = "Lovelace", correo, password = TestPasswords.WithoutDigit(9), estado = 1 }, TestJwt.Build(TestJwt.AdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Prefijo + ReglaLongitud10 + "; " + ReglaNumero + ".", payload.GetProperty("message").GetString());
        Assert.Equal(new[] { ReglaLongitud10, ReglaNumero },
            payload.GetProperty("incumplimientos").EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray());
        Assert.DoesNotContain($"Registro:{correo}", factory.UsuariosRepository.Calls);
        Assert.False(factory.UsuariosRepository.RegisteredHashes.ContainsKey(correo));
    }

    [Fact]
    public async Task Registro_MissingPassword_Returns400ListingEveryRule()
    {
        var correo = "politica-sin-clave@veolia.com";

        var response = await SendAsync("POST", "/api/v1/auth/registro",
            new { nombre = "Ada", apellido = "Lovelace", correo, estado = 1 }, TestJwt.Build(TestJwt.AdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Prefijo + ReglaLongitud10 + "; " + ReglaNumero + "; " + ReglaEspecial + ".", payload.GetProperty("message").GetString());
        Assert.DoesNotContain($"Registro:{correo}", factory.UsuariosRepository.Calls);
    }

    [Fact]
    public async Task Registro_CompliantPassword_ReachesRepository()
    {
        var correo = "politica-ok@veolia.com";
        var clave = TestPasswords.Compliant(10);

        var response = await SendAsync("POST", "/api/v1/auth/registro",
            new { nombre = "Ada", apellido = "Lovelace", correo, password = clave, estado = 1 }, TestJwt.Build(TestJwt.AdminSisuId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"Registro:{correo}", factory.UsuariosRepository.Calls);
        Assert.True(BCrypt.Net.BCrypt.Verify(clave, factory.UsuariosRepository.RegisteredHashes[correo]));
    }

    // The admin check still runs first: a non-admin gets 403, not the policy message.
    [Fact]
    public async Task Registro_NonAdminWithWeakPassword_Returns403()
    {
        var response = await SendAsync("POST", "/api/v1/auth/registro",
            new { nombre = "Eve", apellido = "Intruder", correo = "politica-403@veolia.com", password = TestPasswords.LettersOnly(3), estado = 1 }, TestJwt.Build(TestJwt.NonAdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotAdminMessage, payload.GetProperty("message").GetString());
    }

    // ---------- RF-F2-5: the admin reset generates a password that complies with the active policy.
    [Fact]
    public async Task ResetPass_DefaultPolicy_GeneratesCompliantPassword_AndStoresIt()
    {
        var response = await SendAsync("POST", "/api/v1/auth/resetPass", new { id = 9201 }, TestJwt.Build(TestJwt.AdminSisuId));
        var clave = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        AssertCumple(clave, PoliticaClave.PorDefecto);
        Assert.Equal(clave, factory.UsuariosRepository.ResetPasswords[9201]);
        Assert.True(BCrypt.Net.BCrypt.Verify(clave, factory.UsuariosRepository.StoredHashes[9201]));
    }

    [Fact]
    public async Task ResetPass_LongerConfiguredMinimum_GeneratesPasswordOfThatLength()
    {
        factory.PoliticaClaveRepository.Politica = new PoliticaClave(24, ExigirNumeros: true, ExigirEspecial: true);

        var response = await SendAsync("POST", "/api/v1/auth/resetPass", new { id = 9202 }, TestJwt.Build(TestJwt.AdminSisuId));
        var clave = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(clave.Length >= 24, $"length {clave.Length}");
        AssertCumple(clave, factory.PoliticaClaveRepository.Politica);
        Assert.Equal(clave, factory.UsuariosRepository.ResetPasswords[9202]);
    }

    // ---------- Criterio: "Dado un usuario existente con una contraseña anterior que no cumple la política,
    // cuando inicia sesión, entonces accede normalmente." Login never consults the policy.
    [Fact]
    public async Task Login_ExistingUserWithNonCompliantPassword_LogsIn_WithoutReadingThePolicy()
    {
        var callsBefore = factory.PoliticaClaveRepository.Calls.Count;

        var response = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { correo = "antiguo@veolia.com", pass = TestPasswords.LettersOnly(4), idSistema = 1 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(callsBefore, factory.PoliticaClaveRepository.Calls.Count);
    }

    // ---------- RF-F2-1: Módulo de Seguridad endpoints are admin-only (server-side).
    public static TheoryData<string, object?> AdminEndpoints => new()
    {
        { "GET", null },
        { "PUT", new { longitudMinima = 12, exigirNumeros = true, exigirEspecial = true } }
    };

    [Theory]
    [MemberData(nameof(AdminEndpoints))]
    public async Task PoliticaAdmin_NonAdmin_Returns403_AndDoesNotTouchThePolicy(string method, object? body)
    {
        var callsBefore = factory.PoliticaClaveRepository.Calls.Count;

        var response = await SendAsync(method, PoliticaAdminUrl, body, TestJwt.Build(TestJwt.NonAdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotAdminMessage, payload.GetProperty("message").GetString());
        Assert.Equal(callsBefore, factory.PoliticaClaveRepository.Calls.Count);
        Assert.Equal(PoliticaClave.PorDefecto, factory.PoliticaClaveRepository.Politica);
    }

    // S5: being superadmin grants no admin rights.
    [Theory]
    [MemberData(nameof(AdminEndpoints))]
    public async Task PoliticaAdmin_SuperAdminWithoutMenu204_Returns403(string method, object? body)
    {
        var response = await SendAsync(method, PoliticaAdminUrl, body, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(PoliticaClave.PorDefecto, factory.PoliticaClaveRepository.Politica);
    }

    [Fact]
    public async Task PoliticaAdmin_Get_Admin_ReturnsActivePolicyAndLimits()
    {
        factory.PoliticaClaveRepository.Politica = new PoliticaClave(14, ExigirNumeros: false, ExigirEspecial: true);

        var response = await SendAsync("GET", PoliticaAdminUrl, null, TestJwt.Build(TestJwt.AdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPolitica(payload, 14, false, true);
    }

    // RF-F2-6: every signed-in user reads the active policy to validate before sending.
    [Fact]
    public async Task PoliticaVigente_AnyAuthenticatedUser_ReturnsActivePolicyAndLimits()
    {
        var response = await SendAsync("GET", PoliticaVigenteUrl, null, TestJwt.Build(TestJwt.NonAdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPolitica(payload, 10, true, true);
    }

    [Theory]
    [InlineData(PoliticaVigenteUrl)]
    [InlineData(PoliticaAdminUrl)]
    public async Task Politica_WithoutToken_Returns403(string url)
    {
        var response = await client.GetAsync(url);
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("No existe token de verificacion", payload.GetProperty("message").GetString());
    }

    // ---------- Criterio: "Dado un administrador, cuando intenta fijar la longitud mínima en 8, entonces el sistema lo impide."
    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(0)]
    [InlineData(-10)]
    public async Task PoliticaAdmin_Put_BelowFloor_Returns400_AndKeepsPolicy(int longitudMinima)
    {
        var callsBefore = factory.PoliticaClaveRepository.Calls.Count;

        var response = await SendAsync("PUT", PoliticaAdminUrl,
            new { longitudMinima, exigirNumeros = true, exigirEspecial = true }, TestJwt.Build(TestJwt.AdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("La longitud mínima no puede ser menor a 10 caracteres", payload.GetProperty("message").GetString());
        Assert.Equal(callsBefore, factory.PoliticaClaveRepository.Calls.Count);
        Assert.Equal(PoliticaClave.PorDefecto, factory.PoliticaClaveRepository.Politica);
    }

    [Fact]
    public async Task PoliticaAdmin_Put_AboveCeiling_Returns400_AndKeepsPolicy()
    {
        var response = await SendAsync("PUT", PoliticaAdminUrl,
            new { longitudMinima = 73, exigirNumeros = true, exigirEspecial = true }, TestJwt.Build(TestJwt.AdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("La longitud mínima no puede ser mayor a 72 caracteres", payload.GetProperty("message").GetString());
        Assert.Equal(PoliticaClave.PorDefecto, factory.PoliticaClaveRepository.Politica);
    }

    [Theory]
    [InlineData("{\"exigirNumeros\":true,\"exigirEspecial\":true}")]
    [InlineData("{\"longitudMinima\":12,\"exigirEspecial\":true}")]
    [InlineData("{\"longitudMinima\":12,\"exigirNumeros\":true}")]
    [InlineData("{}")]
    public async Task PoliticaAdmin_Put_MissingField_Returns400_AndKeepsPolicy(string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, PoliticaAdminUrl)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-access-token", TestJwt.Build(TestJwt.AdminSisuId));

        var response = await client.SendAsync(request);
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Debe indicar longitudMinima, exigirNumeros y exigirEspecial", payload.GetProperty("message").GetString());
        Assert.Equal(PoliticaClave.PorDefecto, factory.PoliticaClaveRepository.Politica);
    }

    // RF-F2-2..4: the admin sets the minimum (boundary 10 and ceiling 72 accepted) and both switches.
    [Theory]
    [InlineData(10, false, false)]
    [InlineData(72, true, false)]
    [InlineData(16, false, true)]
    public async Task PoliticaAdmin_Put_Valid_SavesWithActingAdmin_AndReturnsPolicy(int longitudMinima, bool exigirNumeros, bool exigirEspecial)
    {
        var response = await SendAsync("PUT", PoliticaAdminUrl,
            new { longitudMinima, exigirNumeros, exigirEspecial }, TestJwt.Build(TestJwt.AdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Política de contraseñas actualizada", payload.GetProperty("message").GetString());
        AssertPolitica(payload.GetProperty("politica"), longitudMinima, exigirNumeros, exigirEspecial);
        Assert.Contains($"Update:{TestJwt.AdminSisuId}:{longitudMinima}:{exigirNumeros}:{exigirEspecial}", factory.PoliticaClaveRepository.Calls);
        Assert.Equal(new PoliticaClave(longitudMinima, exigirNumeros, exigirEspecial), factory.PoliticaClaveRepository.Politica);
    }

    // A saved change applies to the next new password without restarting (rule: only new passwords).
    [Fact]
    public async Task PolicyChange_AppliesToTheNextPassword()
    {
        var put = await SendAsync("PUT", PoliticaAdminUrl,
            new { longitudMinima = 12, exigirNumeros = false, exigirEspecial = false }, TestJwt.Build(TestJwt.AdminSisuId));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var corta = await SendAsync("POST", "/api/v1/auth/setChangePass",
            new { oldPass = "actual", newPass = TestPasswords.LettersOnly(11), confirmPass = TestPasswords.LettersOnly(11) }, TestJwt.Build(9301));
        var cortaPayload = await ReadJsonAsync(corta);
        Assert.Equal(HttpStatusCode.BadRequest, corta.StatusCode);
        Assert.Equal(Prefijo + "debe tener al menos 12 caracteres.", cortaPayload.GetProperty("msg").GetString());

        var soloLetras = await SendAsync("POST", "/api/v1/auth/setChangePass",
            new { oldPass = "actual", newPass = TestPasswords.LettersOnly(12), confirmPass = TestPasswords.LettersOnly(12) }, TestJwt.Build(9302));
        Assert.Equal(HttpStatusCode.OK, soloLetras.StatusCode);
        Assert.Contains("SetChangePass:9302", factory.UsuariosRepository.Calls);
    }

    // T2b (L9 R2-tryread-result-ignored): the controller itself rejects a caller whose token yields no
    // SISU_ID, even if the admin guard let it through, and never saves with an unknown author.
    [Fact]
    public async Task PutPoliticaAdmin_TokenUnreadable_Returns401_AndDoesNotSave()
    {
        var repository = new StubPoliticaClaveRepository();
        var controller = new SeguridadController(repository, new AllowAllAdmin())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.PutPoliticaAdmin(new PoliticaClaveRequest(12, true, true), default);

        var unauthorized = Assert.IsType<UnauthorizedObjectResult>(result);
        Assert.Equal("No Autorizado!", JsonSerializer.SerializeToElement(unauthorized.Value).GetProperty("message").GetString());
        Assert.Empty(repository.Calls);
        Assert.Equal(PoliticaClave.PorDefecto, repository.Politica);
    }

    private sealed class AllowAllAdmin : IUserAdminAuthorization
    {
        public Task<IActionResult?> RequireAdminAsync(HttpRequest request, CancellationToken cancellationToken) => Task.FromResult<IActionResult?>(null);
        public Task<IActionResult?> RequireSelfOrAdminAsync(HttpRequest request, long targetSisuId, CancellationToken cancellationToken) => Task.FromResult<IActionResult?>(null);
        public Task<bool> IsAdminAsync(long sisuId, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private string SeedStoredHash(long sisuId)
    {
        var hash = BCrypt.Net.BCrypt.HashPassword("hash-previo-de-prueba", workFactor: 4);
        factory.UsuariosRepository.StoredHashes[sisuId] = hash;
        return hash;
    }

    private static void AssertCumple(string clave, PoliticaClave politica)
    {
        Assert.True(clave.Length >= politica.LongitudMinima, $"length {clave.Length} < {politica.LongitudMinima}");
        Assert.Contains(clave, char.IsDigit);
        Assert.Contains(clave, c => !char.IsLetter(c) && !char.IsDigit(c));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(clave, politica));
    }

    private static void AssertPolitica(JsonElement payload, int longitudMinima, bool exigirNumeros, bool exigirEspecial)
    {
        Assert.Equal(longitudMinima, payload.GetProperty("longitudMinima").GetInt32());
        Assert.Equal(exigirNumeros, payload.GetProperty("exigirNumeros").GetBoolean());
        Assert.Equal(exigirEspecial, payload.GetProperty("exigirEspecial").GetBoolean());
        Assert.Equal(10, payload.GetProperty("longitudMinimaPiso").GetInt32());
        Assert.Equal(72, payload.GetProperty("longitudMinimaTecho").GetInt32());
    }

    private async Task<HttpResponseMessage> SendAsync(string method, string url, object? body, string token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }

        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
