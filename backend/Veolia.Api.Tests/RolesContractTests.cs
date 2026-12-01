using System.Net;
using System.Text;
using System.Text.Json;
using Veolia.Api.Modules.Auth.Auditoria;

namespace Veolia.Api.Tests;

/// <summary>
/// F1 roles API, T3 (odd/tasks/roles.md S1, S2, S4; docs/requerimientos-seguridad-accesos.md §3 RF-F1-1..10, RNF
/// seguridad). Every endpoint checks the existing user-admin authorization (menu 204 of system 1, effective
/// permissions) server-side before reading the body or touching the repository (RF-F1-10); then validates the request
/// (400), and maps the repository outcome to 404/409/200 with clear Spanish messages. An admin may assign roles to a
/// superadmin target (superadmin-multisistema S5, superseding T4b L17 on this path).
/// </summary>
public sealed class RolesContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Base = "/api/v1/auth/roles";
    private const string NotAdminMessage = "No tiene permisos para administrar usuarios";
    private const long Otro = 777;

    private readonly HttpClient client = factory.CreateClient();

    private StubRolesRepository Roles => factory.RolesRepository;

    public static TheoryData<string, string, string?, string> AdminOnlyEndpoints => new()
    {
        { "GET", Base, null, "Listar" },
        { "GET", $"{Base}/7", null, "Obtener:7" },
        { "POST", Base, "{\"nombre\":\"Intrusos\"}", "Crear:Intrusos" },
        { "PUT", $"{Base}/7", "{\"nombre\":\"Intrusos\"}", "Editar:7:" },
        { "POST", $"{Base}/7/desactivar", null, "CambiarEstado:7:False" },
        { "POST", $"{Base}/7/reactivar", null, "CambiarEstado:7:True" },
        { "DELETE", $"{Base}/7", null, "Eliminar:7" },
        { "GET", $"{Base}/usuarios", null, "RolesPorUsuario" },
        { "GET", $"{Base}/usuarios/{Otro}", null, $"RolesDeUsuario:{Otro}" },
        { "POST", $"{Base}/usuarios/{Otro}/asignar", "{\"rolId\":7}", $"Asignar:{Otro}:7" },
        { "POST", $"{Base}/usuarios/{Otro}/retirar", "{\"rolId\":7}", $"Retirar:{Otro}:7" }
    };

    // RF-F1-10 / criterio: un usuario no administrador recibe acceso denegado; nothing is read or written.
    [Theory]
    [MemberData(nameof(AdminOnlyEndpoints))]
    public async Task NonAdmin_Gets403_BeforeAnyRead(string method, string url, string? body, string call)
    {
        var before = Count(call);

        var response = await SendAsync(method, url, body, TestJwt.Build(TestJwt.NonAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotAdminMessage, (await JsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(before, Count(call));
    }

    // The admin check runs before the body is parsed: a malformed body from a non-admin is still a 403.
    [Theory]
    [InlineData("POST", Base)]
    [InlineData("PUT", Base + "/7")]
    [InlineData("POST", Base + "/usuarios/777/asignar")]
    public async Task NonAdmin_WithMalformedBody_Gets403_Not400(string method, string url)
    {
        var response = await SendAsync(method, url, "{not json", TestJwt.Build(TestJwt.NonAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotAdminMessage, (await JsonAsync(response)).GetProperty("message").GetString());
    }

    // The superadmin flag alone grants no admin rights (S5): a superadmin without menu 204 is refused too.
    [Fact]
    public async Task SuperAdminWithoutMenu204_Gets403()
    {
        var response = await SendAsync("GET", Base, null, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task WithoutToken_TheTokenMiddlewareRefuses()
    {
        var response = await SendAsync("GET", Base, null, token: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("No existe token de verificacion", (await JsonAsync(response)).GetProperty("message").GetString());
    }

    // RF-F1-9: state and assigned-user count per role.
    [Fact]
    public async Task List_ReturnsStateUserCountAndItemCount()
    {
        var response = await AdminAsync("GET", Base);
        var roles = (await JsonAsync(response)).EnumerateArray().ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, roles.Count);
        Assert.Equal(
            ["id", "nombre", "descripcion", "estado", "activo", "usuariosAsignados", "cantidadItems", "fechaCreacion", "fechaModificacion", "fechaDesactivacion"],
            roles[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, roles[0].GetProperty("id").GetInt64());
        Assert.Equal("Analistas", roles[0].GetProperty("nombre").GetString());
        Assert.Equal(1, roles[0].GetProperty("estado").GetInt32());
        Assert.True(roles[0].GetProperty("activo").GetBoolean());
        Assert.Equal(1, roles[0].GetProperty("usuariosAsignados").GetInt64());
        Assert.Equal(2, roles[0].GetProperty("cantidadItems").GetInt64());
        Assert.Equal("2026-11-27T09:15:00", roles[0].GetProperty("fechaCreacion").GetString());
        Assert.Equal(JsonValueKind.Null, roles[0].GetProperty("fechaDesactivacion").ValueKind);
        Assert.Equal(0, roles[1].GetProperty("estado").GetInt32());
        Assert.False(roles[1].GetProperty("activo").GetBoolean());
        Assert.Equal("2026-11-27T09:15:00", roles[1].GetProperty("fechaDesactivacion").GetString());
    }

    [Fact]
    public async Task Get_ReturnsTheRoleWithItsMenuItems_Or404()
    {
        var found = await JsonAsync(await AdminAsync("GET", $"{Base}/7"));
        Assert.Equal(7, found.GetProperty("id").GetInt64());
        Assert.Equal([100L, 201L], found.GetProperty("items").EnumerateArray().Select(i => i.GetInt64()));

        var missing = await AdminAsync("GET", $"{Base}/404");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("Rol no encontrado", (await JsonAsync(missing)).GetProperty("message").GetString());
    }

    // RF-F1-1: name trimmed (inner spaces collapsed), blank description stored as none, items deduplicated and sorted,
    // the acting admin passed for the dates and the audit.
    [Fact]
    public async Task Create_NormalizesAndReturns201WithTheNewId()
    {
        var response = await AdminAsync("POST", Base, "{\"nombre\":\"  Analistas   SUI \",\"descripcion\":\"   \",\"items\":[201,100,201]}");
        var json = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(7, json.GetProperty("id").GetInt64());
        Assert.Equal("Rol creado", json.GetProperty("message").GetString());
        Assert.Contains($"Crear:Analistas SUI|null|100,201:{TestJwt.AdminSisuId}", Roles.Calls);
    }

    // RF-F1-1: duplicate name, any case -> 409 with the clear message.
    [Fact]
    public async Task Create_DuplicateNameAnyCase_Returns409()
    {
        var response = await AdminAsync("POST", Base, "{\"nombre\":\" aNALISTAS \"}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Ya existe un rol con ese nombre", (await JsonAsync(response)).GetProperty("message").GetString());
    }

    public static TheoryData<string, string> InvalidBodies => new()
    {
        { "{\"nombre\":\"   \"}", "El nombre del rol es obligatorio" },
        { "{}", "El nombre del rol es obligatorio" },
        { "{\"nombre\":\"" + new string('a', 101) + "\"}", "El nombre del rol es demasiado largo: máximo 100 caracteres (las letras con tilde cuentan como 2)" },
        { "{\"nombre\":\"" + new string('á', 51) + "\"}", "El nombre del rol es demasiado largo: máximo 100 caracteres (las letras con tilde cuentan como 2)" },
        { "{\"nombre\":\"Ok\",\"descripcion\":\"" + new string('d', 251) + "\"}", "La descripción del rol es demasiado larga: máximo 250 caracteres (las letras con tilde cuentan como 2)" },
        { "{\"nombre\":\"Ok\",\"items\":[0]}", "Los ítems de menú deben ser identificadores positivos" },
        { "{\"nombre\":\"Ok\",\"items\":\"100\"}", "La solicitud no tiene un formato válido" },
        { "{not json", "La solicitud no tiene un formato válido" },
        { "", "La solicitud no tiene un formato válido" }
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Create_InvalidBody_Returns400_WithoutReachingTheRepository(string body, string message)
    {
        var before = Roles.Calls.Count(c => c.StartsWith("Crear:", StringComparison.Ordinal));

        var response = await AdminAsync("POST", Base, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, (await JsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(before, Roles.Calls.Count(c => c.StartsWith("Crear:", StringComparison.Ordinal)));
    }

    // A 100-byte name is the column limit, accepted.
    [Fact]
    public async Task Create_NameOfExactly100Bytes_IsAccepted()
    {
        var response = await AdminAsync("POST", Base, "{\"nombre\":\"" + new string('b', 100) + "\"}");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // RF-F1-3: items must exist in AUGE_MENU.
    [Fact]
    public async Task Create_UnknownMenuItem_Returns400_NamingIt()
    {
        var response = await AdminAsync("POST", Base, "{\"nombre\":\"Con ítem roto\",\"items\":[100,999]}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Estos ítems de menú no existen: 999", (await JsonAsync(response)).GetProperty("message").GetString());
    }

    // RF-F1-2: name/description/items; items omitted (null) keeps the current set, [] clears it.
    [Fact]
    public async Task Edit_Outcomes()
    {
        var ok = await AdminAsync("PUT", $"{Base}/7", "{\"nombre\":\"Nuevo\",\"descripcion\":\" Ver \"}");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("Rol actualizado", (await JsonAsync(ok)).GetProperty("message").GetString());
        Assert.Contains($"Editar:7:Nuevo|Ver|null:{TestJwt.AdminSisuId}", Roles.Calls);

        var cleared = await AdminAsync("PUT", $"{Base}/7", "{\"nombre\":\"Nuevo\",\"items\":[]}");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Contains($"Editar:7:Nuevo|null|:{TestJwt.AdminSisuId}", Roles.Calls);

        var same = await AdminAsync("PUT", $"{Base}/8", "{\"nombre\":\"Igual\"}");
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal("No hubo cambios en el rol", (await JsonAsync(same)).GetProperty("message").GetString());

        var missing = await AdminAsync("PUT", $"{Base}/404", "{\"nombre\":\"Nuevo\"}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("Rol no encontrado", (await JsonAsync(missing)).GetProperty("message").GetString());

        var duplicate = await AdminAsync("PUT", $"{Base}/7", "{\"nombre\":\"analistas\"}");
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("Ya existe un rol con ese nombre", (await JsonAsync(duplicate)).GetProperty("message").GetString());

        var blank = await AdminAsync("PUT", $"{Base}/7", "{\"nombre\":\"\"}");
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal("El nombre del rol es obligatorio", (await JsonAsync(blank)).GetProperty("message").GetString());
    }

    // RF-F1-4.
    [Theory]
    [InlineData("desactivar", 7, HttpStatusCode.OK, "Rol desactivado")]
    [InlineData("desactivar", 8, HttpStatusCode.OK, "El rol ya estaba desactivado")]
    [InlineData("desactivar", 404, HttpStatusCode.NotFound, "Rol no encontrado")]
    [InlineData("reactivar", 7, HttpStatusCode.OK, "Rol reactivado")]
    [InlineData("reactivar", 8, HttpStatusCode.OK, "El rol ya estaba activo")]
    [InlineData("reactivar", 404, HttpStatusCode.NotFound, "Rol no encontrado")]
    public async Task DeactivateReactivate(string accion, long rolId, HttpStatusCode status, string message)
    {
        var response = await AdminAsync("POST", $"{Base}/{rolId}/{accion}");

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, (await JsonAsync(response)).GetProperty("message").GetString());
        Assert.Contains($"CambiarEstado:{rolId}:{accion == "reactivar"}:{TestJwt.AdminSisuId}", Roles.Calls);
    }

    // RF-F1-5 / criterio: a role assigned to users cannot be deleted; the answer offers deactivating it.
    [Theory]
    [InlineData(7, HttpStatusCode.OK, "Rol eliminado")]
    [InlineData(5, HttpStatusCode.Conflict, "No se puede eliminar el rol porque está asignado a 3 usuario(s). Desactívelo en su lugar.")]
    [InlineData(404, HttpStatusCode.NotFound, "Rol no encontrado")]
    public async Task Delete(long rolId, HttpStatusCode status, string message)
    {
        var response = await AdminAsync("DELETE", $"{Base}/{rolId}");

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, (await JsonAsync(response)).GetProperty("message").GetString());
    }

    // RF-F1-7 / D1: a user's roles (several), with state and items so the screen can show the origin of each item.
    [Fact]
    public async Task UserRoles_ListsEveryRole_Or404()
    {
        var response = await AdminAsync("GET", $"{Base}/usuarios/{Otro}");
        var roles = (await JsonAsync(response)).EnumerateArray().ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["id", "nombre", "descripcion", "estado", "activo", "items", "sistemas"], roles[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal([1L, 9L], roles.Select(r => r.GetProperty("id").GetInt64()));
        Assert.Equal([100L, 201L], roles[0].GetProperty("items").EnumerateArray().Select(i => i.GetInt64()));
        // roles-prevalecen S3/S4: systems where the role has options (a role prevails there when it is active).
        Assert.Equal([1], roles[0].GetProperty("sistemas").EnumerateArray().Select(i => i.GetInt32()));
        Assert.Empty(roles[1].GetProperty("sistemas").EnumerateArray());
        Assert.False(roles[1].GetProperty("activo").GetBoolean());

        var missing = await AdminAsync("GET", $"{Base}/usuarios/404");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("Usuario no encontrado", (await JsonAsync(missing)).GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("asignar", 777, "{\"rolId\":7}", HttpStatusCode.OK, "Rol asignado al usuario")]
    [InlineData("asignar", 777, "{\"rolId\":8}", HttpStatusCode.OK, "El usuario ya tiene ese rol")]
    [InlineData("asignar", 777, "{\"rolId\":9}", HttpStatusCode.BadRequest, "No se puede asignar un rol desactivado: reactívelo primero")]
    [InlineData("asignar", 777, "{\"rolId\":404}", HttpStatusCode.NotFound, "Rol no encontrado")]
    [InlineData("asignar", 404, "{\"rolId\":7}", HttpStatusCode.NotFound, "Usuario no encontrado")]
    [InlineData("asignar", 777, "{}", HttpStatusCode.BadRequest, "Debe indicar el rol (rolId)")]
    [InlineData("asignar", 777, "{\"rolId\":0}", HttpStatusCode.BadRequest, "Debe indicar el rol (rolId)")]
    [InlineData("asignar", 777, "[1]", HttpStatusCode.BadRequest, "La solicitud no tiene un formato válido")]
    [InlineData("retirar", 777, "{\"rolId\":7}", HttpStatusCode.OK, "Rol retirado del usuario")]
    [InlineData("retirar", 777, "{\"rolId\":8}", HttpStatusCode.OK, "El usuario no tiene ese rol")]
    [InlineData("retirar", 777, "{\"rolId\":9}", HttpStatusCode.OK, "Rol retirado del usuario")]
    [InlineData("retirar", 777, "{\"rolId\":404}", HttpStatusCode.NotFound, "Rol no encontrado")]
    [InlineData("retirar", 404, "{\"rolId\":7}", HttpStatusCode.NotFound, "Usuario no encontrado")]
    public async Task AssignRemove(string accion, long sisuId, string body, HttpStatusCode status, string message)
    {
        var response = await AdminAsync("POST", $"{Base}/usuarios/{sisuId}/{accion}", body);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, (await JsonAsync(response)).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Assign_PassesTheActingAdmin()
    {
        await AdminAsync("POST", $"{Base}/usuarios/{Otro}/asignar", "{\"rolId\":7}");

        Assert.Contains($"Asignar:{Otro}:7:{TestJwt.AdminSisuId}", Roles.Calls);
    }

    // superadmin-multisistema S5 (supersedes T4b L17 on this path): an admin may assign or remove a role of a
    // superadmin account; the change reaches the audited repository with the admin as actor.
    // T2 (S3, S4): a superadmin who also holds menu 204 is any admin in a normal system; in the superadmin mode every
    // roles endpoint is the exclusive 403 and nothing reaches the repository.
    [Theory]
    [InlineData("asignar")]
    [InlineData("retirar")]
    public async Task SuperAdminTarget_AdminCallerIsAllowed(string accion)
    {
        var url = $"{Base}/usuarios/{TestJwt.SuperAdminSisuId}/{accion}";
        var operacion = accion == "asignar" ? "Asignar" : "Retirar";

        var allowed = await AdminAsync("POST", url, "{\"rolId\":7}");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Contains($"{operacion}:{TestJwt.SuperAdminSisuId}:7:{TestJwt.AdminSisuId}", Roles.Calls);

        // superadmin-multisistema T2 (S3): in a normal system a superadmin who is also admin (515) is any admin; in the
        // superadmin mode the same call is the exclusive 403 and reaches nothing.
        var comoAdmin = await SendAsync("POST", url, "{\"rolId\":7}", TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));
        Assert.Equal(HttpStatusCode.OK, comoAdmin.StatusCode);
        var llamadas = Roles.Calls.Count;

        var exclusivo = await SendAsync("POST", url, "{\"rolId\":7}", TestJwt.BuildModoSuperAdmin(TestJwt.AdminSuperAdminSisuId));
        Assert.Equal(HttpStatusCode.Forbidden, exclusivo.StatusCode);
        Assert.Equal("El perfil superadministrador solo puede acceder a la sección de superadministración.", (await JsonAsync(exclusivo)).GetProperty("message").GetString());
        Assert.Equal(llamadas, Roles.Calls.Count);
    }

    // S4: the Auditoría screen's type filter (GET auditoria/tipos) lists the role types with their labels.
    [Fact]
    public async Task AuditTypes_IncludeTheRoleTypes()
    {
        var response = await SendAsync("GET", "/api/v1/auth/auditoria/tipos", null, TestJwt.BuildModoSuperAdmin());
        var tipos = (await JsonAsync(response)).EnumerateArray()
            .ToDictionary(t => t.GetProperty("codigo").GetString()!, t => t.GetProperty("etiqueta").GetString());

        Assert.Equal("Rol creado", tipos[AuditoriaTipos.RolCreado]);
        Assert.Equal("Rol editado", tipos[AuditoriaTipos.RolEditado]);
        Assert.Equal("Rol desactivado", tipos[AuditoriaTipos.RolDesactivado]);
        Assert.Equal("Rol reactivado", tipos[AuditoriaTipos.RolReactivado]);
        Assert.Equal("Rol eliminado", tipos[AuditoriaTipos.RolEliminado]);
        Assert.Equal("Rol asignado al usuario", tipos[AuditoriaTipos.RolAsignado]);
        Assert.Equal("Rol retirado del usuario", tipos[AuditoriaTipos.RolRetirado]);
        Assert.Equal(
            ["ROL_CREADO", "ROL_EDITADO", "ROL_DESACTIVADO", "ROL_REACTIVADO", "ROL_ELIMINADO", "ROL_ASIGNADO", "ROL_RETIRADO"],
            tipos.Keys.Where(k => k.StartsWith("ROL_", StringComparison.Ordinal)));
    }

    private int Count(string call) => Roles.Calls.Count(c => c.StartsWith(call, StringComparison.Ordinal));

    private Task<HttpResponseMessage> AdminAsync(string method, string url, string? body = null)
        => SendAsync(method, url, body, TestJwt.Build(TestJwt.AdminSisuId));

    private async Task<HttpResponseMessage> SendAsync(string method, string url, string? body, string? token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        if (token is not null)
        {
            request.Headers.Add("x-access-token", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text).RootElement.Clone();
    }
}
