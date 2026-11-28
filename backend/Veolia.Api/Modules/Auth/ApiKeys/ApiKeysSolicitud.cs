using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Veolia.Api.Modules.Auth.ApiKeys;

/// <summary>
/// odd/tasks/apikeys.md S3, S9: request checks of the keys screen, before anything is generated or written. Text is
/// trimmed (empty optional text = null) and measured in UTF-8 bytes, the unit of the VARCHAR2 columns (like the roles
/// screen: a letter with an accent counts as 2).
/// Expiry (S3: none, 90 days, 1 year or a date; the screen sends the chosen day): null/empty = no expiry, otherwise an
/// ISO date <c>AAAA-MM-DD</c>. S9 amended (L9): the API reads no clock — the database writes the last second of that day
/// (<c>TRUNC(:venceDia) + 1 - 1/86400</c>) and refuses it unless it is later than
/// <c>CAST(SYSTIMESTAMP AS TIMESTAMP)</c>, so "today" is accepted while the day lasts on the database server. The API
/// does not derive 90 días / 1 año itself.
/// </summary>
public static partial class ApiKeysSolicitud
{
    public const int ClienteMax = 100;
    public const int DescripcionMax = 400;
    public const int MotivoMax = 400;

    // Oracle DATE ends at 9999-12-31: that day has no "next day" for TRUNC(:venceDia) + 1.
    private static readonly DateTime UltimoDia = new(9999, 12, 30);

    /// <summary>Last second of the chosen day, the same value as <c>TRUNC(:venceDia) + 1 - 1/86400</c> (no clock).</summary>
    public static DateTime FinDelDia(DateTime dia) => dia.Date.AddDays(1).AddSeconds(-1);

    public static bool TryLeerEmision(ApiKeyEmitirRequest? request, out (string Cliente, string? Descripcion, DateTime? VenceDia) datos, out string error)
    {
        datos = default;
        var cliente = Texto(request?.Cliente);
        if (cliente is null)
        {
            error = ApiKeysMensajes.ClienteObligatorio;
            return false;
        }

        if (Encoding.UTF8.GetByteCount(cliente) > ClienteMax)
        {
            error = ApiKeysMensajes.ClienteLargo;
            return false;
        }

        var descripcion = Texto(request?.Descripcion);
        if (descripcion is not null && Encoding.UTF8.GetByteCount(descripcion) > DescripcionMax)
        {
            error = ApiKeysMensajes.DescripcionLarga;
            return false;
        }

        if (!TryLeerVenceDia(request?.Vence, out var venceDia))
        {
            error = ApiKeysMensajes.VenceFormato;
            return false;
        }

        error = string.Empty;
        datos = (cliente, descripcion, venceDia);
        return true;
    }

    public static bool TryLeerMotivo(ApiKeyRevocarRequest? request, out string? motivo, out string error)
    {
        error = string.Empty;
        motivo = Texto(request?.Motivo);
        if (motivo is not null && Encoding.UTF8.GetByteCount(motivo) > MotivoMax)
        {
            error = ApiKeysMensajes.MotivoLargo;
            return false;
        }

        return true;
    }

    /// <summary>Route id as text (read after the superadmin guard): anything but a positive number is an unknown key.</summary>
    public static bool TryLeerId(string? id, out long valor)
        => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out valor) && valor > 0;

    private static bool TryLeerVenceDia(string? texto, out DateTime? dia)
    {
        dia = null;
        var valor = Texto(texto);
        if (valor is null)
        {
            return true;
        }

        if (!SoloFecha().IsMatch(valor)
            || !DateTime.TryParseExact(valor, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha)
            || fecha > UltimoDia)
        {
            return false;
        }

        dia = fecha.Date;
        return true;
    }

    private static string? Texto(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex SoloFecha();
}
