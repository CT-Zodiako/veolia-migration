using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Veolia.Api.Modules.Auth.ApiKeys;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/apikeys.md L13: regression tests rebuilt from the descriptions of the verifier probes (the probe files were
/// lost): P5 a failure after the key was generated leaks neither the key nor its hash; P6 5,000 keys keep the format;
/// P8 expiry edge cases; P9 odd revoke ids; P11 the revoke answer is exactly {message}; A2 records that carry the hash
/// never print it.
/// </summary>
public sealed class ApiKeysRegresionTests(ApiKeysHost host) : IClassFixture<ApiKeysHost>
{
    private const string Ruta = "/api/v1/auth/apikeys";
    private static readonly Regex Llave = new("ato_[A-Za-z0-9_-]{43}");

    private readonly HttpClient client = host.Factory.CreateClient();

    private static string SuperAdmin => TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 1);

    // ---------- P5 ----------

    [Fact]
    public async Task P5_RepositoryFailsAfterGeneration_Returns500_WithoutTheKeyOrHashInBodyOrLogs()
    {
        var falla = new RepositorioQueFalla();
        var (factory, logs) = host.ConRepositorio(falla);
        using var fabrica = factory;

        var response = await SendAsync(fabrica.CreateClient(), "POST", Ruta, new { cliente = "Falla SA" });
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var hash = Assert.Single(falla.Recibidas).Hash;
        Assert.DoesNotMatch(Llave, body);
        Assert.DoesNotContain(hash, body, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(logs.Entries);
        Assert.DoesNotContain(logs.Entries, entry => Llave.IsMatch(entry) || entry.Contains(hash, StringComparison.OrdinalIgnoreCase));
    }

    // ---------- P6 ----------

    [Fact]
    public void P6_FiveThousandKeys_KeepTheFormat_AreUnique_AndHashAsUppercaseHex()
    {
        var llaves = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 5000; i++)
        {
            var generada = ApiKeyGenerador.Generar();
            Assert.Matches("^ato_[A-Za-z0-9_-]{43}$", generada.Llave);
            Assert.Equal(32, Base64Url.DecodeFromChars(generada.Llave.AsSpan(4)).Length);
            Assert.Matches("^[0-9A-F]{64}$", generada.Hash);
            Assert.Equal(generada.Llave[..12], generada.Prefijo);
            Assert.True(llaves.Add(generada.Llave), "duplicate key");
        }
    }

    // ---------- P8 ----------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task P8_EmptyExpiry_IsNoExpiry(string vence)
    {
        var response = await SendAsync(client, "POST", Ruta, new { cliente = "Sin vence SA", vence });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("vence").ValueKind);
        Assert.Null(host.Repositorio.Emitidas[body.GetProperty("id").GetInt64()].Nueva.VenceDia);
    }

    [Theory]
    [InlineData("2026-11-27", "2026-11-27T23:59:59")] // today by the database clock
    [InlineData("2028-02-29", "2028-02-29T23:59:59")] // leap day
    [InlineData("9999-12-30", "9999-12-30T23:59:59")] // last day with a next day in Oracle DATE
    public async Task P8_ValidDays_AreAccepted(string vence, string esperado)
    {
        var response = await SendAsync(client, "POST", Ruta, new { cliente = "Borde SA", vence });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(esperado, (await ReadJsonAsync(response)).GetProperty("vence").GetString());
    }

    [Theory]
    [InlineData("2026-11-26", "pasada")]
    [InlineData("0001-01-01", "pasada")]
    [InlineData("2027-02-29", "formato")] // not a leap year
    [InlineData("2027-1-05", "formato")]
    [InlineData("20271105", "formato")]
    [InlineData("٢٠٢٧-١١-٠٥", "formato")] // Arabic-Indic digits
    [InlineData("2027-11-05Z", "formato")]
    public async Task P8_InvalidDays_GetTheirMessage_AndNothingIsStored(string vence, string tipo)
    {
        var emitidas = host.Repositorio.Emitidas.Count;

        var response = await SendAsync(client, "POST", Ruta, new { cliente = "Borde SA", vence });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(tipo == "pasada" ? ApiKeysMensajes.VencePasada : ApiKeysMensajes.VenceFormato,
            (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(emitidas, host.Repositorio.Emitidas.Count);
    }

    // ---------- P9 ----------

    // Keys 5 and 1000 exist: no lenient parse may turn these ids into them.
    [Theory]
    [InlineData("1e3")]
    [InlineData("+5")]
    [InlineData("99999999999999999999")]
    [InlineData("٥")]
    [InlineData("%205")]
    [InlineData("5.0")]
    public async Task P9_OddRevokeIds_Return404_AndRevokeNothing(string id)
    {
        host.Repositorio.SembrarConId(5);
        host.Repositorio.SembrarConId(1000);

        var response = await SendAsync(client, "POST", $"{Ruta}/{id}/revocar", new { motivo = "x" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ApiKeysMensajes.NoEncontrada, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.False(host.Repositorio.Revocaciones.ContainsKey(5));
        Assert.False(host.Repositorio.Revocaciones.ContainsKey(1000));
    }

    // ---------- P11 ----------

    [Fact]
    public async Task P11_Revoke_ReturnsExactlyMessage()
    {
        var id = (await ReadJsonAsync(await SendAsync(client, "POST", Ruta, new { cliente = "Forma SA" }))).GetProperty("id").GetInt64();

        var response = await SendAsync(client, "POST", $"{Ruta}/{id}/revocar", new { motivo = "fin" });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["message"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(ApiKeysMensajes.Revocada, body.GetProperty("message").GetString());
    }

    // ---------- A2 ----------

    [Fact]
    public void A2_RecordsCarryingTheHashOrKey_NeverPrintThem()
    {
        var generada = ApiKeyGenerador.Generar();
        var nueva = new ApiKeyNueva("Cliente", "Desc", generada.Prefijo, generada.Hash, new DateTime(2027, 1, 1));
        var emitida = new ApiKeyEmitidaResponse(1, generada.Llave, generada.Prefijo, "Cliente", null);

        foreach (var texto in new[] { nueva.ToString(), generada.ToString(), emitida.ToString(), $"{nueva}", $"{generada}" })
        {
            Assert.DoesNotContain(generada.Hash, texto, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(generada.Llave, texto);
        }

        Assert.Contains(generada.Prefijo, nueva.ToString());
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, string method, string url, object body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url) { Content = JsonContent.Create(body, body.GetType()) };
        request.Headers.Add("x-access-token", SuperAdmin);
        return await http.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement.Clone();
    }

    /// <summary>Accepts the key's hash, then fails like an unexpected database error.</summary>
    private sealed class RepositorioQueFalla : IApiKeysRepository
    {
        internal List<ApiKeyNueva> Recibidas { get; } = [];

        public Task<IReadOnlyList<ApiKeyFila>> ListarAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<long?> EmitirAsync(ApiKeyNueva nueva, long actorSisuId, CancellationToken cancellationToken)
        {
            Recibidas.Add(nueva);
            throw new InvalidOperationException("ORA-03113: end-of-file on communication channel (simulated)");
        }

        public Task<ApiKeyRevocacionResultado> RevocarAsync(long id, string? motivo, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
