using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// Grants and revokes AUGE_SISUSUARIO.SISU_SUPERADMIN (F6-T1-SISU_SUPERADMIN.sql) from the superadmin
/// screen. One transaction: lock the active superadmins (<see cref="SuperAdminBloqueo"/>), lock the
/// target, decide, update the flag and last-change date, write the audit row (RF-F6-6), commit. Any
/// rejection rolls back without writing. T8b: the password reset and deactivation/reactivation of superadmin
/// accounts follow the same lock order and reuse the users' shared writes (<see cref="UsuarioEscritura"/>).
/// </summary>
public class SuperAdminPerfilRepository(IOracleConnectionFactory connectionFactory, ILogger<SuperAdminPerfilRepository> logger) : ISuperAdminPerfilRepository
{
    public SuperAdminPerfilRepository(IOracleConnectionFactory connectionFactory)
        : this(connectionFactory, NullLogger<SuperAdminPerfilRepository>.Instance)
    {
    }

    private const string ListarSql = @"
SELECT SISU_ID, SISU_NOMBRES, SISU_APELLIDOS, SISU_CORREO, SISU_ESTADO, SISU_SUPERADMIN
FROM AUGE_SISUSUARIO
ORDER BY SISU_APELLIDOS, SISU_NOMBRES, SISU_ID";

    private const string ObjetivoSql = "SELECT SISU_ESTADO, SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE";

    private const string UpdateSql = "UPDATE AUGE_SISUSUARIO SET SISU_SUPERADMIN = :valor, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id";

    public async Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync(new CommandDefinition(ListarSql, cancellationToken: cancellationToken));
        return rows.Select(row =>
        {
            var values = (IDictionary<string, object?>)row;
            return new UsuarioPerfil(
                Convert.ToInt64(values["SISU_ID"]),
                Convert.ToString(values["SISU_NOMBRES"]) ?? string.Empty,
                Convert.ToString(values["SISU_APELLIDOS"]) ?? string.Empty,
                Convert.ToString(values["SISU_CORREO"]) ?? string.Empty,
                values["SISU_ESTADO"] is not null && Convert.ToInt32(values["SISU_ESTADO"]) == 1,
                values["SISU_SUPERADMIN"] is not null && Convert.ToInt32(values["SISU_SUPERADMIN"]) == 1);
        }).ToList();
    }

    public async Task<CambioPerfilResultado> CambiarPerfilAsync(long objetivoSisuId, bool superAdmin, long actorSisuId, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var activos = await SuperAdminBloqueo.BloquearActivosAsync(connection, transaction, cancellationToken);
        // The guard checked the caller before; re-checked on the locked rows so a superadmin revoked
        // meanwhile cannot act.
        if (!activos.Contains(actorSisuId))
        {
            return CambioPerfilResultado.ActorNoSuperAdmin;
        }

        var row = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(ObjetivoSql, new { id = objetivoSisuId }, transaction, cancellationToken: cancellationToken));
        if (row is null)
        {
            return CambioPerfilResultado.UsuarioNoEncontrado;
        }

        var values = (IDictionary<string, object?>)row;
        var activo = Convert.ToInt32(values["SISU_ESTADO"]) == 1;
        var esSuperAdmin = Convert.ToInt32(values["SISU_SUPERADMIN"]) == 1;

        if (esSuperAdmin == superAdmin)
        {
            return CambioPerfilResultado.SinCambio;
        }

        if (superAdmin && !activo)
        {
            return CambioPerfilResultado.UsuarioInactivo;
        }

        if (!superAdmin && SuperAdminBloqueo.EsUltimoActivo(activos, objetivoSisuId))
        {
            return CambioPerfilResultado.UltimoSuperAdmin;
        }

        await connection.ExecuteAsync(new CommandDefinition(UpdateSql, new { valor = superAdmin ? 1 : 0, id = objetivoSisuId }, transaction, cancellationToken: cancellationToken));
        await AuditoriaEscritura.InsertarAsync(connection, transaction, new RegistroAuditoria(
            superAdmin ? AuditoriaTipos.SuperAdminOtorgado : AuditoriaTipos.SuperAdminRetirado,
            actorSisuId,
            objetivoSisuId,
            "Superadministrador",
            AuditoriaEscritura.SiNo(esSuperAdmin),
            AuditoriaEscritura.SiNo(superAdmin)), logger, cancellationToken);

        transaction.Commit();
        return CambioPerfilResultado.Aplicado;
    }

    /// <summary>
    /// T8b (L57): password reset of another superadmin account. The hash is computed before the transaction; then the
    /// same lock order as grant/revoke (active superadmins, then the target), the actor re-checked on the locked rows,
    /// the shared reset statement and its audit row (<see cref="UsuarioEscritura"/>), commit. Rejections roll back.
    /// </summary>
    public async Task<CuentaSuperAdminResultado> RestablecerClaveAsync(long objetivoSisuId, string nuevaClave, long actorSisuId, CancellationToken cancellationToken)
    {
        var hash = UsuarioEscritura.HashClave(nuevaClave);

        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var (rechazo, _, _) = await BloquearCuentaAsync(connection, transaction, objetivoSisuId, actorSisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo.Value;
        }

        // The own account goes through Cambiar contraseña, which asks for the current password.
        if (objetivoSisuId == actorSisuId)
        {
            return CuentaSuperAdminResultado.MismaCuenta;
        }

        await UsuarioEscritura.RestablecerClaveAsync(connection, transaction, objetivoSisuId, hash, actorSisuId, logger, cancellationToken);
        transaction.Commit();
        return CuentaSuperAdminResultado.Aplicado;
    }

    /// <summary>
    /// T8b (L57): deactivation or reactivation of a superadmin account, with the dates and audit type of updateUsuario
    /// (<see cref="UsuarioEscritura.CalcularCambioEstado"/>). RF-F6-5: the last active superadmin (necessarily the actor)
    /// is never deactivated; a superadmin may deactivate their own account while another active one remains.
    /// </summary>
    public async Task<CuentaSuperAdminResultado> CambiarEstadoAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var (rechazo, activos, estadoAnterior) = await BloquearCuentaAsync(connection, transaction, objetivoSisuId, actorSisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo.Value;
        }

        if ((estadoAnterior == 1) == activo)
        {
            return CuentaSuperAdminResultado.SinCambio;
        }

        if (!activo && SuperAdminBloqueo.EsUltimoActivo(activos, objetivoSisuId))
        {
            return CuentaSuperAdminResultado.UltimoSuperAdmin;
        }

        var estado = activo ? 1 : 0;
        var cambio = UsuarioEscritura.CalcularCambioEstado(estadoAnterior, estado, actorSisuId, objetivoSisuId)!;
        await UsuarioEscritura.CambiarEstadoAsync(connection, transaction, objetivoSisuId, estado, cambio, logger, cancellationToken);
        transaction.Commit();
        return CuentaSuperAdminResultado.Aplicado;
    }

    /// <summary>
    /// Locks the active superadmins (<see cref="SuperAdminBloqueo"/>), checks the actor is one of them, then locks the
    /// target row and checks it is a superadmin account. Returns the rejection (null when the change may go on), the
    /// locked active set and the target's SISU_ESTADO. Also used by the second-factor reset of a superadmin account
    /// (odd/tasks/doble-factor.md T5) inside its own transaction.
    /// </summary>
    internal static async Task<(CuentaSuperAdminResultado? Rechazo, IReadOnlyList<long> Activos, int Estado)> BloquearCuentaAsync(
        IDbConnection connection, IDbTransaction transaction, long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken)
    {
        var activos = await SuperAdminBloqueo.BloquearActivosAsync(connection, transaction, cancellationToken);
        if (!activos.Contains(actorSisuId))
        {
            return (CuentaSuperAdminResultado.ActorNoSuperAdmin, activos, 0);
        }

        var row = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(ObjetivoSql, new { id = objetivoSisuId }, transaction, cancellationToken: cancellationToken));
        if (row is null)
        {
            return (CuentaSuperAdminResultado.UsuarioNoEncontrado, activos, 0);
        }

        var values = (IDictionary<string, object?>)row;
        var estado = values["SISU_ESTADO"] is null ? 0 : Convert.ToInt32(values["SISU_ESTADO"]);
        var esSuperAdmin = values["SISU_SUPERADMIN"] is not null && Convert.ToInt32(values["SISU_SUPERADMIN"]) == 1;
        return esSuperAdmin ? (null, activos, estado) : (CuentaSuperAdminResultado.ObjetivoNoSuperAdmin, activos, estado);
    }

    private async Task<IDbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection();

        try
        {
            if (connection is DbConnection dbConnection)
            {
                await dbConnection.OpenAsync(cancellationToken);
            }
            else
            {
                connection.Open();
            }
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        return connection;
    }
}
