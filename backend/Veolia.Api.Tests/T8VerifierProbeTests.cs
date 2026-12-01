using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Tests;

public sealed class T8VerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Exclusivo = "El perfil superadministrador solo puede acceder a la sección de superadministración.";

    private static string Url(RouteEndpoint e)
    {
        var raw = e.RoutePattern.RawText ?? "";
        raw = System.Text.RegularExpressions.Regex.Replace(raw, @"\{[^}]+\}", "1");
        return "/" + raw.TrimStart('/');
    }

    private IEnumerable<(string Method, string Url, bool Permitido)> Endpoints()
        => factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(m => (m, Url(e), e.Metadata.GetMetadata<PermitirSuperAdminAttribute>() is not null)));

    private async Task<HttpResponseMessage> Send(HttpClient c, string method, string url, string? token, string? rawBody = "{}")
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), url);
        if (token is not null) req.Headers.Add("x-access-token", token);
        if (method != "GET" && rawBody is not null) req.Content = new StringContent(rawBody, Encoding.UTF8, "application/json");
        return await c.SendAsync(req);
    }

    // superadmin-multisistema T2 (S4): every real /api/v1 endpoint without [PermitirSuperAdmin] answers 403 Exclusivo to
    // the superadmin mode.
    // T8c: routes outside /api/v1 (api/Health) have no token verification, so they are not checked (see P5).
    [Fact]
    public async Task P1_EveryNonAllowlistedEndpoint_DeniesSuperAdmin()
    {
        var c = factory.CreateClient();
        var fallos = new List<string>();
        var total = 0;
        foreach (var (m, u, permitido) in Endpoints().Where(x => !x.Permitido && x.Url.StartsWith("/api/v1/", StringComparison.OrdinalIgnoreCase)))
        {
            total++;
            var r = await Send(c, m, u, TestJwt.BuildModoSuperAdmin());
            var body = await r.Content.ReadAsStringAsync();
            if (r.StatusCode != HttpStatusCode.Forbidden || !body.Contains(Exclusivo)) fallos.Add($"{m} {u} -> {(int)r.StatusCode} {body[..Math.Min(80, body.Length)]}");
        }
        Assert.True(total > 100, $"only {total} endpoints");
        Assert.True(fallos.Count == 0, string.Join("\n", fallos));
    }

    // Normal-mode sessions (superadmins included, T2 S3) never get the Exclusivo message nor the lookup 503 on any endpoint.
    [Fact]
    public async Task P2_NoEndpoint_DeniesNonSuperAdminWithExclusivo()
    {
        var c = factory.CreateClient();
        var fallos = new List<string>();
        foreach (var (m, u, _) in Endpoints())
        {
            foreach (var id in new[] { TestJwt.AdminSisuId, TestJwt.NonAdminSisuId, TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId })
            {
                var r = await Send(c, m, u, TestJwt.Build(id, idSistema: 1));
                var body = await r.Content.ReadAsStringAsync();
                if (body.Contains(Exclusivo) || r.StatusCode == HttpStatusCode.ServiceUnavailable && body.Contains("verificar el perfil")) fallos.Add($"{id} {m} {u} -> {(int)r.StatusCode}");
            }
        }
        Assert.True(fallos.Count == 0, string.Join("\n", fallos));
    }

    // Filter runs before model binding: malformed JSON on a denied endpoint is 403, not 400.
    [Fact]
    public async Task P3_MalformedBody_SuperAdmin_Is403NotModelBinding400()
    {
        var r = await Send(factory.CreateClient(), "POST", "/api/v1/auth/updateUsuario", TestJwt.BuildModoSuperAdmin(), "{not json");
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    // Invalid / expired / missing token keeps middleware answers and never triggers the lookup.
    [Theory]
    [InlineData("expired", 401)]
    [InlineData("unsigned", 401)]
    [InlineData("garbage", 401)]
    [InlineData("none", 403)]
    public async Task P4_BadToken_KeepsMiddlewareAnswer_NoLookup(string kind, int status)
    {
        var token = kind switch
        {
            "expired" => TestJwt.BuildExpired(TestJwt.SuperAdminSisuId),
            "unsigned" => TestJwt.BuildUnsigned(TestJwt.SuperAdminSisuId),
            "garbage" => "abc",
            _ => null
        };
        var before = factory.SuperAdminRepository.Calls.Count;
        var r = await Send(factory.CreateClient(), "GET", "/api/v1/empresas", token);
        Assert.Equal(status, (int)r.StatusCode);
        Assert.Equal(before, factory.SuperAdminRepository.Calls.Count);
    }

    // Outside /api/v1 (no token middleware): does an unsigned forged token reach the lookup?
    [Fact]
    public async Task P5_HealthRoute_UnsignedForgedSuperAdminToken_NotAnEnumerationOracle()
    {
        var c = factory.CreateClient();
        var before = factory.SuperAdminRepository.Calls.Count;
        var anon = await Send(c, "GET", "/api/health", null);
        var forgedSuper = await Send(c, "GET", "/api/health", TestJwt.BuildUnsigned(TestJwt.SuperAdminSisuId));
        var forgedPlain = await Send(c, "GET", "/api/health", TestJwt.BuildUnsigned(TestJwt.NonAdminSisuId));
        Assert.True(anon.StatusCode == forgedSuper.StatusCode && forgedSuper.StatusCode == forgedPlain.StatusCode
            && factory.SuperAdminRepository.Calls.Count == before,
            $"anon={(int)anon.StatusCode} forgedSuper={(int)forgedSuper.StatusCode} forgedPlain={(int)forgedPlain.StatusCode} lookups={factory.SuperAdminRepository.Calls.Count - before}");
    }

    // Per-request cache: no cross-request leak; a flag change is seen on the next request of a superadmin-mode session.
    [Fact]
    public async Task P6_Cache_IsPerRequest_FlagChangeSeenNextRequest()
    {
        var repo = new MutableRepo();
        var c = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<ISuperAdminRepository>();
            s.AddSingleton<ISuperAdminRepository>(repo);
        })).CreateClient();
        var t = TestJwt.BuildModoSuperAdmin(TestJwt.AdminSisuId);
        repo.Value = true;
        Assert.Equal(HttpStatusCode.OK, (await Send(c, "GET", "/api/v1/auth/politicaClave", t)).StatusCode);
        repo.Value = false;
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(c, "GET", "/api/v1/auth/politicaClave", t)).StatusCode);
        repo.Value = true;
        Assert.Equal(HttpStatusCode.OK, (await Send(c, "GET", "/api/v1/auth/politicaClave", t)).StatusCode);
        Assert.Equal(3, repo.Calls);
    }

    private sealed class MutableRepo : ISuperAdminRepository
    {
        public volatile bool Value;
        public int Calls;
        public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken ct) { Interlocked.Increment(ref Calls); return Task.FromResult(Value); }
    }

    private sealed class ThrowingAuth(Exception ex) : ISuperAdminAuthorization
    {
        public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken ct) => Task.FromException<bool>(ex);
        public Task<IActionResult?> RequireSuperAdminAsync(HttpRequest request, CancellationToken ct) => throw new NotImplementedException();
    }

    private static AuthorizationFilterContext Ctx(CancellationToken aborted)
    {
        var http = new DefaultHttpContext { RequestAborted = aborted };
        http.Request.Headers["x-access-token"] = TestJwt.BuildModoSuperAdmin();
        // T8c: the filter only checks requests the token middleware verified; simulate that here.
        AuthTokenValidado.Marcar(http);
        // T2: the lookup runs for a superadmin-mode session on an allowlisted endpoint (profile re-check).
        var ad = new ActionDescriptor { EndpointMetadata = new List<object> { new PermitirSuperAdminAttribute() } };
        return new AuthorizationFilterContext(new ActionContext(http, new RouteData(), ad), new List<IFilterMetadata>());
    }

    // Cancellation propagates; an OCE without a cancelled request fails closed (503).
    [Fact]
    public async Task P7_Cancellation_Propagates_OtherwiseFailsClosed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var f1 = new SuperAdminExclusivoFilter(new ThrowingAuth(new OperationCanceledException(cts.Token)), NullLogger<SuperAdminExclusivoFilter>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f1.OnAuthorizationAsync(Ctx(cts.Token)));

        var f2 = new SuperAdminExclusivoFilter(new ThrowingAuth(new OperationCanceledException()), NullLogger<SuperAdminExclusivoFilter>.Instance);
        var ctx2 = Ctx(CancellationToken.None);
        await f2.OnAuthorizationAsync(ctx2);
        Assert.Equal(503, Assert.IsType<ObjectResult>(ctx2.Result).StatusCode);

        var f3 = new SuperAdminExclusivoFilter(new ThrowingAuth(new TimeoutException()), NullLogger<SuperAdminExclusivoFilter>.Instance);
        var ctx3 = Ctx(CancellationToken.None);
        await f3.OnAuthorizationAsync(ctx3);
        Assert.Equal(503, Assert.IsType<ObjectResult>(ctx3.Result).StatusCode);
    }

    // Filter instance is per-request and its scoped authorization is not shared across requests.
    [Fact]
    public void P8_SuperAdminAuthorization_IsScoped()
    {
        var d = factory.Services.GetRequiredService<IServiceProviderIsService>();
        using var s1 = factory.Services.CreateScope();
        using var s2 = factory.Services.CreateScope();
        Assert.NotSame(s1.ServiceProvider.GetRequiredService<ISuperAdminAuthorization>(), s2.ServiceProvider.GetRequiredService<ISuperAdminAuthorization>());
        Assert.Same(s1.ServiceProvider.GetRequiredService<ISuperAdminAuthorization>(), s1.ServiceProvider.GetRequiredService<ISuperAdminAuthorization>());
    }
}
