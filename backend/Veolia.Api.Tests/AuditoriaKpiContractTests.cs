using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Auditoria;

namespace Veolia.Api.Tests;

/// <summary>
/// Auditoría KPI cards: GET api/v1/auth/auditoria/resumen summarizes every row the list's filters match (not just
/// the page): total, distinct acting users, distinct affected users and the count per change type, labelled once
/// by AuditoriaTipos. Same filters, validation and superadmin check as the list.
/// </summary>
public sealed class AuditoriaKpiContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";

    [Fact]
    public async Task Resumen_SuperAdmin_PassesTheListFilters_AndReturnsLabelledCounts()
    {
        var (client, auditoria) = Build();
        auditoria.Resumen = new AuditoriaResumen(7, 3, 2, [
            new AuditoriaConteoTipo(AuditoriaTipos.AsignacionMenus, 5),
            new AuditoriaConteoTipo(AuditoriaTipos.RolCreado, 2)
        ]);

        var response = await GetAsync(client,
            "/api/v1/auth/auditoria/resumen?desde=2026-11-01&hasta=2026-11-25&usuario=%20ada%20&tipo=asignacion_menus&objetivo=%20ana%20&horaDesde=8&horaHasta=12",
            TestJwt.BuildModoSuperAdmin());
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new AuditoriaFiltro(new DateTime(2026, 11, 1), new DateTime(2026, 11, 26), "ada", AuditoriaTipos.AsignacionMenus, "ana", 8, 12),
            Assert.Single(auditoria.Resumenes));
        Assert.Equal((7L, 3L, 2L), (body.GetProperty("total").GetInt64(), body.GetProperty("actores").GetInt64(), body.GetProperty("afectados").GetInt64()));
        Assert.Equal(
            [("ASIGNACION_MENUS", "Asignación de menús", 5L), ("ROL_CREADO", "Rol creado", 2L)],
            body.GetProperty("tipos").EnumerateArray()
                .Select(t => (t.GetProperty("codigo").GetString(), t.GetProperty("etiqueta").GetString(), t.GetProperty("cantidad").GetInt64())));
    }

    // Without filters the whole audit is summarized (no condition), like the list.
    [Fact]
    public async Task Resumen_WithoutFilters_SummarizesEverything()
    {
        var (client, auditoria) = Build();

        var response = await GetAsync(client, "/api/v1/auth/auditoria/resumen", TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new AuditoriaFiltro(null, null, null, null), Assert.Single(auditoria.Resumenes));
    }

    [Theory]
    [InlineData("tipo=NADA", "El tipo de cambio no es válido")]
    [InlineData("desde=25/11/2026", "Las fechas deben tener el formato AAAA-MM-DD")]
    [InlineData("horaDesde=10&horaHasta=9", "La hora inicial debe ser anterior o igual a la hora final")]
    public async Task Resumen_InvalidFilter_Returns400_AndReadsNothing(string query, string message)
    {
        var (client, auditoria) = Build();

        var response = await GetAsync(client, "/api/v1/auth/auditoria/resumen?" + query, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(auditoria.Resumenes);
    }

    [Theory]
    [InlineData(TestJwt.AdminSisuId)]
    [InlineData(TestJwt.NonAdminSisuId)]
    public async Task Resumen_NonSuperAdmin_IsDenied_AndReadsNothing(long sisuId)
    {
        var (client, auditoria) = Build();

        var response = await GetAsync(client, "/api/v1/auth/auditoria/resumen", TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Empty(auditoria.Resumenes);
    }

    private (HttpClient Client, StubAuditoriaRepository Auditoria) Build()
    {
        var auditoria = new StubAuditoriaRepository();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IAuditoriaRepository>();
            services.AddSingleton<IAuditoriaRepository>(auditoria);
        })).CreateClient();
        return (client, auditoria);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement.Clone();
    }

    private sealed class StubAuditoriaRepository : IAuditoriaRepository
    {
        internal ConcurrentQueue<AuditoriaFiltro> Resumenes { get; } = new();
        internal AuditoriaResumen Resumen { get; set; } = new(0, 0, 0, []);

        public Task<AuditoriaPagina> ConsultarAsync(AuditoriaFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken)
            => Task.FromResult(new AuditoriaPagina([], 0));

        public Task<IReadOnlyList<AuditoriaFila>> ExportarAsync(AuditoriaFiltro filtro, int maxFilas, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<AuditoriaFila>>([]);

        public Task<AuditoriaResumen> ResumirAsync(AuditoriaFiltro filtro, CancellationToken cancellationToken)
        {
            Resumenes.Enqueue(filtro);
            return Task.FromResult(Resumen);
        }
    }
}
