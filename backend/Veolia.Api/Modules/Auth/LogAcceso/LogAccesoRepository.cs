using System.Data;
using System.Data.Common;
using Dapper;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;

namespace Veolia.Api.Modules.Auth.LogAcceso;

/// <summary>
/// AUGE_LOGACCESO (Database/SeguridadAccesos/F4-T3-LOGACCESO.sql): insert and read only. While the
/// script is not applied (ORA-00942) writes are dropped and reads are empty, with one warning per
/// process, so login and logout keep working (RF-F4-10).
/// </summary>
public class LogAccesoRepository(IOracleConnectionFactory connectionFactory, ILogger<LogAccesoRepository> logger, OnceWarningLatch missingTableWarning) : ILogAccesoRepository
{
    private static readonly OnceWarningLatch ProcessMissingTableWarning = new();

    public LogAccesoRepository(IOracleConnectionFactory connectionFactory, ILogger<LogAccesoRepository> logger)
        : this(connectionFactory, logger, ProcessMissingTableWarning)
    {
    }

    // ORA-00942 "table or view does not exist": the F4 script has not been applied to this database yet.
    private const int TableOrViewDoesNotExistOraCode = 942;

    private const string Columns = @"LOAC_ID, LOAC_FECHA, LOAC_EVENTO, LOAC_RESULTADO, LOAC_MOTIVO, LOAC_SISU_ID,
    LOAC_CORREO, LOAC_SUPERADMIN, LOAC_SIST_ID, LOAC_IP, LOAC_USERAGENT";

    // The logout only knows SISU_ID: the e-mail is read from the user in the same statement (no extra round trip).
    private const string InsertSql = @"
INSERT INTO AUGE_LOGACCESO (" + Columns + @")
VALUES (SAUGE_LOGACCESO.NEXTVAL, SYSTIMESTAMP, :evento, :resultado, :motivo, :sisuId,
    NVL(:correo, (SELECT SISU_CORREO FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId)),
    :superAdmin, :idSistema, :ip, :userAgent)";

    private const string OrderBy = " ORDER BY LOAC_FECHA DESC, LOAC_ID DESC";

    /// <summary>
    /// Newest first unless the panel list sorts by a column (superadmin-panel S5): only whitelisted column
    /// expressions reach the SQL text; ties stay newest first.
    /// </summary>
    private static string BuildOrderBy(LogAccesoFiltro filtro)
    {
        var direccion = filtro.Ascendente ? " ASC" : " DESC";
        var columna = filtro.Orden switch
        {
            null => null,
            LogAccesoOrden.Fecha => null,
            LogAccesoOrden.Sistema => "LOAC_SIST_ID",
            LogAccesoOrden.Usuario => "LOWER(LOAC_CORREO)",
            LogAccesoOrden.Resultado => "LOAC_RESULTADO",
            _ => throw new ArgumentOutOfRangeException(nameof(filtro), filtro.Orden, "Orden de logs no soportado")
        };

        if (columna is null)
        {
            return filtro.Ascendente ? " ORDER BY LOAC_FECHA ASC, LOAC_ID ASC" : OrderBy;
        }

        return " ORDER BY " + columna + direccion + ", LOAC_FECHA DESC, LOAC_ID DESC";
    }

    public async Task InsertarAsync(RegistroAcceso registro, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(InsertSql, new
            {
                evento = registro.Evento,
                resultado = registro.Resultado,
                motivo = registro.Motivo,
                sisuId = registro.SisuId,
                correo = registro.Correo,
                superAdmin = registro.SuperAdmin ? 1 : 0,
                idSistema = registro.IdSistema,
                ip = registro.Ip,
                userAgent = registro.UserAgent
            }, cancellationToken: cancellationToken));
        }
        catch (OracleException ex) when (ex.Number == TableOrViewDoesNotExistOraCode)
        {
            WarnMissingTable();
        }
    }

    public async Task<LogAccesoPagina> ConsultarAsync(LogAccesoFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken)
    {
        var (where, parameters) = BuildWhere(filtro);
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var total = await connection.ExecuteScalarAsync<long>(
                new CommandDefinition("SELECT COUNT(*) FROM AUGE_LOGACCESO" + where, parameters, cancellationToken: cancellationToken));

            var pageParameters = new DynamicParameters(parameters);
            // T3 verifier A2: computed in long so a huge page number can never overflow to a negative OFFSET.
            pageParameters.Add("offset", (long)(Math.Max(pagina, 1) - 1) * Math.Max(tamanoPagina, 1));
            pageParameters.Add("tamano", tamanoPagina);
            var rows = await connection.QueryAsync(new CommandDefinition(
                "SELECT " + Columns + " FROM AUGE_LOGACCESO" + where + BuildOrderBy(filtro) + " OFFSET :offset ROWS FETCH NEXT :tamano ROWS ONLY",
                pageParameters, cancellationToken: cancellationToken));

            return new LogAccesoPagina(rows.Select(ToFila).ToList(), total);
        }
        catch (OracleException ex) when (ex.Number == TableOrViewDoesNotExistOraCode)
        {
            WarnMissingTable();
            return new LogAccesoPagina([], 0);
        }
    }

    public async Task<IReadOnlyList<LogAccesoFila>> ExportarAsync(LogAccesoFiltro filtro, int maxFilas, CancellationToken cancellationToken)
    {
        var (where, parameters) = BuildWhere(filtro);
        parameters.Add("maxFilas", maxFilas);
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var rows = await connection.QueryAsync(new CommandDefinition(
                "SELECT " + Columns + " FROM AUGE_LOGACCESO" + where + BuildOrderBy(filtro) + " FETCH FIRST :maxFilas ROWS ONLY",
                parameters, cancellationToken: cancellationToken));
            return rows.Select(ToFila).ToList();
        }
        catch (OracleException ex) when (ex.Number == TableOrViewDoesNotExistOraCode)
        {
            WarnMissingTable();
            return [];
        }
    }

    // KPI cards: one aggregate over the list's WHERE (no sort, no paging). COUNT(CASE ...) is 0 on an empty set;
    // COUNT(DISTINCT ...) skips rows without an account (unknown e-mail) or without an IP.
    private const string ResumenSql = @"
SELECT COUNT(*) AS TOTAL,
    COUNT(CASE WHEN LOAC_EVENTO = '" + LogAccesoEventos.Login + "' AND LOAC_RESULTADO = '" + LogAccesoResultados.Exitoso + @"' THEN 1 END) AS INGRESOS_EXITOSOS,
    COUNT(CASE WHEN LOAC_RESULTADO = '" + LogAccesoResultados.Fallido + @"' THEN 1 END) AS FALLIDOS,
    COUNT(CASE WHEN LOAC_EVENTO = '" + LogAccesoEventos.BloqueoSegundoFactor + @"' THEN 1 END) AS BLOQUEOS,
    COUNT(DISTINCT LOAC_SISU_ID) AS USUARIOS,
    COUNT(DISTINCT LOAC_IP) AS IPS
FROM AUGE_LOGACCESO";

    public async Task<LogAccesoResumen> ResumirAsync(LogAccesoFiltro filtro, CancellationToken cancellationToken)
    {
        var (where, parameters) = BuildWhere(filtro);
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var row = (IDictionary<string, object?>)await connection.QuerySingleAsync(
                new CommandDefinition(ResumenSql + where, parameters, cancellationToken: cancellationToken));
            return new LogAccesoResumen(
                Convert.ToInt64(row["TOTAL"]),
                Convert.ToInt64(row["INGRESOS_EXITOSOS"]),
                Convert.ToInt64(row["FALLIDOS"]),
                Convert.ToInt64(row["BLOQUEOS"]),
                Convert.ToInt64(row["USUARIOS"]),
                Convert.ToInt64(row["IPS"]));
        }
        catch (OracleException ex) when (ex.Number == TableOrViewDoesNotExistOraCode)
        {
            WarnMissingTable();
            return LogAccesoResumen.Vacio;
        }
    }

    /// <summary>
    /// Only the filters present become conditions. The date range can use IX_LOAC_FECHA; the user filter
    /// is a "contains" search (leading wildcard), which cannot range-scan IX_LOAC_CORREO_FECHA, so on a
    /// large table the date range is what keeps it fast.
    /// </summary>
    private static (string Where, DynamicParameters Parameters) BuildWhere(LogAccesoFiltro filtro)
    {
        var conditions = new List<string>();
        var parameters = new DynamicParameters();

        if (filtro.Desde is { } desde)
        {
            conditions.Add("LOAC_FECHA >= :desde");
            parameters.Add("desde", desde);
        }

        if (filtro.HastaExclusivo is { } hasta)
        {
            conditions.Add("LOAC_FECHA < :hasta");
            parameters.Add("hasta", hasta);
        }

        if (!string.IsNullOrWhiteSpace(filtro.Usuario))
        {
            conditions.Add(@"LOWER(LOAC_CORREO) LIKE :usuario ESCAPE '\'");
            parameters.Add("usuario", ConsultaSuperAdmin.PatronContiene(filtro.Usuario));
        }

        if (!string.IsNullOrWhiteSpace(filtro.Resultado))
        {
            conditions.Add("LOAC_RESULTADO = :resultado");
            parameters.Add("resultado", filtro.Resultado);
        }

        // superadmin-panel T2 (S5 "Lista de accesos"): the panel's filters, each one condition with a bind variable.
        LogAccesoFiltros.AgregarCondiciones(conditions, parameters, filtro.HoraDesde, filtro.HoraHasta, filtro.Sistema, filtro.TipoUsuario);

        if (!string.IsNullOrWhiteSpace(filtro.Evento))
        {
            conditions.Add("LOAC_EVENTO = :evento");
            parameters.Add("evento", filtro.Evento);
        }

        if (!string.IsNullOrWhiteSpace(filtro.Ip))
        {
            conditions.Add(@"LOWER(LOAC_IP) LIKE :ip ESCAPE '\'");
            parameters.Add("ip", ConsultaSuperAdmin.PatronContiene(filtro.Ip));
        }

        if (filtro.SisuId is { } sisuId)
        {
            conditions.Add("LOAC_SISU_ID = :sisuId");
            parameters.Add("sisuId", sisuId);
        }

        return (conditions.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", conditions), parameters);
    }

    private static LogAccesoFila ToFila(dynamic row)
    {
        var values = (IDictionary<string, object?>)row;
        return new LogAccesoFila(
            Convert.ToInt64(values["LOAC_ID"]),
            Convert.ToDateTime(values["LOAC_FECHA"]),
            Convert.ToString(values["LOAC_EVENTO"]) ?? string.Empty,
            Convert.ToString(values["LOAC_RESULTADO"]) ?? string.Empty,
            values["LOAC_MOTIVO"] as string,
            values["LOAC_SISU_ID"] is null ? null : Convert.ToInt64(values["LOAC_SISU_ID"]),
            values["LOAC_CORREO"] as string,
            values["LOAC_SUPERADMIN"] is not null && Convert.ToInt32(values["LOAC_SUPERADMIN"]) == 1,
            values["LOAC_SIST_ID"] is null ? null : Convert.ToInt32(values["LOAC_SIST_ID"]),
            values["LOAC_IP"] as string,
            values["LOAC_USERAGENT"] as string);
    }

    private void WarnMissingTable()
    {
        if (missingTableWarning.TryFire())
        {
            logger.LogWarning(
                "La tabla AUGE_LOGACCESO no existe (ORA-00942): aplique el script Database/SeguridadAccesos/F4-T3-LOGACCESO.sql. Mientras tanto los eventos de acceso no se registran y la consulta de logs devuelve una lista vacía; el login y el logout siguen funcionando. Este aviso se registra una sola vez por proceso.");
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
