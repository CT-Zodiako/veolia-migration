using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Veolia.Api.Modules.Auth.Auditoria;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>
/// Second-factor core (odd/tasks/doble-factor.md T3; S1, S4, S5, S7). Each operation runs in one repository
/// transaction holding the user's row lock.
/// <para>
/// Clock: one clock, the API's <see cref="TimeProvider"/>. The TOTP step uses its UTC Unix time; the lockout
/// (SEFA_FECHA_ULTIMO_FALLO, SEFA_BLOQUEADO_HASTA) is written and compared here with its local wall clock
/// (same time zone as the database timestamps, like the superadmin panel), never against SYSTIMESTAMP. The
/// server clock must be NTP-synchronized (RNF compatibilidad).
/// </para>
/// <para>
/// Lockout (RF-F3-10, S5): every failed TOTP, replayed or recovery code counts, including during enrolment
/// confirmation. A failure more than <see cref="SegundoFactorOpciones.VentanaIntentosMinutos"/> after the previous
/// one, or after an expired lock, starts a new count; reaching <see cref="SegundoFactorOpciones.IntentosMaximos"/>
/// locks the second step for <see cref="SegundoFactorOpciones.BloqueoMinutos"/>; while locked no code is checked.
/// A valid code resets the count.
/// </para>
/// Access-log events (RF-F4-4) are written by the login flow (T4), which has the request context; the names are
/// in <see cref="LogAcceso.LogAccesoEventos"/>. Nothing here logs the secret, the key or a code.
/// </summary>
public sealed class SegundoFactorService(
    ISegundoFactorRepository repository,
    SegundoFactorCifrado cifrado,
    TimeProvider reloj,
    IOptions<SegundoFactorOpciones> opciones) : ISegundoFactorService
{
    private const int SecretoBytes = 20; // 160 bits (RFC 4226 §4 recommendation, SHA-1 block)

    public const string CampoDobleFactor = "Doble factor";
    public const string CampoCodigos = "Códigos de recuperación";
    public const string ValorPendiente = "Pendiente";
    public const string ValorActivo = "Activo";
    public const string ValorSinEnrolar = "Sin enrolar";

    private readonly SegundoFactorOpciones politica = opciones.Value;

    public async Task<EstadoSegundoFactor> ObtenerEstadoAsync(long sisuId, CancellationToken cancellationToken)
        => (await repository.LeerAsync(sisuId, cancellationToken)) switch
        {
            null => EstadoSegundoFactor.SinEnrolar,
            { Estado: SegundoFactorFila.EstadoActivo } => EstadoSegundoFactor.Activo,
            _ => EstadoSegundoFactor.Pendiente
        };

    public Task<ResultadoSegundoFactor> IniciarEnrolamientoAsync(long sisuId, string correo, CancellationToken cancellationToken)
        => repository.EnTransaccionAsync<ResultadoSegundoFactor>(sisuId, async (u, fila) =>
        {
            if (fila is { Estado: SegundoFactorFila.EstadoActivo })
            {
                return new R.YaActivo();
            }

            var secreto = RandomNumberGenerator.GetBytes(SecretoBytes);
            try
            {
                var secretoCifrado = cifrado.Cifrar(secreto, sisuId);
                if (fila is null)
                {
                    await u.InsertarPendienteAsync(secretoCifrado);
                }
                else
                {
                    await u.ReemplazarPendienteAsync(secretoCifrado);
                }

                var base32 = Base32.Codificar(secreto);
                return new R.EnrolamientoIniciado(Totp.OtpauthUri(correo, base32), base32);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secreto);
            }
        }, cancellationToken);

    public Task<ResultadoSegundoFactor> ConfirmarEnrolamientoAsync(long sisuId, string? codigo, CancellationToken cancellationToken)
        => repository.EnTransaccionAsync<ResultadoSegundoFactor>(sisuId, async (u, fila) =>
        {
            if (fila is null)
            {
                return new R.SinEnrolamiento();
            }

            if (fila.Estado == SegundoFactorFila.EstadoActivo)
            {
                return new R.YaActivo();
            }

            var ahora = Ahora();
            if (Bloqueo(fila, ahora) is { } bloqueado)
            {
                return bloqueado;
            }

            var verificacion = VerificarTotp(fila, codigo);
            if (verificacion.Estado != TotpEstado.Valido)
            {
                return await FalloAsync(u, fila, ahora, verificacion.Estado == TotpEstado.Repetido);
            }

            await u.ActivarAsync(verificacion.Paso);
            var codigos = await NuevosCodigosAsync(u);
            await u.AuditarAsync(new RegistroAuditoria(AuditoriaTipos.SegundoFactorActivado, sisuId, sisuId, CampoDobleFactor, ValorPendiente, ValorActivo));
            return new R.Activado(codigos);
        }, cancellationToken);

    public Task<ResultadoSegundoFactor> VerificarAsync(long sisuId, string? codigo, CancellationToken cancellationToken)
        => repository.EnTransaccionAsync<ResultadoSegundoFactor>(sisuId, async (u, fila) =>
        {
            if (Activa(fila, out var ahora) is { } noActiva)
            {
                return noActiva;
            }

            var verificacion = VerificarTotp(fila!, codigo);
            if (verificacion.Estado != TotpEstado.Valido)
            {
                return await FalloAsync(u, fila!, ahora, verificacion.Estado == TotpEstado.Repetido);
            }

            await u.RegistrarAciertoAsync(verificacion.Paso);
            return new R.Ok();
        }, cancellationToken);

    public Task<ResultadoSegundoFactor> VerificarCodigoRecuperacionAsync(long sisuId, string? codigo, CancellationToken cancellationToken)
        => repository.EnTransaccionAsync<ResultadoSegundoFactor>(sisuId, async (u, fila) =>
        {
            if (Activa(fila, out var ahora) is { } noActiva)
            {
                return noActiva;
            }

            var normalizado = CodigosRecuperacion.Normalizar(codigo);
            if (normalizado is null)
            {
                return await FalloAsync(u, fila!, ahora, repetido: false);
            }

            var codigos = await u.LeerCodigosAsync();
            var coincidencia = codigos.FirstOrDefault(c => CodigosRecuperacion.Verificar(normalizado, c.Hash));
            if (coincidencia is null || coincidencia.Usado)
            {
                return await FalloAsync(u, fila!, ahora, repetido: coincidencia is not null);
            }

            await u.MarcarCodigoUsadoAsync(coincidencia.Id);
            await u.RegistrarAciertoAsync(null);
            return new R.Ok(codigos.Count(c => !c.Usado) - 1);
        }, cancellationToken);

    public Task<ResultadoSegundoFactor> RegenerarCodigosAsync(long sisuId, CancellationToken cancellationToken)
        => repository.EnTransaccionAsync<ResultadoSegundoFactor>(sisuId, async (u, fila) =>
        {
            if (fila is null)
            {
                return new R.SinEnrolamiento();
            }

            if (fila.Estado != SegundoFactorFila.EstadoActivo)
            {
                return new R.Pendiente();
            }

            var codigos = await NuevosCodigosAsync(u);
            await u.AuditarAsync(new RegistroAuditoria(AuditoriaTipos.CodigosRegenerados, sisuId, sisuId, CampoCodigos, null,
                $"{codigos.Count} códigos nuevos"));
            return new R.CodigosGenerados(codigos);
        }, cancellationToken);

    public Task<ResultadoSegundoFactor> RestablecerAsync(long sisuId, long actorSisuId, CancellationToken cancellationToken)
        => repository.EnTransaccionAsync<ResultadoSegundoFactor>(sisuId, (u, fila) => RestablecerFilaAsync(u, fila, sisuId, actorSisuId), cancellationToken);

    public Task<IReadOnlyList<EstadoSegundoFactorUsuario>> ListarEstadosAsync(CancellationToken cancellationToken)
        => repository.ListarEstadosAsync(cancellationToken);

    // T5 (S7, RF-F3-8): the account rule runs on locked rows in the same transaction as the delete, after the enrolment
    // row lock (lock order: AUGE_SEGUNDOFACTOR, then AUGE_SISUSUARIO; no path locks them the other way round).
    public Task<ResultadoSegundoFactor> RestablecerPorAdministradorAsync(long sisuId, long actorSisuId, CancellationToken cancellationToken)
        => sisuId == actorSisuId
            ? Task.FromResult<ResultadoSegundoFactor>(new R.MismaCuenta())
            : repository.EnTransaccionAsync<ResultadoSegundoFactor>(sisuId, async (u, fila) =>
            {
                await u.ExigirPermisoSobreObjetivoAsync(actorSisuId);
                return await RestablecerFilaAsync(u, fila, sisuId, actorSisuId);
            }, cancellationToken);

    public Task<ResultadoSegundoFactor> RestablecerSuperAdminAsync(long sisuId, long actorSisuId, CancellationToken cancellationToken)
        => sisuId == actorSisuId
            ? Task.FromResult<ResultadoSegundoFactor>(new R.MismaCuenta())
            : repository.EnTransaccionAsync<ResultadoSegundoFactor>(sisuId, async (u, fila) =>
                await u.ExigirCuentaSuperAdminAsync(actorSisuId) is { } rechazo
                    ? new R.CuentaRechazada(rechazo)
                    : await RestablecerFilaAsync(u, fila, sisuId, actorSisuId), cancellationToken);

    private static async Task<ResultadoSegundoFactor> RestablecerFilaAsync(ISegundoFactorTransaccion u, SegundoFactorFila? fila, long sisuId, long actorSisuId)
    {
        if (fila is null)
        {
            return new R.SinEnrolamiento();
        }

        await u.EliminarAsync();
        await u.AuditarAsync(new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, actorSisuId, sisuId, CampoDobleFactor,
            fila.Estado == SegundoFactorFila.EstadoActivo ? ValorActivo : ValorPendiente, ValorSinEnrolar));
        return new R.Restablecido();
    }

    private DateTime Ahora() => reloj.GetLocalNow().DateTime;

    /// <summary>Null when the row is active and not locked (and sets <paramref name="ahora"/>); otherwise the outcome.</summary>
    private R? Activa(SegundoFactorFila? fila, out DateTime ahora)
    {
        ahora = Ahora();
        return fila switch
        {
            null => new R.SinEnrolamiento(),
            { Estado: not SegundoFactorFila.EstadoActivo } => new R.Pendiente(),
            _ => Bloqueo(fila, ahora)
        };
    }

    private static R.Bloqueado? Bloqueo(SegundoFactorFila fila, DateTime ahora)
        => fila.BloqueadoHasta is { } hasta && ahora < hasta ? new R.Bloqueado(hasta) : null;

    private TotpVerificacion VerificarTotp(SegundoFactorFila fila, string? codigo)
    {
        var secreto = cifrado.Descifrar(fila.SecretoCifrado, fila.SisuId);
        try
        {
            return Totp.Verificar(secreto, codigo, Totp.Paso(reloj.GetUtcNow()), fila.UltimoPaso);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secreto);
        }
    }

    private async Task<R> FalloAsync(ISegundoFactorTransaccion u, SegundoFactorFila fila, DateTime ahora, bool repetido)
    {
        var cuentaVigente = fila.BloqueadoHasta is null
            && fila.FechaUltimoFallo is { } anterior
            && ahora - anterior <= TimeSpan.FromMinutes(politica.VentanaIntentosMinutos);
        var intentos = (cuentaVigente ? fila.IntentosFallidos : 0) + 1;

        if (intentos >= politica.IntentosMaximos)
        {
            var hasta = ahora.AddMinutes(politica.BloqueoMinutos);
            await u.RegistrarFalloAsync(intentos, ahora, hasta);
            return new R.Bloqueado(hasta);
        }

        await u.RegistrarFalloAsync(intentos, ahora, null);
        var restantes = politica.IntentosMaximos - intentos;
        return repetido ? new R.CodigoYaUsado(restantes) : new R.CodigoInvalido(restantes);
    }

    private static async Task<IReadOnlyList<string>> NuevosCodigosAsync(ISegundoFactorTransaccion u)
    {
        var codigos = CodigosRecuperacion.Generar();
        await u.ReemplazarCodigosAsync(codigos.Select(CodigosRecuperacion.Hash).ToList());
        return codigos;
    }
}
