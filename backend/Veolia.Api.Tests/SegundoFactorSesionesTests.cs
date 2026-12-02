using System.Data;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T4 (S7, RF-F3-5): the pending token and the proof are single-purpose, bound to the
/// user and the attempt, short-lived and single use; a correct signature alone is never enough (the server-side
/// attempt must be in the matching phase); neither is ever a session token.
/// </summary>
public sealed class SegundoFactorSesionesTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private static readonly DateTime Inicio = new(2026, 11, 27, 12, 0, 0);

    private static (SegundoFactorSesiones Sesiones, SegundoFactorReloj Reloj) Nuevas()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var configuracion = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build();
        return (new SegundoFactorSesiones(configuracion, reloj), reloj);
    }

    [Fact]
    public void PendingToken_IsBoundToItsUser_AndCarriesNoSessionClaims()
    {
        var (sesiones, _) = Nuevas();

        var token = sesiones.IniciarPaso(101, "ana@veolia.com", superAdmin: true);
        var paso = sesiones.LeerPaso(token)!;

        Assert.Equal((101L, "ana@veolia.com", true), (paso.SisuId, paso.Correo, paso.SuperAdmin));
        Assert.False(AuthTokenContextAccessor.TryRead(token, out _));
        Assert.False(AuthJwt.HasValidSignature(token, TestJwt.Secret));
        Assert.DoesNotContain(paso.Intento, paso.ToString());
    }

    // A proof correctly signed with the proof key but for an attempt that never completed is refused: skipping the
    // code step is impossible even for whoever could sign.
    [Fact]
    public void Proof_CorrectlySigned_ButAttemptNeverCompleted_IsRefused()
    {
        var (sesiones, reloj) = Nuevas();
        var paso = sesiones.LeerPaso(sesiones.IniciarPaso(101, "ana@veolia.com", false))!;

        var mismoIntento = AuthJwtProposito.Emitir(TestJwt.Secret, SegundoFactorSesiones.PropositoComprobante,
            new Dictionary<string, object> { ["sub"] = 101L, ["jti"] = paso.Intento }, reloj.GetUtcNow(), TimeSpan.FromMinutes(5));
        var intentoInventado = AuthJwtProposito.Emitir(TestJwt.Secret, SegundoFactorSesiones.PropositoComprobante,
            new Dictionary<string, object> { ["sub"] = 101L, ["jti"] = "inventado" }, reloj.GetUtcNow(), TimeSpan.FromMinutes(5));

        Assert.False(sesiones.ConsumirComprobante(mismoIntento, 101));
        Assert.False(sesiones.ConsumirComprobante(intentoInventado, 101));
        // The real step still works afterwards.
        Assert.True(sesiones.ConsumirComprobante(sesiones.Completar(paso), 101));
    }

    [Fact]
    public void Purposes_AreNotInterchangeable()
    {
        var (sesiones, reloj) = Nuevas();
        var pendiente = sesiones.IniciarPaso(101, "ana@veolia.com", false);
        var comprobante = sesiones.Completar(sesiones.LeerPaso(sesiones.IniciarPaso(101, "ana@veolia.com", false))!)!;

        Assert.Null(sesiones.LeerPaso(comprobante));
        Assert.False(sesiones.ComprobanteValido(pendiente, 101));
        Assert.Null(AuthJwtProposito.Leer(pendiente, TestJwt.Secret, SegundoFactorSesiones.PropositoComprobante, reloj.GetUtcNow()));
        Assert.True(sesiones.ComprobanteValido(comprobante, 101));
    }

    [Fact]
    public void Completing_IsOnce_AndTheProofIsSpentOnce()
    {
        var (sesiones, _) = Nuevas();
        var token = sesiones.IniciarPaso(101, "ana@veolia.com", false);
        var paso = sesiones.LeerPaso(token)!;

        var comprobante = sesiones.Completar(paso);

        Assert.NotNull(comprobante);
        Assert.Null(sesiones.Completar(paso));
        Assert.Null(sesiones.LeerPaso(token));
        Assert.False(sesiones.ConsumirComprobante(comprobante, 202));
        Assert.True(sesiones.ConsumirComprobante(comprobante, 101));
        Assert.False(sesiones.ConsumirComprobante(comprobante, 101));
        Assert.False(sesiones.ComprobanteValido(comprobante, 101));
    }

    // odd/tasks/doble-factor-por-usuario.md T3b (native review R1-001/R3-002 of T3): a proof minted without second factor
    // is honoured only while the login reads the flag as exactly 0; otherwise it is refused and dropped (fail closed),
    // with or without spending. A proof from a verified code is unaffected by the flag.
    [Fact]
    public void ProofWithoutSecondFactor_IsRefusedAndDropped_WhenTheLoginReadsTheFlagOn_VerifiedProofUnaffected()
    {
        var (sesiones, _) = Nuevas();
        var sinFactor = sesiones.EmitirComprobanteSinSegundoFactor(101);
        var otroSinFactor = sesiones.EmitirComprobanteSinSegundoFactor(101);
        var verificado = SegundoFactorPrueba.Comprobante(sesiones, 101);

        Assert.False(sesiones.ComprobanteValido(sinFactor, 101));
        Assert.False(sesiones.ComprobanteValido(sinFactor, 101, dobleFactorRequerido: false));
        Assert.False(sesiones.ConsumirComprobante(otroSinFactor, 101, dobleFactorRequerido: true));
        Assert.False(sesiones.ConsumirComprobante(otroSinFactor, 101, dobleFactorRequerido: false));

        Assert.True(sesiones.ComprobanteValido(verificado, 101, dobleFactorRequerido: false));
        Assert.True(sesiones.ConsumirComprobante(verificado, 101, dobleFactorRequerido: true));

        var vigente = sesiones.EmitirComprobanteSinSegundoFactor(101);
        Assert.True(sesiones.ComprobanteValido(vigente, 101, dobleFactorRequerido: false));
        Assert.True(sesiones.ConsumirComprobante(vigente, 101, dobleFactorRequerido: false));
        Assert.False(sesiones.ConsumirComprobante(vigente, 101, dobleFactorRequerido: false));
    }

    [Fact]
    public async Task Proof_SpentConcurrently_SucceedsExactlyOnce()
    {
        var (sesiones, _) = Nuevas();
        var comprobante = SegundoFactorPrueba.Comprobante(sesiones, 101);

        var resultados = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => sesiones.ConsumirComprobante(comprobante, 101))));

        Assert.Single(resultados, r => r);
    }

    [Fact]
    public void Tokens_TamperedPayload_AreRefused()
    {
        var (sesiones, _) = Nuevas();
        var token = sesiones.IniciarPaso(101, "ana@veolia.com", false);
        var partes = token.Split('.');
        var payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Convert.FromBase64String(Pad(partes[1])))!;
        var cambiado = JsonSerializer.Serialize(payload.ToDictionary(p => p.Key, p => p.Key == "sub" ? (object)202 : p.Value));
        var adulterado = $"{partes[0]}.{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(cambiado)).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.{partes[2]}";

        Assert.Null(sesiones.LeerPaso(adulterado));
        Assert.NotNull(sesiones.LeerPaso(token));
    }

    [Fact]
    public void PendingToken_ExpiresAtFiveMinutes()
    {
        var (sesiones, reloj) = Nuevas();
        var token = sesiones.IniciarPaso(101, "ana@veolia.com", false);

        reloj.Avanzar(TimeSpan.FromSeconds(299));
        Assert.NotNull(sesiones.LeerPaso(token));
        reloj.Avanzar(TimeSpan.FromSeconds(1));
        Assert.Null(sesiones.LeerPaso(token));
        Assert.Equal(300, SegundoFactorSesiones.VigenciaSegundos);
    }

    // T3b: a step read while still pending cannot be completed once the pending window is over (a slow code check
    // must not turn an expired attempt into a proof); the expired attempt stays unusable afterwards.
    [Fact]
    public void Completar_AfterThePendingWindow_GivesNoProof()
    {
        var (sesiones, reloj) = Nuevas();
        var token = sesiones.IniciarPaso(101, "ana@veolia.com", false);
        var paso = sesiones.LeerPaso(token)!;

        reloj.Avanzar(SegundoFactorSesiones.Vigencia);

        Assert.Null(sesiones.Completar(paso));
        Assert.Null(sesiones.LeerPaso(token));
        reloj.Avanzar(TimeSpan.FromSeconds(-1));
        Assert.Null(sesiones.Completar(paso));
    }

    // PRESERVE: one tick before the end of the pending window the step still completes into a live proof.
    [Fact]
    public void Completar_JustBeforeThePendingWindowEnds_GivesAProof()
    {
        var (sesiones, reloj) = Nuevas();
        var paso = sesiones.LeerPaso(sesiones.IniciarPaso(101, "ana@veolia.com", false))!;

        reloj.Avanzar(SegundoFactorSesiones.Vigencia - TimeSpan.FromTicks(1));
        var comprobante = sesiones.Completar(paso);

        Assert.NotNull(comprobante);
        Assert.True(sesiones.ConsumirComprobante(comprobante, 101));
    }

    // Defence in depth: even a token carrying the purpose claim AND a valid session signature with session claims
    // is refused by the session middleware.
    [Fact]
    public async Task Middleware_RefusesAPurposeToken_EvenWithASessionSignature()
    {
        var client = factory.CreateClient();
        var exp = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var hibrido = TestJwt.SignPayload($"{{\"SISU_ID\":101,\"idSistema\":10,\"proposito\":\"segundo_factor_pendiente\",\"exp\":{exp}}}");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/allSistemas");
        request.Headers.Add("x-access-token", hibrido);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        // PRESERVE: the same session claims without the purpose claim are a session token.
        using var normal = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/allSistemas");
        normal.Headers.Add("x-access-token", TestJwt.SignPayload($"{{\"SISU_ID\":101,\"idSistema\":10,\"exp\":{exp}}}"));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(normal)).StatusCode);
    }

    // T4: validate-credentials learns who passed (SISU_ID and stored e-mail) from the repository; the password,
    // inactive and unknown-user checks are unchanged.
    [Fact]
    public async Task LoginRepository_ValidateSuccess_ReportsTheUserAndStoredEmail()
    {
        var pass = TestPasswords.Compliant();
        var db = new F4RecConnection();
        var usuario = new DataTable();
        usuario.Columns.Add("SISU_ID", typeof(decimal));
        usuario.Columns.Add("SISU_CORREO", typeof(string));
        usuario.Columns.Add("SISU_PASS", typeof(string));
        usuario.Columns.Add("SISU_ESTADO", typeof(decimal));
        usuario.Rows.Add(55m, "Ana@Veolia.com", BCrypt.Net.BCrypt.HashPassword(pass, workFactor: 4), 1m);
        db.Results.Enqueue(usuario);
        var sistemas = new DataTable();
        sistemas.Columns.Add("SIST_ID", typeof(decimal));
        sistemas.Columns.Add("SIST_NOMBRE", typeof(string));
        sistemas.Rows.Add(1m, "R");
        db.Results.Enqueue(sistemas);
        var repo = new LoginRepository(new F4RecFactory(db), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build());

        var resultado = await repo.ValidarCredencialesAsync("ana@veolia.com", pass, default);

        Assert.Single(resultado.Sistemas!);
        Assert.Equal((55L, "Ana@Veolia.com", (Veolia.Api.Modules.Auth.LoginMotivoFallo?)null), (resultado.SisuIdIntento!.Value, resultado.Correo, resultado.Motivo));
    }

    private static string Pad(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        return s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
    }
}
