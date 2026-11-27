using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>
/// TOTP (RFC 6238 over RFC 4226 HOTP) with the parameters of odd/tasks/doble-factor.md S1: HMAC-SHA-1,
/// 6 digits, 30-second steps; tolerance of ±1 step (S7, D6). In-house on purpose: the algorithm is a dozen
/// lines over <see cref="HMACSHA1"/>, it is pinned by the RFC 6238 SHA-1 test vectors, and it avoids a new
/// package dependency. Nothing here logs or returns the secret.
/// </summary>
public static class Totp
{
    public const int Digitos = 6;
    public const int PeriodoSegundos = 30;
    public const int VentanaPasos = 1;
    public const string Algoritmo = "SHA1";

    /// <summary>Time step of an instant: Unix seconds / 30 (UTC, independent of the server time zone).</summary>
    public static long Paso(DateTimeOffset instante) => instante.ToUnixTimeSeconds() / PeriodoSegundos;

    /// <summary>RFC 4226 §5.3 dynamic truncation of HMAC-SHA-1(secret, step), left-padded to <paramref name="digitos"/>.</summary>
    public static string Generar(ReadOnlySpan<byte> secreto, long paso, int digitos = Digitos)
    {
        Span<byte> contador = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(contador, paso);
        Span<byte> hmac = stackalloc byte[HMACSHA1.HashSizeInBytes];
        HMACSHA1.HashData(secreto, contador, hmac);

        var desplazamiento = hmac[^1] & 0x0F;
        var binario = (BinaryPrimitives.ReadInt32BigEndian(hmac.Slice(desplazamiento, 4)) & 0x7FFFFFFF);
        var modulo = 1;
        for (var i = 0; i < digitos; i++)
        {
            modulo *= 10;
        }

        return (binario % modulo).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digitos, '0');
    }

    /// <summary>
    /// Checks <paramref name="codigo"/> against the steps <paramref name="pasoActual"/> ±1. Every candidate is
    /// computed and compared in constant time (no early exit). A match on a step greater than
    /// <paramref name="ultimoPaso"/> is accepted (the highest one); a match only on steps already used is a
    /// replay (RF-F3-11).
    /// </summary>
    public static TotpVerificacion Verificar(ReadOnlySpan<byte> secreto, string? codigo, long pasoActual, long? ultimoPaso)
    {
        var normalizado = Normalizar(codigo);
        // Same work for malformed input: compare against a value that can never match.
        var entrada = Encoding.ASCII.GetBytes(normalizado ?? new string('x', Digitos));

        long? aceptado = null;
        var repetido = false;
        for (var paso = pasoActual - VentanaPasos; paso <= pasoActual + VentanaPasos; paso++)
        {
            var esperado = Encoding.ASCII.GetBytes(Generar(secreto, paso));
            var coincide = CryptographicOperations.FixedTimeEquals(esperado, entrada) & normalizado is not null;
            if (coincide && (ultimoPaso is null || paso > ultimoPaso.Value))
            {
                aceptado = paso;
            }
            else if (coincide)
            {
                repetido = true;
            }
        }

        return aceptado is { } valido
            ? TotpVerificacion.Valido(valido)
            : repetido ? TotpVerificacion.Repetido : TotpVerificacion.Invalido;
    }

    /// <summary>Removes spaces (apps show "123 456"); anything but exactly 6 ASCII digits is null.</summary>
    internal static string? Normalizar(string? codigo)
    {
        if (codigo is null)
        {
            return null;
        }

        var limpio = new string(codigo.Where(c => !char.IsWhiteSpace(c)).ToArray());
        return limpio.Length == Digitos && limpio.All(char.IsAsciiDigit) ? limpio : null;
    }

    /// <summary>
    /// Key URI for authenticator apps (S1): otpauth://totp/Veolia:{correo}?secret=…&amp;issuer=Veolia&amp;algorithm=SHA1&amp;digits=6&amp;period=30.
    /// The e-mail is percent-encoded except '@' (valid in a URI path), so it reads as typed.
    /// </summary>
    public static string OtpauthUri(string correo, string secretoBase32)
    {
        var etiqueta = Uri.EscapeDataString(correo.Trim()).Replace("%40", "@", StringComparison.Ordinal);
        return $"otpauth://totp/{Emisor}:{etiqueta}?secret={secretoBase32}&issuer={Emisor}&algorithm={Algoritmo}&digits={Digitos}&period={PeriodoSegundos}";
    }

    public const string Emisor = "Veolia";
}

/// <summary>Outcome of one TOTP check: accepted step, replay of a used step, or no match.</summary>
public readonly record struct TotpVerificacion(TotpEstado Estado, long Paso)
{
    public static TotpVerificacion Valido(long paso) => new(TotpEstado.Valido, paso);
    public static readonly TotpVerificacion Repetido = new(TotpEstado.Repetido, 0);
    public static readonly TotpVerificacion Invalido = new(TotpEstado.Invalido, 0);
}

public enum TotpEstado
{
    Invalido,
    Valido,
    Repetido
}

/// <summary>RFC 4648 Base32 (alphabet A–Z 2–7, no padding), as authenticator apps expect the secret.</summary>
public static class Base32
{
    private const string Alfabeto = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Codificar(ReadOnlySpan<byte> datos)
    {
        var resultado = new StringBuilder((datos.Length * 8 + 4) / 5);
        var buffer = 0;
        var bits = 0;
        foreach (var b in datos)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                resultado.Append(Alfabeto[(buffer >> (bits - 5)) & 0x1F]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            resultado.Append(Alfabeto[(buffer << (5 - bits)) & 0x1F]);
        }

        return resultado.ToString();
    }
}
