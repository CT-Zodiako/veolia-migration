using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Presencia;

namespace Veolia.Api.Tests;

/// <summary>
/// Verifier probes for odd/tasks/conectados.md T2 (S3, S5, S7): shared lookup failure modes, lock scope,
/// closed-token vs new session, window boundaries, auth before body, and timestamp format.
/// </summary>
public sealed class PresenciaVerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 15, 0, 0, TimeSpan.Zero);

    private static PresenciaDatosUsuario Datos(long sisuId, string sistema = "Operaciones")
        => new($"u{sisuId}@veolia.com", $"Usuario {sisuId}", sistema, false);

    // S7 shared lookup: a lookup that throws synchronously (Lazy caches it) or is cancelled must not leave a
    // stuck shared entry; the next heartbeat looks up again and is stored.
    [Theory]
    [InlineData("sincrono")]
    [InlineData("cancelado")]
    public async Task Probe_SharedLookup_SyncThrowOrCancel_IsNotCached_NextHeartbeatRetries(string modo)
    {
        var reloj = new RelojManual(T0);
        var presencia = new PresenciaUsuarios(reloj);
        var llamadas = 0;

        Func<Task<PresenciaDatosUsuario?>> falla = modo == "sincrono"
            ? () => { llamadas++; throw new InvalidOperationException("sync"); }
            : () => { llamadas++; return Task.FromCanceled<PresenciaDatosUsuario?>(new CancellationToken(true)); };

        await Assert.ThrowsAnyAsync<Exception>(() => presencia.SenalAsync(101, 10, true, "t1", falla));
        Assert.Empty(presencia.Listar().Usuarios);

        await presencia.SenalAsync(101, 10, true, "t1", () => { llamadas++; return Task.FromResult<PresenciaDatosUsuario?>(Datos(101)); });

        Assert.Equal(2, llamadas);
        Assert.Equal(101, Assert.Single(presencia.Listar().Usuarios).SisuId);
    }

    // S5/S7 lock correctness: the store lock is not held across the lookup, so a slow lookup of one user never
    // blocks other users, the panel read or logout; the slow lookup is shared, then completes for every waiter.
    [Fact]
    public async Task Probe_SlowLookup_DoesNotBlockOthers_AndIsSharedByWaiters()
    {
        var reloj = new RelojManual(T0);
        var presencia = new PresenciaUsuarios(reloj);
        var lento = new TaskCompletionSource<PresenciaDatosUsuario?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lecturasLentas = 0;
        Func<Task<PresenciaDatosUsuario?>> leerLento = () => { Interlocked.Increment(ref lecturasLentas); return lento.Task; };

        var a = presencia.SenalAsync(101, 10, true, "t-a", leerLento);
        var b = presencia.SenalAsync(101, 10, false, "t-b", leerLento);

        var otro = presencia.SenalAsync(202, 10, true, "t-c", () => Task.FromResult<PresenciaDatosUsuario?>(Datos(202)));
        Assert.True(otro.Wait(TimeSpan.FromSeconds(5)), "another user's heartbeat was blocked by a slow lookup");
        Assert.Equal([202L], presencia.Listar().Usuarios.Select(u => u.SisuId).ToArray());
        presencia.Quitar(303, "t-x");
        Assert.False(a.IsCompleted);

        lento.SetResult(Datos(101));
        await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, lecturasLentas);
        Assert.Equal([101L, 202L], presencia.Listar().Usuarios.Select(u => u.SisuId).Order().ToArray());
    }

    // S7 logout: heartbeats of the closed session racing with logout never bring the user back (also inside the
    // 20 s throttle window, where activo=true must not move ultimaActividad either); a new session (re-login, new
    // token) does.
    [Fact]
    public async Task Probe_LogoutRace_ClosedTokenNeverRevives_NewTokenDoes()
    {
        for (var i = 0; i < 50; i++)
        {
            var reloj = new RelojManual(T0);
            var presencia = new PresenciaUsuarios(reloj);
            Func<Task<PresenciaDatosUsuario?>> leer = async () => { await Task.Yield(); return Datos(101); };
            await presencia.SenalAsync(101, 10, true, "viejo", leer);

            var latidos = Enumerable.Range(0, 8).Select(_ => Task.Run(() => presencia.SenalAsync(101, 10, true, "viejo", leer))).ToArray();
            presencia.Quitar(101, "viejo");
            await Task.WhenAll(latidos);
            await presencia.SenalAsync(101, 10, true, "viejo", leer);
            reloj.Avanzar(TimeSpan.FromSeconds(30));
            await presencia.SenalAsync(101, 20, true, "viejo", leer);

            Assert.Empty(presencia.Listar().Usuarios);

            await presencia.SenalAsync(101, 10, false, "nuevo", leer);
            var usuario = Assert.Single(presencia.Listar().Usuarios);
            Assert.Equal(reloj.GetUtcNow(), usuario.Desde);
        }
    }

    // S3 window: an entry is kept exactly up to 5 min after ultimaSenal and dropped just after; estado turns
    // INACTIVO just after 5 min without activity while heartbeats continue.
    [Fact]
    public async Task Probe_WindowBoundaries_ExactFiveMinutes()
    {
        var reloj = new RelojManual(T0);
        var presencia = new PresenciaUsuarios(reloj);
        Func<Task<PresenciaDatosUsuario?>> leer = () => Task.FromResult<PresenciaDatosUsuario?>(Datos(101));
        await presencia.SenalAsync(101, 10, true, "t", leer);

        reloj.Avanzar(TimeSpan.FromMinutes(5));
        var enElBorde = Assert.Single(presencia.Listar().Usuarios);
        Assert.True(enElBorde.Activo);
        await presencia.SenalAsync(101, 10, false, "t", leer);

        reloj.Avanzar(TimeSpan.FromTicks(1));
        Assert.False(Assert.Single(presencia.Listar().Usuarios).Activo);

        reloj.Avanzar(TimeSpan.FromMinutes(5));
        Assert.Empty(presencia.Listar().Usuarios);
    }

    // S7: the body is read after authentication — an unauthenticated caller with a malformed or huge body gets the
    // middleware's 403/401, never 400/413, and no lookup runs.
    [Theory]
    [InlineData(null, "{\"activo\":")]
    [InlineData("no.es.jwt", "{\"activo\":")]
    [InlineData("vencido", "big")]
    [InlineData("sinFirma", "big")]
    public async Task Probe_Unauthenticated_WithBadBody_GetsAuthAnswer_NoLookup(string? tipo, string cuerpo)
    {
        var (client, presencia, repositorio) = Build();
        var token = tipo switch
        {
            null => null,
            "vencido" => TestJwt.BuildExpired(TestJwt.AdminSisuId),
            "sinFirma" => TestJwt.BuildUnsigned(TestJwt.AdminSisuId),
            _ => tipo
        };
        var body = cuerpo == "big" ? "{\"activo\":true,\"x\":\"" + new string('x', 200 * 1024) + "\"}" : cuerpo;

        var response = await PostAsync(client, body, token, chunked: false);

        Assert.Equal(token is null ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(repositorio.Llamadas);
        Assert.Empty(presencia.Listar().Usuarios);
    }

    // S7: a chunked body (no Content-Length) larger than the read bound is still a heartbeat (204), as activo=false.
    [Fact]
    public async Task Probe_ChunkedOversizedBody_Returns204_AsActivoFalse()
    {
        var (client, presencia, _) = Build();
        var token = TestJwt.Build(TestJwt.AdminSisuId);
        await PostAsync(client, "{\"activo\":true}", token, chunked: false);
        var antes = Assert.Single(presencia.Listar().Usuarios).UltimaActividad;

        var response = await PostAsync(client, "{\"activo\":true,\"x\":\"" + new string('x', 300 * 1024) + "\"}", token, chunked: true);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(antes, Assert.Single(presencia.Listar().Usuarios).UltimaActividad);
    }

    // S7 payload: every timestamp ISO 8601 UTC; no-store; deactivated superadmin heartbeat is not listed.
    [Fact]
    public async Task Probe_Conectados_TimestampsIsoUtc_NoStore_DeactivatedNotListed()
    {
        var (client, _, _) = Build();
        await PostAsync(client, "{\"activo\":true}", TestJwt.Build(TestJwt.NonAdminSisuId), chunked: false);
        await PostAsync(client, "{\"activo\":true}", TestJwt.Build(TestJwt.InactiveSuperAdminSisuId), chunked: false);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/panel/conectados");
        request.Headers.Add("x-access-token", TestJwt.Build(TestJwt.SuperAdminSisuId));
        var response = await client.SendAsync(request);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var iso = new Regex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal(5, root.GetProperty("ventanaMinutos").GetInt32());
        Assert.Matches(iso, root.GetProperty("generadoEn").GetString()!);
        var usuario = Assert.Single(root.GetProperty("usuarios").EnumerateArray());
        Assert.Equal(TestJwt.NonAdminSisuId, usuario.GetProperty("sisuId").GetInt64());
        foreach (var campo in new[] { "desde", "ultimaSenal", "ultimaActividad" })
        {
            Assert.Matches(iso, usuario.GetProperty(campo).GetString()!);
        }
    }

    private (HttpClient client, PresenciaUsuarios presencia, PresenciaContractTests.PresenciaRepositorioFalso repositorio) Build()
    {
        var reloj = new RelojManual(T0);
        var repositorio = new PresenciaContractTests.PresenciaRepositorioFalso();
        var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(reloj);
            services.RemoveAll<IPresenciaRepository>();
            services.AddSingleton<IPresenciaRepository>(repositorio);
        }));
        return (app.CreateClient(), app.Services.GetRequiredService<PresenciaUsuarios>(), repositorio);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string body, string? token, bool chunked)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/presencia");
        var bytes = Encoding.UTF8.GetBytes(body);
        HttpContent content = chunked ? new StreamContent(new NoLengthStream(bytes)) : new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Content = content;
        if (chunked)
        {
            request.Headers.TransferEncodingChunked = true;
        }

        if (token is not null)
        {
            request.Headers.Add("x-access-token", token);
        }

        return await client.SendAsync(request);
    }

    private sealed class NoLengthStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}
