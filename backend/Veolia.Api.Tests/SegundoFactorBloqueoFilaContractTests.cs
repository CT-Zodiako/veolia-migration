using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T3b (S5, S7; L11, L12): when another request holds a user's second-factor row longer than
/// the bounded lock wait, every route that changes it answers 409 with a clear "try again" message (the frontend shows
/// it as is) instead of hanging or returning a raw Oracle error; no code is checked, nothing is written or logged.
/// </summary>
public sealed class SegundoFactorBloqueoFilaContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string OcupadoMessage = "Otra operación del doble factor de este usuario está en curso. Intente de nuevo en unos segundos.";

    [Fact]
    public async Task VerifyStep_RowLockBusy_Is409WithTheRetryMessage_AndNoProof()
    {
        var db = Ocupada();
        using var app = Aplicacion(db);
        var client = app.CreateClient();
        var sesiones = app.Services.GetRequiredService<SegundoFactorSesiones>();
        var paso = sesiones.IniciarPaso(TestJwt.AdminSisuId, "ana@veolia.com", false);
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/segundoFactor/verificar") { Content = JsonContent.Create(new { codigoSecreto = "123456" }) };
        request.Headers.Add(SegundoFactorController.CabeceraPaso, paso);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var cuerpo = await response.Content.ReadAsStringAsync();
        Assert.Equal(OcupadoMessage, JsonDocument.Parse(cuerpo).RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain("segundoFactorToken", cuerpo, StringComparison.Ordinal);
        Assert.DoesNotContain("ORA-", cuerpo, StringComparison.Ordinal);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
        // The pending step is still usable once the row is free.
        Assert.NotNull(sesiones.LeerPaso(paso));
    }

    [Fact]
    public async Task AdminReset_RowLockBusy_Is409WithTheRetryMessage_AndNothingWritten()
    {
        var db = Ocupada();
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/restablecerSegundoFactor") { Content = JsonContent.Create(new { id = 4501L }) };
        request.Headers.Add("x-access-token", TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        using var app = Aplicacion(db);
        var response = await app.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(OcupadoMessage, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("message").GetString());
        Assert.Single(db.Commands);
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
    }

    private static AudRecConnection Ocupada()
        => new() { FailWith = sql => sql.EndsWith("FOR UPDATE WAIT 5", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(30006) : null };

    private WebApplicationFactory<Program> Aplicacion(AudRecConnection db)
        => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISegundoFactorRepository>();
            services.AddSingleton<ISegundoFactorRepository>(new SegundoFactorRepository(new AudRecFactory(db), NullLogger<SegundoFactorRepository>.Instance));
        }));
}
