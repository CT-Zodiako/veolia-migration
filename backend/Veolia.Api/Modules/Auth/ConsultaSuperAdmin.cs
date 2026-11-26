using System.Globalization;
using System.Text;

namespace Veolia.Api.Modules.Auth;

/// <summary>
/// Shared parsing, LIKE escaping and CSV building of the superadmin-only query screens: access logs
/// (F4 RF-F4-7/8) and audit (F5 RF-F5-10/11). Parameters arrive as text and are parsed after the
/// superadmin guard, so a non-superadmin always gets 403 whatever the query string holds.
/// </summary>
public static class ConsultaSuperAdmin
{
    public const int TamanoPaginaPorDefecto = 10;
    public const int TamanoPaginaMaximo = 100;
    public const string FechaInvalidaMessage = "Las fechas deben tener el formato AAAA-MM-DD";
    public const string RangoInvalidoMessage = "La fecha desde no puede ser posterior a la fecha hasta";
    public const string HastaFueraDeRangoMessage = "La fecha hasta está fuera del rango permitido";
    public const string PaginaInvalidaMessage = "La página debe ser un número mayor o igual a 1";
    public static readonly string TamanoInvalidoMessage = $"El tamaño de página debe estar entre 1 y {TamanoPaginaMaximo}";

    /// <summary>Inclusive day range; <paramref name="hastaExclusivo"/> is the day after "hasta".</summary>
    public static bool TryReadRango(string? desde, string? hasta, out DateTime? desdeFecha, out DateTime? hastaExclusivo, out string error)
    {
        desdeFecha = null;
        hastaExclusivo = null;
        error = string.Empty;

        if (!TryReadFecha(desde, out var fechaDesde) || !TryReadFecha(hasta, out var fechaHasta))
        {
            error = FechaInvalidaMessage;
            return false;
        }

        // T3b (L12): "hasta" is turned into the next day (exclusive bound); the last calendar day has none.
        if (fechaHasta is { } ultimoDia && ultimoDia >= DateTime.MaxValue.Date)
        {
            error = HastaFueraDeRangoMessage;
            return false;
        }

        if (fechaDesde is not null && fechaHasta is not null && fechaDesde > fechaHasta)
        {
            error = RangoInvalidoMessage;
            return false;
        }

        desdeFecha = fechaDesde;
        hastaExclusivo = fechaHasta?.AddDays(1);
        return true;
    }

    public static bool TryReadPaginacion(string? pagina, string? tamanoPagina, out int numeroPagina, out int tamano, out string error)
    {
        error = string.Empty;
        tamano = TamanoPaginaPorDefecto;
        if (!TryReadEntero(pagina, 1, out numeroPagina) || numeroPagina < 1)
        {
            error = PaginaInvalidaMessage;
            return false;
        }

        if (!TryReadEntero(tamanoPagina, TamanoPaginaPorDefecto, out tamano) || tamano < 1 || tamano > TamanoPaginaMaximo)
        {
            error = TamanoInvalidoMessage;
            return false;
        }

        return true;
    }

    public static string? Texto(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Lower-cased "contains" pattern for <c>LOWER(col) LIKE :p ESCAPE '\'</c>.</summary>
    public static string PatronContiene(string value)
    {
        var builder = new StringBuilder("%");
        foreach (var c in value.Trim().ToLowerInvariant())
        {
            if (c is '\\' or '%' or '_')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.Append('%').ToString();
    }

    /// <summary>
    /// CSV for Excel: UTF-8 with BOM, ';' separator, every value quoted, CRLF lines, like the app's other
    /// exports. A value starting with = + - @ (or a tab) would run as a formula in Excel, so it is
    /// prefixed with an apostrophe; line breaks inside a value become spaces.
    /// </summary>
    public static byte[] Csv(IEnumerable<IEnumerable<string?>> lineas)
    {
        var builder = new StringBuilder();
        foreach (var linea in lineas)
        {
            builder.Append(string.Join(';', linea.Select(Celda)));
            builder.Append("\r\n");
        }

        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(builder.ToString())).ToArray();
    }

    public static string Fecha(DateTime fecha) => fecha.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    public static string FechaCsv(DateTime fecha) => fecha.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Celda(string? value)
    {
        var texto = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
        if (texto.Length > 0 && "=+-@\t".Contains(texto[0]))
        {
            texto = "'" + texto;
        }

        return "\"" + texto.Replace("\"", "\"\"") + "\"";
    }

    private static bool TryReadFecha(string? value, out DateTime? fecha)
    {
        fecha = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            fecha = parsed;
            return true;
        }

        return false;
    }

    private static bool TryReadEntero(string? value, int porDefecto, out int numero)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            numero = porDefecto;
            return true;
        }

        return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out numero);
    }
}
