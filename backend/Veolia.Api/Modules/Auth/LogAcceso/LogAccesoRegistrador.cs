using System.Text;

namespace Veolia.Api.Modules.Auth.LogAcceso;

/// <summary>
/// F4 RF-F4-10 / RNF rendimiento: writes one access event without ever failing the login/logout that
/// produced it. A failed write is logged as a warning (SISU_ID only, never the e-mail) and dropped; a
/// write slower than <see cref="TiempoMaximoPorDefecto"/> is cancelled and abandoned so the user does
/// not notice it. A request the client already abandoned is not reported.
/// </summary>
public sealed class LogAccesoRegistrador(ILogAccesoRepository repository, ILogger<LogAccesoRegistrador> logger, TimeSpan tiempoMaximo) : ILogAccesoRegistrador
{
    public static readonly TimeSpan TiempoMaximoPorDefecto = TimeSpan.FromSeconds(2);

    // Column sizes of AUGE_LOGACCESO in bytes (F4-T3-LOGACCESO.sql).
    internal const int CorreoMax = 254;
    internal const int IpMax = 45;
    internal const int UserAgentMax = 512;

    public LogAccesoRegistrador(ILogAccesoRepository repository, ILogger<LogAccesoRegistrador> logger)
        : this(repository, logger, TiempoMaximoPorDefecto)
    {
    }

    public async Task RegistrarAsync(RegistroAcceso registro, CancellationToken cancellationToken)
    {
        var normalizado = Normalizar(registro);
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limite.CancelAfter(tiempoMaximo);
        Task? escritura = null;

        try
        {
            // T3b (L12): offloaded so a driver that blocks synchronously before returning its Task is
            // bounded by the budget too (the request thread never runs the write itself).
            escritura = Task.Run(() => repository.InsertarAsync(normalizado, limite.Token), CancellationToken.None);
            // WaitAsync bounds the wait even when the write ignores the cancellation token.
            await escritura.WaitAsync(tiempoMaximo, CancellationToken.None);
        }
        catch (TimeoutException) when (escritura is not null && !escritura.IsCompleted)
        {
            await limite.CancelAsync();
            ObservarAlTerminar(escritura);
            logger.LogWarning(
                "El registro del evento de acceso {Evento} {Resultado} (SISU_ID {SisuId}) superó {TiempoMaximoMs} ms y se abandonó; el acceso continúa sin bloqueo.",
                normalizado.Evento, normalizado.Resultado, normalizado.SisuId, tiempoMaximo.TotalMilliseconds);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug("Registro del evento de acceso {Evento} cancelado: la petición fue abandonada.", normalizado.Evento);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "No se pudo registrar el evento de acceso {Evento} {Resultado} (SISU_ID {SisuId}); el acceso continúa sin bloqueo.",
                normalizado.Evento, normalizado.Resultado, normalizado.SisuId);
        }
    }

    /// <summary>
    /// Trims the typed e-mail (blank becomes null) and cuts every text to its column size. The columns
    /// are VARCHAR2 with BYTE semantics, so the limit is UTF-8 bytes (T3b, L12): a multi-byte value is
    /// cut at a character boundary instead of failing the insert with ORA-12899.
    /// </summary>
    internal static RegistroAcceso Normalizar(RegistroAcceso registro)
    {
        var correo = registro.Correo?.Trim();
        return registro with
        {
            Correo = string.IsNullOrEmpty(correo) ? null : CortarBytes(correo, CorreoMax),
            Ip = string.IsNullOrWhiteSpace(registro.Ip) ? null : CortarBytes(registro.Ip.Trim(), IpMax),
            UserAgent = string.IsNullOrWhiteSpace(registro.UserAgent) ? null : CortarBytes(registro.UserAgent, UserAgentMax)
        };
    }

    /// <summary>Longest prefix of whole characters (runes) whose UTF-8 encoding fits in <paramref name="maxBytes"/>.</summary>
    internal static string CortarBytes(string value, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(value) <= maxBytes)
        {
            return value;
        }

        var bytes = 0;
        var largo = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > maxBytes)
            {
                break;
            }

            bytes += rune.Utf8SequenceLength;
            largo += rune.Utf16SequenceLength;
        }

        return value[..largo];
    }

    private static void ObservarAlTerminar(Task escritura)
        => _ = escritura.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
