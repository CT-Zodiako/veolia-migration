using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// Short-lived single-purpose tokens (odd/tasks/doble-factor.md T4, S7): HS256 like the session token
/// (<see cref="AuthJwt"/>) but never interchangeable with it, in two independent ways:
/// <list type="bullet">
/// <item>the HMAC key is derived per purpose from <c>Auth:JwtSecret</c> (HMAC-SHA256 of the purpose label), so a
/// purpose token never carries a valid session signature and a session token never validates as a purpose token,
/// nor does a token of one purpose validate as another;</item>
/// <item>the payload carries a <see cref="Claim"/> claim and no <c>SISU_ID</c>/<c>idSistema</c> (the user is
/// <c>sub</c>), and <see cref="AuthJwtParityMiddleware"/> rejects any token with that claim.</item>
/// </list>
/// A token is valid only with the matching signature, the expected purpose and an <c>exp</c> still in the future.
/// </summary>
public static class AuthJwtProposito
{
    public const string Claim = "proposito";

    private const string EtiquetaClave = "veolia:auth:proposito:v1:";

    /// <summary>Signed token with <paramref name="claims"/> plus <c>proposito</c>, <c>iat</c> and <c>exp</c>.</summary>
    public static string Emitir(string secret, string proposito, IReadOnlyDictionary<string, object> claims, DateTimeOffset emitido, TimeSpan vigencia)
    {
        var payload = new Dictionary<string, object>(claims)
        {
            [Claim] = proposito,
            ["iat"] = emitido.ToUnixTimeSeconds(),
            ["exp"] = emitido.Add(vigencia).ToUnixTimeSeconds()
        };

        var header = AuthJwt.EncodeBase64Url(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var cuerpo = AuthJwt.EncodeBase64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        var mensaje = $"{header}.{cuerpo}";
        return $"{mensaje}.{Firmar(secret, proposito, mensaje)}";
    }

    /// <summary>The payload when the token is signed for <paramref name="proposito"/>, has that purpose and is live; otherwise null.</summary>
    public static JsonElement? Leer(string? token, string secret, string proposito, DateTimeOffset ahora)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var partes = token.Split('.');
        if (partes.Length != 3)
        {
            return null;
        }

        var esperada = Encoding.UTF8.GetBytes(Firmar(secret, proposito, $"{partes[0]}.{partes[1]}"));
        if (!CryptographicOperations.FixedTimeEquals(esperada, Encoding.UTF8.GetBytes(partes[2])))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(AuthJwt.DecodeBase64Url(partes[1]));
            var raiz = doc.RootElement;
            if (raiz.ValueKind != JsonValueKind.Object
                || !raiz.TryGetProperty(Claim, out var claim) || claim.ValueKind != JsonValueKind.String || claim.GetString() != proposito
                || !raiz.TryGetProperty("exp", out var exp) || exp.ValueKind != JsonValueKind.Number || !exp.TryGetInt64(out var expSegundos)
                || ahora.ToUnixTimeSeconds() >= expSegundos)
            {
                return null;
            }

            return raiz.Clone();
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>True when the (unverified) payload carries a purpose claim: such a token is never a session token.</summary>
    public static bool TieneProposito(string token)
    {
        var partes = token.Split('.');
        if (partes.Length != 3)
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(AuthJwt.DecodeBase64Url(partes[1]));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(Claim, out _);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return false;
        }
    }

    private static string Firmar(string secret, string proposito, string mensaje)
    {
        var clave = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(EtiquetaClave + proposito));
        try
        {
            return AuthJwt.EncodeBase64Url(HMACSHA256.HashData(clave, Encoding.UTF8.GetBytes(mensaje)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clave);
        }
    }
}
