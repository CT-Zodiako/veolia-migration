using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>
/// Encryption key of the TOTP secrets (S7): 32 random bytes in base64 from configuration
/// (<c>SegundoFactor:ClaveCifrado</c>, usually the <c>SegundoFactor__ClaveCifrado</c> environment variable or
/// a secret store on the server), never from a committed appsettings value. There is no fallback: without a
/// valid key the API does not start (same rule as <see cref="Veolia.Api.Infrastructure.Auth.AuthJwtSecret"/>).
/// The key is never logged or echoed in an error.
/// </summary>
public static class SegundoFactorClave
{
    public const string ConfigurationKey = "SegundoFactor:ClaveCifrado";
    public const int Bytes = 32;

    public const string InvalidKeyMessage =
        "SegundoFactor:ClaveCifrado is not configured or is not a base64 value of exactly 32 bytes. Set the SegundoFactor__ClaveCifrado environment variable (a random 32-byte key in base64, for example the output of `openssl rand -base64 32`) before starting the API; never commit it to appsettings.";

    /// <summary>Called at startup so a missing key stops the API instead of failing the first enrolment.</summary>
    public static void EnsureConfigured(IConfiguration configuration) => CryptographicOperations.ZeroMemory(Read(configuration));

    public static byte[] Read(IConfiguration configuration)
    {
        var valor = configuration[ConfigurationKey]?.Trim();
        if (string.IsNullOrEmpty(valor))
        {
            throw new InvalidOperationException(InvalidKeyMessage);
        }

        var clave = new byte[Bytes + 3];
        if (!Convert.TryFromBase64String(valor, clave, out var escritos) || escritos != Bytes)
        {
            CryptographicOperations.ZeroMemory(clave);
            throw new InvalidOperationException(InvalidKeyMessage);
        }

        var resultado = clave[..Bytes];
        CryptographicOperations.ZeroMemory(clave);
        return resultado;
    }
}

/// <summary>
/// AES-256-GCM for AUGE_SEGUNDOFACTOR.SEFA_SECRETO (S7: encrypted, never hashed or in clear). Stored value:
/// <c>v1:</c> + base64(nonce[12] | ciphertext | tag[16]) with a random nonce per encryption. The user id is
/// authenticated data, so a secret copied to another user's row does not decrypt. Tampering, a wrong key or
/// an unknown format throws <see cref="CryptographicException"/> without echoing the stored value.
/// </summary>
public sealed class SegundoFactorCifrado
{
    public const string Prefijo = "v1:";
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly byte[] clave;

    public SegundoFactorCifrado(byte[] clave)
    {
        ArgumentNullException.ThrowIfNull(clave);
        if (clave.Length != SegundoFactorClave.Bytes)
        {
            throw new ArgumentException("The second-factor key must be exactly 32 bytes.", nameof(clave));
        }

        this.clave = clave.ToArray();
    }

    /// <summary>Encrypts a TOTP secret; an empty one is refused (it would store a value <see cref="Descifrar"/> rejects).</summary>
    public string Cifrar(ReadOnlySpan<byte> secreto, long sisuId)
    {
        if (secreto.IsEmpty)
        {
            throw new ArgumentException("The second-factor secret cannot be empty.", nameof(secreto));
        }

        var datos = new byte[NonceBytes + secreto.Length + TagBytes];
        var nonce = datos.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(clave, TagBytes);
        aes.Encrypt(nonce, secreto, datos.AsSpan(NonceBytes, secreto.Length), datos.AsSpan(NonceBytes + secreto.Length), DatosAsociados(sisuId));
        return Prefijo + Convert.ToBase64String(datos);
    }

    public byte[] Descifrar(string almacenado, long sisuId)
    {
        if (almacenado is null || !almacenado.StartsWith(Prefijo, StringComparison.Ordinal))
        {
            throw new CryptographicException("The stored second-factor secret has an unknown format version.");
        }

        byte[] datos;
        try
        {
            datos = Convert.FromBase64String(almacenado[Prefijo.Length..]);
        }
        catch (FormatException)
        {
            throw new CryptographicException("The stored second-factor secret is not valid base64.");
        }

        if (datos.Length <= NonceBytes + TagBytes)
        {
            throw new CryptographicException("The stored second-factor secret is too short.");
        }

        var largo = datos.Length - NonceBytes - TagBytes;
        var secreto = new byte[largo];
        using var aes = new AesGcm(clave, TagBytes);
        aes.Decrypt(datos.AsSpan(0, NonceBytes), datos.AsSpan(NonceBytes, largo), datos.AsSpan(NonceBytes + largo), secreto, DatosAsociados(sisuId));
        return secreto;
    }

    // "AUGE_SEGUNDOFACTOR" + SISU_ID (big-endian): binds the ciphertext to its row.
    private static byte[] DatosAsociados(long sisuId)
    {
        var prefijo = "AUGE_SEGUNDOFACTOR"u8;
        var datos = new byte[prefijo.Length + 8];
        prefijo.CopyTo(datos);
        BinaryPrimitives.WriteInt64BigEndian(datos.AsSpan(prefijo.Length), sisuId);
        return datos;
    }
}
