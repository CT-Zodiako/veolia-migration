namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// F2 Contraseñas seguras (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2):
/// password policy configured by the superadmin from the "Módulo de Seguridad" screen and stored in
/// AUGE_POLITICACLAVE (Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql + F9-T1-POLITICACLAVE_CANTIDADES.sql).
/// odd/tasks/politica-clave-parametrizable.md S1-S4: minimum length, minimum digits and minimum special characters
/// (0 = none required) and the failed attempts before the account is locked (stored here; enforced at login by T2).
/// </summary>
public sealed record PoliticaClave(int LongitudMinima, int MinimoNumeros, int MinimoEspeciales, int IntentosBloqueo)
{
    /// <summary>RF-F2-2 / S7: system floor the screen cannot lower.</summary>
    public const int LongitudMinimaPiso = 10;

    /// <summary>
    /// Technical ceiling: bcrypt only uses the first 72 bytes of a password, so a longer minimum
    /// would demand characters that never reach the stored hash.
    /// </summary>
    public const int LongitudMinimaTecho = 72;

    /// <summary>S7: failed attempts before the lockout, between 1 and 10.</summary>
    public const int IntentosBloqueoMinimo = 1;

    public const int IntentosBloqueoMaximo = 10;

    /// <summary>
    /// S1-S4 defaults (15 characters, 3 digits, 3 specials, 3 attempts), also applied when the table, its row or the
    /// F9 columns are missing.
    /// </summary>
    public static PoliticaClave PorDefecto { get; } = new(15, MinimoNumeros: 3, MinimoEspeciales: 3, IntentosBloqueo: 3);

    /// <summary>
    /// odd/tasks/politica-clave-parametrizable.md T3 (L9): the most lenient policy the S7 limits allow (10 characters, no
    /// digits or specials required, 10 attempts). The login applies it when the stored policy cannot be read, so an outage
    /// never locks an account earlier, nor forces a password change, that any configured policy would not
    /// (<see cref="PoliticaClaveLectura"/>).
    /// </summary>
    public static PoliticaClave MasPermisiva { get; } = new(LongitudMinimaPiso, MinimoNumeros: 0, MinimoEspeciales: 0, IntentosBloqueo: IntentosBloqueoMaximo);
}

/// <summary>
/// Result of a policy update: previous and new values plus the acting user. The F5 audit rows
/// (RF-F2-9, odd/tasks/seguridad.md T4) are written by the repository in the same transaction.
/// </summary>
public sealed record PoliticaClaveCambio(PoliticaClave Anterior, PoliticaClave Nueva, long SisuId);
