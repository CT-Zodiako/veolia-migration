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
/// switch columns are no longer read, but every save keeps them in sync with the counts (1 when above 0, T1b) so a
/// rolled-back API enforces what the administrator set.
/// </summary>
public class PoliticaClaveRepository(IOracleConnectionFactory connectionFactory, ILogger<PoliticaClaveRepository> logger, OnceWarningLatch missingTableWarning,
    OnceWarningLatch reducedCountsWarning) : IPoliticaClaveRepository
{
    private static readonly OnceWarningLatch ProcessMissingTableWarning = new();
    private static readonly OnceWarningLatch ProcessReducedCountsWarning = new();

    public PoliticaClaveRepository(IOracleConnectionFactory connectionFactory, ILogger<PoliticaClaveRepository> logger)
        : this(connectionFactory, logger, ProcessMissingTableWarning, ProcessReducedCountsWarning)
    {
    }

    /// <summary>Tests: their own missing-script latch and a reduced-counts latch of this instance.</summary>
    public PoliticaClaveRepository(IOracleConnectionFactory connectionFactory, ILogger<PoliticaClaveRepository> logger, OnceWarningLatch missingTableWarning)
        : this(connectionFactory, logger, missingTableWarning, new OnceWarningLatch())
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

    // T1b: F2 column only, read when the F9 columns are missing (ORA-00904) so a stricter stored length is kept.
    private const string SelectLongitudSql = @"
SELECT POCL_LONGMIN
FROM AUGE_POLITICACLAVE
WHERE POCL_ID = 1";

    private const string UpdateSql = @"
UPDATE AUGE_POLITICACLAVE
SET POCL_LONGMIN = :longitudMinima,
    POCL_MINNUMEROS = :minimoNumeros,
    POCL_MINESPECIALES = :minimoEspeciales,
    POCL_INTENTOS = :intentosBloqueo,
    POCL_NUMEROS = :exigirNumeros,
    POCL_ESPECIAL = :exigirEspecial,
    POCL_SISU_MOD = :sisuId,
    POCL_FECHA_MOD = SYSDATE
WHERE POCL_ID = 1";

    private const string InsertSql = @"
INSERT INTO AUGE_POLITICACLAVE (POCL_ID, POCL_LONGMIN, POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD)
VALUES (1, :longitudMinima, :minimoNumeros, :minimoEspeciales, :intentosBloqueo, :exigirNumeros, :exigirEspecial, :sisuId, SYSDATE)";

    private const string DefaultsDescription = "15 caracteres, 3 números, 3 caracteres especiales y 3 intentos";

    public async Task<PoliticaClave> GetAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            try
            {
                var row = await connection.QueryFirstOrDefaultAsync(
                    new CommandDefinition(SelectSql, cancellationToken: cancellationToken));
                return row is null ? PoliticaClave.PorDefecto : ToPolitica(row);
            }
            catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
            {
                // T1b: only the F9 columns are missing; the F2 length is still read so a stricter one is never lowered.
                AdvertirFaltante(ex.Number);
                var row = await connection.QueryFirstOrDefaultAsync(
                    new CommandDefinition(SelectLongitudSql, cancellationToken: cancellationToken));
                return row is null ? PoliticaClave.PorDefecto : PorDefectoConLongitud(row);
            }
        }
        catch (OracleException ex) when (ex.Number is TableOrViewDoesNotExistOraCode or InvalidIdentifierOraCode)
        {
            // The defaults keep new passwords protected until the scripts are applied.
            AdvertirFaltante(ex.Number);
            return PoliticaClave.PorDefecto;
        }
    }

    // Logged once per process (L9 R4-003): the condition persists until the script is applied.
    private void AdvertirFaltante(int oraNumber)
    {
        if (missingTableWarning.TryFire())
        {
            logger.LogWarning(oraNumber == TableOrViewDoesNotExistOraCode
                ? $"La tabla AUGE_POLITICACLAVE no existe (ORA-00942): aplique los scripts Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql y F9-T1-POLITICACLAVE_CANTIDADES.sql. Mientras tanto se aplica la política por defecto ({DefaultsDescription}). Este aviso se registra una sola vez por proceso."
                : $"Faltan las columnas de cantidades e intentos de AUGE_POLITICACLAVE (ORA-00904): aplique el script Database/SeguridadAccesos/F9-T1-POLITICACLAVE_CANTIDADES.sql. Mientras tanto se aplica la política por defecto ({DefaultsDescription}), con la longitud mínima guardada si es mayor. Este aviso se registra una sola vez por proceso.");
        }
    }

    private static PoliticaClave PorDefectoConLongitud(dynamic row)
    {
        var guardada = Convert.ToInt32(((IDictionary<string, object?>)row)["POCL_LONGMIN"]);
        return PoliticaClave.PorDefecto with
        {
            LongitudMinima = Math.Clamp(Math.Max(guardada, PoliticaClave.PorDefecto.LongitudMinima), PoliticaClave.LongitudMinimaPiso, PoliticaClave.LongitudMinimaTecho)
        };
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
            // T1b: F2 switches in sync with the counts, for the previous API after a rollback.
            exigirNumeros = nueva.MinimoNumeros > 0 ? 1 : 0,
            exigirEspecial = nueva.MinimoEspeciales > 0 ? 1 : 0,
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
    private async Task<PoliticaClave> WriteAsync(IDbConnection connection, IDbTransaction transaction, object parameters, CancellationToken cancellationToken)
    {
        var row = await connection.QueryFirstOrDefaultAsync(
            new CommandDefinition(SelectSql + "\nFOR UPDATE", transaction: transaction, cancellationToken: cancellationToken));

        await connection.ExecuteAsync(
            new CommandDefinition(row is null ? InsertSql : UpdateSql, parameters, transaction, cancellationToken: cancellationToken));

        return row is null ? PoliticaClave.PorDefecto : ToPolitica(row);
    }

    // Defensive: the CHECK constraints keep the S7 limits, and a stored value outside them is clamped into them (length
    // 10..72, attempts 1..10, counts >= 0). T1b (S7): when digits + specials exceed the length (only possible without
    // CK_POCL_CANTIDADES), the counts are lowered so the policy stays satisfiable: digits capped at the length, then
    // specials at what is left (same rule as the generator). That does weaken the stored counts, so it is warned once per
    // process (T2, L6) until the policy is corrected in the Módulo de Seguridad.
    private PoliticaClave ToPolitica(dynamic row)
    {
        var values = (IDictionary<string, object?>)row;
        var longitudGuardada = Convert.ToInt32(values["POCL_LONGMIN"]);
        var numerosGuardados = Convert.ToInt32(values["POCL_MINNUMEROS"]);
        var especialesGuardados = Convert.ToInt32(values["POCL_MINESPECIALES"]);

        var longitud = Math.Clamp(longitudGuardada, PoliticaClave.LongitudMinimaPiso, PoliticaClave.LongitudMinimaTecho);
        var numeros = Math.Clamp(numerosGuardados, 0, longitud);
        var especiales = Math.Clamp(especialesGuardados, 0, longitud - numeros);
        if ((long)Math.Max(0, numerosGuardados) + Math.Max(0, especialesGuardados) > longitud && reducedCountsWarning.TryFire())
        {
            logger.LogWarning(
                "La política guardada en AUGE_POLITICACLAVE exige {NumerosGuardados} números y {EspecialesGuardados} caracteres especiales con longitud mínima {LongitudGuardada}: la suma supera la longitud. Se aplican {Numeros} números y {Especiales} caracteres especiales con longitud mínima {Longitud}; corríjala en el Módulo de Seguridad. Este aviso se registra una sola vez por proceso.",
                numerosGuardados, especialesGuardados, longitudGuardada, numeros, especiales, longitud);
        }

        return new PoliticaClave(
            longitud,
            MinimoNumeros: numeros,
            MinimoEspeciales: especiales,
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
