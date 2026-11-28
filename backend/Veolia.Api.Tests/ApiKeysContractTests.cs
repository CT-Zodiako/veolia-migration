using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.ApiKeys;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/apikeys.md T3 (S1-S3, S5, S9): the superadmin section issues, lists and revokes the API keys clients use
/// against APItarifasOCI. Only active superadmins reach the three routes (allowlisted for the exclusive profile, then
/// the superadmin guard); the key (<c>ato_</c> + base64url of 32 random bytes) is returned once by the POST and only
/// its uppercase hex SHA-256 and its 12-character prefix are stored; it never reaches the logs or the audit.
/// The repository is an in-memory double (its Oracle side is pinned by <see cref="ApiKeysRepositoryTests"/>) that
/// emulates the database: S9 amended (L9) — the expiry check, the end of the chosen day and the estado use the
/// database clock (<see cref="ApiKeysHost.Ahora"/> here), never the API clock, which the host sets years apart
/// (<see cref="ApiKeysHost.RelojApi"/>) so any use of it would show.
/// </summary>
public sealed class ApiKeysContractTests(ApiKeysHost host) : IClassFixture<ApiKeysHost>
{
    private const string Ruta = "/api/v1/auth/apikeys";
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private static readonly Regex FormatoLlave = new("^ato_[A-Za-z0-9_-]{43}$");

    private readonly HttpClient client = host.Factory.CreateClient();

    private static string SuperAdmin => TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 1);

    // ---------- Routes and authorization ----------

    [Fact]
    public void Routes_AreTheThreeOfTheContract_AndAllowlistedForTheExclusiveProfile()
    {
        var rutas = host.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("api/v1/auth/apikeys", StringComparison.Ordinal) == true)
            .Select(endpoint => (
                Ruta: $"{string.Join(",", endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()!.HttpMethods)} {endpoint.RoutePattern.RawText}",
                Permitida: endpoint.Metadata.GetMetadata<PermitirSuperAdminAttribute>() is not null))
            .OrderBy(r => r.Ruta, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ["GET api/v1/auth/apikeys", "POST api/v1/auth/apikeys", "POST api/v1/auth/apikeys/{id}/revocar"],
            rutas.Select(r => r.Ruta).ToArray());
        Assert.All(rutas, r => Assert.True(r.Permitida, $"{r.Ruta} without [PermitirSuperAdmin]"));
    }

    public static TheoryData<string, string> Rutas => new()
    {
        { "GET", Ruta },
        { "POST", Ruta },
        { "POST", $"{Ruta}/1/revocar" }
    };

    // Admins (menu 204), plain users and a deactivated superadmin with a live token get the superadmin guard's 403;
    // nothing is read, issued or revoked.
    [Theory]
    [MemberData(nameof(Rutas))]
    public async Task NonSuperAdmins_Get403_AndTheRepositoryIsNotTouched(string method, string url)
    {
        foreach (var sisuId in new[] { TestJwt.AdminSisuId, TestJwt.NonAdminSisuId, TestJwt.InactiveSuperAdminSisuId })
        {
            var antes = host.Repositorio.Llamadas.Count;

            var response = await SendAsync(method, url, new { cliente = "Cliente", motivo = "x" }, TestJwt.Build(sisuId, idSistema: 1));

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(NotSuperAdminMessage, (await ReadJsonAsync(response)).GetProperty("message").GetString());
            Assert.Equal(antes, host.Repositorio.Llamadas.Count);
        }
    }

    // An invalid or expired session token gets the token middleware's 401; without a token it keeps the app-wide
    // legacy answer (403 "No existe token de verificacion"). The controller never runs.
    [Theory]
    [MemberData(nameof(Rutas))]
    public async Task Unauthenticated_Get401_OrTheMissingTokenAnswer_AndTheRepositoryIsNotTouched(string method, string url)
    {
        var antes = host.Repositorio.Llamadas.Count;

        var vencido = await SendAsync(method, url, new { cliente = "Cliente" }, TestJwt.BuildExpired(TestJwt.SuperAdminSisuId, idSistema: 1));
        var sinFirma = await SendAsync(method, url, new { cliente = "Cliente" }, TestJwt.BuildUnsigned(TestJwt.SuperAdminSisuId, idSistema: 1));
        var sinToken = await SendAsync(method, url, new { cliente = "Cliente" }, token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, vencido.StatusCode);
        Assert.Equal("No Autorizado!", (await ReadJsonAsync(vencido)).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, sinFirma.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, sinToken.StatusCode);
        Assert.Equal("No existe token de verificacion", (await ReadJsonAsync(sinToken)).GetProperty("message").GetString());
        Assert.Equal(antes, host.Repositorio.Llamadas.Count);
    }

    // ---------- Issue (POST api/v1/auth/apikeys) ----------

    [Fact]
    public async Task Issue_Returns201_WithExactlyIdLlavePrefijoClienteVence_AndTheKeyFormat()
    {
        var response = await SendAsync("POST", Ruta, new { cliente = "  Acueducto Norte  ", descripcion = "  Consulta de tarifas  ", vence = (string?)null }, SuperAdmin);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(["cliente", "id", "llave", "prefijo", "vence"], body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        var llave = body.GetProperty("llave").GetString()!;
        Assert.Matches(FormatoLlave, llave);
        Assert.Equal(32, Base64Url.DecodeFromChars(llave.AsSpan(4)).Length);
        Assert.Equal(llave[..12], body.GetProperty("prefijo").GetString());
        Assert.Equal("Acueducto Norte", body.GetProperty("cliente").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("vence").ValueKind);
        Assert.True(body.GetProperty("id").GetInt64() > 0);
    }

    // S2/S5: only the SHA-256 (uppercase hex of the UTF-8 key) and the prefix are stored; nothing stored equals the key.
    [Fact]
    public async Task Issue_StoresTheSha256OfTheReturnedKey_AndThePrefix_NeverTheKey()
    {
        var body = await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Hash SA", descripcion = "Pruebas" }, SuperAdmin));
        var llave = body.GetProperty("llave").GetString()!;
        var (nueva, actor) = host.Repositorio.Emitidas[body.GetProperty("id").GetInt64()];

        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(llave))), nueva.Hash);
        Assert.Matches("^[0-9A-F]{64}$", nueva.Hash);
        Assert.Equal(llave[..12], nueva.Prefijo);
        Assert.Equal("Hash SA", nueva.Cliente);
        Assert.Equal("Pruebas", nueva.Descripcion);
        Assert.Null(nueva.VenceDia);
        Assert.Equal(TestJwt.SuperAdminSisuId, actor);
        Assert.DoesNotContain(llave, nueva.ToString());
        Assert.DoesNotContain(nueva.GetType().GetProperties().Select(p => p.GetValue(nueva) as string), valor => valor == llave);
    }

    [Fact]
    public async Task Issue_EveryCallReturnsADifferentKey()
    {
        var primera = (await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Dos llaves" }, SuperAdmin))).GetProperty("llave").GetString();
        var segunda = (await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Dos llaves" }, SuperAdmin))).GetProperty("llave").GetString();

        Assert.NotEqual(primera, segunda);
    }

    // S5: "the key shown once and never stored" — no log line of the whole request carries the key or its hash.
    [Fact]
    public async Task Issue_TheKeyAndItsHashNeverReachTheLogs()
    {
        var body = await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Logs SA" }, SuperAdmin));
        var llave = body.GetProperty("llave").GetString()!;
        var hash = host.Repositorio.Emitidas[body.GetProperty("id").GetInt64()].Nueva.Hash;

        Assert.NotEmpty(host.Logs.Entries);
        Assert.DoesNotContain(host.Logs.Entries, entry => entry.Contains(llave, StringComparison.Ordinal) || entry.Contains(hash, StringComparison.OrdinalIgnoreCase)
            || entry.Contains(llave[4..], StringComparison.Ordinal));
    }

    // vence: null = no expiry; an ISO date AAAA-MM-DD expires at the end of that day (computed by the database). The
    // repository gets the day only; the answer carries the same end of day (23:59:59, pure arithmetic, no clock).
    // "Today" by the database clock is accepted while the day lasts, although the API clock is already in 2030.
    [Theory]
    [InlineData("2027-11-27", "2027-11-27T23:59:59")]
    [InlineData("2026-11-27", "2026-11-27T23:59:59")]
    [InlineData(" 2027-02-25 ", "2027-02-25T23:59:59")]
    public async Task Issue_AcceptsAFutureDay_ByTheDatabaseClock_AndAnswersItsEnd(string vence, string esperado)
    {
        var response = await SendAsync("POST", Ruta, new { cliente = "Vence SA", vence }, SuperAdmin);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(esperado, body.GetProperty("vence").GetString());
        var dia = host.Repositorio.Emitidas[body.GetProperty("id").GetInt64()].Nueva.VenceDia;
        Assert.Equal(DateTime.Parse(vence.Trim(), System.Globalization.CultureInfo.InvariantCulture), dia);
        Assert.Equal(TimeSpan.Zero, dia!.Value.TimeOfDay);
    }

    public static TheoryData<object, string> SolicitudesInvalidas => new()
    {
        { new { cliente = (string?)null }, ApiKeysMensajes.ClienteObligatorio },
        { new { descripcion = "sin cliente" }, ApiKeysMensajes.ClienteObligatorio },
        { new { cliente = "   " }, ApiKeysMensajes.ClienteObligatorio },
        { new { cliente = new string('a', 101) }, ApiKeysMensajes.ClienteLargo },
        { new { cliente = new string('ñ', 51) }, ApiKeysMensajes.ClienteLargo }, // 102 bytes in VARCHAR2(100)
        { new { cliente = "Cliente", descripcion = new string('d', 401) }, ApiKeysMensajes.DescripcionLarga },
        { new { cliente = "Cliente", descripcion = new string('é', 201) }, ApiKeysMensajes.DescripcionLarga },
        { new { cliente = "Cliente", vence = "2026-11-26" }, ApiKeysMensajes.VencePasada }, // yesterday by the database clock
        { new { cliente = "Cliente", vence = "2020-01-01" }, ApiKeysMensajes.VencePasada },
        { new { cliente = "Cliente", vence = "2027-11-27T10:00:00" }, ApiKeysMensajes.VenceFormato }, // S9: a date, not a date-time
        { new { cliente = "Cliente", vence = "9999-12-31" }, ApiKeysMensajes.VenceFormato }, // no end of day in Oracle DATE
        { new { cliente = "Cliente", vence = "27/11/2027" }, ApiKeysMensajes.VenceFormato },
        { new { cliente = "Cliente", vence = "2027-02-30" }, ApiKeysMensajes.VenceFormato },
        { new { cliente = "Cliente", vence = "mañana" }, ApiKeysMensajes.VenceFormato }
    };

    [Theory]
    [MemberData(nameof(SolicitudesInvalidas))]
    // Request errors never reach the repository; an expiry day already over is refused by the database (its clock):
    // the repository is asked, inserts nothing, and the generated key is discarded.
    public async Task Issue_InvalidRequest_Returns400WithTheSpanishMessage_AndStoresNothing(object solicitud, string mensaje)
    {
        var llamadas = host.Repositorio.Llamadas.Count;
        var emitidas = host.Repositorio.Emitidas.Count;

        var response = await SendAsync("POST", Ruta, solicitud, SuperAdmin);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(mensaje, body.GetProperty("message").GetString());
        Assert.False(body.TryGetProperty("llave", out _));
        Assert.Equal(emitidas, host.Repositorio.Emitidas.Count);
        Assert.Equal(mensaje == ApiKeysMensajes.VencePasada ? llamadas + 1 : llamadas, host.Repositorio.Llamadas.Count);
    }

    [Fact]
    public async Task Issue_WithoutBody_Returns400ClienteObligatorio()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Ruta);
        request.Headers.Add("x-access-token", SuperAdmin);
        request.Content = new StringContent(string.Empty, Encoding.UTF8, "application/json");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApiKeysMensajes.ClienteObligatorio, (await ReadJsonAsync(response)).GetProperty("message").GetString());
    }

    // Boundaries: exactly 100 bytes of client and 400 of description are accepted.
    [Fact]
    public async Task Issue_AcceptsTheColumnLimits()
    {
        var response = await SendAsync("POST", Ruta, new { cliente = new string('ñ', 50), descripcion = new string('d', 400) }, SuperAdmin);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ---------- List (GET api/v1/auth/apikeys) ----------

    [Fact]
    public async Task List_ReturnsTheContractFields_WithCreatorAsEmail_AndNeverTheHashOrTheKey()
    {
        var emitida = await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Listado SA", descripcion = "Para listar", vence = "2027-11-27" }, SuperAdmin));
        var id = emitida.GetProperty("id").GetInt64();
        var hash = host.Repositorio.Emitidas[id].Nueva.Hash;

        var response = await SendAsync("GET", Ruta, null, SuperAdmin);
        var texto = await response.Content.ReadAsStringAsync();
        var item = JsonDocument.Parse(texto).RootElement.EnumerateArray().Single(e => e.GetProperty("id").GetInt64() == id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            ["cliente", "creadoPor", "descripcion", "estado", "fechaCreacion", "fechaRevocacion", "id", "motivoRevocacion", "prefijo", "revocada", "revocadaPor", "ultimoUso", "vence"],
            item.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Listado SA", item.GetProperty("cliente").GetString());
        Assert.Equal("Para listar", item.GetProperty("descripcion").GetString());
        Assert.Equal(emitida.GetProperty("prefijo").GetString(), item.GetProperty("prefijo").GetString());
        Assert.Equal(ApiKeysRepositorioMemoria.Correo(TestJwt.SuperAdminSisuId), item.GetProperty("creadoPor").GetString());
        Assert.Equal("2027-11-27T23:59:59", item.GetProperty("vence").GetString());
        Assert.False(item.GetProperty("revocada").GetBoolean());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("fechaRevocacion").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("revocadaPor").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("motivoRevocacion").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("ultimoUso").ValueKind);
        Assert.Equal("ACTIVA", item.GetProperty("estado").GetString());
        Assert.DoesNotContain(hash, texto, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(emitida.GetProperty("llave").GetString()!, texto);
    }

    // S9 amended (L9): estado is the database's (REVOCADA > VENCIDA > ACTIVA against CAST(SYSTIMESTAMP AS TIMESTAMP),
    // pinned in ApiKeysRepositoryTests); the API passes it through and never recomputes it with its own clock. Here the
    // database says otherwise than the API clock (2030) would: the database wins.
    [Theory]
    [InlineData(false, "2027-11-27T23:59:59", "VENCIDA")] // API clock (2030) would also say VENCIDA: control
    [InlineData(false, "2029-01-01T23:59:59", "ACTIVA")] // API clock (2030) would say VENCIDA
    [InlineData(false, null, "ACTIVA")]
    [InlineData(true, null, "REVOCADA")]
    public async Task List_EstadoIsTheDatabases_NeverRecomputedWithTheApiClock(bool revocada, string? vence, string estado)
    {
        var id = host.Repositorio.Sembrar(revocada, vence is null ? null : DateTime.Parse(vence, System.Globalization.CultureInfo.InvariantCulture), estado);

        var lista = await ReadJsonAsync(await SendAsync("GET", Ruta, null, SuperAdmin));

        var item = lista.EnumerateArray().Single(e => e.GetProperty("id").GetInt64() == id);
        Assert.Equal(estado, item.GetProperty("estado").GetString());
        Assert.Equal(revocada, item.GetProperty("revocada").GetBoolean());
    }

    // S9 amended (L9): no API clock anywhere in the module (no DateTime.Now/UtcNow/Today, no TimeProvider): every
    // "now" of the keys is the database's.
    [Fact]
    public void Module_NeverReadsTheApiClock()
    {
        var carpeta = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Modules", "Auth", "ApiKeys");
        var fuentes = Directory.GetFiles(carpeta, "*.cs");

        Assert.NotEmpty(fuentes);
        foreach (var fuente in fuentes)
        {
            Assert.DoesNotMatch(@"DateTime(Offset)?\.(Now|UtcNow|Today)|TimeProvider|GetLocalNow|GetUtcNow", File.ReadAllText(fuente));
        }
    }

    // ---------- Revoke (POST api/v1/auth/apikeys/{id}/revocar) ----------

    [Fact]
    public async Task Revoke_MarksTheKeyRevoked_WithDateActorAndTrimmedReason()
    {
        var id = (await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Revocar SA" }, SuperAdmin))).GetProperty("id").GetInt64();

        var response = await SendAsync("POST", $"{Ruta}/{id}/revocar", new { motivo = "  Cliente terminó el contrato  " }, TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));
        var item = (await ReadJsonAsync(await SendAsync("GET", Ruta, null, SuperAdmin))).EnumerateArray().Single(e => e.GetProperty("id").GetInt64() == id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ApiKeysMensajes.Revocada, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(("Cliente terminó el contrato", TestJwt.AdminSuperAdminSisuId), host.Repositorio.Revocaciones[id]);
        Assert.True(item.GetProperty("revocada").GetBoolean());
        Assert.Equal("REVOCADA", item.GetProperty("estado").GetString());
        Assert.Equal(ApiKeysRepositorioMemoria.Correo(TestJwt.AdminSuperAdminSisuId), item.GetProperty("revocadaPor").GetString());
        Assert.Equal("Cliente terminó el contrato", item.GetProperty("motivoRevocacion").GetString());
        Assert.Equal(JsonValueKind.String, item.GetProperty("fechaRevocacion").ValueKind);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"motivo\":\"   \"}")]
    [InlineData("")]
    public async Task Revoke_ReasonIsOptional(string json)
    {
        var id = (await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Sin motivo SA" }, SuperAdmin))).GetProperty("id").GetInt64();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Ruta}/{id}/revocar");
        request.Headers.Add("x-access-token", SuperAdmin);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(host.Repositorio.Revocaciones[id].Motivo);
    }

    [Theory]
    [InlineData("999999")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-3")]
    public async Task Revoke_UnknownKey_Returns404(string id)
    {
        var response = await SendAsync("POST", $"{Ruta}/{id}/revocar", new { motivo = "x" }, SuperAdmin);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ApiKeysMensajes.NoEncontrada, (await ReadJsonAsync(response)).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Revoke_AlreadyRevoked_Returns409_AndKeepsTheFirstRevocation()
    {
        var id = (await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Dos veces SA" }, SuperAdmin))).GetProperty("id").GetInt64();
        await SendAsync("POST", $"{Ruta}/{id}/revocar", new { motivo = "primero" }, SuperAdmin);

        var response = await SendAsync("POST", $"{Ruta}/{id}/revocar", new { motivo = "segundo" }, SuperAdmin);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ApiKeysMensajes.YaRevocada, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal("primero", host.Repositorio.Revocaciones[id].Motivo);
    }

    [Fact]
    public async Task Revoke_ReasonTooLong_Returns400_AndRevokesNothing()
    {
        var id = (await ReadJsonAsync(await SendAsync("POST", Ruta, new { cliente = "Motivo largo SA" }, SuperAdmin))).GetProperty("id").GetInt64();
        var antes = host.Repositorio.Llamadas.Count;

        var response = await SendAsync("POST", $"{Ruta}/{id}/revocar", new { motivo = new string('ó', 201) }, SuperAdmin);
        var limite = await SendAsync("POST", $"{Ruta}/{id}/revocar", new { motivo = new string('m', 400) }, SuperAdmin);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApiKeysMensajes.MotivoLargo, (await ReadJsonAsync(response)).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.OK, limite.StatusCode);
        Assert.Equal(antes + 1, host.Repositorio.Llamadas.Count);
    }

    // ---------- Tables not installed ----------

    // ORA-00942 / ORA-02289 (F7-T2-APIKEYS.sql not applied): a clear 503, never a 500 or a key.
    [Theory]
    [MemberData(nameof(Rutas))]
    public async Task TablesNotInstalled_Return503WithAClearMessage(string method, string url)
    {
        var (sinTablas, _) = host.ConRepositorio(new ApiKeysRepositorioMemoria { SinTablas = true });
        using var fabrica = sinTablas;

        var response = await SendAsync(fabrica.CreateClient(), method, url, new { cliente = "Cliente", motivo = "x" }, SuperAdmin);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(ApiKeysMensajes.NoInstaladas, body.GetProperty("message").GetString());
        Assert.False(body.TryGetProperty("llave", out _));
    }

    private Task<HttpResponseMessage> SendAsync(string method, string url, object? body, string? token)
        => SendAsync(client, method, url, body, token);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, string method, string url, object? body, string? token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (token is not null)
        {
            request.Headers.Add("x-access-token", token);
        }

        if (body is not null && method != "GET")
        {
            request.Content = JsonContent.Create(body, body.GetType());
        }

        return await http.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement.Clone();
    }
}

/// <summary>Unit level: key format, hash and prefix (S5, S9).</summary>
public sealed class ApiKeyGeneradorTests
{
    [Fact]
    public void Generar_IsAtoPlusUnpaddedBase64UrlOf32RandomBytes_WithItsHashAndPrefix()
    {
        var generada = ApiKeyGenerador.Generar();

        Assert.Matches("^ato_[A-Za-z0-9_-]{43}$", generada.Llave);
        Assert.Equal(32, Base64Url.DecodeFromChars(generada.Llave.AsSpan(4)).Length);
        Assert.Equal(generada.Llave[..12], generada.Prefijo);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(generada.Llave))), generada.Hash);
        Assert.DoesNotContain(generada.Llave, generada.ToString());
        Assert.DoesNotContain(generada.Hash, generada.ToString());
    }

    [Fact]
    public void Generar_NeverRepeats()
    {
        var llaves = Enumerable.Range(0, 200).Select(_ => ApiKeyGenerador.Generar().Llave).ToHashSet();

        Assert.Equal(200, llaves.Count);
    }

    // FIPS 180-2 test vector: SHA-256("abc"), uppercase hex (the format APItarifasOCI compares).
    [Fact]
    public void Hash_IsUppercaseHexSha256OfTheUtf8Key()
    {
        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", ApiKeyGenerador.Hash("abc"));
    }

    [Fact]
    public void EmitidaResponse_ToString_NeverPrintsTheKey()
    {
        var generada = ApiKeyGenerador.Generar();

        Assert.DoesNotContain(generada.Llave, new ApiKeyEmitidaResponse(1, generada.Llave, generada.Prefijo, "Cliente", null).ToString());
    }
}

/// <summary>Host of <see cref="ApiKeysContractTests"/>: the auth smoke host with the in-memory key store, a fixed clock and captured logs.</summary>
public sealed class ApiKeysHost : IDisposable
{
    /// <summary>Database clock (CAST(SYSTIMESTAMP AS TIMESTAMP)) emulated by the in-memory repository.</summary>
    internal static readonly DateTime Ahora = new(2026, 11, 27, 10, 0, 0);

    /// <summary>API clock, years after the database clock: the keys must never use it.</summary>
    internal static readonly DateTime RelojApi = new(2030, 6, 1, 12, 0, 0);

    private readonly AuthApiSmokeFactory smoke = new();

    public ApiKeysHost()
    {
        (Factory, Logs) = ConRepositorio(Repositorio);
    }

    internal ApiKeysRepositorioMemoria Repositorio { get; } = new();

    internal WebApplicationFactory<Program> Factory { get; }

    internal ApiKeysLogs Logs { get; }

    internal (WebApplicationFactory<Program> Factory, ApiKeysLogs Logs) ConRepositorio(IApiKeysRepository repositorio)
    {
        var logs = new ApiKeysLogs();
        var factory = smoke.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IApiKeysRepository>();
                services.AddSingleton(repositorio);
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new SegundoFactorReloj(RelojApi));
            });
        });
        return (factory, logs);
    }

    public void Dispose()
    {
        Factory.Dispose();
        smoke.Dispose();
    }
}

internal sealed class ApiKeysLogs : ILoggerProvider
{
    internal ConcurrentQueue<string> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(Entries);

    public void Dispose()
    {
    }

    private sealed class Logger(ConcurrentQueue<string> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => entries.Enqueue($"{formatter(state, exception)} {state} {exception}");
    }
}

/// <summary>
/// In-memory <see cref="IApiKeysRepository"/> with the repository's outcomes (unknown → NoEncontrada, revoked →
/// YaRevocada, expiry day not ending after the database clock → null) and the database's estado, all against
/// <see cref="ApiKeysHost.Ahora"/>. Records every call so authorization and validation tests prove nothing was read or written.
/// </summary>
internal sealed class ApiKeysRepositorioMemoria : IApiKeysRepository
{
    private readonly ConcurrentDictionary<long, ApiKeyFila> filas = new();
    private long siguiente = 1000;

    internal ConcurrentQueue<string> Llamadas { get; } = new();

    internal ConcurrentDictionary<long, (ApiKeyNueva Nueva, long Actor)> Emitidas { get; } = new();

    internal ConcurrentDictionary<long, (string? Motivo, long Actor)> Revocaciones { get; } = new();

    /// <summary>Every call fails like a database without F7-T2-APIKEYS.sql.</summary>
    internal bool SinTablas { get; init; }

    internal static string Correo(long sisuId) => $"usuario{sisuId}@veolia.com";

    /// <summary>Row as the database would list it, with the estado the database computed.</summary>
    internal long Sembrar(bool revocada, DateTime? vence, string estado)
    {
        var id = Interlocked.Increment(ref siguiente);
        filas[id] = new ApiKeyFila(id, $"Sembrada {id}", null, "ato_Sembrada", new DateTime(2026, 1, 1), Correo(1), vence, revocada,
            revocada ? new DateTime(2026, 6, 1) : null, revocada ? Correo(1) : null, null, null, estado);
        return id;
    }

    /// <summary>Active key with a fixed id (odd revoke ids must never reach it).</summary>
    internal void SembrarConId(long id)
        => filas[id] = new ApiKeyFila(id, $"Fija {id}", null, "ato_FijaFija", new DateTime(2026, 1, 1), Correo(1), null, false, null, null, null, null,
            ApiKeyEstados.Activa);

    public Task<IReadOnlyList<ApiKeyFila>> ListarAsync(CancellationToken cancellationToken)
    {
        Registrar("Listar");
        return Task.FromResult<IReadOnlyList<ApiKeyFila>>(filas.Values.OrderByDescending(f => f.Id).ToList());
    }

    public Task<long?> EmitirAsync(ApiKeyNueva nueva, long actorSisuId, CancellationToken cancellationToken)
    {
        Registrar("Emitir");
        // TRUNC(:venceDia) + 1 - 1/86400 > CAST(SYSTIMESTAMP AS TIMESTAMP), or nothing is inserted.
        var vence = nueva.VenceDia?.Date.AddDays(1).AddSeconds(-1);
        if (vence <= ApiKeysHost.Ahora)
        {
            return Task.FromResult<long?>(null);
        }

        var id = Interlocked.Increment(ref siguiente);
        Emitidas[id] = (nueva, actorSisuId);
        filas[id] = new ApiKeyFila(id, nueva.Cliente, nueva.Descripcion, nueva.Prefijo, ApiKeysHost.Ahora, Correo(actorSisuId), vence, false,
            null, null, null, null, ApiKeyEstados.Activa);
        return Task.FromResult<long?>(id);
    }

    public Task<ApiKeyRevocacionResultado> RevocarAsync(long id, string? motivo, long actorSisuId, CancellationToken cancellationToken)
    {
        Registrar("Revocar");
        if (!filas.TryGetValue(id, out var fila))
        {
            return Task.FromResult(ApiKeyRevocacionResultado.NoEncontrada);
        }

        if (fila.Revocada)
        {
            return Task.FromResult(ApiKeyRevocacionResultado.YaRevocada);
        }

        Revocaciones[id] = (motivo, actorSisuId);
        filas[id] = fila with
        {
            Revocada = true, FechaRevocacion = ApiKeysHost.Ahora, RevocadaPor = Correo(actorSisuId), MotivoRevocacion = motivo, Estado = ApiKeyEstados.Revocada
        };
        return Task.FromResult(ApiKeyRevocacionResultado.Revocada);
    }

    private void Registrar(string llamada)
    {
        Llamadas.Enqueue(llamada);
        if (SinTablas)
        {
            throw new ApiKeysNoInstaladasException(new InvalidOperationException("ORA-00942: table or view does not exist (simulated)"));
        }
    }
}
