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

    // Column sizes of AUGE_LOGACCESO (F4-T3-LOGACCESO.sql).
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
            escritura = repository.InsertarAsync(normalizado, limite.Token);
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

    /// <summary>Trims the typed e-mail (blank becomes null) and cuts every text to its column size.</summary>
    internal static RegistroAcceso Normalizar(RegistroAcceso registro)
    {
        var correo = registro.Correo?.Trim();
        return registro with
        {
            Correo = string.IsNullOrEmpty(correo) ? null : Cortar(correo, CorreoMax),
            Ip = string.IsNullOrWhiteSpace(registro.Ip) ? null : Cortar(registro.Ip.Trim(), IpMax),
            UserAgent = string.IsNullOrWhiteSpace(registro.UserAgent) ? null : Cortar(registro.UserAgent, UserAgentMax)
        };
    }

    private static string Cortar(string value, int max) => value.Length <= max ? value : value[..max];

    private static void ObservarAlTerminar(Task escritura)
        => _ = escritura.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
