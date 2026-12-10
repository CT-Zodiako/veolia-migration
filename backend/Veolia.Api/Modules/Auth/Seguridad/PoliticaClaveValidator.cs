using System.Text;

namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// The single server-side check of the F2 password policy (RF-F2-5, RF-F2-8), shared by
/// registro, setChangePass and the generator behind resetPass. The frontend mirrors these
/// rules and messages (frontend/src/app/services/politica-clave.service.ts) but the server is
/// the authority. A special character is any character that is not a letter or a digit (D3).
/// odd/tasks/politica-clave-parametrizable.md S2/S3: digits and specials are counted against the configured minimums,
/// one per Unicode code point (T1b: an emoji is 1 special; a lone surrogate reads as U+FFFD, also 1 special).
/// Stored hashes are never re-validated. odd/tasks/politica-clave-parametrizable.md T3 (S6): the password typed at login is
/// checked too (validate-credentials and, T3b, POST login), only to force its change; the hash itself is not touched.
/// </summary>
public static class PoliticaClaveValidator
{
    public const string PrefijoRechazo = "La contraseña no cumple la política de seguridad: ";
    private const string DefinicionEspecial = "(cualquier carácter que no sea letra ni número)";

    public static string ReglaLongitud(int longitudMinima) => $"debe tener al menos {longitudMinima} caracteres";

    public static string ReglaNumeros(int minimo) => minimo == 1
        ? "debe incluir al menos 1 número"
        : $"debe incluir al menos {minimo} números";

    public static string ReglaEspeciales(int minimo) => minimo == 1
        ? $"debe incluir al menos 1 carácter especial {DefinicionEspecial}"
        : $"debe incluir al menos {minimo} caracteres especiales {DefinicionEspecial}";

    /// <summary>D3 default: anything that is not a letter or a digit.</summary>
    public static bool EsEspecial(Rune caracter) => !Rune.IsLetter(caracter) && !Rune.IsDigit(caracter);

    /// <summary>Unmet rules in the fixed order length, numbers, special characters; empty when compliant.</summary>
    public static IReadOnlyList<string> Incumplimientos(string? clave, PoliticaClave politica)
    {
        clave ??= string.Empty;
        var incumplimientos = new List<string>(3);

        if (clave.Length < politica.LongitudMinima)
        {
            incumplimientos.Add(ReglaLongitud(politica.LongitudMinima));
        }

        if (clave.EnumerateRunes().Count(Rune.IsDigit) < politica.MinimoNumeros)
        {
            incumplimientos.Add(ReglaNumeros(politica.MinimoNumeros));
        }

        if (clave.EnumerateRunes().Count(EsEspecial) < politica.MinimoEspeciales)
        {
            incumplimientos.Add(ReglaEspeciales(politica.MinimoEspeciales));
        }

        return incumplimientos;
    }

    /// <summary>Spanish message listing every unmet rule, or null when the password complies.</summary>
    public static string? MensajeRechazo(string? clave, PoliticaClave politica)
        => MensajeRechazo(Incumplimientos(clave, politica));

    public static string? MensajeRechazo(IReadOnlyList<string> incumplimientos)
        => incumplimientos.Count == 0 ? null : PrefijoRechazo + string.Join("; ", incumplimientos) + ".";
}
