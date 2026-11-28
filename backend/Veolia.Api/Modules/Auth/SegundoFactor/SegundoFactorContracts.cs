using System.Text;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>Second-factor state of a user (AUGE_SEGUNDOFACTOR.SEFA_ESTADO; no row = not enrolled).</summary>
public enum EstadoSegundoFactor
{
    SinEnrolar,
    Pendiente,
    Activo
}

/// <summary>
/// T5 (odd/tasks/doble-factor.md, S7): second-factor state of one enrolled user for the Usuarios and
/// Superadministradores lists; <see cref="ActivoDesde"/> is SEFA_FECHA_CONFIRMACION (null while pending). Never the secret.
/// </summary>
public sealed record EstadoSegundoFactorUsuario(long SisuId, EstadoSegundoFactor Estado, DateTime? ActivoDesde);

/// <summary>
/// Typed outcome of every second-factor operation (odd/tasks/doble-factor.md T3), for T4/T5 to map to HTTP.
/// Values never carry the secret or a code except where the user must see them once
/// (<see cref="EnrolamientoIniciado"/>, <see cref="Activado"/>, <see cref="CodigosGenerados"/>); their
/// <c>ToString()</c> redacts them so a logged outcome leaks nothing (RNF seguridad, RF-F4-6).
/// </summary>
public abstract record ResultadoSegundoFactor
{
    private ResultadoSegundoFactor()
    {
    }

    /// <summary>Code accepted. <see cref="CodigosRecuperacionRestantes"/> is set after a recovery code.</summary>
    public sealed record Ok(int? CodigosRecuperacionRestantes = null) : ResultadoSegundoFactor;

    /// <summary>Pending enrolment created or replaced: key URI for the QR (rendered by the frontend) and manual key.</summary>
    public sealed record EnrolamientoIniciado(string OtpauthUri, string ClaveManual) : ResultadoSegundoFactor
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("OtpauthUri = [oculto], ClaveManual = [oculto]");
            return true;
        }
    }

    /// <summary>First valid code: second factor active; the plain recovery codes, shown only once (RF-F3-3).</summary>
    public sealed record Activado(IReadOnlyList<string> CodigosRecuperacion) : ResultadoSegundoFactor
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("CodigosRecuperacion = [").Append(CodigosRecuperacion.Count).Append(" ocultos]");
            return true;
        }
    }

    /// <summary>Recovery codes regenerated; the previous ones are invalid (RF-F3-7).</summary>
    public sealed record CodigosGenerados(IReadOnlyList<string> CodigosRecuperacion) : ResultadoSegundoFactor
    {
        protected override bool PrintMembers(StringBuilder builder)
        {
            builder.Append("CodigosRecuperacion = [").Append(CodigosRecuperacion.Count).Append(" ocultos]");
            return true;
        }
    }

    /// <summary>Enrolment and codes deleted; the user enrols again at the next login (RF-F3-8, S3).</summary>
    public sealed record Restablecido : ResultadoSegundoFactor;

    /// <summary>Wrong code; counted toward the lockout (S5). <see cref="IntentosRestantes"/> before the lock.</summary>
    public sealed record CodigoInvalido(int IntentosRestantes) : ResultadoSegundoFactor;

    /// <summary>TOTP of an already accepted step, or a used recovery code (RF-F3-6, RF-F3-11); counted too.</summary>
    public sealed record CodigoYaUsado(int IntentosRestantes) : ResultadoSegundoFactor;

    /// <summary>Second step locked until <see cref="Hasta"/> (local wall clock, S5); the code was not checked.</summary>
    public sealed record Bloqueado(DateTime Hasta) : ResultadoSegundoFactor;

    /// <summary>The user has no AUGE_SEGUNDOFACTOR row.</summary>
    public sealed record SinEnrolamiento : ResultadoSegundoFactor;

    /// <summary>Enrolment started but not confirmed: no code is asked at login (RF-F3-2).</summary>
    public sealed record Pendiente : ResultadoSegundoFactor;

    /// <summary>The second factor is already active: a new enrolment never overwrites it.</summary>
    public sealed record YaActivo : ResultadoSegundoFactor;

    /// <summary>T5: an admin or superadmin asked to reset their own second factor; refused before anything is read.</summary>
    public sealed record MismaCuenta : ResultadoSegundoFactor;

    /// <summary>T5: the superadmin-account rule (T8b) refused the reset on the locked rows; nothing was written.</summary>
    public sealed record CuentaRechazada(CuentaSuperAdminResultado Motivo) : ResultadoSegundoFactor;
}

/// <summary>
/// Lockout of RF-F3-10 / S5, adjustable under the "SegundoFactor" configuration section: after
/// <see cref="IntentosMaximos"/> failed codes, each within <see cref="VentanaIntentosMinutos"/> of the previous
/// failure, the second step is locked for <see cref="BloqueoMinutos"/>.
/// </summary>
public sealed class SegundoFactorOpciones
{
    public const string Seccion = "SegundoFactor";

    public int IntentosMaximos { get; set; } = 5;
    public int VentanaIntentosMinutos { get; set; } = 10;
    public int BloqueoMinutos { get; set; } = 5;

    public bool EsValida() => IntentosMaximos >= 1 && VentanaIntentosMinutos >= 1 && BloqueoMinutos >= 1;
}

/// <summary>One AUGE_SEGUNDOFACTOR row (Database/SeguridadAccesos/F3-T2-SEGUNDO_FACTOR.sql).</summary>
public sealed record SegundoFactorFila(
    long SisuId,
    string SecretoCifrado,
    int Estado,
    long? UltimoPaso,
    int IntentosFallidos,
    DateTime? FechaUltimoFallo,
    DateTime? BloqueadoHasta)
{
    public const int EstadoPendiente = 0;
    public const int EstadoActivo = 1;

    // The encrypted secret is not printed either.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SisuId = ").Append(SisuId).Append(", Estado = ").Append(Estado)
            .Append(", UltimoPaso = ").Append(UltimoPaso).Append(", IntentosFallidos = ").Append(IntentosFallidos)
            .Append(", FechaUltimoFallo = ").Append(FechaUltimoFallo).Append(", BloqueadoHasta = ").Append(BloqueadoHasta);
        return true;
    }
}

/// <summary>One AUGE_CODIGORECUPERACION row: bcrypt hash only.</summary>
public sealed record CodigoRecuperacionFila(long Id, string Hash, bool Usado);

/// <summary>
/// Store of AUGE_SEGUNDOFACTOR and AUGE_CODIGORECUPERACION (TARIFICADOR synonyms). Every change runs in
/// <see cref="EnTransaccionAsync{T}"/>: one transaction that first locks the user's row
/// (<c>SELECT … FOR UPDATE WAIT 5</c>), so attempts, last step and recovery codes of one user are serialized.
/// </summary>
public interface ISegundoFactorRepository
{
    /// <summary>Unlocked read (state for the login flow); null when the user has no row.</summary>
    Task<SegundoFactorFila?> LeerAsync(long sisuId, CancellationToken cancellationToken);

    /// <summary>T5: unlocked read of the state and confirmation date of every enrolled user (never the secret).</summary>
    Task<IReadOnlyList<EstadoSegundoFactorUsuario>> ListarEstadosAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Locks and reads the user's row (null if none), runs <paramref name="operacion"/> and commits when it
    /// returns; an exception rolls everything back. A row held by another request for more than the bounded wait
    /// throws <see cref="Veolia.Api.Exceptions.ConflictException"/> (retryable, HTTP 409) before the operation runs.
    /// Only the first-enrolment race (ORA-00001 on PK_AUGE_SEGUNDOFACTOR after reading no row) is retried, once.
    /// </summary>
    Task<T> EnTransaccionAsync<T>(long sisuId, Func<ISegundoFactorTransaccion, SegundoFactorFila?, Task<T>> operacion, CancellationToken cancellationToken);
}

/// <summary>Writes available inside <see cref="ISegundoFactorRepository.EnTransaccionAsync{T}"/>, all for its user.</summary>
public interface ISegundoFactorTransaccion
{
    /// <summary>New pending row (state 0, no attempts).</summary>
    Task InsertarPendienteAsync(string secretoCifrado);

    /// <summary>New secret for a pending row; attempts and lock are kept (a restart does not lift a lock).</summary>
    Task ReemplazarPendienteAsync(string secretoCifrado);

    /// <summary>State 1, confirmation date, accepted step; attempts and lock cleared.</summary>
    Task ActivarAsync(long paso);

    /// <summary>Attempts and lock cleared; with a step (TOTP) it becomes the last accepted step.</summary>
    Task RegistrarAciertoAsync(long? paso);

    /// <summary>Stores the new failure count, its date and the lock end (null = not locked).</summary>
    Task RegistrarFalloAsync(int intentos, DateTime fechaFallo, DateTime? bloqueadoHasta);

    Task<IReadOnlyList<CodigoRecuperacionFila>> LeerCodigosAsync();

    /// <summary>Marks one unused code as used (RF-F3-6); throws (rolling back) unless exactly that row changed.</summary>
    Task MarcarCodigoUsadoAsync(long codigoId);

    /// <summary>Deletes the user's codes and inserts the new hashes (RF-F3-3, RF-F3-7).</summary>
    Task ReemplazarCodigosAsync(IReadOnlyList<string> hashes);

    /// <summary>Deletes the user's codes, then the row (order required by FK_CORE_SEFA).</summary>
    Task EliminarAsync();

    /// <summary>F5 audit row in this transaction (<see cref="AuditoriaEscritura"/>).</summary>
    Task AuditarAsync(RegistroAuditoria registro);

    /// <summary>
    /// T5, L17 (<see cref="SuperAdminProteccion"/>): locks the user's AUGE_SISUSUARIO row and throws
    /// <see cref="SuperAdminProtegidoException"/> when it is a superadmin account and the actor is not an active superadmin.
    /// </summary>
    Task ExigirPermisoSobreObjetivoAsync(long actorSisuId);

    /// <summary>
    /// T5, T8b rule (<see cref="SuperAdminPerfilRepository"/>): locks the active superadmins, then the user's row. Null when
    /// the actor is one of them and the user is a superadmin account; otherwise the rejection.
    /// </summary>
    Task<CuentaSuperAdminResultado?> ExigirCuentaSuperAdminAsync(long actorSisuId);
}

/// <summary>Second-factor core (odd/tasks/doble-factor.md T3): enrolment, verification, recovery codes, reset.</summary>
public interface ISegundoFactorService
{
    Task<EstadoSegundoFactor> ObtenerEstadoAsync(long sisuId, CancellationToken cancellationToken);

    /// <summary><see cref="ResultadoSegundoFactor.EnrolamientoIniciado"/> or <see cref="ResultadoSegundoFactor.YaActivo"/>.</summary>
    Task<ResultadoSegundoFactor> IniciarEnrolamientoAsync(long sisuId, string correo, CancellationToken cancellationToken);

    /// <summary><see cref="ResultadoSegundoFactor.Activado"/>, a failure outcome, SinEnrolamiento or YaActivo.</summary>
    Task<ResultadoSegundoFactor> ConfirmarEnrolamientoAsync(long sisuId, string? codigo, CancellationToken cancellationToken);

    /// <summary>Login code (RF-F3-4): Ok, a failure outcome, Bloqueado, SinEnrolamiento or Pendiente.</summary>
    Task<ResultadoSegundoFactor> VerificarAsync(long sisuId, string? codigo, CancellationToken cancellationToken);

    /// <summary>One-time recovery code (RF-F3-6); shares the lockout with the TOTP codes.</summary>
    Task<ResultadoSegundoFactor> VerificarCodigoRecuperacionAsync(long sisuId, string? codigo, CancellationToken cancellationToken);

    /// <summary>New recovery codes for an active user (RF-F3-7); the caller verifies password and code first.</summary>
    Task<ResultadoSegundoFactor> RegenerarCodigosAsync(long sisuId, CancellationToken cancellationToken);

    /// <summary>Deletes codes and enrolment in one transaction, audited with <paramref name="actorSisuId"/> (RF-F3-8).</summary>
    Task<ResultadoSegundoFactor> RestablecerAsync(long sisuId, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>T5: state and activation date of every enrolled user (users without a row are not enrolled).</summary>
    Task<IReadOnlyList<EstadoSegundoFactorUsuario>> ListarEstadosAsync(CancellationToken cancellationToken);

    /// <summary>
    /// T5, Usuarios (user admin): <see cref="RestablecerAsync"/> after the L17 check on the locked rows. The own account
    /// is refused (MismaCuenta) without a transaction; a superadmin account throws <see cref="SuperAdminProtegidoException"/>.
    /// </summary>
    Task<ResultadoSegundoFactor> RestablecerPorAdministradorAsync(long sisuId, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>
    /// T5, Superadministradores: <see cref="RestablecerAsync"/> of another superadmin account after the T8b rule on the locked
    /// rows (CuentaRechazada otherwise). The own account is refused (MismaCuenta) without a transaction.
    /// </summary>
    Task<ResultadoSegundoFactor> RestablecerSuperAdminAsync(long sisuId, long actorSisuId, CancellationToken cancellationToken);
}
