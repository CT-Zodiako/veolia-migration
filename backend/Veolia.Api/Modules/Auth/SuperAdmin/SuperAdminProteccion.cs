using System.Data;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// odd/tasks/seguridad.md T4b, L17 (user decision, verbatim): "Solo un superadmin edita/resetea superadmins".
/// Thrown inside the write's transaction when the target user carries SISU_SUPERADMIN = 1 and the caller is
/// not an active superadmin; the transaction is disposed (rolled back) before anything is written.
/// </summary>
public sealed class SuperAdminProtegidoException() : Exception(SuperAdminMensajes.ObjetivoProtegido);

/// <summary>Maps <see cref="SuperAdminProtegidoException"/> to 403 with the clear Spanish message.</summary>
public sealed class SuperAdminProtegidoFilterAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is SuperAdminProtegidoException)
        {
            context.Result = new ObjectResult(new { message = SuperAdminMensajes.ObjetivoProtegido }) { StatusCode = StatusCodes.Status403Forbidden };
            context.ExceptionHandled = true;
        }
    }
}

/// <summary>
/// L17 check, the first statement after the transaction's own superadmin-set lock (if any): locks the target
/// row (so a concurrent grant waits, as the grant locks it too) and, only when the target is a superadmin,
/// reads whether the caller is an active superadmin. The caller's row is read without a lock so every path
/// keeps the single lock order "active superadmins, then target" used by grant/revoke (no deadlock).
/// odd/tasks/superadmin-multisistema.md S5 ("Admins y superadmins"): the systems, menus and roles assignment
/// paths use <see cref="BloquearObjetivoAsync"/> instead (same target lock, no caller check); password reset,
/// edit/deactivate, APS and second-factor reset keep <see cref="ExigirPermisoSobreObjetivoAsync"/>.
/// </summary>
public static class SuperAdminProteccion
{
    public const string ObjetivoSql = "SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :objetivo FOR UPDATE";
    public const string ActorSql = "SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :actor AND SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1";

    public static async Task ExigirPermisoSobreObjetivoAsync(IDbConnection connection, IDbTransaction transaction, long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken)
    {
        var flag = await LeerObjetivoBloqueadoAsync(connection, transaction, objetivoSisuId, cancellationToken);
        if (flag != 1)
        {
            return;
        }

        var actorEsSuperAdmin = await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(ActorSql, new { actor = actorSisuId }, transaction, cancellationToken: cancellationToken));
        if (actorEsSuperAdmin == 0)
        {
            throw new SuperAdminProtegidoException();
        }
    }

    /// <summary>
    /// S5: locks the target row as the first statement (same lock order and serialization of the audited
    /// before/after snapshots as before) without refusing a superadmin target: admins and superadmins may assign
    /// systems, menus and roles to a superadmin account.
    /// </summary>
    public static Task BloquearObjetivoAsync(IDbConnection connection, IDbTransaction transaction, long objetivoSisuId, CancellationToken cancellationToken)
        => LeerObjetivoBloqueadoAsync(connection, transaction, objetivoSisuId, cancellationToken);

    private static Task<int?> LeerObjetivoBloqueadoAsync(IDbConnection connection, IDbTransaction transaction, long objetivoSisuId, CancellationToken cancellationToken)
        => connection.QueryFirstOrDefaultAsync<int?>(
            new CommandDefinition(ObjetivoSql, new { objetivo = objetivoSisuId }, transaction, cancellationToken: cancellationToken));
}
