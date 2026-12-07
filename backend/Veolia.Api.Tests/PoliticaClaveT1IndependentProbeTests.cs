using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Tests;

/// <summary>Verifier probes, odd/tasks/politica-clave-parametrizable.md T1 (S1-S3, S4 storage, S7).</summary>
public sealed class PoliticaClaveT1IndependentProbeTests : IClassFixture<AuthApiSmokeFactory>, IDisposable
{
    private const string Url = "/api/v1/auth/seguridad/politicaClave";
    private readonly AuthApiSmokeFactory factory;
    private readonly HttpClient client;

    public PoliticaClaveT1IndependentProbeTests(AuthApiSmokeFactory factory)
    {
        this.factory = factory;
        client = factory.CreateClient();
        factory.PoliticaClaveRepository.Politica = PoliticaClave.PorDefecto;
    }

    public void Dispose() => factory.PoliticaClaveRepository.Politica = PoliticaClave.PorDefecto;

    // S1-S4 defaults.
    [Fact]
    public void Defaults_Are_15_3_3_3()
        => Assert.Equal(new PoliticaClave(15, 3, 3, 3), PoliticaClave.PorDefecto);

    // S2/S3/S7: every legal policy yields a compliant password of the minimum length, grown (T1b, up to 72) so at
    // least 8 positions come from the full alphabet.
    [Fact]
    public void Generator_EveryLegalPolicy_SatisfiesCounts()
    {
        var checkedPolicies = 0;
        for (var l = 10; l <= 72; l++)
        for (var n = 0; n <= l; n++)
        for (var e = 0; n + e <= l; e++)
        {
            var p = new PoliticaClave(l, n, e, 3);
            var clave = PoliticaClaveGenerador.Generar(p);
            Assert.Equal(Math.Min(72, Math.Max(l, n + e + 8)), clave.Length);
            Assert.True(clave.Count(char.IsDigit) >= n, $"{l}/{n}/{e}: {clave}");
            Assert.True(clave.Count(c => !char.IsLetterOrDigit(c)) >= e, $"{l}/{n}/{e}: {clave}");
            Assert.Empty(PoliticaClaveValidator.Incumplimientos(clave, p));
            checkedPolicies++;
        }
        Assert.Equal(Enumerable.Range(10, 63).Sum(l => (l + 1) * (l + 2) / 2), checkedPolicies);
    }

    [Theory]
    [InlineData(10, 5, 5)]
    [InlineData(72, 0, 0)]
    [InlineData(72, 72, 0)]
    [InlineData(72, 0, 72)]
    [InlineData(10, 10, 0)]
    public void Generator_NamedPolicies_Repeated(int l, int n, int e)
    {
        var p = new PoliticaClave(l, n, e, 1);
        for (var i = 0; i < 500; i++)
        {
            Assert.Empty(PoliticaClaveValidator.Incumplimientos(PoliticaClaveGenerador.Generar(p), p));
        }
    }

    // S2/S3: counts; special = not letter or digit.
    [Theory]
    [InlineData("ñÉßabcdefghijkl", 0, 0)]  // unicode letters are not specials
    [InlineData("abc def_ghi-jk!", 0, 4)]   // space, underscore, hyphen, bang
    [InlineData("١٢٣abcdefghijkl", 3, 0)]  // Arabic-Indic digits are digits
    [InlineData("12345abcdefghij", 5, 0)]
    public void Validator_CountsDigitsAndSpecials(string clave, int digits, int specials)
    {
        Assert.Equal(digits, clave.Count(char.IsDigit));
        Assert.Equal(specials, clave.Count(c => !char.IsLetterOrDigit(c)));
        var exact = new PoliticaClave(10, digits, specials, 3);
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(clave, exact));
        var more = new PoliticaClave(10, digits + 1, specials + 1, 3);
        Assert.Equal(2, PoliticaClaveValidator.Incumplimientos(clave, more).Count);
    }

    [Fact]
    public void Validator_Messages_Singular_Plural_AndZeroMeansNone()
    {
        Assert.Equal("La contraseña no cumple la política de seguridad: debe incluir al menos 1 número; debe incluir al menos 2 caracteres especiales (cualquier carácter que no sea letra ni número).",
            PoliticaClaveValidator.MensajeRechazo("abcdefghijklmno", new PoliticaClave(10, 1, 2, 3)));
        Assert.Null(PoliticaClaveValidator.MensajeRechazo("abcdefghij", new PoliticaClave(10, 0, 0, 3)));
        Assert.Equal("La contraseña no cumple la política de seguridad: debe tener al menos 15 caracteres; debe incluir al menos 3 números; debe incluir al menos 1 carácter especial (cualquier carácter que no sea letra ni número).",
            PoliticaClaveValidator.MensajeRechazo("", new PoliticaClave(15, 3, 1, 3)));
    }

    // S7 accepted boundaries are stored and returned.
    [Theory]
    [InlineData(10, 0, 0, 1)]
    [InlineData(72, 72, 0, 10)]
    [InlineData(72, 0, 72, 10)]
    [InlineData(10, 5, 5, 3)]
    [InlineData(72, 0, 0, 10)]
    public async Task Put_Boundaries_Accepted(int l, int n, int e, int a)
    {
        var r = await PutRaw($"{{\"longitudMinima\":{l},\"minimoNumeros\":{n},\"minimoEspeciales\":{e},\"intentosBloqueo\":{a}}}");
        Assert.Equal(HttpStatusCode.OK, r.status);
        Assert.Equal(new PoliticaClave(l, n, e, a), factory.PoliticaClaveRepository.Politica);
        Assert.Contains("\"message\":\"Política de contraseñas actualizada\"", r.body);
    }

    // S7: rejected bodies store nothing.
    [Theory]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":2147483647,\"minimoEspeciales\":2147483647,\"intentosBloqueo\":3}", "La suma del mínimo de números (2147483647) y de caracteres especiales (2147483647) no puede ser mayor a la longitud mínima (15)")]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":3,\"minimoEspeciales\":3}", "Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo")]
    [InlineData("{\"longitudMinima\":15,\"exigirNumeros\":true,\"exigirEspecial\":true}", "Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo")]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":null,\"minimoEspeciales\":3,\"intentosBloqueo\":3}", "Debe indicar longitudMinima, minimoNumeros, minimoEspeciales e intentosBloqueo")]
    [InlineData("{\"longitudMinima\":9,\"minimoNumeros\":-1,\"minimoEspeciales\":3,\"intentosBloqueo\":0}", "La longitud mínima no puede ser menor a 10 caracteres")]
    [InlineData("{\"longitudMinima\":72,\"minimoNumeros\":40,\"minimoEspeciales\":33,\"intentosBloqueo\":3}", "La suma del mínimo de números (40) y de caracteres especiales (33) no puede ser mayor a la longitud mínima (72)")]
    [InlineData("{\"longitudMinima\":10,\"minimoNumeros\":5,\"minimoEspeciales\":5,\"intentosBloqueo\":11}", "Los intentos fallidos antes del bloqueo deben estar entre 1 y 10")]
    public async Task Put_Rejected_StoresNothing(string json, string message)
    {
        factory.PoliticaClaveRepository.Politica = new PoliticaClave(20, 4, 4, 5);
        var before = factory.PoliticaClaveRepository.Calls.Count(c => c.StartsWith("Update"));
        var r = await PutRaw(json);
        Assert.Equal(HttpStatusCode.BadRequest, r.status);
        Assert.Equal(message, JsonDocument.Parse(r.body).RootElement.GetProperty("message").GetString());
        Assert.Equal(new PoliticaClave(20, 4, 4, 5), factory.PoliticaClaveRepository.Politica);
        Assert.Equal(before, factory.PoliticaClaveRepository.Calls.Count(c => c.StartsWith("Update")));
    }

    // Non-integer / malformed: whatever the response, nothing stored (reports body for evidence).
    [Theory]
    [InlineData("{\"longitudMinima\":15.5,\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":3}")]
    [InlineData("{\"longitudMinima\":15,\"minimoNumeros\":3,\"minimoEspeciales\":3,\"intentosBloqueo\":99999999999}")]
    [InlineData("")]
    public async Task Put_Malformed_StoresNothing(string json)
    {
        factory.PoliticaClaveRepository.Politica = new PoliticaClave(20, 4, 4, 5);
        var r = await PutRaw(json);
        Console.WriteLine($"PROBE malformed [{json}] -> {(int)r.status} {r.body}");
        Assert.Equal(HttpStatusCode.BadRequest, r.status);
        Assert.Equal(new PoliticaClave(20, 4, 4, 5), factory.PoliticaClaveRepository.Politica);
    }

    private async Task<(HttpStatusCode status, string body)> PutRaw(string json)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, Url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Add("x-access-token", TestJwt.BuildModoSuperAdmin());
        var resp = await client.SendAsync(req);
        return (resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }
}
