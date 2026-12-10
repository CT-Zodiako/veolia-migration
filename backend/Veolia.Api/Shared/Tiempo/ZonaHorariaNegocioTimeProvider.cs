namespace Veolia.Api.Infrastructure.Tiempo;

/// <summary>
/// odd/tasks/zona-horaria-api.md T1 (S2): the API's local wall clock in the business time zone. Oracle stamps
/// events with SYSTIMESTAMP in America/Bogota, but the production IIS runs in UTC; every
/// <see cref="TimeProvider.GetLocalNow"/> user (panel "generado", "Hoy", periods, second-factor dates) must
/// read Bogotá, never the server's OS zone. UTC time, timestamps and timers come from the system clock
/// unchanged (TOTP, presence, token expiry).
/// <para>
/// Setting <c>ZonaHoraria:Id</c> (environment variable <c>ZonaHoraria__Id</c>), default <c>America/Bogota</c>.
/// When the default IANA id is not available on the server (Windows without ICU) the Windows id
/// <c>SA Pacific Standard Time</c> is used. Any other unknown id stops the API at startup
/// (<see cref="EnsureConfigured"/>).
/// </para>
/// </summary>
public sealed class ZonaHorariaNegocioTimeProvider(TimeProvider sistema, TimeZoneInfo zona) : TimeProvider
{
    public const string ClaveConfiguracion = "ZonaHoraria:Id";
    public const string ZonaPorDefecto = "America/Bogota";
    public const string ZonaPorDefectoWindows = "SA Pacific Standard Time";

    public override TimeZoneInfo LocalTimeZone => zona;

    public override DateTimeOffset GetUtcNow() => sistema.GetUtcNow();

    public override long GetTimestamp() => sistema.GetTimestamp();

    public override long TimestampFrequency => sistema.TimestampFrequency;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        => sistema.CreateTimer(callback, state, dueTime, period);

    /// <summary>The business clock over <paramref name="sistema"/>, in the configured zone.</summary>
    public static ZonaHorariaNegocioTimeProvider Crear(IConfiguration configuration, TimeProvider sistema)
        => new(sistema, Zona(configuration[ClaveConfiguracion], TimeZoneInfo.FindSystemTimeZoneById));

    /// <summary>Fail fast: throws at startup when the configured zone is unknown on this server.</summary>
    public static void EnsureConfigured(IConfiguration configuration)
        => Zona(configuration[ClaveConfiguracion], TimeZoneInfo.FindSystemTimeZoneById);

    /// <summary>
    /// The zone for <paramref name="id"/> (blank = <see cref="ZonaPorDefecto"/>) found with <paramref name="buscar"/>;
    /// the default falls back to <see cref="ZonaPorDefectoWindows"/>.
    /// </summary>
    public static TimeZoneInfo Zona(string? id, Func<string, TimeZoneInfo> buscar)
    {
        var configurada = string.IsNullOrWhiteSpace(id) ? ZonaPorDefecto : id.Trim();
        string[] candidatas = string.Equals(configurada, ZonaPorDefecto, StringComparison.OrdinalIgnoreCase)
            ? [configurada, ZonaPorDefectoWindows]
            : [configurada];

        foreach (var candidata in candidatas)
        {
            try
            {
                return buscar(candidata);
            }
            // ArgumentException: a malformed id (null character, too long) on some platforms.
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
            {
            }
        }

        throw new InvalidOperationException(
            $"{ClaveConfiguracion} '{configurada}' is not a time zone known to this server (zona horaria desconocida). "
            + $"Use an IANA id such as {ZonaPorDefecto} or a Windows id such as {ZonaPorDefectoWindows}.");
    }
}
