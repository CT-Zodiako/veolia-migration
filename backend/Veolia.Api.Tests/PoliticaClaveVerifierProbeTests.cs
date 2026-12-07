using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Tests;

// Independent verifier probes for odd/tasks/seguridad.md S2 (doc §4 F2), adapted to the counts of
// odd/tasks/politica-clave-parametrizable.md S1-S3, S7. Fake values only: runs of "a" plus digits and "#". P6 (generator compliance) dropped: duplicates
// PoliticaClaveValidatorTests.Generador_AlwaysCompliesWithThePolicy and Generador_UsesUnambiguousCharacters_AndVaries.
public sealed class PoliticaClaveVerifierProbeTests : IClassFixture<AuthApiSmokeFactory>, IDisposable
{
    private const string Prefijo = "La contraseña no cumple la política de seguridad: ";
    private const string Url = "/api/v1/auth/seguridad/politicaClave";
    private readonly AuthApiSmokeFactory factory;
    private readonly HttpClient client;

    public PoliticaClaveVerifierProbeTests(AuthApiSmokeFactory factory)
    {
        this.factory = factory;
        client = factory.CreateClient();
        factory.PoliticaClaveRepository.Politica = PoliticaClave.PorDefecto;
    }

    public void Dispose() => factory.PoliticaClaveRepository.Politica = PoliticaClave.PorDefecto;

    private static string A(int n) => new string('a', n);

    // AC1/RF-F2-5: rejected even when confirmation mismatches and old value is wrong; hash untouched.
    [Fact]
    public async Task P1_ChangeRejectedBeforeAnyRepositoryCall()
    {
        const long id = 9901;
        var before = BCrypt.Net.BCrypt.HashPassword("x", workFactor: 4);
        factory.UsuariosRepository.StoredHashes[id] = before;
        var r = await Send("POST", "/api/v1/auth/setChangePass", new { oldPass = "z", newPass = A(8) + "123###", confirmPass = A(9) }, TestJwt.Build(id));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var p = await Json(r);
        Assert.Equal(Prefijo + "debe tener al menos 15 caracteres.", p.GetProperty("msg").GetString());
        Assert.DoesNotContain($"SetChangePass:{id}", factory.UsuariosRepository.Calls);
        Assert.Equal(before, factory.UsuariosRepository.StoredHashes[id]);
    }

    // RF-F2-8 exact messages, server side (frontend probe asserts the same strings).
    [Theory]
    [InlineData(10, 1, 1, "aaaaaaaaa", "debe tener al menos 10 caracteres; debe incluir al menos 1 número; debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).")]
    [InlineData(10, 1, 1, "aaaaaaaaa#", "debe incluir al menos 1 número.")]
    [InlineData(10, 1, 1, "aaaaaaaaa1", "debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).")]
    [InlineData(15, 0, 0, "aaaaaaaaaaaaaa", "debe tener al menos 15 caracteres.")]
    [InlineData(10, 0, 1, "aaaaaaaaaé٣", "debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).")]
    [InlineData(15, 3, 3, "Abcdefghij12!!", "debe tener al menos 15 caracteres; debe incluir al menos 3 números; debe incluir al menos 3 caracteres especiales (cualquier carácter que no sea letra ni número).")]
    public void P2_ServerMessages(int min, int num, int esp, string clave, string reglas)
        => Assert.Equal(Prefijo + reglas, PoliticaClaveValidator.MensajeRechazo(clave, new PoliticaClave(min, num, esp, 3)));

    // D3 classification probes (frontend probe asserts the same results).
    [Theory]
    [InlineData("٣", false)] // Arabic-indic digit three: digit
    [InlineData("é", false)] // e acute: letter
    [InlineData("½", true)]  // vulgar fraction one half (No): special
    [InlineData("_", true)]
    [InlineData(" ", true)]
    [InlineData("😀", true)] // emoji (surrogate pair)
    public void P3_SpecialClassification(string c, bool especial)
        => Assert.Equal(especial, PoliticaClaveValidator.Incumplimientos(A(10) + c, new PoliticaClave(10, 0, 1, 3)).Count == 0);

    // T1b: one emoji (surrogate pair) is one special code point, not two (frontend probe asserts the same).
    [Fact]
    public void P3b_EmojiCountsAsOneSpecial()
    {
        Assert.NotEmpty(PoliticaClaveValidator.Incumplimientos(A(10) + "😀", new PoliticaClave(10, 0, 2, 3)));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(A(10) + "😀😀", new PoliticaClave(10, 0, 2, 3)));
    }

    // RF-F2-2 / AC4, S7: out-of-range and malformed bodies never reach UpdateAsync.
    [Theory]
    [InlineData("{\"longitudMinima\":8,\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":3}", "La longitud mínima no puede ser menor a 10 caracteres")]
    [InlineData("{\"longitudMinima\":9,\"minimoNumeros\":0,\"minimoEspeciales\":0,\"intentosBloqueo\":3}", "La longitud mínima no puede ser menor a 10 caracteres")]
    [InlineData("{\"longitudMinima\":-2147483648,\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":3}", "La longitud mínima no puede ser menor a 10 caracteres")]
    [InlineData("{\"longitudMinima\":73,\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":3}", "La longitud mínima no puede ser mayor a 72 caracteres")]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":2147483647,\"minimoEspeciales\":2147483647,\"intentosBloqueo\":3}", "La suma del mínimo de números (2147483647) y de caracteres especiales (2147483647) no puede ser mayor a la longitud mínima (15)")]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":-2147483648}", "Los intentos fallidos antes del bloqueo deben estar entre 1 y 10")]
    [InlineData("{\"longitudMinima\":9.5,\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":3}", null)]
    [InlineData("{\"longitudMinima\":\"8\",\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":3}", null)]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":true,\"minimoEspeciales\":3,\"intentosBloqueo\":3}", null)]
    [InlineData("{\"longitudMinima\":null,\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":3}", "Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo")]
    [InlineData("null", "Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo")]
    public async Task P4_PutRejectsWithoutUpdate(string json, string? message)
    {
        var before = factory.PoliticaClaveRepository.Calls.Count(c => c.StartsWith("Update"));
        var r = await SendRaw("PUT", Url, json, TestJwt.BuildModoSuperAdmin());
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        if (message is not null) Assert.Equal(message, (await Json(r)).GetProperty("message").GetString());
        Assert.Equal(before, factory.PoliticaClaveRepository.Calls.Count(c => c.StartsWith("Update")));
        Assert.Equal(PoliticaClave.PorDefecto, factory.PoliticaClaveRepository.Politica);
    }

    // RF-F2-1 + T9 (S2, S6): a non-superadmin (plain user or admin) gets 403 on both policy admin endpoints even
    // with an invalid (below-floor) body.
    [Theory]
    [InlineData("GET", TestJwt.NonAdminSisuId)]
    [InlineData("PUT", TestJwt.NonAdminSisuId)]
    [InlineData("GET", TestJwt.AdminSisuId)]
    [InlineData("PUT", TestJwt.AdminSisuId)]
    public async Task P5_NonSuperAdmin403(string method, long sisuId)
    {
        var r = await SendRaw(method, Url, method == "PUT" ? "{\"longitudMinima\":8,\"minimoNumeros\":0,\"minimoEspeciales\":0,\"intentosBloqueo\":3}" : null, TestJwt.Build(sisuId));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal("Acceso denegado: esta opción es exclusiva del superadministrador", (await Json(r)).GetProperty("message").GetString());
        Assert.DoesNotContain(factory.PoliticaClaveRepository.Calls, c => c.StartsWith("Update"));
    }

    // resetPass via API with the 72 ceiling stores the hash of the returned value.
    [Fact]
    public async Task P7_ResetAtCeiling()
    {
        factory.PoliticaClaveRepository.Politica = new PoliticaClave(72, 0, 0, 3);
        var r = await Send("POST", "/api/v1/auth/resetPass", new { id = 9902 }, TestJwt.Build(TestJwt.AdminSisuId));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync();
        Assert.Equal(72, text.Length);
        Assert.Equal(text, factory.UsuariosRepository.ResetPasswords[9902]);
        Assert.True(BCrypt.Net.BCrypt.Verify(text, factory.UsuariosRepository.StoredHashes[9902]));
    }

    // A policy read failure (not ORA-00942) aborts register/change/reset before any write.
    [Fact]
    public async Task P8_PolicyReadErrorPropagatesBeforeWrites()
    {
        var repo = new StubUsuariosRepository();
        var ctl = new UsuariosController(repo, new AuthContractMapper(), new AllowAll(),
            new PoliticaClaveRepository(new Throwing(SuperAdminRepositoryFailClosedTests.MakeOra(3135)), NullLogger<PoliticaClaveRepository>.Instance));
        ctl.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        ctl.ControllerContext.HttpContext.Request.Headers["x-access-token"] = TestJwt.Build(TestJwt.AdminSisuId);
        await Assert.ThrowsAsync<OracleException>(() => ctl.ResetPass(new IdRequest(5), default));
        await Assert.ThrowsAsync<OracleException>(() => ctl.Registro(new RegistroRequest("n", "a", "c@x", TestPasswords.Compliant(), 1), default));
        await Assert.ThrowsAsync<OracleException>(() => ctl.SetChangePass(new SetChangePassRequest("o", TestPasswords.Compliant(), TestPasswords.Compliant()), default));
        Assert.Empty(repo.Calls);
    }

    // ORA-00942 fallback is read-only: an update against a missing table propagates.
    [Fact]
    public async Task P9_UpdateDoesNotSwallow942()
    {
        var repo = new PoliticaClaveRepository(new Throwing(SuperAdminRepositoryFailClosedTests.MakeOra(942)), NullLogger<PoliticaClaveRepository>.Instance);
        Assert.Equal(PoliticaClave.PorDefecto, await repo.GetAsync(default));
        var ex = await Assert.ThrowsAsync<OracleException>(() => repo.UpdateAsync(new PoliticaClave(12, 1, 1, 3), 1, default));
        Assert.Equal(942, ex.Number);
    }

    private sealed class AllowAll : IUserAdminAuthorization
    {
        public Task<IActionResult?> RequireAdminAsync(HttpRequest request, CancellationToken ct) => Task.FromResult<IActionResult?>(null);
        public Task<IActionResult?> RequireSelfOrAdminAsync(HttpRequest request, long id, CancellationToken ct) => Task.FromResult<IActionResult?>(null);
        public Task<bool> IsAdminAsync(long id, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class Throwing(Exception ex) : IOracleConnectionFactory
    {
        public IDbConnection CreateConnection() => throw ex;
    }

    private Task<HttpResponseMessage> Send(string method, string url, object body, string token)
        => SendRaw(method, url, JsonSerializer.Serialize(body), token);

    private async Task<HttpResponseMessage> SendRaw(string method, string url, string? json, string token)
    {
        using var req = new HttpRequestMessage(new HttpMethod(method), url);
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        req.Headers.Add("x-access-token", token);
        return await client.SendAsync(req);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        return d.RootElement.Clone();
    }
}
