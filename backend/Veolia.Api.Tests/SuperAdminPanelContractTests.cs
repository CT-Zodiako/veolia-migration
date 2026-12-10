using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Panel;

namespace Veolia.Api.Tests;

/// <summary>
/// superadmin-panel T2 (S1-S3, S5): the panel read API under /api/v1/auth/panel. Only a superadmin
/// (server-side flag) reads it; parameters are validated after the guard (400 with a clear message and no
/// read); responses carry every figure artboard 03 shows. "Now" is fixed at Thursday 2026-11-26 10:42:30.
/// </summary>
public sealed class SuperAdminPanelContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string Base = "/api/v1/auth/panel";
    private static readonly DateTime Ahora = new(2026, 11, 26, 10, 42, 30);

    public static TheoryData<string> Rutas => new()
    {
        "/resumen?desde=2026-11-20&hasta=2026-11-26",
        "/calendario",
        "/dia?fecha=2026-11-26",
        "/sistemas?desde=2026-11-20&hasta=2026-11-26",
        "/usuarios?desde=2026-11-20&hasta=2026-11-26",
        "/motivos?desde=2026-11-20&hasta=2026-11-26",
        "/actividad?desde=2026-11-20&hasta=2026-11-26"
    };

    // ---------- S1: superadmin only ----------

    [Theory]
    [MemberData(nameof(Rutas))]
    public async Task NonSuperAdmin_Gets403_AndNothingIsRead(string ruta)
    {
        var (client, panel) = Build();

        foreach (var sisuId in new[] { TestJwt.AdminSisuId, TestJwt.NonAdminSisuId })
        {
            // Invalid parameters too: the guard answers before anything is parsed.
            var url = Base + ruta + (ruta.Contains('?') ? "&" : "?") + "horaDesde=99&tipoUsuario=x";
            var response = await GetAsync(client, url, TestJwt.Build(sisuId, idSistema: 1));

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        }

        Assert.Empty(panel.Calls);
    }

    [Theory]
    [MemberData(nameof(Rutas))]
    public async Task WithoutOrWithBadToken_IsRejected(string ruta)
    {
        var (client, panel) = Build();

        var sinToken = await GetAsync(client, Base + ruta, token: null);
        var expirado = await GetAsync(client, Base + ruta, TestJwt.BuildExpired(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, sinToken.StatusCode);
        Assert.Equal("No existe token de verificacion", (await ReadJsonAsync(sinToken)).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, expirado.StatusCode);
        Assert.Empty(panel.Calls);
    }

    [Fact]
    public void Routes_AreReadOnly()
    {
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("api/v1/auth/panel", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();

        Assert.Equal(
            // odd/tasks/conectados.md T2 (S7): panel/conectados, read only like the rest.
            ["api/v1/auth/panel/actividad", "api/v1/auth/panel/calendario", "api/v1/auth/panel/conectados", "api/v1/auth/panel/dia", "api/v1/auth/panel/motivos",
             "api/v1/auth/panel/resumen", "api/v1/auth/panel/sistemas", "api/v1/auth/panel/usuarios"],
            endpoints.Select(e => e.RoutePattern.RawText!).Order().ToArray());
        Assert.All(endpoints, e => Assert.Equal(["GET"], e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
    }

    // ---------- Validation (400, nothing read) ----------

    [Theory]
    [InlineData("", "Indique la fecha desde y la fecha hasta")]
    [InlineData("desde=2026-11-20", "Indique la fecha desde y la fecha hasta")]
    [InlineData("desde=20/11/2026&hasta=2026-11-26", "Las fechas deben tener el formato AAAA-MM-DD")]
    [InlineData("desde=2026-11-26&hasta=2026-11-20", "La fecha desde no puede ser posterior a la fecha hasta")]
    [InlineData("desde=2025-11-25&hasta=2025-11-30", "El registro de accesos guarda 12 meses: elija una fecha desde el 26/11/2025")]
    [InlineData("desde=2026-11-20&hasta=2026-11-27", "La fecha hasta no puede ser posterior a hoy")]
    [InlineData("desde=2026-08-26&hasta=2026-11-26", "El rango máximo es de 92 días")]
    [InlineData("desde=2026-11-20&hasta=2026-11-26&horaDesde=24", "Las horas deben ser números entre 0 y 23")]
    [InlineData("desde=2026-11-20&hasta=2026-11-26&horaHasta=-1", "Las horas deben ser números entre 0 y 23")]
    [InlineData("desde=2026-11-20&hasta=2026-11-26&horaDesde=abc", "Las horas deben ser números entre 0 y 23")]
    [InlineData("desde=2026-11-20&hasta=2026-11-26&horaDesde=15&horaHasta=8", "La hora inicial debe ser anterior o igual a la hora final")]
    [InlineData("desde=2026-11-20&hasta=2026-11-26&sistema=0", "El sistema debe ser un número entero positivo")]
    [InlineData("desde=2026-11-20&hasta=2026-11-26&sistema=uno", "El sistema debe ser un número entero positivo")]
    [InlineData("desde=2026-11-20&hasta=2026-11-26&tipoUsuario=admin", "El tipo de usuario debe ser todos, superadmin o normal")]
    public async Task PeriodRoutes_InvalidParameters_Return400_AndNeverRead(string query, string message)
    {
        var (client, panel) = Build();

        foreach (var ruta in new[] { "/resumen", "/sistemas", "/usuarios", "/motivos", "/actividad" })
        {
            var response = await GetAsync(client, Base + ruta + "?" + query, SuperAdminToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        }

        Assert.Empty(panel.Calls);
    }

    [Theory]
    [InlineData("/usuarios?desde=2026-11-20&hasta=2026-11-26&limite=0", "El límite debe estar entre 1 y 50")]
    [InlineData("/usuarios?desde=2026-11-20&hasta=2026-11-26&limite=51", "El límite debe estar entre 1 y 50")]
    [InlineData("/usuarios?desde=2026-11-20&hasta=2026-11-26&orden=nombre", "El orden debe ser ingresos o fallidos")]
    [InlineData("/actividad?desde=2026-11-20&hasta=2026-11-26&limite=51", "El límite debe estar entre 1 y 50")]
    [InlineData("/actividad?desde=2026-11-20&hasta=2026-11-26&limite=x", "El límite debe estar entre 1 y 50")]
    [InlineData("/actividad?desde=2026-11-20&hasta=2026-11-26&fuente=logs", "La fuente debe ser todo, accesos o cambios")]
    [InlineData("/dia", "Indique la fecha del día")]
    [InlineData("/dia?fecha=2026-13-01", "Las fechas deben tener el formato AAAA-MM-DD")]
    [InlineData("/dia?fecha=2025-11-25", "El registro de accesos guarda 12 meses: elija una fecha desde el 26/11/2025")]
    [InlineData("/dia?fecha=2026-11-27", "La fecha no puede ser posterior a hoy")]
    [InlineData("/dia?fecha=2026-11-26&sistema=-3", "El sistema debe ser un número entero positivo")]
    [InlineData("/calendario?tipoUsuario=todo", "El tipo de usuario debe ser todos, superadmin o normal")]
    [InlineData("/calendario?sistema=1.5", "El sistema debe ser un número entero positivo")]
    public async Task OtherInvalidParameters_Return400_AndNeverRead(string ruta, string message)
    {
        var (client, panel) = Build();

        var response = await GetAsync(client, Base + ruta, SuperAdminToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(panel.Calls);
    }

    // ---------- S2: summary cards ----------

    [Fact]
    public async Task Resumen_ReturnsTheFourCards_WithPreviousPeriodAndChange()
    {
        var (client, panel) = Build();
        panel.Resumen = new PanelResumenDatos(
            Ingresos: 210, IngresosAnterior: 200, Fallidos: 12, FallidosAnterior: 16, Usuarios: 40, UsuariosAnterior: 0,
            IngresosHoy: 31, IngresosSieteDias: 210, Habilitados: 64,
            MotivoPrincipal: LogAccesoMotivos.ClaveIncorrecta, MotivoPrincipalCantidad: 8,
            Cambios: 9, CambiosAnterior: 6, TipoPrincipal: AuditoriaTipos.AsignacionMenus, TipoPrincipalCantidad: 4);

        var response = await GetAsync(client, Base + "/resumen?desde=2026-11-20&hasta=2026-11-26&horaDesde=7&horaHasta=18&sistema=2&tipoUsuario=SuperAdmin", SuperAdminToken);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var (consulta, rangos) = Assert.Single(panel.Resumenes);
        Assert.Equal(new PanelConsulta(new DateTime(2026, 11, 20), new DateTime(2026, 11, 26), 7, 18, 2, TiposUsuario.SuperAdmin), consulta);
        Assert.Equal(new PanelRangosResumen(
            new PanelRango(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27)),
            new PanelRango(new DateTime(2026, 11, 13), new DateTime(2026, 11, 20)),
            new PanelRango(new DateTime(2026, 11, 26), new DateTime(2026, 11, 27)),
            new PanelRango(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27))), rangos);

        var periodo = body.GetProperty("periodo");
        Assert.Equal(("2026-11-20", "2026-11-26", 7), (periodo.GetProperty("desde").GetString(), periodo.GetProperty("hasta").GetString(), periodo.GetProperty("dias").GetInt32()));
        Assert.Equal((7, 18, 2, "superadmin", false), (periodo.GetProperty("horaDesde").GetInt32(), periodo.GetProperty("horaHasta").GetInt32(),
            periodo.GetProperty("sistema").GetInt32(), periodo.GetProperty("tipoUsuario").GetString(), periodo.GetProperty("soloHoy").GetBoolean()));
        var anterior = body.GetProperty("anterior");
        Assert.Equal(("2026-11-13T00:00:00", "2026-11-20T00:00:00", 7),
            (anterior.GetProperty("desde").GetString(), anterior.GetProperty("hastaExclusivo").GetString(), anterior.GetProperty("dias").GetInt32()));
        Assert.Equal("2026-11-26T10:42:30", body.GetProperty("generado").GetString());
        Assert.Equal("2025-11-26", body.GetProperty("retencion").GetString());

        var ingresos = body.GetProperty("ingresos");
        Assert.Equal((210L, 200L, 5, 31L, 210L), (ingresos.GetProperty("total").GetInt64(), ingresos.GetProperty("anterior").GetInt64(),
            ingresos.GetProperty("variacionPct").GetInt32(), ingresos.GetProperty("hoy").GetInt64(), ingresos.GetProperty("ultimos7Dias").GetInt64()));

        var fallidos = body.GetProperty("fallidos");
        Assert.Equal((12L, 16L, -25), (fallidos.GetProperty("total").GetInt64(), fallidos.GetProperty("anterior").GetInt64(), fallidos.GetProperty("variacionPct").GetInt32()));
        var motivo = fallidos.GetProperty("motivoPrincipal");
        Assert.Equal(("CLAVE_INCORRECTA", "Contraseña incorrecta", 8L),
            (motivo.GetProperty("motivo").GetString(), motivo.GetProperty("etiqueta").GetString(), motivo.GetProperty("cantidad").GetInt64()));

        var usuarios = body.GetProperty("usuariosActivos");
        Assert.Equal((40L, 0L, 64L), (usuarios.GetProperty("total").GetInt64(), usuarios.GetProperty("anterior").GetInt64(), usuarios.GetProperty("habilitados").GetInt64()));
        Assert.Equal(JsonValueKind.Null, usuarios.GetProperty("variacionPct").ValueKind);

        var cambios = body.GetProperty("cambiosAuditados");
        Assert.Equal((9L, 6L, 50), (cambios.GetProperty("total").GetInt64(), cambios.GetProperty("anterior").GetInt64(), cambios.GetProperty("variacionPct").GetInt32()));
        var tipo = cambios.GetProperty("tipoPrincipal");
        Assert.Equal(("ASIGNACION_MENUS", "Asignación de menús", 4L),
            (tipo.GetProperty("tipo").GetString(), tipo.GetProperty("etiqueta").GetString(), tipo.GetProperty("cantidad").GetInt64()));
    }

    // "Sin datos del período anterior": the previous period would start before the 12-month retention.
    [Fact]
    public async Task Resumen_PreviousPeriodBeforeRetention_IsNull_AndNoPrincipalWithoutData()
    {
        var (client, panel) = Build();
        panel.Resumen = PanelResumenDatos.Vacio with { Ingresos = 5, IngresosAnterior = 3 };

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/resumen?desde=2025-11-26&hasta=2025-12-02", SuperAdminToken));

        Assert.Null(Assert.Single(panel.Resumenes).Rangos.Anterior);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("anterior").ValueKind);
        foreach (var card in new[] { "ingresos", "fallidos", "usuariosActivos", "cambiosAuditados" })
        {
            Assert.Equal(JsonValueKind.Null, body.GetProperty(card).GetProperty("anterior").ValueKind);
            Assert.Equal(JsonValueKind.Null, body.GetProperty(card).GetProperty("variacionPct").ValueKind);
        }

        Assert.Equal(JsonValueKind.Null, body.GetProperty("fallidos").GetProperty("motivoPrincipal").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("cambiosAuditados").GetProperty("tipoPrincipal").ValueKind);
        var periodo = body.GetProperty("periodo");
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, "todos"), (periodo.GetProperty("sistema").ValueKind, periodo.GetProperty("horaDesde").ValueKind, periodo.GetProperty("tipoUsuario").GetString()));
    }

    // Artboard 03 "Hoy": compared with the same weekday last week up to the same time.
    [Fact]
    public async Task Resumen_TodayOnly_ComparesWithSameWeekdayLastWeekUpToNow()
    {
        var (client, panel) = Build();

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/resumen?desde=2026-11-26&hasta=2026-11-26", SuperAdminToken));

        Assert.Equal(new PanelRango(new DateTime(2026, 11, 19), new DateTime(2026, 11, 19, 10, 42, 30)), Assert.Single(panel.Resumenes).Rangos.Anterior);
        Assert.True(body.GetProperty("periodo").GetProperty("soloHoy").GetBoolean());
        Assert.Equal("2026-11-19T10:42:30", body.GetProperty("anterior").GetProperty("hastaExclusivo").GetString());
    }

    // A failure without a stored reason is still the principal one, labelled "Sin motivo".
    [Fact]
    public async Task Resumen_PrincipalReasonWithoutCode_IsLabelled()
    {
        var (client, panel) = Build();
        panel.Resumen = PanelResumenDatos.Vacio with { Fallidos = 2, MotivoPrincipal = null, MotivoPrincipalCantidad = 2 };

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/resumen?desde=2026-11-20&hasta=2026-11-26", SuperAdminToken));

        var motivo = body.GetProperty("fallidos").GetProperty("motivoPrincipal");
        Assert.Equal((JsonValueKind.Null, "Sin motivo", 2L), (motivo.GetProperty("motivo").ValueKind, motivo.GetProperty("etiqueta").GetString(), motivo.GetProperty("cantidad").GetInt64()));
    }

    // ---------- S3: calendar heatmap ----------

    [Fact]
    public async Task Calendario_Has53WeeksFromMonday_ThroughToday_FlaggingDaysBeforeRetention()
    {
        var (client, panel) = Build();
        panel.Calendario = [new PanelConteoDia(new DateTime(2025, 11, 26), 4), new PanelConteoDia(new DateTime(2026, 11, 16), 12), new PanelConteoDia(new DateTime(2026, 11, 26), 31)];

        var response = await GetAsync(client, Base + "/calendario?sistema=3&tipoUsuario=normal", SuperAdminToken);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((new PanelRango(new DateTime(2025, 11, 26), new DateTime(2026, 11, 27)), (int?)3, (string?)TiposUsuario.Normal), Assert.Single(panel.Calendarios));
        Assert.Equal(("2025-11-24", "2026-11-26", "2025-11-26", 53), (body.GetProperty("inicio").GetString(), body.GetProperty("fin").GetString(),
            body.GetProperty("retencion").GetString(), body.GetProperty("semanas").GetInt32()));
        Assert.Equal((3, "normal", 47L, 31L), (body.GetProperty("sistema").GetInt32(), body.GetProperty("tipoUsuario").GetString(),
            body.GetProperty("total").GetInt64(), body.GetProperty("maximo").GetInt64()));
        var dias = body.GetProperty("dias").EnumerateArray().ToList();
        Assert.Equal(368, dias.Count);
        Assert.Equal(("2025-11-24", 0L, true), Dia(dias[0]));
        Assert.Equal(("2025-11-25", 0L, true), Dia(dias[1]));
        Assert.Equal(("2025-11-26", 4L, false), Dia(dias[2]));
        Assert.Equal(("2026-11-16", 12L, false), Dia(dias[357]));
        Assert.Equal(("2026-11-26", 31L, false), Dia(dias[^1]));
    }

    [Fact]
    public async Task Dia_Returns24HourBuckets_WithSystemAndUserTypeFilters()
    {
        var (client, panel) = Build();
        panel.Horas = [new PanelConteoHora(9, 5, 1, 2, 8), new PanelConteoHora(14, 3, 0, 0, 3)];

        var response = await GetAsync(client, Base + "/dia?fecha=2026-11-16&sistema=1&tipoUsuario=superadmin", SuperAdminToken);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((new PanelRango(new DateTime(2026, 11, 16), new DateTime(2026, 11, 17)), (int?)1, (string?)TiposUsuario.SuperAdmin), Assert.Single(panel.Dias));
        Assert.Equal(("2026-11-16", false, 8L, 1L, 2L, 11L), (body.GetProperty("fecha").GetString(), body.GetProperty("esHoy").GetBoolean(),
            body.GetProperty("ingresos").GetInt64(), body.GetProperty("fallidos").GetInt64(), body.GetProperty("salidas").GetInt64(), body.GetProperty("eventos").GetInt64()));
        var horas = body.GetProperty("horas").EnumerateArray().ToList();
        Assert.Equal(Enumerable.Range(0, 24), horas.Select(h => h.GetProperty("hora").GetInt32()));
        Assert.Equal((5L, 1L, 2L, 8L), (horas[9].GetProperty("ingresos").GetInt64(), horas[9].GetProperty("fallidos").GetInt64(),
            horas[9].GetProperty("salidas").GetInt64(), horas[9].GetProperty("eventos").GetInt64()));
        Assert.Equal(0L, horas[10].GetProperty("eventos").GetInt64());
    }

    [Fact]
    public async Task Dia_Today_IsFlagged()
    {
        var (client, _) = Build();

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/dia?fecha=2026-11-26", SuperAdminToken));

        Assert.True(body.GetProperty("esHoy").GetBoolean());
        Assert.Equal("2026-11-26T10:42:30", body.GetProperty("generado").GetString());
    }

    // ---------- S5: Sistemas, Usuarios, motivos, Actividad reciente ----------

    [Fact]
    public async Task Sistemas_ListsEverySystem_WithShareChangeUsersFailuresAndHourlySeries()
    {
        var (client, panel) = Build();
        var serie = new long[24];
        serie[9] = 30;
        panel.Sistemas =
        [
            new PanelSistemaFila(2, "SUI853", 50, 40, 10, 3, serie),
            new PanelSistemaFila(1, "VEO-Regulator", 150, 0, 30, 5, new long[24]),
            new PanelSistemaFila(3, "Reliquidaciones", 0, 0, 0, 0, new long[24])
        ];

        var response = await GetAsync(client, Base + "/sistemas?desde=2026-11-20&hasta=2026-11-26&sistema=2&tipoUsuario=normal&horaDesde=8", SuperAdminToken);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var (consulta, anterior) = Assert.Single(panel.SistemasConsultas);
        Assert.Equal(new PanelConsulta(new DateTime(2026, 11, 20), new DateTime(2026, 11, 26), 8, 23, null, TiposUsuario.Normal), consulta);
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 13), new DateTime(2026, 11, 20)), anterior);
        Assert.Equal(2, body.GetProperty("periodo").GetProperty("sistema").GetInt32());
        Assert.Equal(200L, body.GetProperty("totalIngresos").GetInt64());
        var filas = body.GetProperty("sistemas").EnumerateArray().ToList();
        Assert.Equal(["VEO-Regulator", "SUI853", "Reliquidaciones"], filas.Select(f => f.GetProperty("nombre").GetString()));
        var sui = filas[1];
        Assert.Equal((2, 50L, 25, 40L, 25, 10L, 3L), (sui.GetProperty("idSistema").GetInt32(), sui.GetProperty("ingresos").GetInt64(),
            sui.GetProperty("participacionPct").GetInt32(), sui.GetProperty("ingresosAnterior").GetInt64(), sui.GetProperty("variacionPct").GetInt32(),
            sui.GetProperty("usuariosUnicos").GetInt64(), sui.GetProperty("fallidos").GetInt64()));
        Assert.Equal(serie, sui.GetProperty("ingresosPorHora").EnumerateArray().Select(v => v.GetInt64()));
        Assert.Equal(JsonValueKind.Null, filas[0].GetProperty("variacionPct").ValueKind);
        Assert.Equal(0, filas[2].GetProperty("participacionPct").GetInt32());
    }

    [Fact]
    public async Task Sistemas_PreviousBeforeRetention_HasNoComparison()
    {
        var (client, panel) = Build();
        panel.Sistemas = [new PanelSistemaFila(null, null, 0, 0, 0, 2, new long[24])];

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/sistemas?desde=2025-11-26&hasta=2025-11-30", SuperAdminToken));

        Assert.Null(Assert.Single(panel.SistemasConsultas).Anterior);
        var fila = Assert.Single(body.GetProperty("sistemas").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, fila.GetProperty("idSistema").ValueKind);
        Assert.Equal("Sin sistema", fila.GetProperty("nombre").GetString());
        Assert.Equal(JsonValueKind.Null, fila.GetProperty("ingresosAnterior").ValueKind);
        Assert.Equal(JsonValueKind.Null, fila.GetProperty("variacionPct").ValueKind);
    }

    [Fact]
    public async Task Usuarios_ReturnsRankingAndAccountsWithFailures_Bounded()
    {
        var (client, panel) = Build();
        panel.Usuarios = new PanelUsuariosDatos(
            [new PanelUsuarioFila(303, "superadmin@veolia.com", true, 20, 1, new DateTime(2026, 11, 26, 9, 15, 0)),
             new PanelUsuarioFila(202, "ana@veolia.com", false, 0, 4, null)],
            [new PanelCuentaFallidaFila(null, "nadie@veolia.com", false, 5, new DateTime(2026, 11, 25, 8, 0, 0), LogAccesoMotivos.UsuarioInexistente, "10.0.0.9"),
             new PanelCuentaFallidaFila(202, "ana@veolia.com", false, 4, new DateTime(2026, 11, 24, 7, 30, 0), null, null)]);

        var response = await GetAsync(client, Base + "/usuarios?desde=2026-11-20&hasta=2026-11-26&orden=FALLIDOS&limite=6", SuperAdminToken);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((new PanelConsulta(new DateTime(2026, 11, 20), new DateTime(2026, 11, 26), null, null, null, null), PanelOrdenUsuarios.Fallidos, 6),
            Assert.Single(panel.UsuariosConsultas));
        Assert.Equal(("fallidos", 6), (body.GetProperty("orden").GetString(), body.GetProperty("limite").GetInt32()));
        var ranking = body.GetProperty("ranking").EnumerateArray().ToList();
        Assert.Equal((303L, "superadmin@veolia.com", true, 20L, 1L, "2026-11-26T09:15:00"), (ranking[0].GetProperty("sisuId").GetInt64(),
            ranking[0].GetProperty("correo").GetString(), ranking[0].GetProperty("superAdmin").GetBoolean(), ranking[0].GetProperty("ingresos").GetInt64(),
            ranking[0].GetProperty("fallidos").GetInt64(), ranking[0].GetProperty("ultimoIngreso").GetString()));
        Assert.Equal(JsonValueKind.Null, ranking[1].GetProperty("ultimoIngreso").ValueKind);
        var cuentas = body.GetProperty("cuentasConFallidos").EnumerateArray().ToList();
        Assert.Equal((JsonValueKind.Null, "nadie@veolia.com", false, 5L, "2026-11-25T08:00:00", "USUARIO_INEXISTENTE", "Usuario inexistente", "10.0.0.9"),
            (cuentas[0].GetProperty("sisuId").ValueKind, cuentas[0].GetProperty("correo").GetString(), cuentas[0].GetProperty("existe").GetBoolean(),
             cuentas[0].GetProperty("fallidos").GetInt64(), cuentas[0].GetProperty("ultimoFallo").GetString(), cuentas[0].GetProperty("ultimoMotivo").GetString(),
             cuentas[0].GetProperty("ultimoMotivoEtiqueta").GetString(), cuentas[0].GetProperty("ultimaIp").GetString()));
        Assert.True(cuentas[1].GetProperty("existe").GetBoolean());
        Assert.Equal(JsonValueKind.Null, cuentas[1].GetProperty("ultimoMotivoEtiqueta").ValueKind);
    }

    [Fact]
    public async Task Usuarios_Defaults_AreIngresosAndTen_UpTo50()
    {
        var (client, panel) = Build();

        await GetAsync(client, Base + "/usuarios?desde=2026-11-20&hasta=2026-11-26", SuperAdminToken);
        await GetAsync(client, Base + "/usuarios?desde=2026-11-20&hasta=2026-11-26&limite=50", SuperAdminToken);

        Assert.Equal([(PanelOrdenUsuarios.Ingresos, 10), (PanelOrdenUsuarios.Ingresos, 50)], panel.UsuariosConsultas.Select(c => (c.Orden, c.Limite)));
    }

    [Fact]
    public async Task Motivos_ListsEveryReasonWithLabelsAndShare_PeakHourAndRepeatedAccounts()
    {
        var (client, panel) = Build();
        var porHora = new long[24];
        porHora[8] = 3;
        porHora[10] = 7;
        porHora[11] = 7;
        panel.Motivos = new PanelMotivosDatos(
            [new PanelMotivoConteo(LogAccesoMotivos.UsuarioInexistente, 5), new PanelMotivoConteo(LogAccesoMotivos.ClaveIncorrecta, 12), new PanelMotivoConteo(null, 3)],
            porHora, 2);

        var response = await GetAsync(client, Base + "/motivos?desde=2026-11-20&hasta=2026-11-26&sistema=1", SuperAdminToken);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((new PanelConsulta(new DateTime(2026, 11, 20), new DateTime(2026, 11, 26), null, null, 1, null), 3), Assert.Single(panel.MotivosConsultas));
        Assert.Equal((20L, 2L, 3), (body.GetProperty("total").GetInt64(), body.GetProperty("cuentasConTresOMas").GetInt64(),
            body.GetProperty("minimoFallidosCuenta").GetInt32()));
        var motivos = body.GetProperty("motivos").EnumerateArray()
            .Select(m => (m.GetProperty("motivo").ValueKind == JsonValueKind.Null ? null : m.GetProperty("motivo").GetString(),
                m.GetProperty("etiqueta").GetString(), m.GetProperty("cantidad").GetInt64(), m.GetProperty("porcentaje").GetInt32()))
            .ToList();
        Assert.Equal(
        [
            ("CLAVE_INCORRECTA", "Contraseña incorrecta", 12L, 60),
            ("USUARIO_INEXISTENTE", "Usuario inexistente", 5L, 25),
            ("USUARIO_INACTIVO", "Usuario inactivo", 0L, 0),
            ("SISTEMA_NO_ASIGNADO", "Sistema no asignado", 0L, 0),
            ("SEGUNDO_FACTOR_INVALIDO", "Segundo factor inválido", 0L, 0),
            // politica-clave-parametrizable T2 (S4): a LOGIN refused because the account is locked.
            ("CUENTA_BLOQUEADA", "Cuenta bloqueada por intentos fallidos", 0L, 0),
            (null, "Sin motivo", 3L, 15)
        ], motivos);
        Assert.Equal(porHora, body.GetProperty("fallidosPorHora").EnumerateArray().Select(v => v.GetInt64()));
        var pico = body.GetProperty("franjaPico");
        Assert.Equal((10, 7L), (pico.GetProperty("hora").GetInt32(), pico.GetProperty("cantidad").GetInt64()));
    }

    [Fact]
    public async Task Motivos_WithoutFailures_HasNoPeak()
    {
        var (client, panel) = Build();
        panel.Motivos = new PanelMotivosDatos([], new long[24], 0);

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/motivos?desde=2026-11-20&hasta=2026-11-26", SuperAdminToken));

        Assert.Equal(0L, body.GetProperty("total").GetInt64());
        Assert.Equal(6, body.GetProperty("motivos").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("franjaPico").ValueKind);
    }

    [Fact]
    public async Task Actividad_MixesAccessAndAuditNewestFirst_LimitedAndWithoutPasswordValues()
    {
        var (client, panel) = Build();
        panel.Actividad = new PanelActividadDatos(
        [
            new PanelEventoAcceso(9, new DateTime(2026, 11, 26, 10, 31, 40), "LOGIN", "FALLIDO", LogAccesoMotivos.ClaveIncorrecta, 202, "ana@veolia.com", false, 1, "VEO-Regulator", "10.0.0.7"),
            new PanelEventoAcceso(8, new DateTime(2026, 11, 26, 10, 0, 0), "LOGOUT", "EXITOSO", null, 303, "superadmin@veolia.com", true, 2, "SUI853", "10.0.0.8"),
            new PanelEventoAcceso(7, new DateTime(2026, 11, 26, 9, 0, 0), "LOGIN", "EXITOSO", null, 303, "superadmin@veolia.com", true, 2, "SUI853", "10.0.0.8")
        ], 40,
        [
            new AuditoriaFila(5, new DateTime(2026, 11, 26, 10, 15, 0), AuditoriaTipos.ClaveRestablecida, 303, "superadmin@veolia.com", 202, "ana@veolia.com", "Contraseña", "x-old", "x-new"),
            new AuditoriaFila(4, new DateTime(2026, 11, 26, 8, 0, 0), AuditoriaTipos.AsignacionSistemas, 303, "superadmin@veolia.com", 202, "ana@veolia.com", "Sistemas", "SUI853", "SUI853, VEO-Regulator")
        ], 9);

        var response = await GetAsync(client, Base + "/actividad?desde=2026-11-20&hasta=2026-11-26&limite=4&tipoUsuario=normal", SuperAdminToken);
        var body = await ReadJsonAsync(response);
        var json = await GetAsync(client, Base + "/actividad?desde=2026-11-20&hasta=2026-11-26", SuperAdminToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((new PanelConsulta(new DateTime(2026, 11, 20), new DateTime(2026, 11, 26), null, null, null, TiposUsuario.Normal), 4), panel.ActividadConsultas.First());
        Assert.Equal((4, "todo", 40L, 9L), (body.GetProperty("limite").GetInt32(), body.GetProperty("fuente").GetString(),
            body.GetProperty("totalAccesos").GetInt64(), body.GetProperty("totalCambios").GetInt64()));
        var eventos = body.GetProperty("eventos").EnumerateArray().ToList();
        Assert.Equal([("acceso", 9L), ("cambio", 5L), ("acceso", 8L), ("acceso", 7L)],
            eventos.Select(e => (e.GetProperty("fuente").GetString()!, e.GetProperty("id").GetInt64())));

        var fallido = eventos[0];
        Assert.Equal(("2026-11-26T10:31:40", "LOGIN", "Intento fallido", "FALLIDO", "CLAVE_INCORRECTA", "Contraseña incorrecta", "ana@veolia.com", false, 1, "VEO-Regulator", "10.0.0.7"),
            (fallido.GetProperty("fecha").GetString(), fallido.GetProperty("tipo").GetString(), fallido.GetProperty("tipoEtiqueta").GetString(),
             fallido.GetProperty("resultado").GetString(), fallido.GetProperty("motivo").GetString(), fallido.GetProperty("motivoEtiqueta").GetString(),
             fallido.GetProperty("correo").GetString(), fallido.GetProperty("superAdmin").GetBoolean(), fallido.GetProperty("idSistema").GetInt32(),
             fallido.GetProperty("sistemaNombre").GetString(), fallido.GetProperty("ip").GetString()));
        Assert.Equal("Salida", eventos[2].GetProperty("tipoEtiqueta").GetString());
        Assert.Equal("Ingreso", eventos[3].GetProperty("tipoEtiqueta").GetString());

        var clave = eventos[1];
        Assert.Equal(("CLAVE_RESTABLECIDA", "Contraseña restablecida por el administrador", "superadmin@veolia.com", "ana@veolia.com", "Contraseña", true),
            (clave.GetProperty("tipo").GetString(), clave.GetProperty("tipoEtiqueta").GetString(), clave.GetProperty("actorCorreo").GetString(),
             clave.GetProperty("objetivoCorreo").GetString(), clave.GetProperty("campo").GetString(), clave.GetProperty("valorOculto").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, clave.GetProperty("valorAnterior").ValueKind);
        Assert.Equal(JsonValueKind.Null, clave.GetProperty("valorNuevo").ValueKind);
        Assert.Equal(JsonValueKind.Null, clave.GetProperty("idSistema").ValueKind);
        var text = await json.Content.ReadAsStringAsync();
        Assert.DoesNotContain("x-old", text);
        Assert.DoesNotContain("x-new", text);
        Assert.Contains("SUI853, VEO-Regulator", text);
        Assert.Equal(8, panel.ActividadConsultas.Last().Limite);
    }

    [Theory]
    [InlineData("accesos", new[] { "acceso", "acceso", "acceso" })]
    [InlineData("CAMBIOS", new[] { "cambio", "cambio" })]
    public async Task Actividad_FuenteFiltersTheMix(string fuente, string[] esperado)
    {
        var (client, panel) = Build();
        panel.Actividad = new PanelActividadDatos(
            [new PanelEventoAcceso(3, Ahora.AddMinutes(-1), "LOGIN", "EXITOSO", null, 1, "a@b.c", false, 1, null, null),
             new PanelEventoAcceso(2, Ahora.AddMinutes(-3), "LOGIN", "EXITOSO", null, 1, "a@b.c", false, 1, null, null),
             new PanelEventoAcceso(1, Ahora.AddMinutes(-5), "LOGIN", "EXITOSO", null, 1, "a@b.c", false, 1, null, null)], 3,
            [new AuditoriaFila(2, Ahora.AddMinutes(-2), AuditoriaTipos.UsuarioModificado, 1, "a@b.c", 2, "d@e.f", "Nombre", "A", "B"),
             new AuditoriaFila(1, Ahora.AddMinutes(-4), AuditoriaTipos.UsuarioModificado, 1, "a@b.c", 2, "d@e.f", "Nombre", "B", "C")], 2);

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/actividad?desde=2026-11-26&hasta=2026-11-26&fuente=" + fuente, SuperAdminToken));

        Assert.Equal(fuente.ToLowerInvariant(), body.GetProperty("fuente").GetString());
        Assert.Equal(esperado, body.GetProperty("eventos").EnumerateArray().Select(e => e.GetProperty("fuente").GetString()!).ToArray());
    }

    // conectados L11: "Actividad reciente" shows every access event code as a Spanish label, never the raw code;
    // an unknown code is still readable (words, not the stored code).
    [Theory]
    [InlineData("LOGIN", "Ingreso")]
    [InlineData("LOGOUT", "Salida")]
    [InlineData("SEGUNDO_FACTOR", "Código de doble factor")]
    [InlineData("SEGUNDO_FACTOR_ACTIVADO", "Doble factor activado")]
    [InlineData("SEGUNDO_FACTOR_DESACTIVADO", "Doble factor desactivado")]
    [InlineData("SEGUNDO_FACTOR_RESTABLECIDO", "Doble factor restablecido")]
    [InlineData("CODIGOS_REGENERADOS", "Códigos de recuperación regenerados")]
    [InlineData("CODIGO_RECUPERACION", "Código de recuperación usado")]
    [InlineData("BLOQUEO_SEGUNDO_FACTOR", "Bloqueo por códigos fallidos")]
    [InlineData("EVENTO_NUEVO", "Evento nuevo")]
    public async Task Actividad_LabelsEveryAccessEvent(string evento, string etiqueta)
    {
        var (client, panel) = Build();
        panel.Actividad = new PanelActividadDatos(
            [new PanelEventoAcceso(1, Ahora.AddMinutes(-1), evento, "EXITOSO", null, 1, "a@b.c", false, 1, null, null)], 1, [], 0);

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/actividad?desde=2026-11-26&hasta=2026-11-26", SuperAdminToken));

        var e = body.GetProperty("eventos")[0];
        Assert.Equal((evento, etiqueta), (e.GetProperty("tipo").GetString(), e.GetProperty("tipoEtiqueta").GetString()));
    }

    // User report (production): the evening logins never showed in "Actividad reciente". The "hasta" day is the whole
    // day in the server's local time on every period route: [desde 00:00, hasta + 1 day 00:00), so an event at 22:43 of
    // today is read, as are today's figures of the summary. (The frozen period was the browser's: superadmin-panel.component.ts.)
    [Fact]
    public async Task PeriodRoutes_ReadTheWholeHastaDay_AnEventAt2243OfTodayIsInside()
    {
        var (client, panel) = Build(new DateTime(2026, 11, 26, 22, 50, 0));
        var evento = new DateTime(2026, 11, 26, 22, 43, 0);
        panel.Actividad = new PanelActividadDatos(
            [new PanelEventoAcceso(1, evento, "LOGIN", "EXITOSO", null, 303, "superadmin@veolia.com", true, null, null, "10.0.0.8")], 1, [], 0);

        foreach (var ruta in new[] { "/resumen", "/sistemas", "/usuarios", "/motivos", "/actividad" })
        {
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, Base + ruta + "?desde=2026-11-20&hasta=2026-11-26", SuperAdminToken)).StatusCode);
        }

        var periodo = new PanelRango(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27));
        var (consulta, rangos) = Assert.Single(panel.Resumenes);
        Assert.Equal(
            [periodo, periodo, periodo, periodo, periodo, periodo],
            [consulta.Rango, rangos.Actual, Assert.Single(panel.SistemasConsultas).Consulta.Rango, Assert.Single(panel.UsuariosConsultas).Consulta.Rango,
             Assert.Single(panel.MotivosConsultas).Consulta.Rango, Assert.Single(panel.ActividadConsultas).Consulta.Rango]);
        Assert.True(evento >= periodo.Desde && evento < periodo.HastaExclusivo);
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 26), new DateTime(2026, 11, 27)), rangos.Hoy);
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27)), rangos.UltimosSieteDias);

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/actividad?desde=2026-11-26&hasta=2026-11-26", SuperAdminToken));
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 26), new DateTime(2026, 11, 27)), panel.ActividadConsultas.Last().Consulta.Rango);
        Assert.Equal("2026-11-26T22:43:00", body.GetProperty("eventos")[0].GetProperty("fecha").GetString());
        Assert.True(body.GetProperty("periodo").GetProperty("soloHoy").GetBoolean());
    }

    // One source of labels: every event the log accepts has its own label (none falls back to the generic text).
    [Fact]
    public void EveryKnownAccessEvent_HasItsOwnLabel()
    {
        Assert.Equal(
            ["Ingreso", "Salida", "Código de doble factor", "Doble factor activado", "Doble factor desactivado", "Doble factor restablecido",
             "Códigos de recuperación regenerados", "Código de recuperación usado", "Bloqueo por códigos fallidos",
             // politica-clave-parametrizable T2 (S4).
             "Cuenta bloqueada por contraseñas fallidas",
             // politica-clave-parametrizable T3 (S6).
             "Cambio obligatorio de contraseña"],
            LogAccesoEventos.Todos.Select(LogAccesoEventos.Etiqueta));
        Assert.Equal("Evento", LogAccesoEventos.Etiqueta(""));
    }

    // ---------- T2b: degraded flag and stable JSON contract ----------

    // A missing security script gives zeros: "degradado" tells them from real zeros on every route.
    [Theory]
    [MemberData(nameof(Rutas))]
    public async Task EveryRoute_ReportsDegradado(string ruta)
    {
        var (client, panel) = Build();

        var normal = await GetAsync(client, Base + ruta, SuperAdminToken);
        panel.Degradado = true;
        var degradado = await GetAsync(client, Base + ruta, SuperAdminToken);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (normal.StatusCode, degradado.StatusCode));
        Assert.False((await ReadJsonAsync(normal)).GetProperty("degradado").GetBoolean());
        Assert.True((await ReadJsonAsync(degradado)).GetProperty("degradado").GetBoolean());
    }

    // The frontend consumes these shapes: T2 fields keep their names and order; T2b only appends fields.
    [Theory]
    [InlineData("/resumen?desde=2026-11-20&hasta=2026-11-26", "periodo,anterior,generado,retencion,ingresos,fallidos,usuariosActivos,cambiosAuditados,degradado")]
    [InlineData("/calendario", "inicio,fin,retencion,semanas,sistema,tipoUsuario,total,maximo,dias,degradado")]
    [InlineData("/dia?fecha=2026-11-26", "fecha,sistema,tipoUsuario,esHoy,generado,ingresos,fallidos,salidas,eventos,horas,degradado")]
    [InlineData("/sistemas?desde=2026-11-20&hasta=2026-11-26", "periodo,anterior,totalIngresos,sistemas,degradado")]
    [InlineData("/usuarios?desde=2026-11-20&hasta=2026-11-26", "periodo,orden,limite,ranking,cuentasConFallidos,degradado")]
    [InlineData("/motivos?desde=2026-11-20&hasta=2026-11-26", "periodo,total,motivos,fallidosPorHora,franjaPico,cuentasConTresOMas,minimoFallidosCuenta,degradado")]
    [InlineData("/actividad?desde=2026-11-20&hasta=2026-11-26", "periodo,limite,fuente,totalAccesos,totalCambios,eventos,degradado")]
    public async Task Responses_KeepTheirFields(string ruta, string campos)
    {
        var (client, _) = Build();

        var body = await ReadJsonAsync(await GetAsync(client, Base + ruta, SuperAdminToken));

        Assert.Equal(campos, string.Join(',', body.EnumerateObject().Select(p => p.Name)));
    }

    // PanelEventoResponse: access and audit events share one shape; every value sits in its own field.
    [Fact]
    public async Task Actividad_EventFields_AreNamedAndNotShifted()
    {
        var (client, panel) = Build();
        panel.Actividad = new PanelActividadDatos(
            [new PanelEventoAcceso(9, Ahora.AddMinutes(-1), "LOGIN", "FALLIDO", LogAccesoMotivos.ClaveIncorrecta, 202, "ana@veolia.com", true, 4, "SUI853", "10.0.0.7")], 1,
            [new AuditoriaFila(5, Ahora.AddMinutes(-2), AuditoriaTipos.UsuarioModificado, 303, "actor@veolia.com", 202, "objetivo@veolia.com", "Nombre", "Ana", "Ana M")], 1);

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/actividad?desde=2026-11-26&hasta=2026-11-26", SuperAdminToken));
        var eventos = body.GetProperty("eventos").EnumerateArray().ToList();

        const string Campos = "fuente,id,fecha,tipo,tipoEtiqueta,resultado,motivo,motivoEtiqueta,correo,superAdmin,actorCorreo,objetivoCorreo,idSistema,sistemaNombre,ip,campo,valorAnterior,valorNuevo,valorOculto";
        Assert.All(eventos, e => Assert.Equal(Campos, string.Join(',', e.EnumerateObject().Select(p => p.Name))));
        Assert.Equal("{\"fuente\":\"acceso\",\"id\":9,\"fecha\":\"2026-11-26T10:41:30\",\"tipo\":\"LOGIN\",\"tipoEtiqueta\":\"Intento fallido\",\"resultado\":\"FALLIDO\","
            + "\"motivo\":\"CLAVE_INCORRECTA\",\"motivoEtiqueta\":\"Contraseña incorrecta\",\"correo\":\"ana@veolia.com\",\"superAdmin\":true,\"actorCorreo\":null,"
            + "\"objetivoCorreo\":null,\"idSistema\":4,\"sistemaNombre\":\"SUI853\",\"ip\":\"10.0.0.7\",\"campo\":null,\"valorAnterior\":null,\"valorNuevo\":null,\"valorOculto\":false}",
            Compacto(eventos[0]));
        Assert.Equal("{\"fuente\":\"cambio\",\"id\":5,\"fecha\":\"2026-11-26T10:40:30\",\"tipo\":\"USUARIO_MODIFICADO\",\"tipoEtiqueta\":\"" + AuditoriaTipos.Etiqueta(AuditoriaTipos.UsuarioModificado) + "\","
            + "\"resultado\":null,\"motivo\":null,\"motivoEtiqueta\":null,\"correo\":null,\"superAdmin\":false,\"actorCorreo\":\"actor@veolia.com\","
            + "\"objetivoCorreo\":\"objetivo@veolia.com\",\"idSistema\":null,\"sistemaNombre\":null,\"ip\":null,\"campo\":\"Nombre\",\"valorAnterior\":\"Ana\",\"valorNuevo\":\"Ana M\",\"valorOculto\":false}",
            Compacto(eventos[1]));
    }

    // ---------- helpers ----------

    private static string Compacto(JsonElement elemento)
        => JsonSerializer.Serialize(elemento, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static string SuperAdminToken => TestJwt.BuildModoSuperAdmin();

    private static (string, long, bool) Dia(JsonElement dia)
        => (dia.GetProperty("fecha").GetString()!, dia.GetProperty("ingresos").GetInt64(), dia.GetProperty("fueraDeRetencion").GetBoolean());

    private (HttpClient Client, StubPanelRepository Panel) Build(DateTime? ahora = null)
    {
        var panel = new StubPanelRepository();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IPanelRepository>();
            services.AddSingleton<IPanelRepository>(panel);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new PanelRelojFijo(ahora ?? Ahora));
        })).CreateClient();
        return (client, panel);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null)
        {
            request.Headers.Add("x-access-token", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    internal sealed class StubPanelRepository : IPanelRepository
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public ConcurrentQueue<(PanelConsulta Consulta, PanelRangosResumen Rangos)> Resumenes { get; } = new();
        public ConcurrentQueue<(PanelRango Rango, int? Sistema, string? TipoUsuario)> Calendarios { get; } = new();
        public ConcurrentQueue<(PanelRango Rango, int? Sistema, string? TipoUsuario)> Dias { get; } = new();
        public ConcurrentQueue<(PanelConsulta Consulta, PanelRango? Anterior)> SistemasConsultas { get; } = new();
        public ConcurrentQueue<(PanelConsulta Consulta, string Orden, int Limite)> UsuariosConsultas { get; } = new();
        public ConcurrentQueue<(PanelConsulta Consulta, int Minimo)> MotivosConsultas { get; } = new();
        public ConcurrentQueue<(PanelConsulta Consulta, int Limite)> ActividadConsultas { get; } = new();

        public PanelResumenDatos Resumen { get; set; } = PanelResumenDatos.Vacio;
        public IReadOnlyList<PanelConteoDia> Calendario { get; set; } = [];
        public IReadOnlyList<PanelConteoHora> Horas { get; set; } = [];
        public IReadOnlyList<PanelSistemaFila> Sistemas { get; set; } = [];
        public PanelUsuariosDatos Usuarios { get; set; } = new([], []);
        public PanelMotivosDatos Motivos { get; set; } = new([], new long[24], 0);
        public PanelActividadDatos Actividad { get; set; } = new([], 0, [], 0);

        /// <summary>Every read reports the missing-script fallback (T2b).</summary>
        public bool Degradado { get; set; }

        public Task<PanelResumenDatos> ResumenAsync(PanelConsulta consulta, PanelRangosResumen rangos, CancellationToken cancellationToken)
        {
            Calls.Enqueue("Resumen");
            Resumenes.Enqueue((consulta, rangos));
            return Task.FromResult(Resumen with { Degradado = Resumen.Degradado || Degradado });
        }

        public Task<PanelFilas<PanelConteoDia>> CalendarioAsync(PanelRango rango, int? sistema, string? tipoUsuario, CancellationToken cancellationToken)
        {
            Calls.Enqueue("Calendario");
            Calendarios.Enqueue((rango, sistema, tipoUsuario));
            return Task.FromResult(new PanelFilas<PanelConteoDia>(Calendario, Degradado));
        }

        public Task<PanelFilas<PanelConteoHora>> DiaAsync(PanelRango rango, int? sistema, string? tipoUsuario, CancellationToken cancellationToken)
        {
            Calls.Enqueue("Dia");
            Dias.Enqueue((rango, sistema, tipoUsuario));
            return Task.FromResult(new PanelFilas<PanelConteoHora>(Horas, Degradado));
        }

        public Task<PanelFilas<PanelSistemaFila>> SistemasAsync(PanelConsulta consulta, PanelRango? anterior, CancellationToken cancellationToken)
        {
            Calls.Enqueue("Sistemas");
            SistemasConsultas.Enqueue((consulta, anterior));
            return Task.FromResult(new PanelFilas<PanelSistemaFila>(Sistemas, Degradado));
        }

        public Task<PanelUsuariosDatos> UsuariosAsync(PanelConsulta consulta, string orden, int limite, CancellationToken cancellationToken)
        {
            Calls.Enqueue("Usuarios");
            UsuariosConsultas.Enqueue((consulta, orden, limite));
            return Task.FromResult(Usuarios with { Degradado = Usuarios.Degradado || Degradado });
        }

        public Task<PanelMotivosDatos> MotivosAsync(PanelConsulta consulta, int minimoCuenta, CancellationToken cancellationToken)
        {
            Calls.Enqueue("Motivos");
            MotivosConsultas.Enqueue((consulta, minimoCuenta));
            return Task.FromResult(Motivos with { Degradado = Motivos.Degradado || Degradado });
        }

        public Task<PanelActividadDatos> ActividadAsync(PanelConsulta consulta, int limite, CancellationToken cancellationToken)
        {
            Calls.Enqueue("Actividad");
            ActividadConsultas.Enqueue((consulta, limite));
            return Task.FromResult(Actividad with { Degradado = Actividad.Degradado || Degradado });
        }
    }
}

/// <summary>Fixed "now" for the panel: the local wall clock is <paramref name="ahora"/>.</summary>
internal sealed class PanelRelojFijo(DateTime ahora) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(ahora, DateTimeKind.Utc));

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
