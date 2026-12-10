using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Infrastructure.Tiempo;
using Veolia.Api.Modules.Auth.Panel;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/zona-horaria-api.md T1 (S2, S3): the API's local wall clock comes from the configured business time
/// zone (ZonaHoraria:Id, default America/Bogota), never from the server's OS time zone; an unknown zone stops the
/// API at startup with a clear message.
/// </summary>
public sealed class ZonaHorariaNegocioTests
{
    private const string Bogota = "America/Bogota";
    private const string MensajeDesconocida = "ZonaHoraria:Id '{0}' is not a time zone known to this server (zona horaria desconocida). "
        + "Use an IANA id such as America/Bogota or a Windows id such as SA Pacific Standard Time.";

    // ---------- S2: the registered clock uses the configured zone ----------

    [Fact]
    public void RegisteredClock_WithoutSetting_IsBogota()
    {
        using var factory = Factory(zona: null);

        var reloj = factory.Services.GetRequiredService<TimeProvider>();

        Assert.Equal(TimeZoneInfo.FindSystemTimeZoneById(Bogota), reloj.LocalTimeZone);
        Assert.Equal(TimeSpan.FromHours(-5), reloj.GetLocalNow().Offset);
    }

    [Fact]
    public void RegisteredClock_UsesConfiguredZone_NotTheServerZone()
    {
        // Neither UTC (production IIS) nor Bogotá (this machine): only the setting can produce +09:00.
        using var factory = Factory(zona: "Asia/Tokyo");

        var reloj = factory.Services.GetRequiredService<TimeProvider>();

        Assert.Equal(TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo"), reloj.LocalTimeZone);
        Assert.Equal(TimeSpan.FromHours(9), reloj.GetLocalNow().Offset);
    }

    [Fact]
    public void RegisteredClock_UtcNowIsTheSystemUtc_WhateverTheZone()
    {
        using var factory = Factory(zona: "Asia/Tokyo");
        var reloj = factory.Services.GetRequiredService<TimeProvider>();

        var utc = reloj.GetUtcNow();
        Assert.Equal(TimeSpan.Zero, utc.Offset);
        Assert.InRange((utc - DateTimeOffset.UtcNow).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(5));
        Assert.Equal(reloj.GetLocalNow().UtcDateTime, utc.UtcDateTime, TimeSpan.FromSeconds(5));
    }

    // ---------- S2: the provider ----------

    [Fact]
    public void Provider_LocalNowIsTheZoneWallClock_UtcIsUnchanged()
    {
        var utc = new DateTime(2026, 12, 8, 2, 30, 0);
        var sistema = new PanelRelojFijo(utc); // OS zone UTC, like the production IIS
        var reloj = new ZonaHorariaNegocioTimeProvider(sistema, TimeZoneInfo.FindSystemTimeZoneById(Bogota));

        Assert.Equal(new DateTimeOffset(2026, 12, 7, 21, 30, 0, TimeSpan.FromHours(-5)), reloj.GetLocalNow());
        Assert.Equal(new DateTime(2026, 12, 7, 21, 30, 0), reloj.GetLocalNow().DateTime);
        Assert.Equal(sistema.GetUtcNow(), reloj.GetUtcNow());
        Assert.Equal(TimeSpan.Zero, reloj.GetUtcNow().Offset);
        Assert.Equal(sistema.TimestampFrequency, reloj.TimestampFrequency);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(Bogota)]
    public void Zona_DefaultOrIanaId_IsBogota(string? id)
    {
        var zona = ZonaHorariaNegocioTimeProvider.Zona(id, TimeZoneInfo.FindSystemTimeZoneById);

        Assert.Equal(TimeZoneInfo.FindSystemTimeZoneById(Bogota), zona);
        Assert.Equal(TimeSpan.FromHours(-5), zona.GetUtcOffset(new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Zona_WindowsId_IsAccepted()
    {
        var zona = ZonaHorariaNegocioTimeProvider.Zona("SA Pacific Standard Time", TimeZoneInfo.FindSystemTimeZoneById);

        Assert.Equal(TimeSpan.FromHours(-5), zona.BaseUtcOffset);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Bogota)]
    public void Zona_WithoutIanaIds_FallsBackToWindowsId(string? id)
    {
        var buscados = new List<string>();
        var windows = TimeZoneInfo.CreateCustomTimeZone("SA Pacific Standard Time", TimeSpan.FromHours(-5), "SA Pacific", "SA Pacific");

        var zona = ZonaHorariaNegocioTimeProvider.Zona(id, buscado =>
        {
            buscados.Add(buscado);
            return buscado == "SA Pacific Standard Time" ? windows : throw new TimeZoneNotFoundException();
        });

        Assert.Same(windows, zona);
        Assert.Equal([Bogota, "SA Pacific Standard Time"], buscados);
    }

    [Fact]
    public void Zona_Unknown_ThrowsClearMessage_WithoutFallback()
    {
        var buscados = new List<string>();

        var error = Assert.Throws<InvalidOperationException>(() => ZonaHorariaNegocioTimeProvider.Zona("Marte/Olympus", buscado =>
        {
            buscados.Add(buscado);
            return TimeZoneInfo.FindSystemTimeZoneById(buscado);
        }));

        Assert.Equal(string.Format(MensajeDesconocida, "Marte/Olympus"), error.Message);
        Assert.Equal(["Marte/Olympus"], buscados);
    }

    public static TheoryData<string> IdsMalformados => new() { "America/\0Bogota", new string('x', 256) };

    [Theory]
    [MemberData(nameof(IdsMalformados))]
    public void Zona_MalformedId_ThrowsClearMessage(string id)
    {
        var error = Assert.Throws<InvalidOperationException>(() => ZonaHorariaNegocioTimeProvider.Zona(id, TimeZoneInfo.FindSystemTimeZoneById));

        Assert.Equal(string.Format(MensajeDesconocida, id), error.Message);
    }

    [Fact]
    public void Zona_LookupRejectsTheIdAsArgument_ThrowsClearMessage()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ZonaHorariaNegocioTimeProvider.Zona("Marte/Olympus", _ => throw new ArgumentException("bad id")));

        Assert.Equal(string.Format(MensajeDesconocida, "Marte/Olympus"), error.Message);
    }

    [Fact]
    public void Zona_DefaultUnavailable_ThrowsClearMessage()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ZonaHorariaNegocioTimeProvider.Zona(null, _ => throw new TimeZoneNotFoundException()));

        Assert.Equal(string.Format(MensajeDesconocida, Bogota), error.Message);
    }

    // ---------- S3: unknown zone fails at startup ----------

    [Fact]
    public void Startup_WithUnknownZone_FailsWithClearMessage()
    {
        using var factory = Factory(zona: "Marte/Olympus");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Equal(string.Format(MensajeDesconocida, "Marte/Olympus"), BuscarInvalidOperation(exception)?.Message);
    }

    // ---------- helpers ----------

    private static WebApplicationFactory<Program> Factory(string? zona) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseSetting("Auth:JwtSecret", TestJwt.Secret);
        if (zona is not null)
        {
            builder.UseSetting("ZonaHoraria:Id", zona);
        }
    });

    private static InvalidOperationException? BuscarInvalidOperation(Exception? exception)
    {
        while (exception is not null)
        {
            if (exception is InvalidOperationException invalida && invalida.Message.StartsWith("ZonaHoraria:Id", StringComparison.Ordinal))
            {
                return invalida;
            }

            exception = exception is AggregateException { InnerExceptions.Count: > 0 } agregada ? agregada.InnerExceptions[0] : exception.InnerException;
        }

        return null;
    }
}

/// <summary>
/// S1/S3 (zona-horaria-api): production IIS runs in UTC while Oracle stamps events in Bogotá. With the server
/// clock in UTC (OS zone UTC) at 02:30Z on 2026-12-08, Bogotá is still 2026-12-07 21:30: the panel's
/// <c>generado</c> is the Bogotá wall clock, an event stamped one minute ago in Bogotá is one minute before
/// <c>generado</c> (not five hours) and "Hoy" is the Bogotá day.
/// </summary>
public sealed class ZonaHorariaPanelContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Base = "/api/v1/auth/panel";
    private static readonly DateTime UtcServidor = new(2026, 12, 8, 2, 30, 0);

    [Fact]
    public async Task Resumen_GeneradoAndHoy_AreBogota_OnAUtcServer()
    {
        var (client, panel) = Build();

        var response = await GetAsync(client, Base + "/resumen?desde=2026-12-07&hasta=2026-12-07");
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("2026-12-07T21:30:00", body.GetProperty("generado").GetString());
        Assert.True(body.GetProperty("periodo").GetProperty("soloHoy").GetBoolean());
        var (_, rangos) = Assert.Single(panel.Resumenes);
        Assert.Equal(new PanelRango(new DateTime(2026, 12, 7), new DateTime(2026, 12, 8)), rangos.Hoy);
    }

    [Fact]
    public async Task Calendario_EndsOnTheBogotaDay_OnAUtcServer()
    {
        var (client, _) = Build();

        var body = await ReadJsonAsync(await GetAsync(client, Base + "/calendario"));

        Assert.Equal("2026-12-07", body.GetProperty("fin").GetString());
    }

    [Fact]
    public async Task Actividad_EventStampedNowInBogota_IsMinutesBeforeGenerado()
    {
        var (client, panel) = Build();
        // Oracle SYSTIMESTAMP in Bogotá, one minute before the request.
        panel.Actividad = new PanelActividadDatos(
            [new PanelEventoAcceso(1, new DateTime(2026, 12, 7, 21, 29, 0), "LOGIN", "EXITOSO", null, 303, "superadmin@veolia.com", true, 2, "SUI853", "10.0.0.8")],
            1, [], 0);

        var resumen = await ReadJsonAsync(await GetAsync(client, Base + "/resumen?desde=2026-12-07&hasta=2026-12-07"));
        var actividad = await ReadJsonAsync(await GetAsync(client, Base + "/actividad?desde=2026-12-07&hasta=2026-12-07"));

        var generado = DateTime.Parse(resumen.GetProperty("generado").GetString()!);
        var evento = DateTime.Parse(actividad.GetProperty("eventos")[0].GetProperty("fecha").GetString()!);
        Assert.Equal(TimeSpan.FromMinutes(1), generado - evento);
    }

    private (HttpClient Client, SuperAdminPanelContractTests.StubPanelRepository Panel) Build()
    {
        var panel = new SuperAdminPanelContractTests.StubPanelRepository();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IPanelRepository>();
            services.AddSingleton<IPanelRepository>(panel);
            // The production clock (default zone) over a server clock whose OS zone is UTC.
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(sp => ZonaHorariaNegocioTimeProvider.Crear(sp.GetRequiredService<IConfiguration>(), new PanelRelojFijo(UtcServidor)));
        })).CreateClient();
        return (client, panel);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-access-token", TestJwt.BuildModoSuperAdmin());
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }
}
