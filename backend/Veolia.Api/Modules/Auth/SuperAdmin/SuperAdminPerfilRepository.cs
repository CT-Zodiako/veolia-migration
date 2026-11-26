using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// Grants and revokes AUGE_SISUSUARIO.SISU_SUPERADMIN (F6-T1-SISU_SUPERADMIN.sql) from the superadmin
/// screen. One transaction: lock the active superadmins (<see cref="SuperAdminBloqueo"/>), lock the
/// target, decide, update the flag and last-change date, write the audit row (RF-F6-6), commit. Any
/// rejection rolls back without writing.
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
