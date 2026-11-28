namespace Veolia.Api.Modules.Auth.Presencia;

/// <summary>
/// Body of <c>POST api/v1/auth/presencia</c> (odd/tasks/conectados.md S7): <c>activo</c> = the user interacted with
/// a visible page since the previous heartbeat. Missing or invalid → false.
/// </summary>
public sealed record PresenciaRequest(bool? activo);

/// <summary>
/// What the presence lookup reads once per presence start: the user's e-mail, display name and superadmin flag, and
/// the name of the session's system (null when the system does not exist).
/// </summary>
public sealed record PresenciaDatosUsuario(string? Correo, string Nombre, string? Sistema, bool EsSuperAdmin);

/// <summary>One connected user as listed by <see cref="PresenciaUsuarios.Listar"/>; <see cref="Activo"/> = estado ACTIVO.</summary>
public sealed record PresenciaUsuario(
    long SisuId,
    string? Correo,
    string Nombre,
    string Sistema,
    DateTimeOffset Desde,
    DateTimeOffset UltimaSenal,
    DateTimeOffset UltimaActividad,
    bool Activo,
    bool EsSuperAdmin);

/// <summary>Connected users at <see cref="GeneradoEn"/> (UTC), ordered ACTIVO first, then ultimaActividad descending.</summary>
public sealed record PresenciaInstantanea(DateTimeOffset GeneradoEn, IReadOnlyList<PresenciaUsuario> Usuarios);

/// <summary>
/// The single cheap read behind a presence (AUGE_SISUSUARIO by SISU_ID plus AUGE_SISTEMA by SIST_ID).
/// Returns null for a deactivated (SISU_ESTADO != 1) or deleted user, who is never shown.
/// </summary>
public interface IPresenciaRepository
{
    Task<PresenciaDatosUsuario?> LeerAsync(long sisuId, int idSistema, CancellationToken cancellationToken);
}
