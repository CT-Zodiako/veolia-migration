using System.Data;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Tests;

/// <summary>
/// Independent verifier probes for T3 (odd/tasks/seguridad.md S1, S3), kept as regression tests:
/// SISU_ESTADO read whatever numeric type the driver returns (A1), hanging log writes never change
/// or block login/logout (RF-F4-10), failure bodies never reveal the reason, CSV formula escaping,
/// and a huge page number never binds a negative OFFSET (A2).
/// </summary>
public sealed class LogAccesoVerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly string Hash = BCrypt.Net.BCrypt.HashPassword(Pass, workFactor: 4);

    // P1 (risk item 3): an active user must log in whatever CLR type the driver uses for SISU_ESTADO.
    [Theory]
    [InlineData(typeof(decimal))]
    [InlineData(typeof(int))]
    [InlineData(typeof(long))]
    [InlineData(typeof(short))]
    [InlineData(typeof(byte))]
    [InlineData(typeof(double))]
    [InlineData(typeof(string))]
    public async Task P1_ActiveUser_LogsIn_ForEveryEstadoType(Type estadoType)
    {
        var db = new F4RecConnection();
        var user = new DataTable();
        user.Columns.Add("SISU_ID", typeof(decimal));
        user.Columns.Add("SISU_CORREO", typeof(string));
        user.Columns.Add("SISU_PASS", typeof(string));
        user.Columns.Add("SISU_ESTADO", estadoType);
        user.Rows.Add(55m, "ana@veolia.com", Hash, Convert.ChangeType(1, estadoType));
        db.Results.Enqueue(user);
        var sis = new DataTable();
        sis.Columns.Add("SIST_ID", typeof(decimal));
        sis.Columns.Add("SIST_NOMBRE", typeof(string));
        sis.Rows.Add(1m, "R");
        db.Results.Enqueue(sis);
        var repo = new LoginRepository(new F4RecFactory(db), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build());

        var result = Assert.IsType<LoginRepositoryResult>(await repo.LoginAsync("ana@veolia.com", Pass, 1, default));
        Assert.Equal(LoginOutcomeKind.Success, result.Kind);
    }

    // P2 (RF-F4-10, RNF rendimiento): a hanging log write never changes nor blocks login / failed login / logout.
    [Theory]
    [InlineData("/api/v1/auth/login", "ok@veolia.com", HttpStatusCode.OK)]
    [InlineData("/api/v1/auth/login", "fail@veolia.com", HttpStatusCode.Unauthorized)]
    [InlineData("/api/v1/auth/validate-credentials", "fail@veolia.com", HttpStatusCode.Unauthorized)]
    [InlineData("/api/v1/auth/logout", "x", HttpStatusCode.OK)]
    public async Task P2_HangingLogWrite_ResponseSame_AndBounded(string url, string correo, HttpStatusCode status)
    {
        var normal = Client(new NullLog());
        var hanging = Client(new HangingLog());
        string? token = url.EndsWith("logout") ? TestJwt.Build(778) : null;

        // T4 (doble-factor): a successful login carries the second-factor proof of its host.
        var expected = await Post(normal, url, Cuerpo(normal, correo), token);
        var cuerpo = Cuerpo(hanging, correo);
        var sw = Stopwatch.StartNew();
        var actual = await Post(hanging, url, cuerpo, token);
        sw.Stop();

        Assert.Equal(status, actual.StatusCode);
        Assert.Equal(await expected.Content.ReadAsStringAsync(), await actual.Content.ReadAsStringAsync());
        Assert.InRange(sw.ElapsedMilliseconds, 0, 1500);
    }

    // P3 (no reveal): the 401 body of every failure reason equals the baseline body (repository without reasons).
    [Fact]
    public async Task P3_FailedLoginBodies_EqualBaselineShape()
    {
        var withReasons = Client(new NullLog(), new FailLogin(LoginMotivoFallo.UsuarioInactivo));
        var baseline = Client(new NullLog(), new FailLogin(null));
        foreach (var url in new[] { "/api/v1/auth/login", "/api/v1/auth/validate-credentials" })
        {
            var a = await Post(withReasons, url, new { correo = "fail@veolia.com", pass = Pass, idSistema = 1 }, null);
            var b = await Post(baseline, url, new { correo = "fail@veolia.com", pass = Pass, idSistema = 1 }, null);
            Assert.Equal((b.StatusCode, await b.Content.ReadAsStringAsync()), (a.StatusCode, await a.Content.ReadAsStringAsync()));
            Assert.DoesNotContain("inactiv", await a.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }
    }

    // P4 (CSV formula injection).
    [Fact]
    public async Task P4_Csv_EscapesFormulaStarts()
    {
        var log = new StubLogAccesoRepository
        {
            Filas = new[] { "=1+1", "+1", "-1", "@SUM(A1)", "\t=1", "\r=1", "\n=1", " =1", "a\"b;c" }
                .Select((v, i) => new LogAccesoFila(i, new DateTime(2026, 1, 1), "LOGIN", "FALLIDO", null, null, v, false, null, null, v)).ToList()
        };
        var client = Client(log);
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/logsAcceso/exportar");
        req.Headers.Add("x-access-token", TestJwt.BuildModoSuperAdmin());
        var resp = await client.SendAsync(req);
        var csv = Encoding.UTF8.GetString(await resp.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        foreach (var line in csv.Split("\r\n").Skip(1).Where(l => l.Length > 0))
        {
            var cells = line.Split("\";\"").Select(c => c.Trim('"', '﻿')).ToArray();
            Assert.False(cells[4].Length > 0 && "=+-@\t\r\n".Contains(cells[4][0]), "unsafe correo cell: " + cells[4]);
            // The user agent is no longer exported: the last cell is the IP.
            Assert.Equal(9, cells.Length);
        }
    }

    // P6 (A2): a huge page number must never overflow the OFFSET bind to a negative value.
    [Fact]
    public async Task P6_HugePage_OffsetNotNegative()
    {
        var db = new F4RecConnection { Scalar = 0L };
        var repo = new LogAccesoRepository(new F4RecFactory(db), Microsoft.Extensions.Logging.Abstractions.NullLogger<LogAccesoRepository>.Instance);
        await repo.ConsultarAsync(new LogAccesoFiltro(null, null, null, null), int.MaxValue, 100, default);
        var offset = Convert.ToInt64(db.Commands[1].Binds.First(b => b.Key.Contains("offset")).Value);
        Assert.True(offset >= 0, "offset bound = " + offset);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<HttpClient, IServiceProvider> hosts = new();

    private object Cuerpo(HttpClient client, string correo)
        => new { correo, pass = Pass, idSistema = 1, segundoFactorToken = SegundoFactorPrueba.Comprobante(hosts[client], TestJwt.AdminSisuId) };

    private HttpClient Client(ILogAccesoRepository log, ILoginRepository? login = null)
    {
        var app = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<ILogAccesoRepository>();
            s.AddSingleton(log);
            // T3b: small injected budget keeps P2 fast and deterministic.
            s.RemoveAll<ILogAccesoRegistrador>();
            s.AddScoped<ILogAccesoRegistrador>(sp => new LogAccesoRegistrador(sp.GetRequiredService<ILogAccesoRepository>(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<LogAccesoRegistrador>.Instance, TimeSpan.FromMilliseconds(100)));
            if (login is not null) { s.RemoveAll<ILoginRepository>(); s.AddSingleton(login); }
            else { s.RemoveAll<ILoginRepository>(); s.AddSingleton<ILoginRepository>(new FailLogin(LoginMotivoFallo.ClaveIncorrecta, okCorreo: "ok@veolia.com", inner: null)); }
        }));
        var client = app.CreateClient();
        hosts[client] = app.Services;
        return client;
    }

    private static async Task<HttpResponseMessage> Post(HttpClient c, string url, object body, string? token)
    {
        using var r = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (token is not null) r.Headers.Add("x-access-token", token);
        return await c.SendAsync(r);
    }

    private sealed class NullLog : ILogAccesoRepository
    {
        public Task InsertarAsync(RegistroAcceso r, CancellationToken ct) => Task.CompletedTask;
        public Task<LogAccesoPagina> ConsultarAsync(LogAccesoFiltro f, int p, int t, CancellationToken ct) => Task.FromResult(new LogAccesoPagina([], 0));
        public Task<IReadOnlyList<LogAccesoFila>> ExportarAsync(LogAccesoFiltro f, int m, CancellationToken ct) => Task.FromResult<IReadOnlyList<LogAccesoFila>>([]);
        public Task<LogAccesoResumen> ResumirAsync(LogAccesoFiltro f, CancellationToken ct) => Task.FromResult(LogAccesoResumen.Vacio);
    }

    private sealed class HangingLog : ILogAccesoRepository
    {
        public Task InsertarAsync(RegistroAcceso r, CancellationToken ct) => new TaskCompletionSource().Task; // ignores the token
        public Task<LogAccesoPagina> ConsultarAsync(LogAccesoFiltro f, int p, int t, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<LogAccesoFila>> ExportarAsync(LogAccesoFiltro f, int m, CancellationToken ct) => throw new NotSupportedException();
        public Task<LogAccesoResumen> ResumirAsync(LogAccesoFiltro f, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FailLogin(LoginMotivoFallo? motivo, string? okCorreo = null, object? inner = null) : ILoginRepository, ILoginMotivoRepository
    {
        private bool Ok(string c) => okCorreo is not null && c == okCorreo;
        public Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken ct)
            => Task.FromResult(Ok(correo) ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1 }]) : new ValidacionCredencialesResult(null, motivo, 9));
        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken ct)
            => (await ValidarCredencialesAsync(correo, pass, ct)).Sistemas;
        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken ct)
            => Task.FromResult<object?>(Ok(correo)
                ? new LoginRepositoryResult(LoginOutcomeKind.Success, "OK", new Dictionary<string, object?> { ["SISU_ID"] = TestJwt.AdminSisuId }, new Dictionary<string, object> { ["SIST_ID"] = 1 }, "h.p.s")
                : new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", Motivo: motivo, SisuIdIntento: motivo is null ? null : 9));
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken ct) => Task.FromResult<IReadOnlyList<object>>([]);
        public Task<Veolia.Api.Modules.Auth.SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken ct) => throw new NotSupportedException();
        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken ct) => Task.FromResult<object?>(new { rowsAffected = 1 });
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<object>>([]);
    }
}
