using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Dapper;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Modules.Auth.ApiKeys;

/// <summary>
/// odd/tasks/apikeys.md T3 (S2, S9): VEOLIA_SEG.AUGE_APIKEY and its sequence SAUGE_APIKEY
/// (Database/SeguridadAccesos/F7-T2-APIKEYS.sql), reached unqualified through the TARIFICADOR synonyms; values only as
/// bind variables. Only the hash and the prefix are written; the list never selects the hash. Issuing and revoking each
/// run in one transaction with their AUGE_AUDITORIA row (<see cref="AuditoriaEscritura"/>), which never carries the key
/// or the hash. S9 amended (L9): every "now" is the database server clock without session time-zone conversion
/// (<c>CAST(SYSTIMESTAMP AS TIMESTAMP)</c>): the estado, the end of the chosen expiry day and the check that it is still
/// ahead are computed in SQL, never with the API clock.
/// ORA-00942 / ORA-02289 on the key table or sequence (script not applied) become
/// <see cref="ApiKeysNoInstaladasException"/> and are logged once per process; the same errors on the audit table keep
/// the usual F5 behaviour (the change fails, AuditoriaEscritura names its scripts).
/// </summary>
public class ApiKeysRepository(IOracleConnectionFactory connectionFactory, ILogger<ApiKeysRepository> logger, OnceWarningLatch avisoScriptFaltante) : IApiKeysRepository
{
    private static readonly OnceWarningLatch AvisoProceso = new();

    public ApiKeysRepository(IOracleConnectionFactory connectionFactory, ILogger<ApiKeysRepository> logger)
        : this(connectionFactory, logger, AvisoProceso)
    {
    }

    // ORA-00942 table or view missing / ORA-02289 sequence missing: F7-T2-APIKEYS.sql not applied.
    private const int TablaInexistenteOraCode = 942;
    private const int SecuenciaInexistenteOraCode = 2289;

    /// <summary>
    /// S9 amended (L9): the estado of row <c>k</c> with the database server clock and no session time-zone conversion,
    /// the exact complement of APItarifasOCI's validity rule
    /// <c>APIK_REVOCADA = 0 AND (APIK_VENCE IS NULL OR APIK_VENCE &gt; CAST(SYSTIMESTAMP AS TIMESTAMP))</c>.
    /// </summary>
    public const string EstadoSql = @"CASE WHEN k.APIK_REVOCADA <> 0 THEN 'REVOCADA'
        WHEN k.APIK_VENCE IS NOT NULL AND k.APIK_VENCE <= CAST(SYSTIMESTAMP AS TIMESTAMP) THEN 'VENCIDA'
        ELSE 'ACTIVA' END AS APIK_ESTADO";

    public const string ListarSql = @"
SELECT k.APIK_ID, k.APIK_CLIENTE, k.APIK_DESCRIPCION, k.APIK_PREFIJO, k.APIK_FECHACREACION, c.SISU_CORREO AS CREADOPOR_CORREO,
    k.APIK_VENCE, k.APIK_REVOCADA, k.APIK_FECHAREVOCACION, r.SISU_CORREO AS REVOCADAPOR_CORREO, k.APIK_MOTIVOREVOCACION, k.APIK_ULTIMOUSO,
    " + EstadoSql + @"
FROM AUGE_APIKEY k
LEFT JOIN AUGE_SISUSUARIO c ON c.SISU_ID = k.APIK_CREADOPOR
LEFT JOIN AUGE_SISUSUARIO r ON r.SISU_ID = k.APIK_REVOCADAPOR
ORDER BY k.APIK_FECHACREACION DESC, k.APIK_ID DESC";

    public const string SiguienteIdSql = "SELECT SAUGE_APIKEY.NEXTVAL FROM DUAL";

    /// <summary>
    /// S9 amended (L9): the database turns the chosen day into its last second (<c>TRUNC(:venceDia) + 1 - 1/86400</c>)
    /// and inserts only when that is later than its own clock (or there is no expiry); 0 rows = refused.
    /// </summary>
    public const string InsertarSql = @"
INSERT INTO AUGE_APIKEY (APIK_ID, APIK_CLIENTE, APIK_DESCRIPCION, APIK_PREFIJO, APIK_HASH, APIK_FECHACREACION, APIK_CREADOPOR, APIK_VENCE, APIK_REVOCADA)
SELECT :id, :cliente, :descripcion, :prefijo, :hash, SYSTIMESTAMP, :creadoPor, TRUNC(:venceDia) + 1 - 1/86400, 0
FROM DUAL
WHERE :venceDia IS NULL OR TRUNC(:venceDia) + 1 - 1/86400 > CAST(SYSTIMESTAMP AS TIMESTAMP)";

    // The row lock serializes two revocations of the same key; APItarifasOCI's last-use UPDATE holds it only briefly.
    // The estado before the revocation (audit) comes from the database clock too.
    public const string BloquearSql = @"
SELECT k.APIK_ID, k.APIK_CLIENTE, k.APIK_PREFIJO, k.APIK_REVOCADA,
    " + EstadoSql + @"
FROM AUGE_APIKEY k
WHERE k.APIK_ID = :id
FOR UPDATE";

    public const string RevocarSql = @"
UPDATE AUGE_APIKEY
SET APIK_REVOCADA = 1, APIK_FECHAREVOCACION = SYSTIMESTAMP, APIK_REVOCADAPOR = :actor, APIK_MOTIVOREVOCACION = :motivo
WHERE APIK_ID = :id AND APIK_REVOCADA = 0";

    public async Task<IReadOnlyList<ApiKeyFila>> ListarAsync(CancellationToken cancellationToken)
    {
        using var connection = await AbrirAsync(cancellationToken);
        var filas = await EnTablasAsync(() => connection.QueryAsync(new CommandDefinition(ListarSql, cancellationToken: cancellationToken)));
        return filas.Select(fila => Mapear((IDictionary<string, object?>)fila)).ToList();
    }

    public async Task<long?> EmitirAsync(ApiKeyNueva nueva, long actorSisuId, CancellationToken cancellationToken)
    {
        using var connection = await AbrirAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var id = await EnTablasAsync<long?>(async () =>
        {
            var siguiente = Convert.ToInt64(await connection.ExecuteScalarAsync(
                new CommandDefinition(SiguienteIdSql, transaction: transaction, cancellationToken: cancellationToken)), CultureInfo.InvariantCulture);
            var filas = await connection.ExecuteAsync(new CommandDefinition(InsertarSql, new
            {
                id = siguiente,
                cliente = nueva.Cliente,
                descripcion = nueva.Descripcion,
                prefijo = nueva.Prefijo,
                hash = nueva.Hash,
                creadoPor = actorSisuId,
                venceDia = nueva.VenceDia?.Date
            }, transaction, cancellationToken: cancellationToken));
            return filas == 1 ? siguiente : null;
        });

        if (id is not { } emitida)
        {
            // The expiry day already ended by the database clock: nothing written (the transaction rolls back).
            return null;
        }

        var vence = nueva.VenceDia is { } dia
            ? $"vence {ApiKeysSolicitud.FinDelDia(dia).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}"
            : "sin vencimiento";
        await AuditoriaEscritura.InsertarAsync(connection, transaction, new RegistroAuditoria(
            ApiKeysAuditoriaTipos.Emitir, actorSisuId, null, Campo(emitida, nueva.Cliente), null, $"Prefijo {nueva.Prefijo}, {vence}"), logger, cancellationToken);

        transaction.Commit();
        return emitida;
    }

    public async Task<ApiKeyRevocacionResultado> RevocarAsync(long id, string? motivo, long actorSisuId, CancellationToken cancellationToken)
    {
        using var connection = await AbrirAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var fila = await EnTablasAsync(() => connection.QueryFirstOrDefaultAsync(
            new CommandDefinition(BloquearSql, new { id }, transaction, cancellationToken: cancellationToken)));
        if (fila is null)
        {
            return ApiKeyRevocacionResultado.NoEncontrada;
        }

        var valores = (IDictionary<string, object?>)fila;
        if (Convert.ToInt32(valores["APIK_REVOCADA"], CultureInfo.InvariantCulture) != 0)
        {
            return ApiKeyRevocacionResultado.YaRevocada;
        }

        await connection.ExecuteAsync(new CommandDefinition(RevocarSql, new { id, actor = actorSisuId, motivo }, transaction, cancellationToken: cancellationToken));

        var cliente = Convert.ToString(valores["APIK_CLIENTE"], CultureInfo.InvariantCulture) ?? string.Empty;
        var prefijo = Convert.ToString(valores["APIK_PREFIJO"], CultureInfo.InvariantCulture) ?? string.Empty;
        var anterior = ApiKeyEstados.Etiqueta(Texto(valores["APIK_ESTADO"]) ?? string.Empty);
        var nuevo = motivo is null ? $"Revocada (prefijo {prefijo})" : $"Revocada (prefijo {prefijo}). Motivo: {motivo}";
        await AuditoriaEscritura.InsertarAsync(connection, transaction, new RegistroAuditoria(
            ApiKeysAuditoriaTipos.Revocar, actorSisuId, null, Campo(id, cliente), anterior, nuevo), logger, cancellationToken);

        transaction.Commit();
        return ApiKeyRevocacionResultado.Revocada;
    }

    /// <summary>"Llave de API 7 (cliente)", the client cut so the whole value fits AUDI_CAMPO (bytes), like the roles.</summary>
    private static string Campo(long id, string cliente)
    {
        var marco = $"Llave de API {id} ()";
        var disponible = Math.Max(0, AuditoriaEscritura.CampoMax - Encoding.UTF8.GetByteCount(marco));
        return $"Llave de API {id} ({LogAccesoRegistrador.CortarBytes(cliente, disponible)})";
    }

    private async Task<T> EnTablasAsync<T>(Func<Task<T>> operacion)
    {
        try
        {
            return await operacion();
        }
        catch (OracleException ex) when (ex.Number is TablaInexistenteOraCode or SecuenciaInexistenteOraCode)
        {
            if (avisoScriptFaltante.TryFire())
            {
                logger.LogWarning(ex,
                    "Las tablas de llaves de API no están instaladas (ORA-{Codigo:00000}): aplique el script Database/SeguridadAccesos/F7-T2-APIKEYS.sql. Mientras tanto la emisión, el listado y la revocación de llaves responden 503. Este aviso se registra una sola vez por proceso.",
                    ex.Number);
            }

            throw new ApiKeysNoInstaladasException(ex);
        }
    }

    private static ApiKeyFila Mapear(IDictionary<string, object?> valores) => new(
        Convert.ToInt64(valores["APIK_ID"], CultureInfo.InvariantCulture),
        Texto(valores["APIK_CLIENTE"]) ?? string.Empty,
        Texto(valores["APIK_DESCRIPCION"]),
        Texto(valores["APIK_PREFIJO"]) ?? string.Empty,
        Fecha(valores["APIK_FECHACREACION"]) ?? default,
        Texto(valores["CREADOPOR_CORREO"]),
        Fecha(valores["APIK_VENCE"]),
        Convert.ToInt32(valores["APIK_REVOCADA"], CultureInfo.InvariantCulture) != 0,
        Fecha(valores["APIK_FECHAREVOCACION"]),
        Texto(valores["REVOCADAPOR_CORREO"]),
        Texto(valores["APIK_MOTIVOREVOCACION"]),
        Fecha(valores["APIK_ULTIMOUSO"]),
        Texto(valores["APIK_ESTADO"]) ?? string.Empty);

    private static string? Texto(object? valor) => valor is null or DBNull ? null : Convert.ToString(valor, CultureInfo.InvariantCulture);

    private static DateTime? Fecha(object? valor) => valor is null or DBNull ? null : Convert.ToDateTime(valor, CultureInfo.InvariantCulture);

    private async Task<IDbConnection> AbrirAsync(CancellationToken cancellationToken)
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

            return connection;
        }
        catch
        {
            // The caller's using never sees a connection that failed to open.
            connection.Dispose();
            throw;
        }
    }
}
