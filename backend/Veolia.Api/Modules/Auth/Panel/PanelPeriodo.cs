using System.Globalization;

namespace Veolia.Api.Modules.Auth.Panel;

/// <summary>
/// Date math of the superadmin panel (odd/tasks/superadmin-panel.md T2, S2, S3, artboard 03). Dates are the
/// wall-clock values stored in AUGE_LOGACCESO / AUGE_AUDITORIA (SYSTIMESTAMP of the database), shown as is
/// like the Logs de acceso screen; "now" comes from the API clock, which must share the database time zone.
/// </summary>
public static class PanelPeriodo
{
    /// <summary>Longest query period, inclusive days.</summary>
    public const int MaxDias = 92;

    /// <summary>AUGE_LOGACCESO keeps 12 months (D9, F4-T3-LOGACCESO_PURGA.sql).</summary>
    public const int MesesRetencion = 12;

    /// <summary>Calendar heatmap: 53 weeks x 7 days (S3).</summary>
    public const int SemanasCalendario = 53;

    public const string MaxDiasMessage = "El rango máximo es de 92 días";
    public const string FuturoMessage = "La fecha hasta no puede ser posterior a hoy";

    /// <summary>Single-date routes (dia): the message speaks of "la fecha", not "la fecha hasta".</summary>
    public const string FechaFuturaMessage = "La fecha no puede ser posterior a hoy";

    /// <summary>First day still inside the 12-month retention.</summary>
    public static DateTime Retencion(DateTime hoy) => hoy.Date.AddMonths(-MesesRetencion);

    /// <summary>Monday of the week of <paramref name="dia"/> (weeks run Monday to Sunday).</summary>
    public static DateTime InicioSemana(DateTime dia) => dia.Date.AddDays(-(((int)dia.DayOfWeek + 6) % 7));

    /// <summary>The Monday 52 weeks before the current week: the first cell of the 53-week heatmap.</summary>
    public static DateTime InicioCalendario(DateTime hoy) => InicioSemana(hoy).AddDays(-7 * (SemanasCalendario - 1));

    /// <summary>
    /// The previous comparable range: the equal-length period right before, or for "today only" the same
    /// weekday of last week up to the current time (artboard 03). Null when it would start before retention.
    /// </summary>
    public static PanelRango? Anterior(DateTime desde, DateTime hasta, DateTime ahora)
    {
        var hoy = ahora.Date;
        PanelRango rango;
        if (desde.Date == hoy && hasta.Date == hoy)
        {
            var semanaPasada = hoy.AddDays(-7);
            rango = new PanelRango(semanaPasada, semanaPasada + ahora.TimeOfDay);
        }
        else
        {
            var dias = (hasta.Date - desde.Date).Days + 1;
            rango = new PanelRango(desde.Date.AddDays(-dias), desde.Date);
        }

        return rango.Desde < Retencion(hoy) ? null : rango;
    }

    public static PanelRangosResumen Rangos(PanelConsulta consulta, DateTime ahora)
    {
        var hoy = ahora.Date;
        var manana = hoy.AddDays(1);
        return new PanelRangosResumen(
            consulta.Rango,
            Anterior(consulta.Desde, consulta.Hasta, ahora),
            new PanelRango(hoy, manana),
            new PanelRango(hoy.AddDays(-6), manana));
    }

    /// <summary>Rounded percent change; null when there is no previous figure or it is 0.</summary>
    public static int? Variacion(long actual, long? anterior)
        => anterior is null or 0
            ? null
            : (int)Math.Round((actual - anterior.Value) * 100m / anterior.Value, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Inclusive days must be in order (desde not after hasta), inside the retention, not after today, and at
    /// most <see cref="MaxDias"/>.
    /// </summary>
    public static bool TryValidarDias(DateTime desde, DateTime hasta, DateTime hoy, out string error)
    {
        if (desde.Date > hasta.Date)
        {
            error = ConsultaSuperAdmin.RangoInvalidoMessage;
            return false;
        }

        if (!TryValidarDentroDeRetencion(desde, hasta, hoy, FuturoMessage, out error))
        {
            return false;
        }

        if ((hasta.Date - desde.Date).Days + 1 > MaxDias)
        {
            error = MaxDiasMessage;
            return false;
        }

        return true;
    }

    /// <summary>One day (dia route): inside the retention and not after today.</summary>
    public static bool TryValidarDia(DateTime dia, DateTime hoy, out string error)
        => TryValidarDentroDeRetencion(dia, dia, hoy, FechaFuturaMessage, out error);

    private static bool TryValidarDentroDeRetencion(DateTime desde, DateTime hasta, DateTime hoy, string futuroMessage, out string error)
    {
        error = string.Empty;
        var retencion = Retencion(hoy);
        if (desde.Date < retencion)
        {
            error = RetencionMessage(retencion);
            return false;
        }

        if (hasta.Date > hoy.Date)
        {
            error = futuroMessage;
            return false;
        }

        return true;
    }

    public static string RetencionMessage(DateTime retencion)
        => "El registro de accesos guarda 12 meses: elija una fecha desde el " + retencion.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
