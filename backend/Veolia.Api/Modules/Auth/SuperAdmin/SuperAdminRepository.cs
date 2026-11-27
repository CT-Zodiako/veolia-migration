using Dapper;
using Oracle.ManagedDataAccess.Client;
using System.Data.Common;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// Reads the superadmin flag added by Database/SeguridadAccesos/F6-T1-SISU_SUPERADMIN.sql.
/// The flag is independent of AUGE_USUAMENU/AUGE_MENU: no menu grants it (RF-F6-1).
/// </summary>
public class SuperAdminRepository(IOracleConnectionFactory connectionFactory, ILogger<SuperAdminRepository> logger, OnceWarningLatch missingColumnWarning) : ISuperAdminRepository
{
    private static readonly OnceWarningLatch ProcessMissingColumnWarning = new();

    public SuperAdminRepository(IOracleConnectionFactory connectionFactory, ILogger<SuperAdminRepository> logger)
        : this(connectionFactory, logger, ProcessMissingColumnWarning)
    {
    }

    public const string FlagColumn = "SISU_SUPERADMIN";

    // ORA-00904 "invalid identifier": the F6 column script has not been applied to this database yet.
    private const int InvalidIdentifierOraCode = 904;

    public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT COUNT(*)
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :sisuId
  AND SISU_ESTADO = 1
  AND SISU_SUPERADMIN = 1";

        return ContarAsync(sql, sisuId, cancellationToken);
    }

    /// <summary>
    /// T8d (S6): the account carries SISU_SUPERADMIN = 1, active or not. Used by the exclusive-profile filter so a
    /// superadmin deactivated with a live token still gets the exclusive 403 on normal endpoints; the superadmin
    /// section keeps requiring an active superadmin (<see cref="IsSuperAdminAsync"/>).
    /// </summary>
    public Task<bool> EsCuentaSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT COUNT(*)
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :sisuId
  AND SISU_SUPERADMIN = 1";

        return ContarAsync(sql, sisuId, cancellationToken);
    }

    private async Task<bool> ContarAsync(string sql, long sisuId, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var count = await connection.QuerySingleAsync<long>(
                new CommandDefinition(sql, new { sisuId }, cancellationToken: cancellationToken));
            return count > 0;
        }
        catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
        {
            // Fail closed: until the column exists nobody is superadmin, and login keeps working.
            // Logged once per process (L7): the condition persists until the script is applied.
            if (missingColumnWarning.TryFire())
            {
                logger.LogWarning(
                    "La columna AUGE_SISUSUARIO.SISU_SUPERADMIN no existe (ORA-00904): aplique el script Database/SeguridadAccesos/F6-T1-SISU_SUPERADMIN.sql. Mientras tanto ningún usuario es superadministrador (SISU_ID {SisuId}). Este aviso se registra una sola vez por proceso.",
                    sisuId);
            }

            return false;
        }
    }

    private async Task<System.Data.IDbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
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
            // The caller's using never sees a connection that failed to open.
            connection.Dispose();
            throw;
        }

        return connection;
    }
}
