using System.Data;
using System.Data.Common;
using Dapper;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Modules.Auth.Auditoria;

/// <summary>
/// AUGE_AUDITORIA (Database/SeguridadAccesos/F5-T4-AUDITORIA.sql), read only: rows are inserted by
/// <see cref="AuditoriaEscritura"/> in the transaction of each change. While the script is not applied
/// (ORA-00942) the query is empty, with one warning per process.
/// </summary>
public class AuditoriaRepository(IOracleConnectionFactory connectionFactory, ILogger<AuditoriaRepository> logger, OnceWarningLatch missingTableWarning) : IAuditoriaRepository
{
    private static readonly OnceWarningLatch ProcessMissingTableWarning = new();

    public AuditoriaRepository(IOracleConnectionFactory connectionFactory, ILogger<AuditoriaRepository> logger)
        : this(connectionFactory, logger, ProcessMissingTableWarning)
    {
    }

    private const int TableOrViewDoesNotExistOraCode = 942;

    private const string Columns = @"AUDI_ID, AUDI_FECHA, AUDI_TIPO, AUDI_SISU_ACTOR, AUDI_ACTOR_CORREO,
    AUDI_SISU_OBJETIVO, AUDI_OBJETIVO_CORREO, AUDI_CAMPO, AUDI_VALOR_ANTERIOR, AUDI_VALOR_NUEVO";

    private const string OrderBy = " ORDER BY AUDI_FECHA DESC, AUDI_ID DESC";

    // Auditoría KPI cards: one row per change type present plus the grand total (GENERAL = 1), so a single scan
    // of the filtered set gives the total, the distinct actors/affected users and the count per type. The rows
    // are bounded by the number of change types.
    private const string ResumenSelect = @"SELECT GROUPING(AUDI_TIPO) AS GENERAL, AUDI_TIPO, COUNT(*) AS CANTIDAD,
    COUNT(DISTINCT AUDI_SISU_ACTOR) AS ACTORES, COUNT(DISTINCT AUDI_SISU_OBJETIVO) AS AFECTADOS
    FROM AUGE_AUDITORIA";

    public async Task<AuditoriaPagina> ConsultarAsync(AuditoriaFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken)
    {
        var (where, parameters) = BuildWhere(filtro);
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var total = await connection.ExecuteScalarAsync<long>(
                new CommandDefinition("SELECT COUNT(*) FROM AUGE_AUDITORIA" + where, parameters, cancellationToken: cancellationToken));

            var pageParameters = new DynamicParameters(parameters);
            pageParameters.Add("offset", (long)(Math.Max(pagina, 1) - 1) * Math.Max(tamanoPagina, 1));
            pageParameters.Add("tamano", tamanoPagina);
            var rows = await connection.QueryAsync(new CommandDefinition(
                "SELECT " + Columns + " FROM AUGE_AUDITORIA" + where + OrderBy + " OFFSET :offset ROWS FETCH NEXT :tamano ROWS ONLY",
                pageParameters, cancellationToken: cancellationToken));

            return new AuditoriaPagina(rows.Select(ToFila).ToList(), total);
        }
        catch (OracleException ex) when (ex.Number == TableOrViewDoesNotExistOraCode)
        {
            WarnMissingTable();
            return new AuditoriaPagina([], 0);
        }
    }

    public async Task<AuditoriaResumen> ResumirAsync(AuditoriaFiltro filtro, CancellationToken cancellationToken)
    {
        var (where, parameters) = BuildWhere(filtro);
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var filas = (await connection.QueryAsync(new CommandDefinition(
                ResumenSelect + where + " GROUP BY ROLLUP(AUDI_TIPO)", parameters, cancellationToken: cancellationToken)))
                .Select(row => (IDictionary<string, object?>)row)
                .ToList();
            var general = filas.FirstOrDefault(row => Convert.ToInt32(row["GENERAL"]) == 1);
            return new AuditoriaResumen(
                general is null ? 0 : Convert.ToInt64(general["CANTIDAD"]),
                general is null ? 0 : Convert.ToInt64(general["ACTORES"]),
                general is null ? 0 : Convert.ToInt64(general["AFECTADOS"]),
                filas
                    .Where(row => Convert.ToInt32(row["GENERAL"]) == 0)
                    .Select(row => new AuditoriaConteoTipo(Convert.ToString(row["AUDI_TIPO"]) ?? string.Empty, Convert.ToInt64(row["CANTIDAD"])))
                    .OrderByDescending(tipo => tipo.Cantidad)
                    .ThenBy(tipo => tipo.Tipo, StringComparer.Ordinal)
                    .ToList());
        }
        catch (OracleException ex) when (ex.Number == TableOrViewDoesNotExistOraCode)
        {
            WarnMissingTable();
            return new AuditoriaResumen(0, 0, 0, []);
        }
    }

    public async Task<IReadOnlyList<AuditoriaFila>> ExportarAsync(AuditoriaFiltro filtro, int maxFilas, CancellationToken cancellationToken)
    {
        var (where, parameters) = BuildWhere(filtro);
        parameters.Add("maxFilas", maxFilas);
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var rows = await connection.QueryAsync(new CommandDefinition(
                "SELECT " + Columns + " FROM AUGE_AUDITORIA" + where + OrderBy + " FETCH FIRST :maxFilas ROWS ONLY",
                parameters, cancellationToken: cancellationToken));
            return rows.Select(ToFila).ToList();
        }
        catch (OracleException ex) when (ex.Number == TableOrViewDoesNotExistOraCode)
        {
            WarnMissingTable();
            return [];
        }
    }

    /// <summary>
    /// Only the filters present become conditions (RF-F5-10). Date range and type use IX_AUDI_FECHA /
    /// IX_AUDI_TIPO_FECHA; the acting-user filter is a "contains" search, which the date range bounds.
    /// </summary>
    private static (string Where, DynamicParameters Parameters) BuildWhere(AuditoriaFiltro filtro)
    {
        var conditions = new List<string>();
        var parameters = new DynamicParameters();

        if (filtro.Desde is { } desde)
        {
            conditions.Add("AUDI_FECHA >= :desde");
            parameters.Add("desde", desde);
        }

        if (filtro.HastaExclusivo is { } hasta)
        {
            conditions.Add("AUDI_FECHA < :hasta");
            parameters.Add("hasta", hasta);
        }

        if (!string.IsNullOrWhiteSpace(filtro.Usuario))
        {
            conditions.Add(@"LOWER(AUDI_ACTOR_CORREO) LIKE :usuario ESCAPE '\'");
            parameters.Add("usuario", ConsultaSuperAdmin.PatronContiene(filtro.Usuario));
        }

        if (!string.IsNullOrWhiteSpace(filtro.Tipo))
        {
            conditions.Add("AUDI_TIPO = :tipo");
            parameters.Add("tipo", filtro.Tipo);
        }

        // superadmin-panel T2 (S5 "Cambios auditados"): target user (contains, bounded by the date range and
        // IX_AUDI_OBJETIVO_FECHA's date part) and hour range of the stored wall-clock time.
        if (!string.IsNullOrWhiteSpace(filtro.Objetivo))
        {
            conditions.Add(@"LOWER(AUDI_OBJETIVO_CORREO) LIKE :objetivo ESCAPE '\'");
            parameters.Add("objetivo", ConsultaSuperAdmin.PatronContiene(filtro.Objetivo));
        }

        LogAccesoFiltros.AgregarHoras(conditions, parameters, "AUDI_FECHA", filtro.HoraDesde, filtro.HoraHasta);

        return (conditions.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", conditions), parameters);
    }

    /// <summary>Maps an AUGE_AUDITORIA row (also used by the superadmin panel's recent activity).</summary>
    internal static AuditoriaFila ToFila(dynamic row)
    {
        var values = (IDictionary<string, object?>)row;
        return new AuditoriaFila(
            Convert.ToInt64(values["AUDI_ID"]),
            Convert.ToDateTime(values["AUDI_FECHA"]),
            Convert.ToString(values["AUDI_TIPO"]) ?? string.Empty,
            Convert.ToInt64(values["AUDI_SISU_ACTOR"]),
            values["AUDI_ACTOR_CORREO"] as string,
            values["AUDI_SISU_OBJETIVO"] is null ? null : Convert.ToInt64(values["AUDI_SISU_OBJETIVO"]),
            values["AUDI_OBJETIVO_CORREO"] as string,
            Convert.ToString(values["AUDI_CAMPO"]) ?? string.Empty,
            values["AUDI_VALOR_ANTERIOR"] as string,
            values["AUDI_VALOR_NUEVO"] as string);
    }

    private void WarnMissingTable()
    {
        if (missingTableWarning.TryFire())
        {
            logger.LogWarning(
                "La tabla AUGE_AUDITORIA no existe (ORA-00942): aplique los scripts Database/SeguridadAccesos/F5-T4-AUDITORIA.sql y F5-T4-SISU_FECHAS.sql. Mientras tanto la consulta de auditoría devuelve una lista vacía y los cambios auditados no se aplican. Este aviso se registra una sola vez por proceso.");
        }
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
