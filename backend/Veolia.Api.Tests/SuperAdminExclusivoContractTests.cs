using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/superadmin-multisistema.md T2 (S3, S4, S6; supersedes the exclusive profile of seguridad.md S6/T8): the
/// session token's mode decides. Superadmin mode (claim modo=superadmin) reaches only the endpoints marked
/// [PermitirSuperAdmin] and is re-checked on every request (still an active superadmin, else 403; only logout stays
/// open); normal mode has no superadmin exclusivity at all — a superadmin is any user of that system with their own
/// menus and roles — and the superadmin section refuses it (403). A failed lookup never grants the mode (503).
/// </summary>
public sealed class SuperAdminExclusivoContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string ExclusivoMessage = "El perfil superadministrador solo puede acceder a la sección de superadministración.";
    private const string VerificacionMessage = "No se pudo verificar el perfil del usuario. Intente de nuevo en unos minutos.";
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";

    private readonly HttpClient client = factory.CreateClient();

    // ---------- Allowlist (deny by default) ----------

    // The allowlist lives on the endpoints themselves ([PermitirSuperAdmin]); any endpoint added later
    // without the attribute is denied to a superadmin. This pins the exact set.
    [Fact]
    public void Allowlist_IsExactlyTheSessionOwnAccountAndSuperAdminRoutes()
    {
        var permitidas = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<PermitirSuperAdminAttribute>() is not null)
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(method => $"{method} {endpoint.RoutePattern.RawText}"))
            .OrderBy(route => route, StringComparer.Ordinal)
            .ToArray();

        string[] esperadas =
        [
            "GET api/v1/auth/allSistemas",
            // odd/tasks/apikeys.md T3 (S1, S9): API keys of APItarifasOCI, superadmin section.
            "GET api/v1/auth/apikeys",
            "POST api/v1/auth/apikeys",
            "POST api/v1/auth/apikeys/{id}/revocar",
            "GET api/v1/auth/auditoria",
            "GET api/v1/auth/auditoria/exportar",
            "GET api/v1/auth/auditoria/tipos",
            "GET api/v1/auth/getSistemasByCorreo",
            "GET api/v1/auth/logsAcceso",
            "GET api/v1/auth/logsAcceso/exportar",
            // KPI cards of Logs de acceso: the list's filters over the whole filtered set, superadmin section.
            "GET api/v1/auth/logsAcceso/resumen",
            // KPI cards of Auditoría: the list's filters over the whole filtered set, superadmin section.
            "GET api/v1/auth/auditoria/resumen",
            "GET api/v1/auth/panel/actividad",
            "GET api/v1/auth/panel/calendario",
            // odd/tasks/conectados.md T2 (S7): connected users right now, superadmin section.
            "GET api/v1/auth/panel/conectados",
            "GET api/v1/auth/panel/dia",
            "GET api/v1/auth/panel/motivos",
            "GET api/v1/auth/panel/resumen",
            "GET api/v1/auth/panel/sistemas",
            "GET api/v1/auth/panel/usuarios",
            "GET api/v1/auth/politicaClave",
            // T9 (S2, S6): the Módulo de Seguridad moved to the superadmin section.
            "GET api/v1/auth/seguridad/politicaClave",
            "GET api/v1/auth/superadmin/usuarios",
            "POST api/v1/auth/getGeneralMenuTree",
            "POST api/v1/auth/getUserMenu",
            "POST api/v1/auth/login",
            // odd/tasks/politica-clave-parametrizable.md T3 (S6): a superadmin's non-compliant password is changed at login too.
            "POST api/v1/auth/cambioClaveObligatorio",
            // odd/tasks/doble-factor.md T4 (S3): superadmins go through the second-factor login steps too.
            "GET api/v1/auth/segundoFactor/estado",
            "POST api/v1/auth/segundoFactor/enrolamiento/confirmar",
            "POST api/v1/auth/segundoFactor/enrolamiento/iniciar",
            "POST api/v1/auth/segundoFactor/recuperacion",
            "POST api/v1/auth/segundoFactor/verificar",
            "POST api/v1/auth/logout",
            // odd/tasks/conectados.md T2 (S7): presence heartbeat of any session, superadmins included.
            "POST api/v1/auth/presencia",
            "POST api/v1/auth/setChangePass",
            // odd/tasks/doble-factor-por-usuario.md T3 (S4, S5): per-user second factor, superadmin section only.
            "POST api/v1/auth/superadmin/activarDobleFactor",
            "POST api/v1/auth/superadmin/desactivar",
            "POST api/v1/auth/superadmin/desactivarDobleFactor",
            // odd/tasks/politica-clave-parametrizable.md T2 (S5): unlock of another superadmin account.
            "POST api/v1/auth/superadmin/desbloquear",
            "POST api/v1/auth/superadmin/otorgar",
            "POST api/v1/auth/superadmin/reactivar",
            "POST api/v1/auth/superadmin/restablecerClave",
            // odd/tasks/doble-factor.md T5 (S7): second-factor reset of another superadmin account.
            "POST api/v1/auth/superadmin/restablecerSegundoFactor",
            "POST api/v1/auth/superadmin/retirar",
            "POST api/v1/auth/switchSistema",
            "POST api/v1/auth/validate-credentials",
            "PUT api/v1/auth/seguridad/politicaClave"
        ];

        Assert.Equal(esperadas.OrderBy(route => route, StringComparer.Ordinal).ToArray(), permitidas);
    }

    // T2 (T4 contract): the allowlisted routes a superadmin-mode token may still call once the account is no longer an
    // active superadmin: leave the mode (logout, switchSistema, the system list) and the layout's empty menus.
    [Fact]
    public void SinPerfilVigente_IsOnlyTheRoutesToLeaveTheMode()
    {
        var exentas = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.OfType<PermitirSuperAdminAttribute>().Any(a => a.SinPerfilVigente))
            .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
            .OrderBy(route => route, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["api/v1/auth/getGeneralMenuTree", "api/v1/auth/getSistemasByCorreo", "api/v1/auth/getUserMenu",
            "api/v1/auth/logout", "api/v1/auth/switchSistema"], exentas);
    }

    // ---------- Superadmin mode: only the allowlist ----------

    public static TheoryData<string, string> EndpointsNormales => new()
    {
        { "GET", "/api/v1/auth/getAllUsers" },
        { "POST", "/api/v1/auth/getUserbyId" },
        { "POST", "/api/v1/auth/resetPass" },
        { "POST", "/api/v1/auth/updateUsuario" },
        { "POST", "/api/v1/auth/getMenuCatalog" },
        { "POST", "/api/v1/auth/getMenuByUser" },
        { "POST", "/api/v1/auth/getApsAsignadas" },
        { "GET", "/api/v1/auth/roles" },
        { "GET", "/api/v1/empresas" },
        { "GET", "/api/v1/aps" }
    };

    // S4 "cada uno separado": in the Superadministrador mode nothing outside the superadmin section and the session
    // routes runs, even for a superadmin who also holds menus or roles (515 holds 204 of system 1).
    [Theory]
    [MemberData(nameof(EndpointsNormales))]
    public async Task ModoSuperAdmin_NormalEndpoint_Returns403Exclusive_AndNothingRuns(string method, string url)
    {
        foreach (var sisuId in new[] { TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId })
        {
            var antes = RepositoryCalls();

            var response = await SendAsync(method, url, new { id = 44, sisuId = 44, idSistema = 1, nombre = "Ada", apellido = "Lovelace", correo = "ada@veolia.com", estado = 1 },
                TestJwt.BuildModoSuperAdmin(sisuId));

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(ExclusivoMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
            Assert.Equal(antes, RepositoryCalls());
        }
    }

    [Theory]
    [InlineData("GET", "/api/v1/auth/logsAcceso")]
    [InlineData("GET", "/api/v1/auth/auditoria/tipos")]
    [InlineData("GET", "/api/v1/auth/seguridad/politicaClave")]
    public async Task ModoSuperAdmin_SuperAdminSection_Returns200(string method, string url)
    {
        var response = await SendAsync(method, url, null, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---------- Normal mode: a superadmin is any user of that system (S3) ----------

    // Own menus and roles decide: 515 holds menu 204 of system 1 (users admin), 303 holds no 204.
    [Theory]
    [InlineData("GET", "/api/v1/auth/getAllUsers")]
    [InlineData("GET", "/api/v1/auth/roles")]
    [InlineData("GET", "/api/v1/empresas")]
    public async Task ModoNormal_SuperAdminWithTheMenu_ReachesNormalEndpoints(string method, string url)
    {
        var response = await SendAsync(method, url, null, TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ModoNormal_SuperAdminWithoutTheMenu_GetsTheSameAnswerAsAnyUser()
    {
        var empresas = await SendAsync("GET", "/api/v1/empresas", null, TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 1));
        var usuarios = await SendAsync("GET", "/api/v1/auth/getAllUsers", null, TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, empresas.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, usuarios.StatusCode);
        Assert.Equal("No tiene permisos para administrar usuarios", (await ReadJsonAsync(usuarios)).GetProperty("message").GetString());
    }

    // S4: the superadmin screens are refused in a normal system, superadmin or not, before anything is read.
    [Theory]
    [InlineData("GET", "/api/v1/auth/logsAcceso")]
    [InlineData("GET", "/api/v1/auth/auditoria")]
    [InlineData("GET", "/api/v1/auth/superadmin/usuarios")]
    [InlineData("POST", "/api/v1/auth/superadmin/restablecerClave")]
    [InlineData("GET", "/api/v1/auth/seguridad/politicaClave")]
    [InlineData("GET", "/api/v1/auth/panel/resumen")]
    [InlineData("GET", "/api/v1/auth/panel/conectados")]
    [InlineData("GET", "/api/v1/auth/apikeys")]
    public async Task ModoNormal_SuperAdminSection_Returns403NotSuperAdmin(string method, string url)
    {
        foreach (var sisuId in new[] { TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId, TestJwt.AdminSisuId })
        {
            var logsAntes = factory.LogAccesoRepository.Calls.Count;

            var response = await SendAsync(method, url, new { sisuId = 44 }, TestJwt.Build(sisuId, idSistema: 1));

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
            Assert.Equal(logsAntes, factory.LogAccesoRepository.Calls.Count);
        }
    }

    // ---------- Session routes: reachable in both modes ----------

    [Theory]
    [InlineData("POST", "/api/v1/auth/switchSistema")]
    [InlineData("GET", "/api/v1/auth/allSistemas")]
    [InlineData("GET", "/api/v1/auth/getSistemasByCorreo?correo=superadmin%40veolia.com")]
    [InlineData("GET", "/api/v1/auth/politicaClave")]
    [InlineData("POST", "/api/v1/auth/getUserMenu")]
    [InlineData("POST", "/api/v1/auth/getGeneralMenuTree")]
    [InlineData("POST", "/api/v1/auth/presencia")]
    [InlineData("POST", "/api/v1/auth/logout")]
    public async Task SuperAdmin_SessionRoutes_WorkInBothModes(string method, string url)
    {
        var normal = await SendAsync(method, url, new { idSistema = 10, activo = true }, TestJwt.Build(TestJwt.SuperAdminSisuId));
        var modo = await SendAsync(method, url, new { idSistema = 10, activo = true }, TestJwt.BuildModoSuperAdmin());

        Assert.True(normal.IsSuccessStatusCode, $"normal: {(int)normal.StatusCode}");
        Assert.True(modo.IsSuccessStatusCode, $"modo: {(int)modo.StatusCode}");
    }

    [Fact]
    public async Task SuperAdmin_ChangesOwnPassword_InBothModes()
    {
        var nueva = TestPasswords.Compliant();
        var antes = factory.UsuariosRepository.Calls.Count(c => c == $"SetChangePass:{TestJwt.SuperAdminSisuId}");

        foreach (var token in new[] { TestJwt.Build(TestJwt.SuperAdminSisuId), TestJwt.BuildModoSuperAdmin() })
        {
            var response = await SendAsync("POST", "/api/v1/auth/setChangePass", new { oldPass = "anterior", newPass = nueva, confirmPass = nueva }, token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(antes + 2, factory.UsuariosRepository.Calls.Count(c => c == $"SetChangePass:{TestJwt.SuperAdminSisuId}"));
    }

    [Fact]
    public async Task SuperAdmin_LoginFlow_Works()
    {
        // politica-clave-parametrizable T3 (S6): a password that complies with the policy (a non-compliant one must be changed first).
        var validate = await client.PostAsJsonAsync("/api/v1/auth/validate-credentials",
            new { correo = AuthApiSmokeFactory.SuperAdminCorreo, pass = TestPasswords.Compliant() });
        // T4 (doble-factor): the superadmin gets the pending second-factor step too; the session needs the proof.
        var login = await client.PostAsJsonAsync("/api/v1/auth/login",
            new { correo = AuthApiSmokeFactory.SuperAdminCorreo, pass = TestPasswords.Compliant(), idSistema = 10,
                segundoFactorToken = SegundoFactorPrueba.Comprobante(factory.Services, TestJwt.SuperAdminSisuId) });

        Assert.Equal(HttpStatusCode.OK, validate.StatusCode);
        Assert.True((await ReadJsonAsync(validate)).GetProperty("segundoFactor").GetProperty("requiereEnrolamiento").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True((await ReadJsonAsync(login)).GetProperty("usuario").GetProperty("esSuperAdmin").GetBoolean());
    }

    // ---------- Menus by mode ----------

    // Normal mode: the user's real menu of that system (515 holds 100 and 204 of system 1), read without any superadmin lookup.
    [Fact]
    public async Task ModoNormal_SuperAdmin_GetsItsRealMenuAndTree()
    {
        var lookups = factory.SuperAdminRepository.Calls.Count;

        var menu = await ReadJsonAsync(await SendAsync("POST", "/api/v1/auth/getUserMenu", new { }, TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1)));
        var arbol = await ReadJsonAsync(await SendAsync("POST", "/api/v1/auth/getGeneralMenuTree", new { idSistema = 1 }, TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1)));

        Assert.Equal([100L, 204L], menu.EnumerateArray().Select(item => item.GetProperty("MENU_ID").GetInt64()).ToArray());
        Assert.Equal(100, Assert.Single(arbol.EnumerateArray()).GetProperty("id").GetInt32());
        Assert.Equal(lookups, factory.SuperAdminRepository.Calls.Count);
    }

    // Superadmin mode: the frontend shows only its static superadmin section; no normal menu is read.
    [Theory]
    [InlineData(TestJwt.SuperAdminSisuId)]
    [InlineData(TestJwt.AdminSuperAdminSisuId)]
    public async Task ModoSuperAdmin_UserMenuAndMenuTree_AreEmpty_WithoutReadingMenus(long sisuId)
    {
        var antes = factory.MenuRepository.Calls.Count;

        var menu = await SendAsync("POST", "/api/v1/auth/getUserMenu", new { }, TestJwt.BuildModoSuperAdmin(sisuId));
        var arbol = await SendAsync("POST", "/api/v1/auth/getGeneralMenuTree", new { idSistema = 1 }, TestJwt.BuildModoSuperAdmin(sisuId));

        Assert.Equal(HttpStatusCode.OK, menu.StatusCode);
        Assert.Equal(HttpStatusCode.OK, arbol.StatusCode);
        Assert.Equal(0, (await ReadJsonAsync(menu)).GetArrayLength());
        Assert.Equal(0, (await ReadJsonAsync(arbol)).GetArrayLength());
        Assert.Equal(antes, factory.MenuRepository.Calls.Count);
    }

    // ---------- A superadmin-mode token after the profile is lost (revoked or deactivated) ----------

    // Re-checked on every request: 616 is a deactivated superadmin account, 101 never was one (token forged with the
    // test secret). The superadmin section and the other allowlisted routes answer 403; normal routes keep the exclusive
    // 403; only the routes to leave the mode keep working (see ModoSuperAdmin_ProfileLost_CanLeaveTheMode).
    [Theory]
    [InlineData(TestJwt.InactiveSuperAdminSisuId)]
    [InlineData(TestJwt.AdminSisuId)]
    public async Task ModoSuperAdmin_ProfileLost_SectionAndOtherRoutesAre403(long sisuId)
    {
        var token = TestJwt.BuildModoSuperAdmin(sisuId);
        (string Method, string Url)[] permitidas =
        [
            ("GET", "/api/v1/auth/logsAcceso"), ("GET", "/api/v1/auth/seguridad/politicaClave"), ("GET", "/api/v1/auth/superadmin/usuarios"),
            ("POST", "/api/v1/auth/presencia"), ("POST", "/api/v1/auth/setChangePass"), ("GET", "/api/v1/auth/politicaClave")
        ];
        var antes = RepositoryCalls();

        foreach (var (method, url) in permitidas)
        {
            var response = await SendAsync(method, url, new { idSistema = 1, activo = true }, token);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{url}: {(int)response.StatusCode}");
            Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        }

        var normal = await SendAsync("GET", "/api/v1/empresas", null, token);
        var logout = await SendAsync("POST", "/api/v1/auth/logout", null, token);

        Assert.Equal(HttpStatusCode.Forbidden, normal.StatusCode);
        Assert.Equal(ExclusivoMessage, (await ReadJsonAsync(normal)).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        Assert.Equal(antes, RepositoryCalls());
    }

    // T4 contract: a superadmin who revoked their own flag while in the mode can still load the layout (empty menus),
    // list their systems (no "Control" entry any more) and switch to an assigned normal system; switching
    // back into the mode is refused (404, flag re-checked).
    [Fact]
    public async Task ModoSuperAdmin_ProfileLost_CanLeaveTheMode()
    {
        var token = TestJwt.BuildModoSuperAdmin(TestJwt.InactiveSuperAdminSisuId);

        var menu = await SendAsync("POST", "/api/v1/auth/getUserMenu", new { }, token);
        var arbol = await SendAsync("POST", "/api/v1/auth/getGeneralMenuTree", new { idSistema = -1 }, token);
        var sistemas = await SendAsync("GET", "/api/v1/auth/getSistemasByCorreo?correo=x%40veolia.com", null, token);
        var aNormal = await SendAsync("POST", "/api/v1/auth/switchSistema", new { idSistema = 10 }, token);
        var aModo = await SendAsync("POST", "/api/v1/auth/switchSistema", new { idSistema = -1 }, token);

        Assert.Equal((HttpStatusCode.OK, 0), (menu.StatusCode, (await ReadJsonAsync(menu)).GetArrayLength()));
        Assert.Equal((HttpStatusCode.OK, 0), (arbol.StatusCode, (await ReadJsonAsync(arbol)).GetArrayLength()));
        Assert.Equal(HttpStatusCode.OK, sistemas.StatusCode);
        Assert.DoesNotContain("esModoSuperAdmin", await sistemas.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, aNormal.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, aModo.StatusCode);
    }

    // ---------- Normal users unaffected ----------

    [Theory]
    [InlineData("GET", "/api/v1/auth/getAllUsers")]
    [InlineData("GET", "/api/v1/auth/roles")]
    [InlineData("GET", "/api/v1/empresas")]
    public async Task Admin_NormalEndpoints_StillReturn200(string method, string url)
    {
        var response = await SendAsync(method, url, null, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Admin_UserMenuAndTree_Unchanged()
    {
        var menu = await ReadJsonAsync(await SendAsync("POST", "/api/v1/auth/getUserMenu", new { }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1)));
        var arbol = await ReadJsonAsync(await SendAsync("POST", "/api/v1/auth/getGeneralMenuTree", new { idSistema = 1 }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1)));

        Assert.Equal([100L, 204L], menu.EnumerateArray().Select(item => item.GetProperty("MENU_ID").GetInt64()).ToArray());
        Assert.Equal(100, Assert.Single(arbol.EnumerateArray()).GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task PlainUser_NormalEndpoint_KeepsItsOwnAnswer()
    {
        var empresas = await SendAsync("GET", "/api/v1/empresas", null, TestJwt.Build(TestJwt.NonAdminSisuId));
        var usuarios = await SendAsync("GET", "/api/v1/auth/getAllUsers", null, TestJwt.Build(TestJwt.NonAdminSisuId));

        Assert.Equal(HttpStatusCode.OK, empresas.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, usuarios.StatusCode);
        Assert.Equal("No tiene permisos para administrar usuarios", (await ReadJsonAsync(usuarios)).GetProperty("message").GetString());
    }

    // Requests without a token are still answered by the token middleware, not by this check.
    [Fact]
    public async Task NoToken_NormalEndpoint_KeepsMiddlewareAnswer()
    {
        var response = await client.GetAsync("/api/v1/empresas");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("No existe token de verificacion", (await ReadJsonAsync(response)).GetProperty("message").GetString());
    }

    // ---------- Only requests whose token the middleware validated (T8c, verifier blocker B1) ----------

    // Outside /api/v1 the token middleware does not run, so the token is unverified: the check stays out of
    // the way exactly as before it existed (no lookup, no 403/503), even for a genuine superadmin token
    // (the frontend sends it to /api/health) or a forged unsigned one (no superadmin enumeration oracle).
    [Theory]
    [InlineData("signed")]
    [InlineData("unsigned")]
    public async Task OutsideApiV1_SuperAdminToken_IsNotChecked_NoLookup(string kind)
    {
        var token = kind == "signed" ? TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 1) : TestJwt.BuildUnsigned(TestJwt.SuperAdminSisuId, idSistema: 1);
        var antes = factory.SuperAdminRepository.Calls.Count;

        var response = await SendAsync("GET", "/api/health", null, token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", (await ReadJsonAsync(response)).GetProperty("status").GetString());
        Assert.Equal(antes, factory.SuperAdminRepository.Calls.Count);
    }

    // A validated token whose caller cannot be read (signed, live, but no idSistema) fails closed with the
    // middleware's own 401 answer: the caller might be a superadmin, so the endpoint never runs (empresas does not
    // read the caller itself, so before T8c it answered 200 here).
    [Fact]
    public async Task ValidatedToken_UnreadableCaller_NormalEndpoint_Returns401_AndNothingRuns()
    {
        var antes = RepositoryCalls();
        var lookupsAntes = factory.SuperAdminRepository.Calls.Count;

        var response = await SendAsync("GET", "/api/v1/empresas", null, SignedTokenWithoutSistema(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("No Autorizado!", (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(antes, RepositoryCalls());
        Assert.Equal(lookupsAntes, factory.SuperAdminRepository.Calls.Count);
    }

    // Allowlisted endpoints are not affected by the unreadable-caller rule (they skip the check entirely).
    [Fact]
    public async Task ValidatedToken_UnreadableCaller_AllowlistedPolicyRead_StillWorks()
    {
        var response = await SendAsync("GET", "/api/v1/auth/politicaClave", null, SignedTokenWithoutSistema(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // HS256 token signed with the test secret, live, carrying SISU_ID but no idSistema (unreadable caller).
    private static string SignedTokenWithoutSistema(long sisuId)
    {
        static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = B64(System.Text.Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var payload = B64(System.Text.Encoding.UTF8.GetBytes(
            $"{{\"SISU_ID\":{sisuId},\"jti\":\"{Guid.NewGuid():N}\",\"exp\":{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}"));
        using var hmac = new System.Security.Cryptography.HMACSHA256(System.Text.Encoding.UTF8.GetBytes(TestJwt.Secret));
        return $"{header}.{payload}.{B64(hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes($"{header}.{payload}")))}";
    }

    // ---------- Cost ----------

    // T2: a normal-mode request never reads the superadmin flag in the filter (the mode is in the token).
    [Theory]
    [InlineData(TestJwt.AdminSisuId)]
    [InlineData(TestJwt.SuperAdminSisuId)]
    public async Task ModoNormal_NormalEndpoint_NoSuperAdminLookup(long sisuId)
    {
        var antes = factory.SuperAdminRepository.Calls.Count;

        var response = await SendAsync("GET", "/api/v1/empresas", null, TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(antes, factory.SuperAdminRepository.Calls.Count);
    }

    // Superadmin mode: the filter's re-check and the section guard share one read per request.
    [Fact]
    public async Task ModoSuperAdmin_SuperAdminEndpoint_ReadsTheFlagOncePerRequest()
    {
        var antes = LookupsOf(TestJwt.SuperAdminSisuId);

        var response = await SendAsync("GET", "/api/v1/auth/logsAcceso", null, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(antes + 1, LookupsOf(TestJwt.SuperAdminSisuId));
    }

    // ---------- Fail closed ----------

    // Superadmin mode: if the flag cannot be read the mode is not granted: 503 with a clear message, logged, nothing runs.
    [Theory]
    [InlineData("POST", "/api/v1/auth/presencia")]
    [InlineData("POST", "/api/v1/auth/setChangePass")]
    [InlineData("GET", "/api/v1/auth/logsAcceso")]
    public async Task LookupFails_ModoSuperAdmin_Returns503_AndNothingRuns(string method, string url)
    {
        var (fallando, usuarios) = BuildWithFailingLookup();
        var antes = usuarios.Calls.Count;

        var response = await SendAsync(fallando, method, url, new { }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(VerificacionMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(antes, usuarios.Calls.Count);
    }

    // Normal mode does not depend on the lookup at all (menus included).
    [Theory]
    [InlineData(TestJwt.AdminSisuId)]
    [InlineData(TestJwt.SuperAdminSisuId)]
    public async Task LookupFails_ModoNormal_NormalEndpointsAndMenu_StillWork(long sisuId)
    {
        var (fallando, _) = BuildWithFailingLookup();

        var empresas = await SendAsync(fallando, "GET", "/api/v1/empresas", null, TestJwt.Build(sisuId, idSistema: 1));
        var menu = await SendAsync(fallando, "POST", "/api/v1/auth/getUserMenu", new { }, TestJwt.Build(sisuId, idSistema: 1));
        var politica = await SendAsync(fallando, "GET", "/api/v1/auth/politicaClave", null, TestJwt.Build(sisuId));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK), (empresas.StatusCode, menu.StatusCode, politica.StatusCode));
    }

    private (HttpClient Client, StubUsuariosRepository Usuarios) BuildWithFailingLookup()
    {
        var usuarios = new StubUsuariosRepository();
        var fallando = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISuperAdminRepository>();
            services.AddSingleton<ISuperAdminRepository>(new FailingSuperAdminRepository());
            services.RemoveAll<Veolia.Api.Modules.Auth.Usuarios.IUsuariosRepository>();
            services.AddSingleton<Veolia.Api.Modules.Auth.Usuarios.IUsuariosRepository>(usuarios);
        })).CreateClient();
        return (fallando, usuarios);
    }

    private int LookupsOf(long sisuId)
        => factory.SuperAdminRepository.Calls.Count(call => call == $"IsSuperAdmin:{sisuId}");

    private int RepositoryCalls()
        => factory.UsuariosRepository.Calls.Count + factory.MenuRepository.Calls.Count + factory.AsignacionesRepository.Calls.Count
            + factory.RolesRepository.Calls.Count + factory.PoliticaClaveRepository.Calls.Count;

    private Task<HttpResponseMessage> SendAsync(string method, string url, object? body, string token)
        => SendAsync(client, method, url, body, token);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, string method, string url, object? body, string token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        request.Headers.Add("x-access-token", token);
        if (body is not null && method != "GET")
        {
            request.Content = JsonContent.Create(body);
        }

        return await http.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement.Clone();
    }

    private sealed class FailingSuperAdminRepository : ISuperAdminRepository
    {
        internal ConcurrentQueue<long> Calls { get; } = new();

        public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue(sisuId);
            throw new InvalidOperationException("ORA-03113: end-of-file on communication channel (simulated)");
        }


    }
}
