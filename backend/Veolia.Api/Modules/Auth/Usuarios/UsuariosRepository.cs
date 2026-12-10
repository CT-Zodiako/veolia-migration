using Dapper;
using System.Data;
using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Usuarios;

public class UsuariosRepository(IOracleConnectionFactory connectionFactory, ILogger<UsuariosRepository> logger, OnceWarningLatch missingColumnsWarning) : IUsuariosRepository
{
    private static readonly OnceWarningLatch ProcessMissingColumnsWarning = new();

    public UsuariosRepository(IOracleConnectionFactory connectionFactory, ILogger<UsuariosRepository> logger)
        : this(connectionFactory, logger, ProcessMissingColumnsWarning)
    {
    }

    public UsuariosRepository(IOracleConnectionFactory connectionFactory)
        : this(connectionFactory, NullLogger<UsuariosRepository>.Instance)
    {
    }

    // The six columns of the legacy positional INSERT (auth/controller.js) plus the F5 dates
    // (RF-F5-2, Database/SeguridadAccesos/F5-T4-SISU_FECHAS.sql): creation and last change, and the
    // deactivation date when the user is created inactive (T4 verifier A2). The id is read from
    // SAUGE_SISUSUARIO first so the audit row of the same transaction can reference the new user.
    public const string RegistroInsertSql = @"
INSERT INTO AUGE_SISUSUARIO (
    SISU_ID,
    SISU_NOMBRES,
    SISU_APELLIDOS,
    SISU_CORREO,
    SISU_PASS,
    SISU_ESTADO,
    SISU_FECHA_CREACION,
    SISU_FECHA_MODIFICACION,
    SISU_FECHA_DESACTIVACION)
VALUES (:id, :nombre, :apellido, :correo, :password, :estado, SYSDATE, SYSDATE,
    CASE WHEN :estado = 1 THEN NULL ELSE SYSDATE END)";

    private const string NextIdSql = "SELECT SAUGE_SISUSUARIO.NEXTVAL FROM DUAL";

    private const string UsuarioBloqueadoSql = @"
SELECT SISU_NOMBRES, SISU_APELLIDOS, SISU_CORREO, SISU_ESTADO
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :id
FOR UPDATE";

    // RF-F5-6: the three dates are returned as is; NULL ("No disponible", D10) for users created before F5.
    private const string UsuarioColumnasF5 = @"
    SISU_ID,
    SISU_NOMBRES AS SISU_NOMBRE,
    SISU_APELLIDOS AS SISU_APELLIDO,
    SISU_CORREO,
    SISU_ESTADO,
    SISU_FECHA_CREACION,
    SISU_FECHA_MODIFICACION,
    SISU_FECHA_DESACTIVACION";

    // odd/tasks/politica-clave-parametrizable.md T2 (S5): SISU_BLOQUEADO (1 = locked by failed passwords) for the
    // "Bloqueado" badge and the unlock action; 0 before F9-T2-SISU_BLOQUEO.sql (ORA-00904, UsuarioColumnasSinBloqueo).
    private const string UsuarioColumnas = UsuarioColumnasF5 + @",
    SISU_BLOQUEADO";

    private const string UsuarioColumnasSinBloqueo = UsuarioColumnasF5 + @",
    0 AS SISU_BLOQUEADO";

    // T4b (L16): same response shape before the F5 scripts (ORA-00904), with the dates NULL.
    private const string UsuarioColumnasSinF5 = @"
    SISU_ID,
    SISU_NOMBRES AS SISU_NOMBRE,
    SISU_APELLIDOS AS SISU_APELLIDO,
    SISU_CORREO,
    SISU_ESTADO,
    NULL AS SISU_FECHA_CREACION,
    NULL AS SISU_FECHA_MODIFICACION,
    NULL AS SISU_FECHA_DESACTIVACION,
    0 AS SISU_BLOQUEADO";

    // T4b (L17): rows the caller may not change (superadmins, for a caller who is not superadmin), so the
    // screen can hide the actions the server refuses anyway.
    private const string ProtegidoColumna = ",\n    CASE WHEN SISU_SUPERADMIN = 1 THEN 1 ELSE 0 END AS SISU_PROTEGIDO";
    private const string NoProtegidoColumna = ",\n    0 AS SISU_PROTEGIDO";

    private const string ListaOrden = @"
FROM AUGE_SISUSUARIO
ORDER BY SISU_APELLIDOS, SISU_NOMBRES, SISU_ID";

    private const string DetalleFiltro = @"
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :id";

    // ORA-00904 "invalid identifier": the F5 date columns (or the F6 flag) do not exist yet.
    private const int InvalidIdentifierOraCode = 904;

    public async Task<(int Status, string Response, string Msg)> SetChangePassAsync(long sisuId, string oldPass, string newPass, string confirmPass, CancellationToken cancellationToken)
    {
        if (!string.Equals(newPass, confirmPass, StringComparison.Ordinal))
        {
            return (403, "Las contraseñas no coinciden", "Las contraseñas no coinciden");
        }

        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var currentPass = await connection.QueryFirstOrDefaultAsync<string>(
                new CommandDefinition(ClaveActualSql, new { sisuId }, cancellationToken: cancellationToken));

            if (string.IsNullOrEmpty(currentPass))
            {
                return (403, "Usuario no encontrado", "Usuario no encontrado");
            }

            if (!BCrypt.Net.BCrypt.Verify(oldPass, currentPass))
            {
                return (403, "Contraseña actual inválida", "Contraseña actual inválida");
            }

            var hashedNewPass = UsuarioEscritura.HashClave(newPass);
            using var transaction = connection.BeginTransaction();
            // F5: the user's own change, audited without any password value.
            if (await UsuarioEscritura.CambiarClavePropiaAsync(connection, transaction, sisuId, hashedNewPass, logger, cancellationToken) <= 0)
            {
                return (500, "No se actualizó la contraseña", "No se actualizó la contraseña");
            }

            transaction.Commit();
            return (200, "OK", "Contraseña actualizada");
        }
        catch (Exception ex)
        {
            return (500, ex.Message, "No se pudo cambiar la contraseña");
        }
    }

    // Stored hash of an active user (own change and forced change).
    private const string ClaveActualSql = @"
SELECT SISU_PASS
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :sisuId
  AND SISU_ESTADO = 1";

    // T3b (L10 item 4): the forced change reads (and writes) only an unlocked account.
    private const string ClaveActualDesbloqueadaSql = ClaveActualSql + @"
  AND SISU_BLOQUEADO = 0";

    /// <summary>
    /// odd/tasks/politica-clave-parametrizable.md T3 (S6): the forced change at login. The current password is refused before
    /// anything is claimed or written; the change token is claimed right before the write (a refused attempt keeps it), and
    /// the password is stored with the own-change write and audit (<see cref="UsuarioEscritura.CambiarClavePropiaAsync"/>).
    /// Unlike SetChangePassAsync, errors propagate (the global handler answers 500 and logs them).
    /// T3b (L10 item 4): a locked account is not found (read and write filter SISU_BLOQUEADO = 0, so a lock taken after the
    /// read changes no row); before F9-T2 (ORA-00904 on that column) there is no lockout and the plain statements run.
    /// T3c (L11 items 1, 2): <paramref name="alConfirmar"/> runs right before the commit, so the caller tells a failure that
    /// stored nothing (rolled back) from one whose commit may have stored the password.
    /// </summary>
    public async Task<CambioClaveObligatorioResultado> CambiarClaveObligatoriaAsync(long sisuId, string newPass, Func<bool> reclamarCambio, Action alConfirmar,
        CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var conBloqueo = true;
        string? currentPass;
        try
        {
            currentPass = await connection.QueryFirstOrDefaultAsync<string>(
                new CommandDefinition(ClaveActualDesbloqueadaSql, new { sisuId }, cancellationToken: cancellationToken));
        }
        catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
        {
            conBloqueo = false;
            currentPass = await connection.QueryFirstOrDefaultAsync<string>(
                new CommandDefinition(ClaveActualSql, new { sisuId }, cancellationToken: cancellationToken));
        }

        if (string.IsNullOrEmpty(currentPass))
        {
            return CambioClaveObligatorioResultado.UsuarioNoEncontrado;
        }

        if (BCrypt.Net.BCrypt.Verify(newPass, currentPass))
        {
            return CambioClaveObligatorioResultado.ClaveRepetida;
        }

        var hash = UsuarioEscritura.HashClave(newPass);
        if (!reclamarCambio())
        {
            return CambioClaveObligatorioResultado.CambioNoVigente;
        }

        using var transaction = connection.BeginTransaction();
        if (await UsuarioEscritura.CambiarClavePropiaAsync(connection, transaction, sisuId, hash, logger, cancellationToken, soloDesbloqueada: conBloqueo) <= 0)
        {
            return CambioClaveObligatorioResultado.UsuarioNoEncontrado;
        }

        alConfirmar();
        transaction.Commit();
        return CambioClaveObligatorioResultado.Cambiada;
    }

    public Task<IReadOnlyList<object>> GetAllUsersAsync(bool marcarProtegidos, CancellationToken cancellationToken)
        => LeerUsuariosAsync(
            "SELECT" + UsuarioColumnas + (marcarProtegidos ? ProtegidoColumna : NoProtegidoColumna) + ListaOrden,
            "SELECT" + UsuarioColumnasSinBloqueo + (marcarProtegidos ? ProtegidoColumna : NoProtegidoColumna) + ListaOrden,
            "SELECT" + UsuarioColumnasSinF5 + NoProtegidoColumna + ListaOrden,
            null, cancellationToken);

    public async Task<UserMutationRepositoryResult> RegistroAsync(string nombre, string apellido, string correo, string password, int estado, long actorSisuId, CancellationToken cancellationToken)
    {
        if (await EmailExistsAsync(correo, null, cancellationToken))
        {
            return new UserMutationRepositoryResult(true, null, DuplicateEmailMessage);
        }

        var hashedPassword = UsuarioEscritura.HashClave(password);
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var id = await connection.ExecuteScalarAsync<long>(new CommandDefinition(NextIdSql, transaction: transaction, cancellationToken: cancellationToken));
        var rowsAffected = await connection.ExecuteAsync(
            new CommandDefinition(RegistroInsertSql, new { id, nombre, apellido, correo, password = hashedPassword, estado }, transaction, cancellationToken: cancellationToken));

        // RF-F5-7/8: the creation, with the readable data of the new user (never the password).
        await AuditoriaEscritura.InsertarAsync(connection, transaction, new RegistroAuditoria(
            AuditoriaTipos.UsuarioCreado, actorSisuId, id, "Usuario", null,
            $"{nombre} {apellido} <{correo}> ({AuditoriaEscritura.Estado(estado)})"), logger, cancellationToken);
        transaction.Commit();

        return new UserMutationRepositoryResult(false, new { rowsAffected });
    }

    /// <summary>
    /// F5 RF-F5-3..5, RF-F5-7/8 and F6 RF-F6-5, one transaction: when the user may be deactivated the
    /// active superadmins are locked first (<see cref="SuperAdminBloqueo"/>), then the user row; the
    /// last active superadmin is never deactivated. Only real changes are written: the last-change date,
    /// the deactivation date (set on deactivation, cleared on reactivation, D11) and one audit row per
    /// changed field.
    /// </summary>
    public async Task<UserMutationRepositoryResult> UpdateUsuarioAsync(long id, string nombre, string apellido, string correo, int estado, long actorSisuId, CancellationToken cancellationToken)
    {
        if (await EmailExistsAsync(correo, id, cancellationToken))
        {
            return new UserMutationRepositoryResult(true, null, DuplicateEmailMessage);
        }

        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var superAdminsActivos = estado == 1
            ? []
            : await SuperAdminBloqueo.BloquearActivosAsync(connection, transaction, cancellationToken);
        await SuperAdminProteccion.ExigirPermisoSobreObjetivoAsync(connection, transaction, id, cancellationToken);

        var row = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(UsuarioBloqueadoSql, new { id }, transaction, cancellationToken: cancellationToken));
        if (row is null)
        {
            return new UserMutationRepositoryResult(false, new { rowsAffected = 0 });
        }

        if (SuperAdminBloqueo.EsUltimoActivo(superAdminsActivos, id))
        {
            return new UserMutationRepositoryResult(false, null, IsUltimoSuperAdmin: true);
        }

        var values = (IDictionary<string, object?>)row;
        var estadoAnterior = Convert.ToInt32(values["SISU_ESTADO"]);
        var cambios = new List<RegistroAuditoria>();
        AgregarCambio(cambios, actorSisuId, id, "Nombres", values["SISU_NOMBRES"] as string, nombre);
        AgregarCambio(cambios, actorSisuId, id, "Apellidos", values["SISU_APELLIDOS"] as string, apellido);
        AgregarCambio(cambios, actorSisuId, id, "Correo", values["SISU_CORREO"] as string, correo);

        // Any real estado change is written and audited (T4 verifier A1). Only crossing the active/
        // non-active boundary is an activation or deactivation and touches the deactivation date; a change
        // between two non-active values (e.g. 0 -> 2 via the API) is a plain modification of "Estado".
        var desactivacion = string.Empty;
        if (UsuarioEscritura.CalcularCambioEstado(estadoAnterior, estado, actorSisuId, id) is { } cambioEstado)
        {
            cambios.Add(cambioEstado.Auditoria);
            desactivacion = cambioEstado.FechaDesactivacionSql;
        }

        if (cambios.Count == 0)
        {
            return new UserMutationRepositoryResult(false, new { rowsAffected = 1 });
        }

        var sql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_NOMBRES = :nombre,
    SISU_APELLIDOS = :apellido,
    SISU_CORREO = :correo,
    SISU_ESTADO = :estado,
    SISU_FECHA_MODIFICACION = SYSDATE" + desactivacion + @"
WHERE SISU_ID = :id";

        var rowsAffected = await connection.ExecuteAsync(
            new CommandDefinition(sql, new { id, nombre, apellido, correo, estado }, transaction, cancellationToken: cancellationToken));
        foreach (var cambio in cambios)
        {
            await AuditoriaEscritura.InsertarAsync(connection, transaction, cambio, logger, cancellationToken);
        }

        transaction.Commit();
        return new UserMutationRepositoryResult(false, new { rowsAffected });
    }

    public Task<IReadOnlyList<object>> GetUserByIdAsync(long id, CancellationToken cancellationToken)
        => LeerUsuariosAsync("SELECT" + UsuarioColumnas + DetalleFiltro, "SELECT" + UsuarioColumnasSinBloqueo + DetalleFiltro,
            "SELECT" + UsuarioColumnasSinF5 + DetalleFiltro, new { id }, cancellationToken);

    /// <summary>
    /// T4b (L16): the users screen keeps working before the F5 scripts, without dates; politica-clave-parametrizable T2:
    /// before F9-T2 only the lockout flag is missing (read as 0). The script that is missing is warned once per process.
    /// </summary>
    private async Task<IReadOnlyList<object>> LeerUsuariosAsync(string sql, string sqlSinBloqueo, string sqlSinF5, object? parameters, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        try
        {
            var rows = await connection.QueryAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken));
            return rows.Select(ToDictionaryObject).ToList();
        }
        catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
        {
            // A missing column: read again without the F9-T2 flag, then without the F5 dates.
        }

        try
        {
            var rows = await connection.QueryAsync(new CommandDefinition(sqlSinBloqueo, parameters, cancellationToken: cancellationToken));
            if (missingColumnsWarning.TryFire())
            {
                logger.LogWarning(
                    "La columna de bloqueo por intentos de AUGE_SISUSUARIO no existe (ORA-00904): aplique el script Database/SeguridadAccesos/F9-T2-SISU_BLOQUEO.sql. Mientras tanto la lista y el detalle de usuarios no muestran cuentas bloqueadas. Este aviso se registra una sola vez por proceso.");
            }

            return rows.Select(ToDictionaryObject).ToList();
        }
        catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
        {
            if (missingColumnsWarning.TryFire())
            {
                logger.LogWarning(
                    "Las columnas de fechas de AUGE_SISUSUARIO no existen (ORA-00904): aplique los scripts Database/SeguridadAccesos/F5-T4-SISU_FECHAS.sql y F5-T4-AUDITORIA.sql. Mientras tanto la lista y el detalle de usuarios se muestran sin fechas y los cambios de usuarios fallan sin aplicarse. Este aviso se registra una sola vez por proceso.");
            }

            var rows = await connection.QueryAsync(new CommandDefinition(sqlSinF5, parameters, cancellationToken: cancellationToken));
            return rows.Select(ToDictionaryObject).ToList();
        }
    }

    public async Task ResetPassAsync(long id, string newPass, long actorSisuId, CancellationToken cancellationToken)
    {
        var hashedNewPass = UsuarioEscritura.HashClave(newPass);

        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        await SuperAdminProteccion.ExigirPermisoSobreObjetivoAsync(connection, transaction, id, cancellationToken);

        // F5: the reset is audited as "Contraseña" without values; neither the password nor its hash.
        await UsuarioEscritura.RestablecerClaveAsync(connection, transaction, id, hashedNewPass, actorSisuId, logger, cancellationToken);
        transaction.Commit();
    }

    private const string DuplicateEmailMessage = "El correo ya se encuentra registrado";

    private static void AgregarCambio(List<RegistroAuditoria> cambios, long actorSisuId, long id, string campo, string? anterior, string nuevo)
    {
        if (!string.Equals(anterior, nuevo, StringComparison.Ordinal))
        {
            cambios.Add(new RegistroAuditoria(AuditoriaTipos.UsuarioModificado, actorSisuId, id, campo, anterior, nuevo));
        }
    }

    private async Task<IDbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection();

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

    private object ToDictionaryObject(dynamic row)
        => ToDictionary(row);

    private static Dictionary<string, object?> ToDictionary(dynamic row)
    {
        if (row is IDictionary<string, object> dictionary)
        {
            return dictionary.ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        }

        return ((object)row)
            .GetType()
            .GetProperties()
            .ToDictionary(prop => prop.Name, prop => prop.GetValue(row));
    }

    private async Task<bool> EmailExistsAsync(string correo, long? excludeUserId, CancellationToken cancellationToken)
    {
        const string baseSql = @"
SELECT COUNT(1)
FROM AUGE_SISUSUARIO
WHERE LOWER(SISU_CORREO) = LOWER(:correo)";

        var sql = excludeUserId.HasValue
            ? $"{baseSql} AND SISU_ID <> :excludeUserId"
            : baseSql;

        using var connection = await OpenConnectionAsync(cancellationToken);
        var count = await connection.ExecuteScalarAsync<int>(
            new CommandDefinition(sql, new { correo, excludeUserId }, cancellationToken: cancellationToken));

        return count > 0;
    }
}
