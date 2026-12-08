using System.Data;
using Dapper;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Modules.Auth.Auditoria;

namespace Veolia.Api.Modules.Auth.Usuarios;

/// <summary>
/// User writes shared by the admin users screen (<see cref="UsuariosRepository"/>) and the Superadministradores screen
/// (SuperAdminPerfilRepository, odd/tasks/seguridad.md T8b): the bcrypt hash of a reset password, the reset statement
/// with its audit row (field name only, never values; RNF seguridad F2/F5), and the estado change with its dates and
/// audit type (RF-F5-3..5, D11). Callers run them inside their own transaction after their own locks and checks.
/// </summary>
public static class UsuarioEscritura
{
    /// <summary>bcrypt cost of every stored password (registro, cambio, restablecimiento).</summary>
    public const int BcryptWorkFactor = 10;

    public const string CampoContrasena = "Contraseña";
    public const string CampoEstado = "Estado";
    public const string CampoBloqueo = "Bloqueo por intentos fallidos";

    // odd/tasks/politica-clave-parametrizable.md T2 (S5): manual unlock (Database/SeguridadAccesos/F9-T2-SISU_BLOQUEO.sql);
    // only a locked row changes, and it is a change of the user (last-change date). A password reset never unlocks.
    // T2b (L7): answer of both unlock routes (409) while F9-T2-SISU_BLOQUEO.sql is not applied (ORA-00904 on DesbloquearSql).
    public const string DesbloqueoNoDisponible = "El desbloqueo no está disponible: falta aplicar en la base de datos el script F9-T2-SISU_BLOQUEO.sql "
        + "(bloqueo por intentos fallidos). Solicítelo al administrador de la base de datos.";

    public const string DesbloquearSql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_BLOQUEADO = 0, SISU_INTENTOS_FALLIDOS = 0, SISU_FECHA_BLOQUEO = NULL, SISU_FECHA_MODIFICACION = SYSDATE
WHERE SISU_ID = :id
  AND SISU_BLOQUEADO = 1";

    // F5 RF-F5-3: a reset is a change of the user (last-change date).
    public const string RestablecerClaveSql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_PASS = :newPass, SISU_FECHA_MODIFICACION = SYSDATE
WHERE SISU_ID = :id";

    // F5 RF-F5-3: a password change is a change of the user. Own change of an active user (setChangePass and, T3, the forced
    // change at login).
    public const string CambiarClavePropiaSql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_PASS = :newPass, SISU_FECHA_MODIFICACION = SYSDATE
WHERE SISU_ID = :sisuId
  AND SISU_ESTADO = 1";

    // T3b (L10 item 4): the forced change at login writes only an unlocked account.
    public const string CambiarClavePropiaDesbloqueadaSql = CambiarClavePropiaSql + @"
  AND SISU_BLOQUEADO = 0";

    public static string HashClave(string clave) => BCrypt.Net.BCrypt.HashPassword(clave, workFactor: BcryptWorkFactor);

    /// <summary>
    /// The user's own password change (setChangePass; odd/tasks/politica-clave-parametrizable.md T3: also the forced change at
    /// login): stores <paramref name="hash"/> (from <see cref="HashClave"/>) and audits CLAVE_CAMBIADA as "Contraseña" by the
    /// user, without values, in the caller's transaction. Returns the rows updated (0: not an active user, nothing audited).
    /// T3b: <paramref name="soloDesbloqueada"/> also requires an unlocked account (forced change, F9-T2 applied).
    /// </summary>
    public static async Task<int> CambiarClavePropiaAsync(IDbConnection connection, IDbTransaction transaction, long sisuId, string hash, ILogger logger,
        CancellationToken cancellationToken, bool soloDesbloqueada = false)
    {
        var rowsAffected = await connection.ExecuteAsync(new CommandDefinition(soloDesbloqueada ? CambiarClavePropiaDesbloqueadaSql : CambiarClavePropiaSql,
            new { newPass = hash, sisuId }, transaction, cancellationToken: cancellationToken));
        if (rowsAffected > 0)
        {
            await AuditoriaEscritura.InsertarAsync(connection, transaction,
                new RegistroAuditoria(AuditoriaTipos.ClaveCambiada, sisuId, sisuId, CampoContrasena, null, null), logger, cancellationToken);
        }

        return rowsAffected;
    }

    /// <summary>
    /// Stores <paramref name="hash"/> (from <see cref="HashClave"/>, computed before the transaction so no lock waits on
    /// bcrypt) and audits CLAVE_RESTABLECIDA as "Contraseña" without values. Returns the rows updated.
    /// </summary>
    public static async Task<int> RestablecerClaveAsync(IDbConnection connection, IDbTransaction transaction, long id, string hash, long actorSisuId, ILogger logger, CancellationToken cancellationToken)
    {
        var rowsAffected = await connection.ExecuteAsync(
            new CommandDefinition(RestablecerClaveSql, new { id, newPass = hash }, transaction, cancellationToken: cancellationToken));
        if (rowsAffected > 0)
        {
            await AuditoriaEscritura.InsertarAsync(connection, transaction,
                new RegistroAuditoria(AuditoriaTipos.ClaveRestablecida, actorSisuId, id, CampoContrasena, null, null), logger, cancellationToken);
        }

        return rowsAffected;
    }

    // ORA-00904 "invalid identifier": the F9-T2 lockout columns are missing.
    private const int InvalidIdentifierOraCode = 904;

    /// <summary>
    /// T2 (S5): unlocks the account (counter and lock date cleared) and audits USUARIO_DESBLOQUEADO "Sí" -> "No", in the
    /// caller's transaction after its own locks and checks. False when the account was not locked (nothing written).
    /// T2b (L7): null when the F9-T2 columns are missing (ORA-00904 on the unlock UPDATE; nothing written, the caller does
    /// not commit). T3 (L9): only that UPDATE is covered: any error of the audit write propagates.
    /// </summary>
    public static async Task<bool?> DesbloquearAsync(IDbConnection connection, IDbTransaction transaction, long id, long actorSisuId, ILogger logger, CancellationToken cancellationToken)
    {
        int rowsAffected;
        try
        {
            rowsAffected = await connection.ExecuteAsync(new CommandDefinition(DesbloquearSql, new { id }, transaction, cancellationToken: cancellationToken));
        }
        catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
        {
            return null;
        }

        if (rowsAffected == 0)
        {
            return false;
        }

        await AuditoriaEscritura.InsertarAsync(connection, transaction,
            new RegistroAuditoria(AuditoriaTipos.UsuarioDesbloqueado, actorSisuId, id, CampoBloqueo, AuditoriaEscritura.SiNo(true), AuditoriaEscritura.SiNo(false)),
            logger, cancellationToken);
        return true;
    }

    /// <summary>
    /// The audit row and the deactivation-date clause of an estado change, or null when the estado does not change. Only
    /// crossing the active/non-active boundary is an activation (date cleared, D11) or a deactivation (date set); a change
    /// between two non-active values is a plain USUARIO_MODIFICADO of "Estado" (T4 verifier A1).
    /// </summary>
    public static CambioEstado? CalcularCambioEstado(int estadoAnterior, int estado, long actorSisuId, long id)
    {
        if (estadoAnterior == estado)
        {
            return null;
        }

        var cruzaActivo = (estadoAnterior == 1) != (estado == 1);
        var tipo = !cruzaActivo ? AuditoriaTipos.UsuarioModificado
            : estado == 1 ? AuditoriaTipos.UsuarioActivado : AuditoriaTipos.UsuarioDesactivado;
        var desactivacion = !cruzaActivo ? string.Empty
            : estado == 1 ? ", SISU_FECHA_DESACTIVACION = NULL" : ", SISU_FECHA_DESACTIVACION = SYSDATE";
        return new CambioEstado(
            new RegistroAuditoria(tipo, actorSisuId, id, CampoEstado, AuditoriaEscritura.Estado(estadoAnterior), AuditoriaEscritura.Estado(estado)),
            desactivacion);
    }

    /// <summary>
    /// Writes only the estado change (Superadministradores screen): SISU_ESTADO, last-change date, deactivation date and
    /// the audit row, in the caller's transaction.
    /// </summary>
    public static async Task CambiarEstadoAsync(IDbConnection connection, IDbTransaction transaction, long id, int estado, CambioEstado cambio, ILogger logger, CancellationToken cancellationToken)
    {
        var sql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_ESTADO = :estado, SISU_FECHA_MODIFICACION = SYSDATE" + cambio.FechaDesactivacionSql + @"
WHERE SISU_ID = :id";

        await connection.ExecuteAsync(new CommandDefinition(sql, new { id, estado }, transaction, cancellationToken: cancellationToken));
        await AuditoriaEscritura.InsertarAsync(connection, transaction, cambio.Auditoria, logger, cancellationToken);
    }
}

/// <param name="Auditoria">USUARIO_ACTIVADO / USUARIO_DESACTIVADO / USUARIO_MODIFICADO row of "Estado".</param>
/// <param name="FechaDesactivacionSql">", SISU_FECHA_DESACTIVACION = SYSDATE|NULL" or empty, appended to the SET list.</param>
public sealed record CambioEstado(RegistroAuditoria Auditoria, string FechaDesactivacionSql);
