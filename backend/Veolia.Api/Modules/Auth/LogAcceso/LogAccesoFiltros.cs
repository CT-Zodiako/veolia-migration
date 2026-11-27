using System.Globalization;
using Dapper;

namespace Veolia.Api.Modules.Auth.LogAcceso;

/// <summary>"Tipo de usuario" filter of the superadmin panel and the access list (superadmin-panel S5).</summary>
public static class TiposUsuario
{
    public const string Todos = "todos";
    public const string SuperAdmin = "superadmin";
    public const string Normal = "normal";
}

/// <summary>
/// Filters shared by the access list (logsAcceso), the audit list (hours only) and the superadmin panel
/// (odd/tasks/superadmin-panel.md T2, S5): hour range, system and user type. Values are parsed from text
/// after the superadmin guard and always reach SQL as bind variables; the SQL text only holds constants.
/// </summary>
public static class LogAccesoFiltros
{
    public const int HoraMinima = 0;
    public const int HoraMaxima = 23;

    public const string HoraInvalidaMessage = "Las horas deben ser números entre 0 y 23";
    public const string HorasInvertidasMessage = "La hora inicial debe ser anterior o igual a la hora final";
    public const string SistemaInvalidoMessage = "El sistema debe ser un número entero positivo";
    public const string TipoUsuarioInvalidoMessage = "El tipo de usuario debe ser todos, superadmin o normal";

    /// <summary>
    /// A login is a superadmin's when the event was flagged (successful superadmin login, RF-F6-7) or the
    /// user currently has the superadmin flag (failed attempts and logouts are stored with flag 0).
    /// </summary>
    public const string EsSuperAdminSql =
        "(LOAC_SUPERADMIN = 1 OR EXISTS (SELECT 1 FROM AUGE_SISUSUARIO su WHERE su.SISU_ID = LOAC_SISU_ID AND su.SISU_SUPERADMIN = 1))";

    /// <summary>
    /// Hour range (0-23, inclusive). A missing bound takes 0 or 23; the full day 0-23 is no filter, so both
    /// come back null.
    /// </summary>
    public static bool TryReadHoras(string? desde, string? hasta, out int? horaDesde, out int? horaHasta, out string error)
    {
        horaDesde = null;
        horaHasta = null;
        error = string.Empty;

        if (!TryReadHora(desde, HoraMinima, out var inicio) || !TryReadHora(hasta, HoraMaxima, out var fin))
        {
            error = HoraInvalidaMessage;
            return false;
        }

        if (inicio > fin)
        {
            error = HorasInvertidasMessage;
            return false;
        }

        if (inicio != HoraMinima || fin != HoraMaxima)
        {
            horaDesde = inicio;
            horaHasta = fin;
        }

        return true;
    }

    /// <summary>SIST_ID of AUGE_SISTEMA; empty means every system.</summary>
    public static bool TryReadSistema(string? value, out int? sistema, out string error)
    {
        sistema = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            sistema = id;
            return true;
        }

        error = SistemaInvalidoMessage;
        return false;
    }

    /// <summary>todos | superadmin | normal (case-insensitive); "todos" and empty come back null (no filter).</summary>
    public static bool TryReadTipoUsuario(string? value, out string? tipoUsuario, out string error)
    {
        tipoUsuario = null;
        error = string.Empty;
        var texto = string.IsNullOrWhiteSpace(value) ? TiposUsuario.Todos : value.Trim().ToLowerInvariant();
        switch (texto)
        {
            case TiposUsuario.Todos:
                return true;
            case TiposUsuario.SuperAdmin:
            case TiposUsuario.Normal:
                tipoUsuario = texto;
                return true;
            default:
                error = TipoUsuarioInvalidoMessage;
                return false;
        }
    }

    /// <summary>
    /// Adds the AUGE_LOGACCESO conditions for the filters present (unqualified LOAC_ columns), each with a
    /// bind variable: hours by EXTRACT(HOUR ...) on the stored wall-clock timestamp, system by LOAC_SIST_ID
    /// and user type by <see cref="EsSuperAdminSql"/>.
    /// </summary>
    public static void AgregarCondiciones(ICollection<string> conditions, DynamicParameters parameters,
        int? horaDesde, int? horaHasta, int? sistema, string? tipoUsuario)
    {
        AgregarHoras(conditions, parameters, "LOAC_FECHA", horaDesde, horaHasta);

        if (sistema is { } idSistema)
        {
            conditions.Add("LOAC_SIST_ID = :sistema");
            parameters.Add("sistema", idSistema);
        }

        if (tipoUsuario == TiposUsuario.SuperAdmin)
        {
            conditions.Add(EsSuperAdminSql);
        }
        else if (tipoUsuario == TiposUsuario.Normal)
        {
            conditions.Add("NOT " + EsSuperAdminSql);
        }
    }

    /// <summary>Hour range condition on a TIMESTAMP column (AUGE_LOGACCESO or AUGE_AUDITORIA).</summary>
    public static void AgregarHoras(ICollection<string> conditions, DynamicParameters parameters, string columnaFecha, int? horaDesde, int? horaHasta)
    {
        if (horaDesde is null && horaHasta is null)
        {
            return;
        }

        conditions.Add("EXTRACT(HOUR FROM " + columnaFecha + ") BETWEEN :horaDesde AND :horaHasta");
        parameters.Add("horaDesde", horaDesde ?? HoraMinima);
        parameters.Add("horaHasta", horaHasta ?? HoraMaxima);
    }

    private static bool TryReadHora(string? value, int porDefecto, out int hora)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            hora = porDefecto;
            return true;
        }

        return int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out hora)
            && hora is >= HoraMinima and <= HoraMaxima;
    }
}
