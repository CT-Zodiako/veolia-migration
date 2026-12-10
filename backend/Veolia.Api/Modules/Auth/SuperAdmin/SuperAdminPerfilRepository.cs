using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// Grants and revokes AUGE_SISUSUARIO.SISU_SUPERADMIN (F6-T1-SISU_SUPERADMIN.sql) from the superadmin
/// screen. One transaction: lock the active superadmins (<see cref="SuperAdminBloqueo"/>), lock the
/// target, decide, update the flag and last-change date, write the audit row (RF-F6-6), commit. Any
/// rejection rolls back without writing. T8b: the password reset and deactivation/reactivation of superadmin
/// accounts follow the same lock order and reuse the users' shared writes (<see cref="UsuarioEscritura"/>).
/// odd/tasks/doble-factor-por-usuario.md T3: the list carries SISU_DOBLEFACTOR, and the superadmin turns it on or off
/// (<see cref="CambiarDobleFactorAsync"/>).
/// </summary>
public class SuperAdminPerfilRepository(IOracleConnectionFactory connectionFactory, ILogger<SuperAdminPerfilRepository> logger) : ISuperAdminPerfilRepository
{
    public SuperAdminPerfilRepository(IOracleConnectionFactory connectionFactory)
        : this(connectionFactory, NullLogger<SuperAdminPerfilRepository>.Instance)
    {
    }

    // odd/tasks/politica-clave-parametrizable.md T2 (S5): SISU_BLOQUEADO (F9-T2-SISU_BLOQUEO.sql); before that script the list
    // is read without it (ORA-00904, every user unlocked) and the missing script is warned once per process.
    private const string ListarSql = @"
SELECT SISU_ID, SISU_NOMBRES, SISU_APELLIDOS, SISU_CORREO, SISU_ESTADO, SISU_SUPERADMIN, SISU_DOBLEFACTOR, SISU_BLOQUEADO
FROM AUGE_SISUSUARIO
ORDER BY SISU_APELLIDOS, SISU_NOMBRES, SISU_ID";

    private const string ListarSinBloqueoSql = @"
SELECT SISU_ID, SISU_NOMBRES, SISU_APELLIDOS, SISU_CORREO, SISU_ESTADO, SISU_SUPERADMIN, SISU_DOBLEFACTOR
FROM AUGE_SISUSUARIO
ORDER BY SISU_APELLIDOS, SISU_NOMBRES, SISU_ID";

    private static readonly OnceWarningLatch AvisoBloqueoFaltante = new();

    // ORA-00904 "invalid identifier".
    private const int InvalidIdentifierOraCode = 904;

    private const string ObjetivoSql = "SELECT SISU_ESTADO, SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE";

    private const string UpdateSql = "UPDATE AUGE_SISUSUARIO SET SISU_SUPERADMIN = :valor, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id";

    // doble-factor-por-usuario T3 (F8-T1-SISU_DOBLEFACTOR.sql): the target's flag, read and written on its locked row.
    private const string ObjetivoDobleFactorSql = "SELECT SISU_SUPERADMIN, SISU_DOBLEFACTOR FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE";

    private const string UpdateDobleFactorSql = "UPDATE AUGE_SISUSUARIO SET SISU_DOBLEFACTOR = :valor, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id";

    private const string CampoDobleFactorExigido = "Doble factor exigido";

    public async Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        IEnumerable<dynamic> rows;
        try
        {
            rows = await connection.QueryAsync(new CommandDefinition(ListarSql, cancellationToken: cancellationToken));
        }
        catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
        {
            rows = await connection.QueryAsync(new CommandDefinition(ListarSinBloqueoSql, cancellationToken: cancellationToken));
            if (AvisoBloqueoFaltante.TryFire())
            {
                logger.LogWarning(
                    "La columna de bloqueo por intentos de AUGE_SISUSUARIO no existe (ORA-00904): aplique el script Database/SeguridadAccesos/F9-T2-SISU_BLOQUEO.sql. Mientras tanto Superadministradores no muestra cuentas bloqueadas. Este aviso se registra una sola vez por proceso.");
            }
        }

        return rows.Select(row =>
        {
            var values = (IDictionary<string, object?>)row;
            return new UsuarioPerfil(
                Convert.ToInt64(values["SISU_ID"]),
                Convert.ToString(values["SISU_NOMBRES"]) ?? string.Empty,
                Convert.ToString(values["SISU_APELLIDOS"]) ?? string.Empty,
                Convert.ToString(values["SISU_CORREO"]) ?? string.Empty,
                values["SISU_ESTADO"] is not null && Convert.ToInt32(values["SISU_ESTADO"]) == 1,
                values["SISU_SUPERADMIN"] is not null && Convert.ToInt32(values["SISU_SUPERADMIN"]) == 1,
                DobleFactor: values["SISU_DOBLEFACTOR"] is not null && Convert.ToInt32(values["SISU_DOBLEFACTOR"]) == 1,
                Bloqueado: values.TryGetValue("SISU_BLOQUEADO", out var bloqueado) && bloqueado is not null && Convert.ToInt32(bloqueado) == 1);
        }).ToList();
    }

    /// <summary>
    /// odd/tasks/doble-factor-por-usuario.md T3 (S4, S5, S7). The own account is refused before anything is read (like the
    /// superadmin's second-factor reset). Then one transaction: to switch off, the user's enrolment row first (the reset's
    /// lock order, bounded wait); the active superadmins (<see cref="SuperAdminBloqueo"/>, the actor re-checked on them);
    /// the target row. Any user may be the target (normal or superadmin account, active or not). A value already set is
    /// SinCambio and writes nothing. Otherwise the flag and last-change date are updated, switching off also deletes the
    /// recovery codes and the enrolment (<see cref="SegundoFactorRepository.EliminarEnrolamientoAsync"/>; the user must scan
    /// a new QR if it is switched on again), and each change gets its audit row; commit. Rejections roll back.
    /// T3b (native review R3-003): switching off deletes even when the locking read found no enrolment (a no-op then), so
    /// one inserted after that read cannot survive with the flag at 0; the SEGUNDO_FACTOR_RESTABLECIDO audit row is only
    /// written for a row that was found. R4-001/R3-001: an enrolment row locked past the bounded wait throws the reset's
    /// <see cref="Veolia.Api.Exceptions.ConflictException"/> (409 <see cref="SegundoFactorRepository.OcupadoMessage"/>)
    /// before anything is written.
    /// </summary>
    public async Task<CambioDobleFactorResultado> CambiarDobleFactorAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
    {
        if (objetivoSisuId == actorSisuId)
        {
            return new CambioDobleFactorResultado(CuentaSuperAdminResultado.MismaCuenta);
        }

        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var enrolamiento = activo ? null : await SegundoFactorRepository.BloquearEnrolamientoAsync(connection, transaction, objetivoSisuId, logger, cancellationToken);

        var activos = await SuperAdminBloqueo.BloquearActivosAsync(connection, transaction, cancellationToken);
        if (!activos.Contains(actorSisuId))
        {
            return new CambioDobleFactorResultado(CuentaSuperAdminResultado.ActorNoSuperAdmin);
        }

        var row = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(ObjetivoDobleFactorSql, new { id = objetivoSisuId }, transaction, cancellationToken: cancellationToken));
        if (row is null)
        {
            return new CambioDobleFactorResultado(CuentaSuperAdminResultado.UsuarioNoEncontrado);
        }

        var values = (IDictionary<string, object?>)row;
        var objetivoSuperAdmin = values["SISU_SUPERADMIN"] is not null && Convert.ToInt32(values["SISU_SUPERADMIN"]) == 1;
        var actual = values["SISU_DOBLEFACTOR"] is not null && Convert.ToInt32(values["SISU_DOBLEFACTOR"]) == 1;
        if (actual == activo)
        {
            return new CambioDobleFactorResultado(CuentaSuperAdminResultado.SinCambio, objetivoSuperAdmin);
        }

        await connection.ExecuteAsync(new CommandDefinition(UpdateDobleFactorSql, new { valor = activo ? 1 : 0, id = objetivoSisuId }, transaction, cancellationToken: cancellationToken));
        if (!activo)
        {
            await SegundoFactorRepository.EliminarEnrolamientoAsync(connection, transaction, objetivoSisuId, cancellationToken);
        }

        await AuditoriaEscritura.InsertarAsync(connection, transaction, new RegistroAuditoria(
            activo ? AuditoriaTipos.SegundoFactorHabilitado : AuditoriaTipos.SegundoFactorDeshabilitado,
            actorSisuId,
            objetivoSisuId,
            CampoDobleFactorExigido,
            AuditoriaEscritura.SiNo(actual),
            AuditoriaEscritura.SiNo(activo)), logger, cancellationToken);
        if (enrolamiento is not null)
        {
            // Same row as the reset (RF-F3-8): the enrolment state before the delete.
            await AuditoriaEscritura.InsertarAsync(connection, transaction, new RegistroAuditoria(
                AuditoriaTipos.SegundoFactorRestablecido,
                actorSisuId,
                objetivoSisuId,
                SegundoFactorService.CampoDobleFactor,
                enrolamiento.Estado == SegundoFactorFila.EstadoActivo ? SegundoFactorService.ValorActivo : SegundoFactorService.ValorPendiente,
                SegundoFactorService.ValorSinEnrolar), logger, cancellationToken);
        }

        transaction.Commit();
        return new CambioDobleFactorResultado(CuentaSuperAdminResultado.Aplicado, objetivoSuperAdmin);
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
