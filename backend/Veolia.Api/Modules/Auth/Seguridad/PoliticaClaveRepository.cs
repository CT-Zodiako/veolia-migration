using Dapper;
using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;

namespace Veolia.Api.Modules.Auth.Seguridad;

/// <summary>
/// Reads and writes the single-row F2 policy table created by
/// Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql (POCL_ID = 1).
/// </summary>
public class PoliticaClaveRepository(IOracleConnectionFactory connectionFactory, ILogger<PoliticaClaveRepository> logger, OnceWarningLatch missingTableWarning) : IPoliticaClaveRepository
{
    private static readonly OnceWarningLatch ProcessMissingTableWarning = new();

    public PoliticaClaveRepository(IOracleConnectionFactory connectionFactory, ILogger<PoliticaClaveRepository> logger)
        : this(connectionFactory, logger, ProcessMissingTableWarning)
    {
    }

    // ORA-00942 "table or view does not exist": the F2 script has not been applied to this database yet.
    private const int TableOrViewDoesNotExistOraCode = 942;

    // ORA-00001 "unique constraint violated": another first save inserted the single row meanwhile.
    private const int UniqueConstraintOraCode = 1;

    private const string SelectSql = @"
SELECT POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL
FROM AUGE_POLITICACLAVE
WHERE POCL_ID = 1";

    private const string UpdateSql = @"
UPDATE AUGE_POLITICACLAVE
SET POCL_LONGMIN = :longitudMinima,
    POCL_NUMEROS = :exigirNumeros,
    POCL_ESPECIAL = :exigirEspecial,
    POCL_SISU_MOD = :sisuId,
    POCL_FECHA_MOD = SYSDATE
WHERE POCL_ID = 1";

    private const string InsertSql = @"
INSERT INTO AUGE_POLITICACLAVE (POCL_ID, POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD)
VALUES (1, :longitudMinima, :exigirNumeros, :exigirEspecial, :sisuId, SYSDATE)";

    public async Task<PoliticaClave> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var row = await connection.QueryFirstOrDefaultAsync(
                new CommandDefinition(SelectSql, cancellationToken: cancellationToken));
            return row is null ? PoliticaClave.PorDefecto : ToPolitica(row);
        }
        catch (OracleException ex) when (ex.Number == TableOrViewDoesNotExistOraCode)
        {
            // The doc defaults are the strictest floor the screen allows, so new passwords stay protected.
            // Logged once per process (L9 R4-003): the condition persists until the script is applied.
            if (missingTableWarning.TryFire())
            {
                logger.LogWarning(
                    "La tabla AUGE_POLITICACLAVE no existe (ORA-00942): aplique el script Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql. Mientras tanto se aplica la política por defecto (10 caracteres, número y carácter especial). Este aviso se registra una sola vez por proceso.");
            }

            return PoliticaClave.PorDefecto;
        }
    }

    public async Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var parameters = new
        {
            longitudMinima = nueva.LongitudMinima,
            exigirNumeros = nueva.ExigirNumeros ? 1 : 0,
            exigirEspecial = nueva.ExigirEspecial ? 1 : 0,
            sisuId
        };

        PoliticaClave anterior;
        try
        {
            anterior = await WriteAsync(connection, transaction, parameters, cancellationToken);
        }
        catch (OracleException ex) when (ex.Number == UniqueConstraintOraCode)
        {
            // Two first saves raced on the missing row (L9 R3-002/R4-004): Oracle rolled back only the
            // failed INSERT, the row now exists, so retry once and it becomes a locked UPDATE.
            anterior = await WriteAsync(connection, transaction, parameters, cancellationToken);
        }

        // RF-F2-9 / RF-F5-9: one audit row per changed parameter, in the same transaction as the change.
        foreach (var (campo, valorAnterior, valorNuevo) in CambiosAuditables(anterior, nueva))
        {
            await AuditoriaEscritura.InsertarAsync(connection, transaction,
                new RegistroAuditoria(AuditoriaTipos.PoliticaClave, sisuId, null, campo, valorAnterior, valorNuevo), logger, cancellationToken);
        }

        transaction.Commit();
        return new PoliticaClaveCambio(anterior, nueva, sisuId);
    }

    private static IEnumerable<(string Campo, string Anterior, string Nuevo)> CambiosAuditables(PoliticaClave anterior, PoliticaClave nueva)
    {
        if (anterior.LongitudMinima != nueva.LongitudMinima)
        {
            yield return ("Longitud mínima", anterior.LongitudMinima.ToString(System.Globalization.CultureInfo.InvariantCulture),
                nueva.LongitudMinima.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (anterior.ExigirNumeros != nueva.ExigirNumeros)
        {
            yield return ("Exigir números", AuditoriaEscritura.SiNo(anterior.ExigirNumeros), AuditoriaEscritura.SiNo(nueva.ExigirNumeros));
        }

        if (anterior.ExigirEspecial != nueva.ExigirEspecial)
        {
            yield return ("Exigir carácter especial", AuditoriaEscritura.SiNo(anterior.ExigirEspecial), AuditoriaEscritura.SiNo(nueva.ExigirEspecial));
        }
    }

    /// <summary>Locks the row (or finds it missing), then updates or inserts it; returns the previous values.</summary>
    private static async Task<PoliticaClave> WriteAsync(IDbConnection connection, IDbTransaction transaction, object parameters, CancellationToken cancellationToken)
    {
        var row = await connection.QueryFirstOrDefaultAsync(
            new CommandDefinition(SelectSql + "\nFOR UPDATE", transaction: transaction, cancellationToken: cancellationToken));

        await connection.ExecuteAsync(
            new CommandDefinition(row is null ? InsertSql : UpdateSql, parameters, transaction, cancellationToken: cancellationToken));

        return row is null ? PoliticaClave.PorDefecto : ToPolitica(row);
    }

    private static PoliticaClave ToPolitica(dynamic row)
    {
        var values = (IDictionary<string, object?>)row;
        var longitud = Convert.ToInt32(values["POCL_LONGMIN"]);
        return new PoliticaClave(
            Math.Clamp(longitud, PoliticaClave.LongitudMinimaPiso, PoliticaClave.LongitudMinimaTecho),
            ExigirNumeros: Convert.ToInt32(values["POCL_NUMEROS"]) == 1,
            ExigirEspecial: Convert.ToInt32(values["POCL_ESPECIAL"]) == 1);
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
            // The caller's using never sees a connection that failed to open.
            connection.Dispose();
            throw;
        }

        return connection;
    }
}
