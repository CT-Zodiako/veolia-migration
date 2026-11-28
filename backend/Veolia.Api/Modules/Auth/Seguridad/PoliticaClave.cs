namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// F2 Contraseñas seguras (docs/requerimientos-seguridad-accesos.md §4, odd/tasks/seguridad.md S2):
/// password policy configured by the administrator from the "Módulo de Seguridad" screen and
/// stored in AUGE_POLITICACLAVE (Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql).
/// </summary>
public sealed record PoliticaClave(int LongitudMinima, bool ExigirNumeros, bool ExigirEspecial)
{
    /// <summary>RF-F2-2 / regla de negocio: 10 is the default and a system floor the screen cannot lower.</summary>
    public const int LongitudMinimaPiso = 10;

    /// <summary>
    /// Technical ceiling: bcrypt only uses the first 72 bytes of a password, so a longer minimum
    /// would demand characters that never reach the stored hash.
    /// </summary>
    public const int LongitudMinimaTecho = 72;

    /// <summary>Policy applied when the table has no row yet (or does not exist): the doc defaults.</summary>
    public static PoliticaClave PorDefecto { get; } = new(LongitudMinimaPiso, ExigirNumeros: true, ExigirEspecial: true);
}

/// <summary>
/// Result of a policy update: previous and new values plus the acting user. The F5 audit rows
/// (RF-F2-9, odd/tasks/seguridad.md T4) are written by the repository in the same transaction.
/// </summary>
public sealed record PoliticaClaveCambio(PoliticaClave Anterior, PoliticaClave Nueva, long SisuId);
