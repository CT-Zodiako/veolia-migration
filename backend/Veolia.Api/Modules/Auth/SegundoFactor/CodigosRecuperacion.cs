using System.Security.Cryptography;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>
/// One-time recovery codes (RF-F3-3, RF-F3-6, S7): 10 codes XXXX-XXXX from an alphabet without look-alike
/// characters (no 0/O, 1/I/L), stored only as bcrypt hashes (work factor 10) of the normalized form.
/// </summary>
public static class CodigosRecuperacion
{
    public const int Cantidad = 10;
    public const string Alfabeto = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    public const int FactorTrabajoBcrypt = 10;
    private const int Mitad = 4;

    /// <summary>Distinct plain codes, shown to the user only once.</summary>
    public static IReadOnlyList<string> Generar()
    {
        var codigos = new HashSet<string>(StringComparer.Ordinal);
        while (codigos.Count < Cantidad)
        {
            var normalizado = RandomNumberGenerator.GetString(Alfabeto, Mitad * 2);
            codigos.Add(normalizado[..Mitad] + "-" + normalizado[Mitad..]);
        }

        return codigos.ToList();
    }

    /// <summary>Upper case without spaces or hyphens; anything but 8 characters of the alphabet is null.</summary>
    public static string? Normalizar(string? codigo)
    {
        if (codigo is null)
        {
            return null;
        }

        var limpio = new string(codigo.Where(c => c != '-' && !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant).ToArray());
        return limpio.Length == Mitad * 2 && limpio.All(c => Alfabeto.Contains(c, StringComparison.Ordinal)) ? limpio : null;
    }

    public static string Hash(string codigo)
        => BCrypt.Net.BCrypt.HashPassword(Normalizar(codigo) ?? throw new ArgumentException("Invalid recovery code format.", nameof(codigo)), workFactor: FactorTrabajoBcrypt);

    /// <summary>
    /// bcrypt check of a normalized code. A null, empty or otherwise malformed stored hash (bad version, rounds, salt
    /// length or characters) is a mismatch, never an exception: BCrypt.Net reports those as SaltParseException,
    /// ArgumentException (null, empty, out of range), FormatException or IndexOutOfRangeException.
    /// </summary>
    public static bool Verificar(string normalizado, string hash)
    {
        if (string.IsNullOrEmpty(normalizado) || string.IsNullOrWhiteSpace(hash))
        {
            return false;
        }

        try
        {
            return BCrypt.Net.BCrypt.Verify(normalizado, hash);
        }
        catch (Exception ex) when (ex is BCrypt.Net.SaltParseException or BCrypt.Net.HashInformationException or ArgumentException
            or FormatException or IndexOutOfRangeException or OverflowException)
        {
            return false;
        }
    }
}
