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
/// repository, so the stored hash stays as it was. The "Módulo de Seguridad" endpoints keep the
/// 10-character floor (RF-F2-2) and, since T9 (S2, S6; user: "lo de modulo de seguridad paso a lo de
/// superusuarios a ese menu"), are superadmin-only: admins (menu 204) get the NotSuperAdmin 403 like
/// everyone else who is not an active superadmin. odd/tasks/politica-clave-parametrizable.md S1-S4, S7: the policy is
/// minimum length (15), minimum numbers (3), minimum special characters (3) and lockout attempts (3, stored only);
/// the PUT enforces length 10..72, attempts 1..10, counts >= 0 and numbers + specials <= length.
/// </summary>
public sealed class PoliticaClaveContractTests : IClassFixture<AuthApiSmokeFactory>, IDisposable
{
    private const string NotAdminMessage = "No tiene permisos para administrar usuarios";
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string Prefijo = "La contraseña no cumple la política de seguridad: ";
    private const string ReglaLongitud15 = "debe tener al menos 15 caracteres";
    private const string ReglaNumero = "debe incluir al menos 3 números";
    private const string ReglaEspecial = "debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número)";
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
    // entonces se rechaza con un mensaje que indica la longitud mínima." (S1: the default minimum is now 15.)
    [Fact]
    public async Task SetChangePass_FourteenCharacters_Returns400WithLengthMessage_AndKeepsStoredHash()
    {
        var sisuId = 9101L;
        var storedBefore = SeedStoredHash(sisuId);

        var response = await SendAsync("POST", "/api/v1/auth/setChangePass",
            new { oldPass = "actual", newPass = TestPasswords.Compliant(14), confirmPass = TestPasswords.Compliant(14) }, TestJwt.Build(sisuId));
        var payload = await ReadJsonAsync(response);

        var expected = Prefijo + ReglaLongitud15 + ".";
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
            new { oldPass = "actual", newPass = TestPasswords.WithoutDigit(15), confirmPass = TestPasswords.WithoutDigit(15) }, TestJwt.Build(sisuId));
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
            new { oldPass = "actual", newPass = TestPasswords.WithoutSpecial(15), confirmPass = TestPasswords.WithoutSpecial(15) }, TestJwt.Build(sisuId));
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
        Assert.Equal(Prefijo + ReglaLongitud15 + "; " + ReglaNumero + "; " + ReglaEspecial + ".", payload.GetProperty("msg").GetString());
        Assert.DoesNotContain("SetChangePass:9104", factory.UsuariosRepository.Calls);
    }

    [Fact]
    public async Task SetChangePass_CompliantPassword_ReachesRepository_AndStoresNewHash()
    {
        var sisuId = 9105L;
        var storedBefore = SeedStoredHash(sisuId);
        var nueva = TestPasswords.Compliant(15);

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
            new { nombre = "Ada", apellido = "Lovelace", correo, password = TestPasswords.WithoutDigit(14), estado = 1 }, TestJwt.Build(TestJwt.AdminSisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(Prefijo + ReglaLongitud15 + "; " + ReglaNumero + ".", payload.GetProperty("message").GetString());
        Assert.Equal(new[] { ReglaLongitud15, ReglaNumero },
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
        Assert.Equal(Prefijo + ReglaLongitud15 + "; " + ReglaNumero + "; " + ReglaEspecial + ".", payload.GetProperty("message").GetString());
        Assert.DoesNotContain($"Registro:{correo}", factory.UsuariosRepository.Calls);
    }

    [Fact]
    public async Task Registro_CompliantPassword_ReachesRepository()
    {
        var correo = "politica-ok@veolia.com";
        var clave = TestPasswords.Compliant(15);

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
        factory.PoliticaClaveRepository.Politica = new PoliticaClave(24, MinimoNumeros: 5, MinimoEspeciales: 4, IntentosBloqueo: 3);

        var response = await SendAsync("POST", "/api/v1/auth/resetPass", new { id = 9202 }, TestJwt.Build(TestJwt.AdminSisuId));
        var clave = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(clave.Length >= 24, $"length {clave.Length}");
        AssertCumple(clave, factory.PoliticaClaveRepository.Politica);
        Assert.Equal(clave, factory.UsuariosRepository.ResetPasswords[9202]);
    }

    // ---------- Former criterio "Dado un usuario existente con una contraseña anterior que no cumple la política, cuando
    // inicia sesión, entonces accede normalmente", replaced by odd/tasks/politica-clave-parametrizable.md S6 ("Forzar cambio
    // en el próximo login"). T3b (L10 item 7): POST login re-checks the policy, so even with a valid proof a non-compliant
    // password opens no session (SEGUNDO_FACTOR_REQUERIDO: the screen goes back to the password and the forced change).
    [Fact]
    public async Task Login_ExistingUserWithNonCompliantPassword_AndAProof_OpensNoSession_AfterReadingThePolicy()
    {
        var callsBefore = factory.PoliticaClaveRepository.Calls.Count;

        var response = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { correo = "antiguo@veolia.com", pass = TestPasswords.LettersOnly(4), idSistema = 1,
                segundoFactorToken = SegundoFactorPrueba.Comprobante(factory.Services, TestJwt.AdminSisuId) });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("SEGUNDO_FACTOR_REQUERIDO", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codigo").GetString());
        Assert.DoesNotContain("auth_token", await response.Content.ReadAsStringAsync());
        Assert.True(factory.PoliticaClaveRepository.Calls.Count > callsBefore);
    }

    // ---------- RF-F2-1 + T9 (S2, S6): Módulo de Seguridad endpoints are superadmin-only (server-side).
    // Plain users, admins (menu 204) and a deactivated superadmin account (also holds menu 204) all get the
    // superadmin guard's 403 before the body is validated, and the policy is never read or changed.
    public static TheoryData<string, long> PoliticaAdminDenegada => new()
    {
        { "GET", TestJwt.NonAdminSisuId },
        { "PUT", TestJwt.NonAdminSisuId },
        { "GET", TestJwt.AdminSisuId },
        { "PUT", TestJwt.AdminSisuId },
        { "GET", TestJwt.InactiveSuperAdminSisuId },
        { "PUT", TestJwt.InactiveSuperAdminSisuId }
    };

    [Theory]
    [MemberData(nameof(PoliticaAdminDenegada))]
    public async Task PoliticaAdmin_NotAnActiveSuperAdmin_Returns403NotSuperAdmin_AndDoesNotTouchThePolicy(string method, long sisuId)
    {
        var callsBefore = factory.PoliticaClaveRepository.Calls.Count;
        object? body = method == "PUT" ? new { longitudMinima = 12, minimoNumeros = 1, minimoEspeciales = 1, intentosBloqueo = 3 } : null;

        var response = await SendAsync(method, PoliticaAdminUrl, body, TestJwt.Build(sisuId, idSistema: 1));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, payload.GetProperty("message").GetString());
        Assert.Equal(callsBefore, factory.PoliticaClaveRepository.Calls.Count);
        Assert.Equal(PoliticaClave.PorDefecto, factory.PoliticaClaveRepository.Politica);
    }

    // The guard runs first: an admin sending an invalid (below-floor) body still gets 403, not the 400.
    [Fact]
    public async Task PoliticaAdmin_Put_AdminWithBelowFloorBody_Returns403NotSuperAdmin()
    {
        var response = await SendAsync("PUT", PoliticaAdminUrl,
            new { longitudMinima = 8, minimoNumeros = 3, minimoEspeciales = 3, intentosBloqueo = 3 }, TestJwt.Build(TestJwt.AdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(TestJwt.SuperAdminSisuId)]
    [InlineData(TestJwt.AdminSuperAdminSisuId)]
    public async Task PoliticaAdmin_Get_SuperAdmin_ReturnsActivePolicyAndLimits(long sisuId)
    {
        factory.PoliticaClaveRepository.Politica = new PoliticaClave(14, MinimoNumeros: 0, MinimoEspeciales: 2, IntentosBloqueo: 5);

        var response = await SendAsync("GET", PoliticaAdminUrl, null, TestJwt.BuildModoSuperAdmin(sisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPolitica(payload, 14, 0, 2, 5);
    }

    // RF-F2-6: every signed-in user reads the active policy to validate before sending (unchanged by T9: plain
    // users, admins and superadmins alike).
    [Theory]
    [InlineData(TestJwt.NonAdminSisuId)]
    [InlineData(TestJwt.AdminSisuId)]
    [InlineData(TestJwt.SuperAdminSisuId)]
    public async Task PoliticaVigente_AnyAuthenticatedUser_ReturnsActivePolicyAndLimits(long sisuId)
    {
        var response = await SendAsync("GET", PoliticaVigenteUrl, null, TestJwt.Build(sisuId));
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertPolitica(payload, 15, 3, 3, 3);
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

    // ---------- S7: out-of-range values are rejected with a clear Spanish message and nothing is stored.
    // Criterio: "Dado un administrador, cuando intenta fijar la longitud mínima en 8, entonces el sistema lo impide."
    public static TheoryData<int, int, int, int, string> FueraDeRango => new()
    {
        { 9, 3, 3, 3, "La longitud mínima no puede ser menor a 10 caracteres" },
        { 8, 0, 0, 3, "La longitud mínima no puede ser menor a 10 caracteres" },
        { 0, 0, 0, 3, "La longitud mínima no puede ser menor a 10 caracteres" },
        { -10, 0, 0, 3, "La longitud mínima no puede ser menor a 10 caracteres" },
        { 73, 3, 3, 3, "La longitud mínima no puede ser mayor a 72 caracteres" },
        { 15, -1, 3, 3, "El mínimo de números no puede ser negativo" },
        { 15, 3, -1, 3, "El mínimo de caracteres especiales no puede ser negativo" },
        { 10, 6, 5, 3, "La suma del mínimo de números (6) y de caracteres especiales (5) no puede ser mayor a la longitud mínima (10)" },
        { 15, 16, 0, 3, "La suma del mínimo de números (16) y de caracteres especiales (0) no puede ser mayor a la longitud mínima (15)" },
        { 15, 3, 3, 0, "Los intentos fallidos antes del bloqueo deben estar entre 1 y 10" },
        { 15, 3, 3, -1, "Los intentos fallidos antes del bloqueo deben estar entre 1 y 10" },
        { 15, 3, 3, 11, "Los intentos fallidos antes del bloqueo deben estar entre 1 y 10" }
    };

    [Theory]
    [MemberData(nameof(FueraDeRango))]
    public async Task PoliticaAdmin_Put_OutOfRange_Returns400WithTheMessage_AndStoresNothing(
        int longitudMinima, int minimoNumeros, int minimoEspeciales, int intentosBloqueo, string mensaje)
    {
        var stored = new PoliticaClave(20, 2, 2, 4);
        factory.PoliticaClaveRepository.Politica = stored;
        var callsBefore = factory.PoliticaClaveRepository.Calls.Count;

        var response = await SendAsync("PUT", PoliticaAdminUrl,
            new { longitudMinima, minimoNumeros, minimoEspeciales, intentosBloqueo }, TestJwt.BuildModoSuperAdmin());
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(mensaje, payload.GetProperty("message").GetString());
        Assert.Equal(callsBefore, factory.PoliticaClaveRepository.Calls.Count);
        Assert.Equal(stored, factory.PoliticaClaveRepository.Politica);

        // The stored policy is still the one every form reads.
        var vigente = await ReadJsonAsync(await SendAsync("GET", PoliticaVigenteUrl, null, TestJwt.Build(TestJwt.NonAdminSisuId)));
        AssertPolitica(vigente, 20, 2, 2, 4);
    }

    // Every field is required; the F2 body (exigirNumeros / exigirEspecial switches) is no longer accepted.
    [Theory]
    [InlineData("{\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":3}")]
    [InlineData("{\"longitudMinima\":15,\"minimoEspeciales\":3,\"intentosBloqueo\":3}")]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":3,\"intentosBloqueo\":3}")]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":3,\"minimoEspeciales\":3}")]
    [InlineData("{\"longitudMinima\":15,\"exigirNumeros\":true,\"exigirEspecial\":true}")]
    [InlineData("{}")]
    public async Task PoliticaAdmin_Put_MissingField_Returns400_AndKeepsPolicy(string json)
    {
        var callsBefore = factory.PoliticaClaveRepository.Calls.Count;
        using var request = new HttpRequestMessage(HttpMethod.Put, PoliticaAdminUrl)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-access-token", TestJwt.BuildModoSuperAdmin());

        var response = await client.SendAsync(request);
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo", payload.GetProperty("message").GetString());
        Assert.Equal(callsBefore, factory.PoliticaClaveRepository.Calls.Count);
        Assert.Equal(PoliticaClave.PorDefecto, factory.PoliticaClaveRepository.Politica);
    }

    // S1-S4, S7: the superadmin (T9) sets the four values (boundaries: length 10 and 72, attempts 1 and 10, counts 0,
    // numbers + specials equal to the length); the acting superadmin is the author recorded with the change.
    [Theory]
    [InlineData(10, 0, 0, 1)]
    [InlineData(72, 3, 3, 10)]
    [InlineData(10, 5, 5, 3)]
    [InlineData(10, 10, 0, 3)]
    [InlineData(16, 0, 2, 5)]
    public async Task PoliticaAdmin_Put_Valid_SavesWithActingSuperAdmin_AndReturnsPolicy(int longitudMinima, int minimoNumeros, int minimoEspeciales, int intentosBloqueo)
    {
        var response = await SendAsync("PUT", PoliticaAdminUrl,
            new { longitudMinima, minimoNumeros, minimoEspeciales, intentosBloqueo }, TestJwt.BuildModoSuperAdmin());
        var payload = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Política de contraseñas actualizada", payload.GetProperty("message").GetString());
        AssertPolitica(payload.GetProperty("politica"), longitudMinima, minimoNumeros, minimoEspeciales, intentosBloqueo);
        Assert.Contains($"Update:{TestJwt.SuperAdminSisuId}:{longitudMinima}:{minimoNumeros}:{minimoEspeciales}:{intentosBloqueo}", factory.PoliticaClaveRepository.Calls);
        Assert.Equal(new PoliticaClave(longitudMinima, minimoNumeros, minimoEspeciales, intentosBloqueo), factory.PoliticaClaveRepository.Politica);
    }

    // A saved change applies to the next new password without restarting (rule: only new passwords).
    [Fact]
    public async Task PolicyChange_AppliesToTheNextPassword()
    {
        var put = await SendAsync("PUT", PoliticaAdminUrl,
            new { longitudMinima = 12, minimoNumeros = 0, minimoEspeciales = 0, intentosBloqueo = 3 }, TestJwt.BuildModoSuperAdmin());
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
    // SISU_ID, even if the superadmin guard let it through, and never saves with an unknown author.
    [Fact]
    public async Task PutPoliticaAdmin_TokenUnreadable_Returns401_AndDoesNotSave()
    {
        var repository = new StubPoliticaClaveRepository();
        var controller = new SeguridadController(repository, new AllowAllSuperAdmin())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await controller.PutPoliticaAdmin(new PoliticaClaveRequest(12, 1, 1, 3), default);

        var unauthorized = Assert.IsType<UnauthorizedObjectResult>(result);
        Assert.Equal("No Autorizado!", JsonSerializer.SerializeToElement(unauthorized.Value).GetProperty("message").GetString());
        Assert.Empty(repository.Calls);
        Assert.Equal(PoliticaClave.PorDefecto, repository.Politica);
    }

    private sealed class AllowAllSuperAdmin : ISuperAdminAuthorization
    {
        public Task<IActionResult?> RequireSuperAdminAsync(HttpRequest request, CancellationToken cancellationToken) => Task.FromResult<IActionResult?>(null);
        public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken) => Task.FromResult(true);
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
        Assert.True(clave.Count(char.IsDigit) >= politica.MinimoNumeros, clave);
        Assert.True(clave.Count(c => !char.IsLetter(c) && !char.IsDigit(c)) >= politica.MinimoEspeciales, clave);
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(clave, politica));
    }

    private static void AssertPolitica(JsonElement payload, int longitudMinima, int minimoNumeros, int minimoEspeciales, int intentosBloqueo)
    {
        Assert.Equal(longitudMinima, payload.GetProperty("longitudMinima").GetInt32());
        Assert.Equal(minimoNumeros, payload.GetProperty("minimoNumeros").GetInt32());
        Assert.Equal(minimoEspeciales, payload.GetProperty("minimoEspeciales").GetInt32());
        Assert.Equal(intentosBloqueo, payload.GetProperty("intentosBloqueo").GetInt32());
        Assert.Equal(10, payload.GetProperty("longitudMinimaPiso").GetInt32());
        Assert.Equal(72, payload.GetProperty("longitudMinimaTecho").GetInt32());
        Assert.Equal(1, payload.GetProperty("intentosBloqueoMinimo").GetInt32());
        Assert.Equal(10, payload.GetProperty("intentosBloqueoMaximo").GetInt32());
        Assert.False(payload.TryGetProperty("exigirNumeros", out _));
        Assert.False(payload.TryGetProperty("exigirEspecial", out _));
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
