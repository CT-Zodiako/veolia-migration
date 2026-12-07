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
/// Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql (POCL_ID = 1), with the counts and lockout attempts columns
/// added by F9-T1-POLITICACLAVE_CANTIDADES.sql (odd/tasks/politica-clave-parametrizable.md T1). The F2 yes/no
/// switch columns are no longer read or written (kept in the table for the previous API).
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

    // ORA-00904 "invalid identifier": the table exists but the F9 columns have not been added yet.
    private const int InvalidIdentifierOraCode = 904;

    // ORA-00001 "unique constraint violated": another first save inserted the single row meanwhile.
    private const int UniqueConstraintOraCode = 1;

    private const string SelectSql = @"
SELECT POCL_LONGMIN, POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS
FROM AUGE_POLITICACLAVE
WHERE POCL_ID = 1";

    private const string UpdateSql = @"
UPDATE AUGE_POLITICACLAVE
SET POCL_LONGMIN = :longitudMinima,
    POCL_MINNUMEROS = :minimoNumeros,
    POCL_MINESPECIALES = :minimoEspeciales,
    POCL_INTENTOS = :intentosBloqueo,
    POCL_SISU_MOD = :sisuId,
    POCL_FECHA_MOD = SYSDATE
WHERE POCL_ID = 1";

    private const string InsertSql = @"
INSERT INTO AUGE_POLITICACLAVE (POCL_ID, POCL_LONGMIN, POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS, POCL_SISU_MOD, POCL_FECHA_MOD)
VALUES (1, :longitudMinima, :minimoNumeros, :minimoEspeciales, :intentosBloqueo, :sisuId, SYSDATE)";

    private const string DefaultsDescription = "15 caracteres, 3 números, 3 caracteres especiales y 3 intentos";

    public async Task<PoliticaClave> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var row = await connection.QueryFirstOrDefaultAsync(
                new CommandDefinition(SelectSql, cancellationToken: cancellationToken));
            return row is null ? PoliticaClave.PorDefecto : ToPolitica(row);
        }
        catch (OracleException ex) when (ex.Number is TableOrViewDoesNotExistOraCode or InvalidIdentifierOraCode)
        {
            // The defaults keep new passwords protected until the scripts are applied.
            // Logged once per process (L9 R4-003): the condition persists until the script is applied.
            if (missingTableWarning.TryFire())
            {
                logger.LogWarning(ex.Number == TableOrViewDoesNotExistOraCode
                    ? $"La tabla AUGE_POLITICACLAVE no existe (ORA-00942): aplique los scripts Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql y F9-T1-POLITICACLAVE_CANTIDADES.sql. Mientras tanto se aplica la política por defecto ({DefaultsDescription}). Este aviso se registra una sola vez por proceso."
                    : $"Faltan las columnas de cantidades e intentos de AUGE_POLITICACLAVE (ORA-00904): aplique el script Database/SeguridadAccesos/F9-T1-POLITICACLAVE_CANTIDADES.sql. Mientras tanto se aplica la política por defecto ({DefaultsDescription}). Este aviso se registra una sola vez por proceso.");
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
            minimoNumeros = nueva.MinimoNumeros,
            minimoEspeciales = nueva.MinimoEspeciales,
            intentosBloqueo = nueva.IntentosBloqueo,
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

        // RF-F2-9 / RF-F5-9 / S8: one audit row per changed parameter, in the same transaction as the change.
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
        var campos = new (string Campo, int Anterior, int Nuevo)[]
        {
            ("Longitud mínima", anterior.LongitudMinima, nueva.LongitudMinima),
            ("Mínimo de números", anterior.MinimoNumeros, nueva.MinimoNumeros),
            ("Mínimo de caracteres especiales", anterior.MinimoEspeciales, nueva.MinimoEspeciales),
            ("Intentos fallidos antes del bloqueo", anterior.IntentosBloqueo, nueva.IntentosBloqueo)
        };

        return campos
            .Where(campo => campo.Anterior != campo.Nuevo)
            .Select(campo => (campo.Campo,
                campo.Anterior.ToString(System.Globalization.CultureInfo.InvariantCulture),
                campo.Nuevo.ToString(System.Globalization.CultureInfo.InvariantCulture)));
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

    // Defensive: the CHECK constraints keep the S7 limits, but a stored value outside them never weakens the policy.
    private static PoliticaClave ToPolitica(dynamic row)
    {
        var values = (IDictionary<string, object?>)row;
        return new PoliticaClave(
            Math.Clamp(Convert.ToInt32(values["POCL_LONGMIN"]), PoliticaClave.LongitudMinimaPiso, PoliticaClave.LongitudMinimaTecho),
            MinimoNumeros: Math.Max(0, Convert.ToInt32(values["POCL_MINNUMEROS"])),
            MinimoEspeciales: Math.Max(0, Convert.ToInt32(values["POCL_MINESPECIALES"])),
            IntentosBloqueo: Math.Clamp(Convert.ToInt32(values["POCL_INTENTOS"]), PoliticaClave.IntentosBloqueoMinimo, PoliticaClave.IntentosBloqueoMaximo));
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
