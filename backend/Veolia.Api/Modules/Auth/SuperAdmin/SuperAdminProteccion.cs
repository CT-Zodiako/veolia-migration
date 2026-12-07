using System.Data;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// odd/tasks/seguridad.md T4b, L17 (user decision, verbatim): "Solo un superadmin edita/resetea superadmins".
/// Thrown inside the write's transaction when a users-screen write targets a SISU_SUPERADMIN = 1 account; the
/// transaction is disposed (rolled back) before anything is written.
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
/// row (so a concurrent grant waits, as the grant locks it too), keeping the single lock order "active superadmins,
/// then target" used by grant/revoke (no deadlock).
/// odd/tasks/superadmin-multisistema.md S5 ("Admins y superadmins"): the systems, menus and roles assignment
/// paths use <see cref="BloquearObjetivoAsync"/> (same target lock, no refusal); password reset, edit/deactivate, APS
/// and second-factor reset from the users screen use <see cref="ExigirPermisoSobreObjetivoAsync"/>. T2 (S3, S4): those
/// endpoints only run in a normal system (the superadmin mode gets the exclusive 403 there), where being superadmin
/// grants nothing extra, so a superadmin target is refused whoever the caller is; superadmin accounts are managed from
/// Superadministradores (superadmin mode, T8b rule).
/// </summary>
public static class SuperAdminProteccion
{
    public const string ObjetivoSql = "SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :objetivo FOR UPDATE";

    /// <summary>Throws for a superadmin target; otherwise true when the target row exists (and is now locked).</summary>
    public static async Task<bool> ExigirPermisoSobreObjetivoAsync(IDbConnection connection, IDbTransaction transaction, long objetivoSisuId, CancellationToken cancellationToken)
    {
        var superAdmin = await LeerObjetivoBloqueadoAsync(connection, transaction, objetivoSisuId, cancellationToken);
        if (superAdmin == 1)
        {
            throw new SuperAdminProtegidoException();
        }

        return superAdmin is not null;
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
