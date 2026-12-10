using System.Data;
using Dapper;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>F6 grant/revoke outcome (RF-F6-3, RF-F6-5), decided on locked rows.</summary>
public enum CambioPerfilResultado
{
    Aplicado,
    SinCambio,
    UsuarioNoEncontrado,
    UsuarioInactivo,
    UltimoSuperAdmin,
    ActorNoSuperAdmin,
    /// <summary>politica-clave-parametrizable T2b (L7): unlock before F9-T2-SISU_BLOQUEO.sql (ORA-00904); nothing written.</summary>
    BloqueoNoDisponible
}

/// <summary>
/// T8b (odd/tasks/seguridad.md S1, S4, S6; L57): outcome of a password reset or a deactivation/reactivation of a
/// superadmin account from the Superadministradores screen, decided on locked rows.
/// </summary>
public enum CuentaSuperAdminResultado
{
    Aplicado,
    SinCambio,
    UsuarioNoEncontrado,
    /// <summary>The target is a normal account: it stays with the admins in Usuarios.</summary>
    ObjetivoNoSuperAdmin,
    /// <summary>Password reset of the caller's own account: Cambiar contraseña (current password) applies.</summary>
    MismaCuenta,
    UltimoSuperAdmin,
    ActorNoSuperAdmin,
    /// <summary>politica-clave-parametrizable T2b (L7): unlock before F9-T2-SISU_BLOQUEO.sql (ORA-00904); nothing written.</summary>
    BloqueoNoDisponible
}

/// <summary>
/// A row of the Superadministradores list. odd/tasks/doble-factor.md T5: <see cref="SegundoFactor"/> (ACTIVO | PENDIENTE |
/// SIN_ENROLAR) and its activation date are filled by the controller from the second-factor store.
/// odd/tasks/doble-factor-por-usuario.md T3 (S1, S5): <see cref="DobleFactor"/> is AUGE_SISUSUARIO.SISU_DOBLEFACTOR = 1, i.e.
/// whether the login asks this user for the second factor (decided by the superadmin).
/// odd/tasks/politica-clave-parametrizable.md T2 (S5): <see cref="Bloqueado"/> is SISU_BLOQUEADO = 1 (locked by failed
/// passwords; false before F9-T2-SISU_BLOQUEO.sql).
/// </summary>
public sealed record UsuarioPerfil(long SisuId, string Nombre, string Apellido, string Correo, bool Activo, bool SuperAdmin,
    string? SegundoFactor = null, DateTime? SegundoFactorActivoDesde = null, bool DobleFactor = false, bool Bloqueado = false);

/// <summary>
/// odd/tasks/doble-factor-por-usuario.md T3: outcome of turning a user's second factor on or off (Aplicado, SinCambio,
/// UsuarioNoEncontrado, MismaCuenta, ActorNoSuperAdmin) and whether the target is a superadmin account (type of its
/// access-log event).
/// </summary>
public sealed record CambioDobleFactorResultado(CuentaSuperAdminResultado Resultado, bool ObjetivoSuperAdmin = false);

/// <summary>
/// F6 superadmin screen store (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3, -5, -6): lists the
/// users with their flag and grants or revokes it, auditing the change in the same transaction.
/// </summary>
public interface ISuperAdminPerfilRepository
{
    Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken);

    Task<CambioPerfilResultado> CambiarPerfilAsync(long objetivoSisuId, bool superAdmin, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>T8b: stores the bcrypt hash of <paramref name="nuevaClave"/> (already checked against the F2 policy) on another superadmin account; audited without values.</summary>
    Task<CuentaSuperAdminResultado> RestablecerClaveAsync(long objetivoSisuId, string nuevaClave, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>T8b: deactivates (<paramref name="activo"/> false) or reactivates a superadmin account; RF-F6-5 keeps one active superadmin.</summary>
    Task<CuentaSuperAdminResultado> CambiarEstadoAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>
    /// odd/tasks/doble-factor-por-usuario.md T3 (S4, S7): sets SISU_DOBLEFACTOR of any user (normal or superadmin account,
    /// active or not) except the actor's own account; turning it off also deletes the user's enrolment and recovery codes in
    /// the same transaction; audited.
    /// </summary>
    Task<CambioDobleFactorResultado> CambiarDobleFactorAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken);
}

public static class SuperAdminMensajes
{
    public const string Otorgado = "Perfil de superadministrador otorgado";
    public const string Retirado = "Perfil de superadministrador retirado";
    public const string YaEraSuperAdmin = "El usuario ya es superadministrador";
    public const string NoEraSuperAdmin = "El usuario no es superadministrador";
    public const string UsuarioNoEncontrado = "Usuario no encontrado";
    public const string UsuarioInactivo = "No se puede otorgar el perfil a un usuario inactivo";
    public const string UsuarioObligatorio = "Debe indicar el usuario (sisuId)";

    // odd/tasks/apikeys.md L13 A1: malformed body (broken JSON, wrong types, not JSON) of a superadmin POST.
    public const string SolicitudInvalida = "La solicitud no tiene un formato válido";

    // T4b, L17 as amended by superadmin-multisistema T2/T6 (S5): any users-screen write on a superadmin account other
    // than assigning systems, menus and roles.
    public const string ObjetivoProtegido = "Esta cuenta es de superadministrador: se gestiona desde Superadministradores, en el modo Control. Desde Usuarios solo se le pueden asignar sistemas, menús y roles.";

    // RF-F6-5: "siempre debe existir al menos un superadministrador activo ... con un mensaje claro".
    public const string UltimoRetiro = "No se puede retirar el perfil al último superadministrador activo: otorgue el perfil a otro usuario antes de retirarlo.";
    public const string UltimaDesactivacion = "No se puede desactivar al último superadministrador activo: otorgue el perfil a otro usuario antes de desactivarlo.";

    // T8b (L57): superadmin accounts managed from the Superadministradores screen.
    public const string ClaveRestablecida = "Contraseña restablecida";
    public const string Desactivado = "Superadministrador desactivado";
    public const string Reactivado = "Superadministrador reactivado";
    public const string YaInactivo = "El superadministrador ya estaba inactivo";
    public const string YaActivo = "El superadministrador ya estaba activo";
    public const string ObjetivoNoSuperAdmin = "El usuario no es superadministrador: su cuenta se administra desde Usuarios.";
    public const string MismaCuentaClave = "Para su propia cuenta use Cambiar contraseña, que pide la contraseña actual.";

    // odd/tasks/doble-factor-por-usuario.md T3 (S4): per-user second factor decided on the Superadministradores screen.
    public const string DobleFactorActivado = "Doble factor activado: se pedirá en el próximo ingreso del usuario (si no está enrolado, deberá escanear el código QR).";
    public const string DobleFactorDesactivado = "Doble factor desactivado: se borró su enrolamiento; si se activa de nuevo deberá escanear un nuevo código QR.";
    public const string DobleFactorYaActivo = "El usuario ya tenía el doble factor activado";
    public const string DobleFactorYaInactivo = "El usuario ya tenía el doble factor desactivado";
    public const string DobleFactorPropio = "No puede cambiar su propio doble factor: pídaselo a otro superadministrador.";

    // odd/tasks/politica-clave-parametrizable.md T2 (S5): a superadmin account locked by failed passwords.
    public const string Desbloqueado = "Superadministrador desbloqueado: ya puede ingresar con su contraseña.";
    public const string NoBloqueado = "El superadministrador no estaba bloqueado";
    public const string DesbloqueoPropio = "No puede desbloquear su propia cuenta: pídaselo a otro superadministrador.";
}

/// <summary>
/// RF-F6-5 atomic check: every change that can leave the system without an active superadmin (revoking
/// the flag, deactivating a user) first locks the rows of all active superadmins with this statement,
/// in the same transaction and before touching any other row. Concurrent revocations/deactivations
/// therefore run one after the other, and the waiting one re-reads the committed set, so two of them
/// can never each see "another superadmin remains" and both proceed. Locking the set first in every
/// path also keeps one lock order (no deadlock between the two paths).
/// </summary>
public static class SuperAdminBloqueo
{
    public const string BloquearActivosSql = "SELECT SISU_ID FROM AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE";

    public static async Task<IReadOnlyList<long>> BloquearActivosAsync(IDbConnection connection, IDbTransaction transaction, CancellationToken cancellationToken)
        => (await connection.QueryAsync<long>(new CommandDefinition(BloquearActivosSql, transaction: transaction, cancellationToken: cancellationToken))).ToList();

    /// <summary>True when <paramref name="sisuId"/> is the only active superadmin of the locked set.</summary>
    public static bool EsUltimoActivo(IReadOnlyList<long> activos, long sisuId) => activos.Count == 1 && activos[0] == sisuId;
}
