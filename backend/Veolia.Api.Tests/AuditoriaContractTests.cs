using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Tests;

/// <summary>
/// F5 audit query/export (docs/requerimientos-seguridad-accesos.md §7 RF-F5-10, RF-F5-11) and F6
/// superadmin screen (§8 RF-F6-3, -4, -5, -8), odd/tasks/seguridad.md S1, S4: only a superadmin
/// (server-side flag) reads, exports or changes the profile; an admin or a regular user gets 403 and
/// nothing is touched; the audit has no write route; the last active superadmin cannot be revoked or
/// deactivated (409 with a clear message); every admin change passes the acting user to the repository
/// that audits it.
/// </summary>
public sealed class AuditoriaContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";

    // ---------- Consulta y exportación (RF-F5-10, RF-F5-11, RF-F6-8) ----------

    // Criterio: un superadministrador consulta con filtros y ve los registros coincidentes, paginados.
    [Fact]
    public async Task Consultar_SuperAdmin_PassesFilters_AndReturnsThePage()
    {
        var (client, auditoria, _) = Build();

        var response = await GetAsync(client,
            "/api/v1/auth/auditoria?desde=2026-11-01&hasta=2026-11-25&usuario=%20ada%20&tipo=politica_clave&pagina=2&tamanoPagina=5",
            TestJwt.BuildModoSuperAdmin());
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((new AuditoriaFiltro(new DateTime(2026, 11, 1), new DateTime(2026, 11, 26), "ada", AuditoriaTipos.PoliticaClave), 2, 5),
            Assert.Single(auditoria.Consultas));
        Assert.Equal((7L, 2, 5), (body.GetProperty("total").GetInt64(), body.GetProperty("pagina").GetInt32(), body.GetProperty("tamanoPagina").GetInt32()));
        var fila = Assert.Single(body.GetProperty("filas").EnumerateArray());
        Assert.Equal("2026-11-25T10:30:00", fila.GetProperty("fecha").GetString());
        Assert.Equal("POLITICA_CLAVE", fila.GetProperty("tipo").GetString());
        Assert.Equal("Política de contraseñas", fila.GetProperty("tipoEtiqueta").GetString());
        Assert.Equal("ada@veolia.com", fila.GetProperty("actorCorreo").GetString());
        Assert.Equal(JsonValueKind.Null, fila.GetProperty("objetivoSisuId").ValueKind);
        Assert.Equal(("Longitud mínima", "10", "12"),
            (fila.GetProperty("campo").GetString(), fila.GetProperty("valorAnterior").GetString(), fila.GetProperty("valorNuevo").GetString()));
    }

    [Theory]
    [InlineData("tipo=NADA", "El tipo de cambio no es válido")]
    [InlineData("desde=25/11/2026", "Las fechas deben tener el formato AAAA-MM-DD")]
    [InlineData("tamanoPagina=500", "El tamaño de página debe estar entre 1 y 100")]
    public async Task Consultar_InvalidFilter_Returns400(string query, string message)
    {
        var (client, auditoria, _) = Build();

        var response = await GetAsync(client, "/api/v1/auth/auditoria?" + query, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(auditoria.Consultas);
    }

    // superadmin-panel T2 (S5 "Cambios auditados"): target user (contains) and hour range; omitted ones keep
    // the previous behaviour.
    [Fact]
    public async Task Consultar_PanelFilters_ArePassedToTheRepository()
    {
        var (client, auditoria, _) = Build();

        var response = await GetAsync(client, "/api/v1/auth/auditoria?objetivo=%20Ana%20&horaDesde=8&horaHasta=12", TestJwt.BuildModoSuperAdmin());
        await GetAsync(client, "/api/v1/auth/auditoria/exportar?horaHasta=9", TestJwt.BuildModoSuperAdmin());
        await GetAsync(client, "/api/v1/auth/auditoria?horaDesde=0&horaHasta=23&objetivo=%20", TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([new AuditoriaFiltro(null, null, null, null, "Ana", 8, 12), new AuditoriaFiltro(null, null, null, null)],
            auditoria.Consultas.Select(c => c.Item1));
        Assert.Equal(new AuditoriaFiltro(null, null, null, null, null, 0, 9), Assert.Single(auditoria.Exportaciones));
    }

    [Theory]
    [InlineData("horaDesde=-1", "Las horas deben ser números entre 0 y 23")]
    [InlineData("horaDesde=10&horaHasta=9", "La hora inicial debe ser anterior o igual a la hora final")]
    public async Task ConsultarYExportar_InvalidHours_Return400(string query, string message)
    {
        var (client, auditoria, _) = Build();

        foreach (var url in new[] { "/api/v1/auth/auditoria?", "/api/v1/auth/auditoria/exportar?" })
        {
            var response = await GetAsync(client, url + query, TestJwt.BuildModoSuperAdmin());

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        }

        Assert.Empty(auditoria.Consultas);
        Assert.Empty(auditoria.Exportaciones);
    }

    // The filter's change types come from the server (one definition of codes and labels).
    [Fact]
    public async Task Tipos_SuperAdmin_ListsCodesWithSpanishLabels()
    {
        var (client, _, _) = Build();

        var tipos = (await ReadJsonAsync(await GetAsync(client, "/api/v1/auth/auditoria/tipos", TestJwt.BuildModoSuperAdmin()))).EnumerateArray().ToList();

        Assert.Equal(AuditoriaTipos.Todos, tipos.Select(t => t.GetProperty("codigo").GetString()));
        Assert.Contains(tipos, t => t.GetProperty("codigo").GetString() == "SUPERADMIN_OTORGADO" && t.GetProperty("etiqueta").GetString() == "Perfil superadministrador otorgado");
    }

    // odd/tasks/apikeys.md T3 follow-up (S9): the API key audit rows have a Spanish label, appear in the filter's
    // types and the tipo filter accepts them (case-insensitive, like the other codes).
    [Theory]
    [InlineData("APIKEY_EMITIR", "apikey_emitir", "Llave de API emitida")]
    [InlineData("APIKEY_REVOCAR", "Apikey_Revocar", "Llave de API revocada")]
    public async Task ApiKeyTipos_AreListed_Filterable_AndLabelled(string codigo, string consulta, string etiqueta)
    {
        var (client, auditoria, _) = Build();
        auditoria.Filas = [new AuditoriaFila(9, new DateTime(2026, 11, 27, 9, 0, 0), codigo, 101, "ada@veolia.com", null, null, "Llave 4 (Cliente)", null, "ato_AbC1d2E3")];
        var token = TestJwt.BuildModoSuperAdmin();

        var tipos = (await ReadJsonAsync(await GetAsync(client, "/api/v1/auth/auditoria/tipos", token))).EnumerateArray().ToList();
        var response = await GetAsync(client, "/api/v1/auth/auditoria?tipo=" + consulta, token);
        var body = await ReadJsonAsync(response);
        var exportacion = await GetAsync(client, "/api/v1/auth/auditoria/exportar?tipo=" + consulta, token);
        var csv = await exportacion.Content.ReadAsStringAsync();

        Assert.Contains(tipos, t => t.GetProperty("codigo").GetString() == codigo && t.GetProperty("etiqueta").GetString() == etiqueta);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new AuditoriaFiltro(null, null, null, codigo), Assert.Single(auditoria.Consultas).Item1);
        var fila = Assert.Single(body.GetProperty("filas").EnumerateArray());
        Assert.Equal((codigo, etiqueta), (fila.GetProperty("tipo").GetString(), fila.GetProperty("tipoEtiqueta").GetString()));
        Assert.Equal(HttpStatusCode.OK, exportacion.StatusCode);
        Assert.Equal(codigo, Assert.Single(auditoria.Exportaciones).Tipo);
        Assert.Contains("\"" + etiqueta + "\"", csv);
    }

    // CSV for Excel with every filtered row; values that would run as a formula are neutralized.
    [Fact]
    public async Task Exportar_SuperAdmin_ReturnsEscapedCsv()
    {
        var (client, auditoria, _) = Build();
        auditoria.Filas = [Fila(campo: "Nombres", anterior: "=HYPERLINK(\"x\")", nuevo: "Ada")];

        var response = await GetAsync(client, "/api/v1/auth/auditoria/exportar?tipo=USUARIO_MODIFICADO", TestJwt.BuildModoSuperAdmin());
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var csv = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes.Take(3).ToArray());
        var lineas = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("\"Fecha-hora\";\"Tipo de cambio\";\"Realizado por\";\"Usuario afectado\";\"Qué cambió\";\"Valor anterior\";\"Valor nuevo\"", lineas[0]);
        Assert.Equal("\"2026-11-25 10:30:00\";\"Política de contraseñas\";\"ada@veolia.com\";\"\";\"Nombres\";\"'=HYPERLINK(\"\"x\"\")\";\"Ada\"", lineas[1]);
        Assert.Equal(AuditoriaTipos.UsuarioModificado, Assert.Single(auditoria.Exportaciones).Tipo);
    }

    // Criterio + RF-F6-4: a non-superadmin (admin included) is denied on every audit and superadmin route,
    // even calling the API directly, and nothing is read or changed.
    [Theory]
    [InlineData(TestJwt.AdminSisuId, "GET", "/api/v1/auth/auditoria")]
    [InlineData(TestJwt.AdminSisuId, "GET", "/api/v1/auth/auditoria/exportar")]
    [InlineData(TestJwt.AdminSisuId, "GET", "/api/v1/auth/auditoria/tipos")]
    [InlineData(TestJwt.AdminSisuId, "GET", "/api/v1/auth/superadmin/usuarios")]
    [InlineData(TestJwt.AdminSisuId, "POST", "/api/v1/auth/superadmin/otorgar")]
    [InlineData(TestJwt.AdminSisuId, "POST", "/api/v1/auth/superadmin/retirar")]
    [InlineData(TestJwt.NonAdminSisuId, "GET", "/api/v1/auth/auditoria")]
    [InlineData(TestJwt.NonAdminSisuId, "GET", "/api/v1/auth/auditoria/exportar")]
    [InlineData(TestJwt.NonAdminSisuId, "GET", "/api/v1/auth/superadmin/usuarios")]
    [InlineData(TestJwt.NonAdminSisuId, "POST", "/api/v1/auth/superadmin/otorgar")]
    [InlineData(TestJwt.NonAdminSisuId, "POST", "/api/v1/auth/superadmin/retirar")]
    public async Task NonSuperAdmin_IsDenied_AndNothingIsTouched(long sisuId, string method, string url)
    {
        var (client, auditoria, perfil) = Build();

        var response = await SendAsync(client, method, url, new { sisuId = 44 }, TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(auditoria.Consultas);
        Assert.Empty(auditoria.Exportaciones);
        Assert.Empty(perfil.Calls);
    }

    // Criterio: no existe forma de editar o eliminar registros de auditoría.
    [Theory]
    [InlineData("PUT", "/api/v1/auth/auditoria")]
    [InlineData("DELETE", "/api/v1/auth/auditoria")]
    [InlineData("POST", "/api/v1/auth/auditoria")]
    [InlineData("PUT", "/api/v1/auth/auditoria/1")]
    [InlineData("DELETE", "/api/v1/auth/auditoria/1")]
    public async Task Auditoria_HasNoWriteRoute(string method, string url)
    {
        var (client, auditoria, _) = Build();

        var response = await SendAsync(client, method, url, new { }, TestJwt.BuildModoSuperAdmin());

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Empty(auditoria.Consultas);
    }

    // ---------- Pantalla de superadministrador (RF-F6-3, RF-F6-5, RF-F6-6) ----------

    [Fact]
    public async Task ListarUsuarios_SuperAdmin_ReturnsUsersWithTheirFlag()
    {
        var (client, _, _) = Build();

        var response = await GetAsync(client, "/api/v1/auth/superadmin/usuarios", TestJwt.BuildModoSuperAdmin());
        var usuarios = (await ReadJsonAsync(response)).EnumerateArray().ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, usuarios.Count);
        Assert.Equal((303L, "superadmin@veolia.com", true, true),
            (usuarios[0].GetProperty("sisuId").GetInt64(), usuarios[0].GetProperty("correo").GetString(),
                usuarios[0].GetProperty("activo").GetBoolean(), usuarios[0].GetProperty("superAdmin").GetBoolean()));
    }

    // Criterio: otorgar desde la pantalla exclusiva (the repository audits it with the acting superadmin).
    [Theory]
    [InlineData("otorgar", true, "Perfil de superadministrador otorgado")]
    [InlineData("retirar", false, "Perfil de superadministrador retirado")]
    public async Task CambiarPerfil_SuperAdmin_AppliesWithTheActingUser(string accion, bool superAdmin, string message)
    {
        var (client, _, perfil) = Build();

        var response = await SendAsync(client, "POST", "/api/v1/auth/superadmin/" + accion, new { sisuId = 44 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal($"Cambiar:44:{superAdmin}:{TestJwt.SuperAdminSisuId}", Assert.Single(perfil.Calls));
    }

    // Criterio (RF-F6-5): con un único superadministrador activo, retirarle el perfil se impide con un mensaje claro.
    [Theory]
    [InlineData("retirar", CambioPerfilResultado.UltimoSuperAdmin, HttpStatusCode.Conflict, SuperAdminMensajes.UltimoRetiro)]
    [InlineData("retirar", CambioPerfilResultado.UsuarioNoEncontrado, HttpStatusCode.NotFound, SuperAdminMensajes.UsuarioNoEncontrado)]
    [InlineData("retirar", CambioPerfilResultado.ActorNoSuperAdmin, HttpStatusCode.Forbidden, NotSuperAdminMessage)]
    [InlineData("retirar", CambioPerfilResultado.SinCambio, HttpStatusCode.OK, SuperAdminMensajes.NoEraSuperAdmin)]
    [InlineData("otorgar", CambioPerfilResultado.UsuarioInactivo, HttpStatusCode.BadRequest, SuperAdminMensajes.UsuarioInactivo)]
    public async Task CambiarPerfil_RepositoryOutcome_IsMapped(string accion, CambioPerfilResultado resultado, HttpStatusCode status, string message)
    {
        var (client, _, perfil) = Build();
        perfil.Resultado = resultado;

        var response = await SendAsync(client, "POST", "/api/v1/auth/superadmin/" + accion, new { sisuId = 44 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
    }

    // Two superadmins left and two revocations at the same time: the controller relies only on the
    // repository's locked decision, so exactly one succeeds and a superadmin always remains.
    [Fact]
    public async Task ConcurrentRevocations_ExactlyOneSucceeds_AndOneSuperAdminRemains()
    {
        var perfil = new LockingPerfilRepository([TestJwt.SuperAdminSisuId, 304]);
        var (client, _, _) = Build(perfil);

        var responses = await Task.WhenAll(
            SendAsync(client, "POST", "/api/v1/auth/superadmin/retirar", new { sisuId = 304 }, TestJwt.BuildModoSuperAdmin()),
            SendAsync(client, "POST", "/api/v1/auth/superadmin/retirar", new { sisuId = TestJwt.SuperAdminSisuId }, TestJwt.BuildModoSuperAdmin()));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(perfil.Activos);
    }

    // ---------- Cambios de usuario desde la pantalla de usuarios (RF-F5-3..5, RF-F6-5) ----------

    // Criterio: con un único superadministrador activo, desactivarlo desde la pantalla de usuarios se impide.
    // superadmin-multisistema T2 (S3): an admin + superadmin working in a normal system is any admin, so the
    // superadmin-target protection refuses it (403) before the repository's 409 rule; superadmin accounts are
    // deactivated from Superadministradores (superadmin mode).
    [Fact]
    public async Task UpdateUsuario_DeactivatingLastSuperAdmin_IsRefused()
    {
        var (client, _, _) = Build();

        var response = await SendAsync(client, "POST", "/api/v1/auth/updateUsuario",
            new { id = TestJwt.SuperAdminSisuId, nombre = "Sara", apellido = "Admin", correo = "superadmin@veolia.com", estado = 0 }, TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(SuperAdminMensajes.ObjetivoProtegido, (await ReadJsonAsync(response)).GetProperty("message").GetString());
    }

    // T4b (L17): "Solo un superadmin edita/resetea superadmins" — an admin's write on a superadmin target
    // answers 403 with a clear message and nothing reaches the repository's write. Systems and menus are
    // assignable since superadmin-multisistema S5 (next test).
    [Theory]
    [InlineData("/api/v1/auth/updateUsuario")]
    [InlineData("/api/v1/auth/resetPass")]
    [InlineData("/api/v1/auth/setApsxUsuario")]
    public async Task AdminWrite_OnSuperAdminTarget_Returns403WithClearMessage(string url)
    {
        var (client, _, _) = Build();
        factory.Actores.Clear();

        var response = await SendAsync(client, "POST", url, Cuerpo(TestJwt.SuperAdminSisuId), TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(SuperAdminMensajes.ObjetivoProtegido, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(factory.Actores);
    }

    // superadmin-multisistema S5: an admin may assign systems and menus to a superadmin target; the change reaches
    // the audited repository with the admin as actor.
    [Theory]
    [InlineData("/api/v1/auth/asignarSistema", "AsignarSistema")]
    [InlineData("/api/v1/auth/uptUserMenu", "UptUserMenu")]
    public async Task AdminAssignment_OnSuperAdminTarget_IsAllowed(string url, string operacion)
    {
        var (client, _, _) = Build();
        factory.Actores.Clear();

        var response = await SendAsync(client, "POST", url, Cuerpo(TestJwt.SuperAdminSisuId), TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([$"{operacion}:actor={TestJwt.AdminSisuId}"], factory.Actores);
    }

    // The users list marks superadmin rows as protected for a caller who is not superadmin, so the screen
    // can hide the actions the server would refuse.
    [Fact]
    public async Task GetAllUsers_ByAnAdmin_AsksToMarkProtectedRows()
    {
        var (client, _, _) = Build();

        var response = await SendAsync(client, "GET", "/api/v1/auth/getAllUsers", null, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(factory.UsuariosRepository.UltimoMarcarProtegidos);
    }

    // Each audited admin change reaches its repository with the acting user (the audit "quién").
    [Theory]
    [InlineData("/api/v1/auth/registro", "Registro")]
    [InlineData("/api/v1/auth/updateUsuario", "UpdateUsuario")]
    [InlineData("/api/v1/auth/resetPass", "ResetPass")]
    [InlineData("/api/v1/auth/setApsxUsuario", "SetApsxUsuario")]
    [InlineData("/api/v1/auth/asignarSistema", "AsignarSistema")]
    [InlineData("/api/v1/auth/uptUserMenu", "UptUserMenu")]
    public async Task AdminChange_PassesTheActingUserToTheAuditedRepository(string url, string operacion)
    {
        var (client, _, _) = Build();
        factory.Actores.Clear();

        var response = await SendAsync(client, "POST", url, Cuerpo(44), TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([$"{operacion}:actor={TestJwt.AdminSisuId}"], factory.Actores);
    }

    private static object Cuerpo(long objetivo) => new
    {
        id = objetivo, sisuId = objetivo, nombre = "Ada", apellido = "Lovelace", correo = "ada@veolia.com", estado = 1,
        password = TestPasswords.Compliant(), outAps = Array.Empty<long>(), inAps = new long[] { 2 },
        asignados = new long[] { 10 }, noAsignados = Array.Empty<long>(), options = new long[] { 11 }, sistema = 1
    };

    // ---------- helpers ----------

    private (HttpClient Client, StubAuditoriaRepository Auditoria, StubPerfilRepository Perfil) Build(ISuperAdminPerfilRepository? perfilOverride = null)
    {
        var auditoria = new StubAuditoriaRepository();
        var perfil = new StubPerfilRepository();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IAuditoriaRepository>();
            services.AddSingleton<IAuditoriaRepository>(auditoria);
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton(perfilOverride ?? perfil);
        })).CreateClient();
        return (client, auditoria, perfil);
    }

    private static AuditoriaFila Fila(string campo = "Longitud mínima", string? anterior = "10", string? nuevo = "12")
        => new(1, new DateTime(2026, 11, 25, 10, 30, 0), AuditoriaTipos.PoliticaClave, 101, "ada@veolia.com", null, null, campo, anterior, nuevo);

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string token)
        => SendAsync(client, "GET", url, null, token);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string url, object? body, string token)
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

    private sealed class StubAuditoriaRepository : IAuditoriaRepository
    {
        internal ConcurrentQueue<(AuditoriaFiltro, int, int)> Consultas { get; } = new();
        internal ConcurrentQueue<AuditoriaFiltro> Exportaciones { get; } = new();
        internal IReadOnlyList<AuditoriaFila> Filas { get; set; } = [Fila()];

        public Task<AuditoriaPagina> ConsultarAsync(AuditoriaFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken)
        {
            Consultas.Enqueue((filtro, pagina, tamanoPagina));
            return Task.FromResult(new AuditoriaPagina(Filas, 7));
        }

        public Task<IReadOnlyList<AuditoriaFila>> ExportarAsync(AuditoriaFiltro filtro, int maxFilas, CancellationToken cancellationToken)
        {
            Exportaciones.Enqueue(filtro);
            return Task.FromResult(Filas);
        }

        public Task<AuditoriaResumen> ResumirAsync(AuditoriaFiltro filtro, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class StubPerfilRepository : ISuperAdminPerfilRepository
    {
        internal ConcurrentQueue<string> Calls { get; } = new();
        internal CambioPerfilResultado Resultado { get; set; } = CambioPerfilResultado.Aplicado;

        public Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken)
        {
            Calls.Enqueue("Listar");
            return Task.FromResult<IReadOnlyList<UsuarioPerfil>>([
                new UsuarioPerfil(TestJwt.SuperAdminSisuId, "Sara", "Admin", "superadmin@veolia.com", true, true),
                new UsuarioPerfil(44, "Ada", "Lovelace", "ada@veolia.com", true, false)
            ]);
        }

        public Task<CambioPerfilResultado> CambiarPerfilAsync(long objetivoSisuId, bool superAdmin, long actorSisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"Cambiar:{objetivoSisuId}:{superAdmin}:{actorSisuId}");
            return Task.FromResult(Resultado);
        }

        // T8b account actions are covered by SuperAdminCuentasContractTests.
        public Task<CuentaSuperAdminResultado> RestablecerClaveAsync(long objetivoSisuId, string nuevaClave, long actorSisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"Clave:{objetivoSisuId}:{actorSisuId}");
            return Task.FromResult(CuentaSuperAdminResultado.Aplicado);
        }

        public Task<CuentaSuperAdminResultado> CambiarEstadoAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"Estado:{objetivoSisuId}:{activo}:{actorSisuId}");
            return Task.FromResult(CuentaSuperAdminResultado.Aplicado);
        }

        public Task<CambioDobleFactorResultado> CambiarDobleFactorAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    /// <summary>Emulates the row lock of the real repository: one decision at a time on the current set.</summary>
    private sealed class LockingPerfilRepository(IEnumerable<long> activos) : ISuperAdminPerfilRepository
    {
        private readonly SemaphoreSlim bloqueo = new(1, 1);
        internal HashSet<long> Activos { get; } = [.. activos];

        public Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<UsuarioPerfil>>([]);

        public async Task<CambioPerfilResultado> CambiarPerfilAsync(long objetivoSisuId, bool superAdmin, long actorSisuId, CancellationToken cancellationToken)
        {
            await bloqueo.WaitAsync(cancellationToken);
            try
            {
                await Task.Delay(20, cancellationToken);
                if (!Activos.Contains(actorSisuId))
                {
                    return CambioPerfilResultado.ActorNoSuperAdmin;
                }

                if (Activos.Contains(objetivoSisuId) && Activos.Count == 1)
                {
                    return CambioPerfilResultado.UltimoSuperAdmin;
                }

                Activos.Remove(objetivoSisuId);
                return CambioPerfilResultado.Aplicado;
            }
            finally
            {
                bloqueo.Release();
            }
        }

        public Task<CuentaSuperAdminResultado> RestablecerClaveAsync(long objetivoSisuId, string nuevaClave, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<CuentaSuperAdminResultado> CambiarEstadoAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<CambioDobleFactorResultado> CambiarDobleFactorAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
