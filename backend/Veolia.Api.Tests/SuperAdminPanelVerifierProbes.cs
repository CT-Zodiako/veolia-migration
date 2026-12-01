using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Panel;

namespace Veolia.Api.Tests;

/// <summary>Verifier probes for superadmin-panel T2 (S1-S3, S5): guard order on the extended lists, backward
/// compatibility of the Angular query params, masking, hostile filter values and date math.</summary>
public sealed class SuperAdminPanelVerifierProbes(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private static readonly DateTime Jueves = new(2026, 11, 26, 10, 42, 30);

    // S1: the new list filters are parsed after the guard (invalid values still give 403 to a non-superadmin).
    [Theory]
    [InlineData("/api/v1/auth/logsAcceso?horaDesde=99&sistema=x&tipoUsuario=x&evento=x&sisuId=x&orden=x&direccion=x&ip=%27")]
    [InlineData("/api/v1/auth/logsAcceso/exportar?horaDesde=99&sistema=x&tipoUsuario=x&evento=x&sisuId=x&orden=x&direccion=x")]
    [InlineData("/api/v1/auth/auditoria?horaDesde=99&horaHasta=-1&objetivo=%27")]
    [InlineData("/api/v1/auth/auditoria/exportar?horaDesde=99&horaHasta=-1")]
    public async Task ExtendedLists_NonSuperAdmin_InvalidNewParams_Still403(string url)
    {
        var (client, auditoria, _) = Build(Jueves);
        var before = factory.LogAccesoRepository.Calls.Count;
        foreach (var sisuId in new[] { TestJwt.AdminSisuId, TestJwt.NonAdminSisuId })
        {
            var response = await GetAsync(client, url, TestJwt.Build(sisuId, idSistema: 1));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        }

        Assert.Equal(before, factory.LogAccesoRepository.Calls.Count);
        Assert.Empty(auditoria.Filtros);
    }

    // Backward compatibility: exactly the params the Angular screens send give the legacy 4-field filters.
    [Fact]
    public async Task ExtendedLists_AngularParams_GiveLegacyFilters()
    {
        var log = new StubLogAccesoRepository();
        var (client, auditoria, _) = Build(Jueves, log);
        var token = TestJwt.BuildModoSuperAdmin();

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, "/api/v1/auth/logsAcceso?desde=2026-11-01&hasta=2026-11-26&usuario=ana&resultado=FALLIDO&pagina=2&tamanoPagina=25", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, "/api/v1/auth/logsAcceso/exportar?desde=2026-11-01&usuario=ana", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, "/api/v1/auth/logsAcceso?direccion=desc", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, "/api/v1/auth/auditoria?desde=2026-11-01&hasta=2026-11-26&usuario=ana&tipo=CLAVE_CAMBIADA&pagina=1&tamanoPagina=10", token)).StatusCode);

        Assert.Equal(new LogAccesoFiltro(new DateTime(2026, 11, 1), new DateTime(2026, 11, 27), "ana", "FALLIDO"), log.Consultas.First().Filtro);
        Assert.Equal(new LogAccesoFiltro(new DateTime(2026, 11, 1), null, "ana", null), Assert.Single(log.Exportaciones).Filtro);
        // A direction alone sorts by date, newest first: the same ORDER BY as before.
        Assert.Equal(new LogAccesoFiltro(null, null, null, null, Orden: LogAccesoOrden.Fecha), log.Consultas.Last().Filtro);
        Assert.Equal(new AuditoriaFiltro(new DateTime(2026, 11, 1), new DateTime(2026, 11, 27), "ana", "CLAVE_CAMBIADA"), Assert.Single(auditoria.Filtros));
    }

    // S5 actividad: any password-related audit row never carries values.
    [Fact]
    public async Task Actividad_MasksPasswordFieldEvenUnderOtherTypeOrCase()
    {
        var (client, _, panel) = Build(Jueves);
        panel.Actividad = new PanelActividadDatos([], 0,
        [
            new AuditoriaFila(3, Jueves.AddMinutes(-1), AuditoriaTipos.UsuarioModificado, 1, "a@b.c", 2, "d@e.f", "CONTRASEÑA", "s3cr3t-a", "s3cr3t-b"),
            new AuditoriaFila(2, Jueves.AddMinutes(-2), AuditoriaTipos.ClaveCambiada, 2, "d@e.f", 2, "d@e.f", "Otro", "s3cr3t-c", "s3cr3t-d"),
            new AuditoriaFila(1, Jueves.AddMinutes(-3), AuditoriaTipos.UsuarioModificado, 1, "a@b.c", 2, "d@e.f", "Nombre", "Ana", "Ana M")
        ], 3);

        var response = await GetAsync(client, "/api/v1/auth/panel/actividad?desde=2026-11-26&hasta=2026-11-26&fuente=cambios", TestJwt.BuildModoSuperAdmin());
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("s3cr3t", text);
        var eventos = JsonDocument.Parse(text).RootElement.GetProperty("eventos").EnumerateArray().ToList();
        Assert.Equal([true, true, false], eventos.Select(e => e.GetProperty("valorOculto").GetBoolean()));
        Assert.Equal("Ana M", eventos[2].GetProperty("valorNuevo").GetString());
    }

    // S2/S5: hostile filter values are rejected before any read.
    [Theory]
    [InlineData("/resumen?desde=2026-11-20&hasta=2026-11-26&sistema=1%20OR%201%3D1", "El sistema debe ser un número entero positivo")]
    [InlineData("/resumen?desde=2026-11-20&hasta=2026-11-26&tipoUsuario=normal%27--", "El tipo de usuario debe ser todos, superadmin o normal")]
    [InlineData("/sistemas?desde=2026-11-20&hasta=2026-11-26&horaDesde=1;DROP", "Las horas deben ser números entre 0 y 23")]
    [InlineData("/sistemas?desde=2026-11-20&hasta=2026-11-26&horaDesde=8.0", "Las horas deben ser números entre 0 y 23")]
    [InlineData("/usuarios?desde=2026-11-20&hasta=2026-11-26&orden=ingresos%20DESC;--", "El orden debe ser ingresos o fallidos")]
    [InlineData("/usuarios?desde=2026-11-20&hasta=2026-11-26&limite=%2B5", "El límite debe estar entre 1 y 50")]
    [InlineData("/actividad?desde=2026-11-20&hasta=2026-11-26&limite=-1", "El límite debe estar entre 1 y 50")]
    [InlineData("/motivos?desde=2026-11-20&hasta=2026-11-26&sistema=2147483648", "El sistema debe ser un número entero positivo")]
    public async Task Panel_HostileValues_400_NoRead(string ruta, string message)
    {
        var (client, _, panel) = Build(Jueves);
        var response = await GetAsync(client, "/api/v1/auth/panel" + ruta, TestJwt.BuildModoSuperAdmin());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(panel.Calls);
    }

    // S2/S5: previous period per artboard 03 rangoAnterior (equal length right before; today = same weekday last week up to now;
    // null when it starts before the 12-month retention).
    [Theory]
    [InlineData("2026-11-01", "2026-11-26", "2026-10-06T00:00:00", "2026-11-01T00:00:00")] // Este mes (26 days)
    [InlineData("2026-11-20", "2026-11-26", "2026-11-13T00:00:00", "2026-11-20T00:00:00")] // 7 días
    [InlineData("2026-10-28", "2026-11-26", "2026-09-28T00:00:00", "2026-10-28T00:00:00")] // 30 días
    [InlineData("2026-11-26", "2026-11-26", "2026-11-19T00:00:00", "2026-11-19T10:42:30")] // Hoy
    [InlineData("2026-11-25", "2026-11-25", "2026-11-24T00:00:00", "2026-11-25T00:00:00")] // ayer: el día anterior
    [InlineData("2025-12-01", "2025-12-05", "2025-11-26T00:00:00", "2025-12-01T00:00:00")] // starts exactly at retention
    [InlineData("2025-12-01", "2025-12-06", null, null)]                                   // would start 2025-11-25
    public async Task Resumen_PreviousPeriod_MatchesArtboard(string desde, string hasta, string? antDesde, string? antHasta)
    {
        var (client, _, panel) = Build(Jueves);
        var body = await ReadJsonAsync(await GetAsync(client, $"/api/v1/auth/panel/resumen?desde={desde}&hasta={hasta}", TestJwt.BuildModoSuperAdmin()));
        var (_, rangos) = Assert.Single(panel.Resumenes);
        if (antDesde is null)
        {
            Assert.Null(rangos.Anterior);
            Assert.Equal(JsonValueKind.Null, body.GetProperty("anterior").ValueKind);
            Assert.Equal(JsonValueKind.Null, body.GetProperty("ingresos").GetProperty("anterior").ValueKind);
        }
        else
        {
            Assert.Equal(new PanelRango(DateTime.Parse(antDesde), DateTime.Parse(antHasta!)), rangos.Anterior);
            Assert.Equal(antDesde, body.GetProperty("anterior").GetProperty("desde").GetString());
        }

        Assert.Equal(new PanelRango(new DateTime(2026, 11, 26), new DateTime(2026, 11, 27)), rangos.Hoy);
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27)), rangos.UltimosSieteDias);
    }

    // S3: 53 weeks Monday..Sunday ending in the current week, for a Sunday and a Monday "today".
    [Theory]
    [InlineData("2026-11-29", "2025-11-24", 371, "2025-11-29", 5)]
    [InlineData("2026-11-30", "2025-12-01", 365, "2025-11-30", 0)]
    public async Task Calendario_53Weeks_FromMonday(string hoy, string inicio, int dias, string retencion, int fuera)
    {
        var (client, _, panel) = Build(DateTime.Parse(hoy).AddHours(9));
        var body = await ReadJsonAsync(await GetAsync(client, "/api/v1/auth/panel/calendario", TestJwt.BuildModoSuperAdmin()));
        var lista = body.GetProperty("dias").EnumerateArray().ToList();
        Assert.Equal((inicio, hoy, retencion, 53), (body.GetProperty("inicio").GetString(), body.GetProperty("fin").GetString(),
            body.GetProperty("retencion").GetString(), body.GetProperty("semanas").GetInt32()));
        Assert.Equal(dias, lista.Count);
        Assert.Equal(DayOfWeek.Monday, DateTime.Parse(lista[0].GetProperty("fecha").GetString()!).DayOfWeek);
        Assert.Equal(fuera, lista.Count(d => d.GetProperty("fueraDeRetencion").GetBoolean()));
        var (rango, _, _) = Assert.Single(panel.Calendarios);
        Assert.Equal(new PanelRango(DateTime.Parse(fuera > 0 ? retencion : inicio), DateTime.Parse(hoy).AddDays(1)), rango);
    }

    private (HttpClient, StubAuditoria, SuperAdminPanelContractTests.StubPanelRepository) Build(DateTime ahora, StubLogAccesoRepository? log = null)
    {
        var auditoria = new StubAuditoria();
        var panel = new SuperAdminPanelContractTests.StubPanelRepository();
        var client = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
        {
            services.RemoveAll<IAuditoriaRepository>();
            services.AddSingleton<IAuditoriaRepository>(auditoria);
            services.RemoveAll<IPanelRepository>();
            services.AddSingleton<IPanelRepository>(panel);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new PanelRelojFijo(ahora));
            if (log is not null)
            {
                services.RemoveAll<ILogAccesoRepository>();
                services.AddSingleton<ILogAccesoRepository>(log);
            }
        })).CreateClient();
        return (client, auditoria, panel);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private sealed class StubAuditoria : IAuditoriaRepository
    {
        internal ConcurrentQueue<AuditoriaFiltro> Filtros { get; } = new();

        public Task<AuditoriaPagina> ConsultarAsync(AuditoriaFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken)
        {
            Filtros.Enqueue(filtro);
            return Task.FromResult(new AuditoriaPagina([], 0));
        }

        public Task<IReadOnlyList<AuditoriaFila>> ExportarAsync(AuditoriaFiltro filtro, int maxFilas, CancellationToken cancellationToken)
        {
            Filtros.Enqueue(filtro);
            return Task.FromResult<IReadOnlyList<AuditoriaFila>>([]);
        }

        public Task<AuditoriaResumen> ResumirAsync(AuditoriaFiltro filtro, CancellationToken cancellationToken)
        {
            Filtros.Enqueue(filtro);
            return Task.FromResult(new AuditoriaResumen(0, 0, 0, []));
        }
    }
}
