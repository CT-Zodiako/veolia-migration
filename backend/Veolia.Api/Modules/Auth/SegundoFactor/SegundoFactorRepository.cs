using System.Data;
using System.Data.Common;
using Dapper;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Exceptions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>
/// AUGE_SEGUNDOFACTOR and AUGE_CODIGORECUPERACION (Database/SeguridadAccesos/F3-T2-SEGUNDO_FACTOR.sql),
/// reached unqualified through the TARIFICADOR synonyms; values only as bind variables. Every change runs
/// in one transaction that first locks the user's row (<c>SELECT … FOR UPDATE WAIT 5</c>): all operations of a user
/// take that lock before touching attempts, last step or recovery codes, so they are serialized. The wait is bounded
/// (bcrypt runs under a holder's lock): past <see cref="EsperaBloqueoSegundos"/> the operation is refused with a
/// <see cref="ConflictException"/> (<see cref="OcupadoMessage"/>, HTTP 409, retryable) and nothing is written. The
/// informative dates (alta, confirmación, uso, creación) use the database clock (SYSTIMESTAMP); the lockout
/// dates are written from the API clock by <see cref="SegundoFactorService"/>, which is the only one that
/// compares them.
/// </summary>
public class SegundoFactorRepository(IOracleConnectionFactory connectionFactory, ILogger<SegundoFactorRepository> logger, OnceWarningLatch avisoScriptFaltante) : ISegundoFactorRepository
{
    private static readonly OnceWarningLatch AvisoProceso = new();

    public SegundoFactorRepository(IOracleConnectionFactory connectionFactory, ILogger<SegundoFactorRepository> logger)
        : this(connectionFactory, logger, AvisoProceso)
    {
    }

    // ORA-00942 table / ORA-02289 sequence missing: F3-T2-SEGUNDO_FACTOR.sql not applied. ORA-00001 on
    // PK_AUGE_SEGUNDOFACTOR: two first enrolments inserted the same SISU_ID. ORA-30006 (WAIT n expired) / ORA-00054
    // (resource busy): another request holds the user's row.
    private const int TablaInexistenteOraCode = 942;
    private const int SecuenciaInexistenteOraCode = 2289;
    private const int ClaveDuplicadaOraCode = 1;
    private const int EsperaBloqueoAgotadaOraCode = 30006;
    private const int RecursoOcupadoOraCode = 54;
    private const string PkSegundoFactor = "PK_AUGE_SEGUNDOFACTOR";

    /// <summary>Longest wait for the user's row lock before the operation is refused (T3b).</summary>
    public const int EsperaBloqueoSegundos = 5;

    /// <summary>409 message when the user's row stays locked by another request longer than the bounded wait.</summary>
    public const string OcupadoMessage = "Otra operación del doble factor de este usuario está en curso. Intente de nuevo en unos segundos.";

    public const string SelectSql = @"
SELECT SISU_ID, SEFA_SECRETO, SEFA_ESTADO, SEFA_ULTIMO_PASO, SEFA_INTENTOS_FALLIDOS, SEFA_FECHA_ULTIMO_FALLO, SEFA_BLOQUEADO_HASTA
FROM AUGE_SEGUNDOFACTOR
WHERE SISU_ID = :sisuId";

    // T5: state lists of Usuarios / Superadministradores; never the secret.
    public const string EstadosSql = @"
SELECT SISU_ID, SEFA_ESTADO, SEFA_FECHA_CONFIRMACION
FROM AUGE_SEGUNDOFACTOR";

    private static readonly string BloquearSql = $"{SelectSql}\nFOR UPDATE WAIT {EsperaBloqueoSegundos}";

    private const string InsertarPendienteSql = @"
INSERT INTO AUGE_SEGUNDOFACTOR (SISU_ID, SEFA_SECRETO, SEFA_ESTADO, SEFA_FECHA_ALTA, SEFA_INTENTOS_FALLIDOS)
VALUES (:sisuId, :secreto, 0, SYSTIMESTAMP, 0)";

    // Only a pending row: an active enrolment is never overwritten.
    private const string ReemplazarPendienteSql = @"
UPDATE AUGE_SEGUNDOFACTOR
SET SEFA_SECRETO = :secreto, SEFA_FECHA_ALTA = SYSTIMESTAMP, SEFA_ULTIMO_PASO = NULL
WHERE SISU_ID = :sisuId AND SEFA_ESTADO = 0";

    private const string ActivarSql = @"
UPDATE AUGE_SEGUNDOFACTOR
SET SEFA_ESTADO = 1, SEFA_FECHA_CONFIRMACION = SYSTIMESTAMP, SEFA_ULTIMO_PASO = :paso,
    SEFA_INTENTOS_FALLIDOS = 0, SEFA_FECHA_ULTIMO_FALLO = NULL, SEFA_BLOQUEADO_HASTA = NULL
WHERE SISU_ID = :sisuId AND SEFA_ESTADO = 0";

    private const string AciertoTotpSql = @"
UPDATE AUGE_SEGUNDOFACTOR
SET SEFA_ULTIMO_PASO = :paso, SEFA_INTENTOS_FALLIDOS = 0, SEFA_FECHA_ULTIMO_FALLO = NULL, SEFA_BLOQUEADO_HASTA = NULL
WHERE SISU_ID = :sisuId";

    private const string AciertoSql = @"
UPDATE AUGE_SEGUNDOFACTOR
SET SEFA_INTENTOS_FALLIDOS = 0, SEFA_FECHA_ULTIMO_FALLO = NULL, SEFA_BLOQUEADO_HASTA = NULL
WHERE SISU_ID = :sisuId";

    private const string FalloSql = @"
UPDATE AUGE_SEGUNDOFACTOR
SET SEFA_INTENTOS_FALLIDOS = :intentos, SEFA_FECHA_ULTIMO_FALLO = :fechaFallo, SEFA_BLOQUEADO_HASTA = :bloqueadoHasta
WHERE SISU_ID = :sisuId";

    private const string CodigosSql = @"
SELECT CORE_ID, CORE_HASH, CORE_USADO
FROM AUGE_CODIGORECUPERACION
WHERE SISU_ID = :sisuId
ORDER BY CORE_ID";

    private const string MarcarUsadoSql = @"
UPDATE AUGE_CODIGORECUPERACION
SET CORE_USADO = 1, CORE_FECHA_USO = SYSTIMESTAMP
WHERE CORE_ID = :id AND SISU_ID = :sisuId AND CORE_USADO = 0";

    private const string BorrarCodigosSql = "DELETE FROM AUGE_CODIGORECUPERACION WHERE SISU_ID = :sisuId";

    private const string InsertarCodigoSql = @"
INSERT INTO AUGE_CODIGORECUPERACION (CORE_ID, SISU_ID, CORE_HASH, CORE_USADO, CORE_FECHA_CREACION)
VALUES (SAUGE_CODIGORECUPERACION.NEXTVAL, :sisuId, :hash, 0, SYSTIMESTAMP)";

    private const string BorrarSql = "DELETE FROM AUGE_SEGUNDOFACTOR WHERE SISU_ID = :sisuId";

    public async Task<SegundoFactorFila?> LeerAsync(long sisuId, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await AbrirAsync(cancellationToken);
            var fila = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(SelectSql, new { sisuId }, cancellationToken: cancellationToken));
            return fila is null ? null : Mapear(fila);
        }
        catch (OracleException ex) when (ex.Number is TablaInexistenteOraCode or SecuenciaInexistenteOraCode)
        {
            AvisarScriptFaltante(ex);
            throw;
        }
    }

    public async Task<IReadOnlyList<EstadoSegundoFactorUsuario>> ListarEstadosAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await AbrirAsync(cancellationToken);
            var filas = await connection.QueryAsync(new CommandDefinition(EstadosSql, cancellationToken: cancellationToken));
            return filas.Select(fila =>
            {
                var valores = (IDictionary<string, object?>)fila;
                var activo = valores["SEFA_ESTADO"] is not null && Convert.ToInt32(valores["SEFA_ESTADO"]) == SegundoFactorFila.EstadoActivo;
                return new EstadoSegundoFactorUsuario(
                    Convert.ToInt64(valores["SISU_ID"]),
                    activo ? EstadoSegundoFactor.Activo : EstadoSegundoFactor.Pendiente,
                    activo && valores["SEFA_FECHA_CONFIRMACION"] is { } fecha ? Convert.ToDateTime(fecha) : null);
            }).ToList();
        }
        catch (OracleException ex) when (ex.Number is TablaInexistenteOraCode or SecuenciaInexistenteOraCode)
        {
            AvisarScriptFaltante(ex);
            throw;
        }
    }

    public async Task<T> EnTransaccionAsync<T>(long sisuId, Func<ISegundoFactorTransaccion, SegundoFactorFila?, Task<T>> operacion, CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                return await EjecutarAsync(sisuId, operacion, reintentarCarrera: true, cancellationToken);
            }
            catch (CarreraPrimeraInscripcionException)
            {
                // A concurrent first enrolment inserted the row after our read (a missing row cannot be locked):
                // everything was rolled back; once more, the row now exists and is locked. Any further ORA-00001
                // propagates.
                return await EjecutarAsync(sisuId, operacion, reintentarCarrera: false, cancellationToken);
            }
        }
        catch (OracleException ex) when (ex.Number is TablaInexistenteOraCode or SecuenciaInexistenteOraCode)
        {
            AvisarScriptFaltante(ex);
            throw;
        }
    }

    private async Task<T> EjecutarAsync<T>(long sisuId, Func<ISegundoFactorTransaccion, SegundoFactorFila?, Task<T>> operacion, bool reintentarCarrera,
        CancellationToken cancellationToken)
    {
        using var connection = await AbrirAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var fila = await BloquearAsync(connection, transaction, sisuId, cancellationToken);
        T resultado;
        try
        {
            resultado = await operacion(new Transaccion(connection, transaction, sisuId, logger, cancellationToken), fila);
        }
        catch (OracleException ex) when (reintentarCarrera && fila is null && EsCarreraPrimeraInscripcion(ex))
        {
            throw new CarreraPrimeraInscripcionException(ex);
        }

        transaction.Commit();
        return resultado;
    }

    private Task<SegundoFactorFila?> BloquearAsync(IDbConnection connection, IDbTransaction transaction, long sisuId, CancellationToken cancellationToken)
        => BloquearEnrolamientoAsync(connection, transaction, sisuId, logger, cancellationToken);

    /// <summary>
    /// Locks and reads the user's enrolment row in the caller's transaction (null if none), with the bounded wait of
    /// every second-factor operation (409 <see cref="OcupadoMessage"/> past it). Also used by the superadmin's
    /// per-user switch (odd/tasks/doble-factor-por-usuario.md T3), which keeps the same lock order: this row first.
    /// </summary>
    internal static async Task<SegundoFactorFila?> BloquearEnrolamientoAsync(IDbConnection connection, IDbTransaction transaction, long sisuId, ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            var fila = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(BloquearSql, new { sisuId }, transaction, cancellationToken: cancellationToken));
            return fila is null ? null : (SegundoFactorFila)Mapear(fila);
        }
        catch (OracleException ex) when (ex.Number is EsperaBloqueoAgotadaOraCode or RecursoOcupadoOraCode)
        {
            logger.LogWarning(ex,
                "El registro de doble factor de SISU_ID {SisuId} siguió bloqueado por otra solicitud más de {Segundos} s (ORA-{Codigo:00000}); se rechaza la operación con 409 para reintentar.",
                sisuId, EsperaBloqueoSegundos, ex.Number);
            throw new ConflictException(OcupadoMessage);
        }
    }

    // Only the first-insert race: ORA-00001 on the enrolment primary key while the locked read found no row. The
    // constraint name is parsed like every other Oracle error (OracleOperationException.Constraint, "OWNER.NAME").
    private static bool EsCarreraPrimeraInscripcion(OracleException ex)
        => ex.Number == ClaveDuplicadaOraCode
            && new OracleOperationException(nameof(EnTransaccionAsync), new Dictionary<string, object?>(), ex.Number, ex.Message).Constraint is { } restriccion
            && string.Equals(restriccion[(restriccion.LastIndexOf('.') + 1)..].Trim('"'), PkSegundoFactor, StringComparison.OrdinalIgnoreCase);

    private sealed class CarreraPrimeraInscripcionException(OracleException inner)
        : Exception("Concurrent first second-factor enrolment (ORA-00001 on PK_AUGE_SEGUNDOFACTOR).", inner);

    private void AvisarScriptFaltante(OracleException ex)
    {
        if (avisoScriptFaltante.TryFire())
        {
            logger.LogWarning(ex,
                "Las tablas del doble factor no están instaladas (ORA-{Codigo:00000}): aplique el script Database/SeguridadAccesos/F3-T2-SEGUNDO_FACTOR.sql. Mientras tanto el enrolamiento y la verificación del segundo factor fallan. Este aviso se registra una sola vez por proceso.",
                ex.Number);
        }
    }

    private static SegundoFactorFila Mapear(dynamic fila)
    {
        var valores = (IDictionary<string, object?>)fila;
        return new SegundoFactorFila(
            Convert.ToInt64(valores["SISU_ID"]),
            Convert.ToString(valores["SEFA_SECRETO"]) ?? string.Empty,
            Convert.ToInt32(valores["SEFA_ESTADO"]),
            valores["SEFA_ULTIMO_PASO"] is null ? null : Convert.ToInt64(valores["SEFA_ULTIMO_PASO"]),
            valores["SEFA_INTENTOS_FALLIDOS"] is null ? 0 : Convert.ToInt32(valores["SEFA_INTENTOS_FALLIDOS"]),
            valores["SEFA_FECHA_ULTIMO_FALLO"] is null ? null : Convert.ToDateTime(valores["SEFA_FECHA_ULTIMO_FALLO"]),
            valores["SEFA_BLOQUEADO_HASTA"] is null ? null : Convert.ToDateTime(valores["SEFA_BLOQUEADO_HASTA"]));
    }

    /// <summary>
    /// Deletes the user's recovery codes, then the enrolment row, in the caller's transaction (FK_CORE_SEFA has no
    /// cascade: codes first). The reset (RF-F3-8) and the superadmin's switch-off (doble-factor-por-usuario T3, S4) use it.
    /// </summary>
    internal static async Task EliminarEnrolamientoAsync(IDbConnection connection, IDbTransaction transaction, long sisuId, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition(BorrarCodigosSql, new { sisuId }, transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(BorrarSql, new { sisuId }, transaction, cancellationToken: cancellationToken));
    }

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
            connection.Dispose();
            throw;
        }
    }

    private sealed class Transaccion(IDbConnection connection, IDbTransaction transaction, long sisuId, ILogger logger, CancellationToken cancellationToken) : ISegundoFactorTransaccion
    {
        public Task InsertarPendienteAsync(string secretoCifrado) => Ejecutar(InsertarPendienteSql, new { sisuId, secreto = secretoCifrado });

        public Task ReemplazarPendienteAsync(string secretoCifrado) => Ejecutar(ReemplazarPendienteSql, new { secreto = secretoCifrado, sisuId });

        public Task ActivarAsync(long paso) => Ejecutar(ActivarSql, new { paso, sisuId });

        public Task RegistrarAciertoAsync(long? paso)
            => paso is { } valor ? Ejecutar(AciertoTotpSql, new { paso = valor, sisuId }) : Ejecutar(AciertoSql, new { sisuId });

        public Task RegistrarFalloAsync(int intentos, DateTime fechaFallo, DateTime? bloqueadoHasta)
            => Ejecutar(FalloSql, new { intentos, fechaFallo, bloqueadoHasta, sisuId });

        public async Task<IReadOnlyList<CodigoRecuperacionFila>> LeerCodigosAsync()
        {
            var filas = await connection.QueryAsync(new CommandDefinition(CodigosSql, new { sisuId }, transaction, cancellationToken: cancellationToken));
            return filas.Select(fila =>
            {
                var valores = (IDictionary<string, object?>)fila;
                return new CodigoRecuperacionFila(
                    Convert.ToInt64(valores["CORE_ID"]),
                    Convert.ToString(valores["CORE_HASH"]) ?? string.Empty,
                    valores["CORE_USADO"] is not null && Convert.ToInt32(valores["CORE_USADO"]) == 1);
            }).ToList();
        }

        // T3b: exactly one unused row must change; otherwise the operation fails and is rolled back (never a code
        // accepted without being spent).
        public async Task MarcarCodigoUsadoAsync(long codigoId)
        {
            var filas = await Ejecutar(MarcarUsadoSql, new { id = codigoId, sisuId });
            if (filas != 1)
            {
                throw new InvalidOperationException(
                    $"The recovery code {codigoId} of SISU_ID {sisuId} was not marked as used ({filas} rows changed); the operation is rolled back.");
            }
        }

        public async Task ReemplazarCodigosAsync(IReadOnlyList<string> hashes)
        {
            await Ejecutar(BorrarCodigosSql, new { sisuId });
            foreach (var hash in hashes)
            {
                await Ejecutar(InsertarCodigoSql, new { sisuId, hash });
            }
        }

        public Task EliminarAsync() => EliminarEnrolamientoAsync(connection, transaction, sisuId, cancellationToken);

        public Task AuditarAsync(RegistroAuditoria registro) => AuditoriaEscritura.InsertarAsync(connection, transaction, registro, logger, cancellationToken);

        // T5: the shared account rules, on this transaction (the enrolment row is already locked).
        public Task ExigirPermisoSobreObjetivoAsync(long actorSisuId)
            => SuperAdminProteccion.ExigirPermisoSobreObjetivoAsync(connection, transaction, sisuId, actorSisuId, cancellationToken);

        public async Task<CuentaSuperAdminResultado?> ExigirCuentaSuperAdminAsync(long actorSisuId)
            => (await SuperAdminPerfilRepository.BloquearCuentaAsync(connection, transaction, sisuId, actorSisuId, cancellationToken)).Rechazo;

        private Task<int> Ejecutar(string sql, object parametros)
            => connection.ExecuteAsync(new CommandDefinition(sql, parametros, transaction, cancellationToken: cancellationToken));
    }
}
