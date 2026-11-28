namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// The single server-side check of the F2 password policy (RF-F2-5, RF-F2-8), shared by
/// registro, setChangePass and the generator behind resetPass. The frontend mirrors these
/// rules and messages (frontend/src/app/services/politica-clave.service.ts) but the server is
/// the authority. A special character is any character that is not a letter or a digit (D3).
/// Only new passwords are checked: login and existing hashes are never validated against it.
/// </summary>
public static class PoliticaClaveValidator
{
    public const string PrefijoRechazo = "La contraseña no cumple la política de seguridad: ";
    public const string ReglaNumero = "debe incluir al menos un número";
    public const string ReglaEspecial = "debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número)";

    public static string ReglaLongitud(int longitudMinima) => $"debe tener al menos {longitudMinima} caracteres";

    /// <summary>D3 default: anything that is not a letter or a digit.</summary>
    public static bool EsEspecial(char caracter) => !char.IsLetter(caracter) && !char.IsDigit(caracter);

    /// <summary>Unmet rules in the fixed order length, number, special character; empty when compliant.</summary>
    public static IReadOnlyList<string> Incumplimientos(string? clave, PoliticaClave politica)
    {
        clave ??= string.Empty;
        var incumplimientos = new List<string>(3);

        if (clave.Length < politica.LongitudMinima)
        {
            incumplimientos.Add(ReglaLongitud(politica.LongitudMinima));
        }

        if (politica.ExigirNumeros && !clave.Any(char.IsDigit))
        {
            incumplimientos.Add(ReglaNumero);
        }

        if (politica.ExigirEspecial && !clave.Any(EsEspecial))
        {
            incumplimientos.Add(ReglaEspecial);
        }

        return incumplimientos;
    }

    /// <summary>Spanish message listing every unmet rule, or null when the password complies.</summary>
    public static string? MensajeRechazo(string? clave, PoliticaClave politica)
        => MensajeRechazo(Incumplimientos(clave, politica));

    public static string? MensajeRechazo(IReadOnlyList<string> incumplimientos)
        => incumplimientos.Count == 0 ? null : PrefijoRechazo + string.Join("; ", incumplimientos) + ".";
}
