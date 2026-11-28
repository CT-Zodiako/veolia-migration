using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Veolia.Api.Modules.Auth.ApiKeys;

/// <summary>A freshly generated key. <see cref="ToString"/> never prints the key or its hash.</summary>
public sealed record ApiKeyGenerada(string Llave, string Hash, string Prefijo)
{
    public override string ToString() => $"ApiKeyGenerada {{ Prefijo = {Prefijo} }}";
}

/// <summary>
/// odd/tasks/apikeys.md S5, S9: same key format as APItarifasOCI's tools/new-api-key.cs — <c>ato_</c> + base64url
/// without padding of 32 bytes from the OS CSPRNG (43 characters, 256 bits). Stored: the uppercase hex SHA-256 of the
/// UTF-8 key (what APItarifasOCI compares in constant time) and its first 12 characters as a visible prefix.
/// </summary>
public static class ApiKeyGenerador
{
    public const string PrefijoFormato = "ato_";
    public const int BytesAleatorios = 32;
    public const int LargoPrefijo = 12;

    public static ApiKeyGenerada Generar()
    {
        var llave = PrefijoFormato + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(BytesAleatorios));
        return new ApiKeyGenerada(llave, Hash(llave), llave[..LargoPrefijo]);
    }

    public static string Hash(string llave) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(llave)));
}
