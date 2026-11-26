using Dapper;
using System.Data;
using System.Data.Common;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Usuarios;

public class UsuariosRepository(IOracleConnectionFactory connectionFactory) : IUsuariosRepository
{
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
    private const string UsuarioColumnas = @"
    SISU_ID,
    SISU_NOMBRES AS SISU_NOMBRE,
    SISU_APELLIDOS AS SISU_APELLIDO,
    SISU_CORREO,
    SISU_ESTADO,
    SISU_FECHA_CREACION,
    SISU_FECHA_MODIFICACION,
    SISU_FECHA_DESACTIVACION";

    public async Task<(int Status, string Response, string Msg)> SetChangePassAsync(long sisuId, string oldPass, string newPass, string confirmPass, CancellationToken cancellationToken)
    {
        if (!string.Equals(newPass, confirmPass, StringComparison.Ordinal))
        {
            return (403, "Las contraseñas no coinciden", "Las contraseñas no coinciden");
        }

        const string currentPassSql = @"
SELECT SISU_PASS
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :sisuId
  AND SISU_ESTADO = 1";

        // F5 RF-F5-3: a password change is a change of the user.
        const string updateSql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_PASS = :newPass, SISU_FECHA_MODIFICACION = SYSDATE
WHERE SISU_ID = :sisuId
  AND SISU_ESTADO = 1";

        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            var currentPass = await connection.QueryFirstOrDefaultAsync<string>(
                new CommandDefinition(currentPassSql, new { sisuId }, cancellationToken: cancellationToken));

            if (string.IsNullOrEmpty(currentPass))
            {
                return (403, "Usuario no encontrado", "Usuario no encontrado");
            }

            if (!BCrypt.Net.BCrypt.Verify(oldPass, currentPass))
            {
                return (403, "Contraseña actual inválida", "Contraseña actual inválida");
            }

            var hashedNewPass = BCrypt.Net.BCrypt.HashPassword(newPass, workFactor: 10);
            using var transaction = connection.BeginTransaction();
            var rowsAffected = await connection.ExecuteAsync(
                new CommandDefinition(updateSql, new { newPass = hashedNewPass, sisuId }, transaction, cancellationToken: cancellationToken));

            if (rowsAffected <= 0)
            {
                return (500, "No se actualizó la contraseña", "No se actualizó la contraseña");
            }

            // F5: the user's own change, audited without any password value.
            await AuditoriaEscritura.InsertarAsync(connection, transaction,
                new RegistroAuditoria(AuditoriaTipos.ClaveCambiada, sisuId, sisuId, CampoContrasena, null, null), cancellationToken);
            transaction.Commit();
            return (200, "OK", "Contraseña actualizada");
        }
        catch (Exception ex)
        {
            return (500, ex.Message, "No se pudo cambiar la contraseña");
        }
    }

    public async Task<IReadOnlyList<object>> GetAllUsersAsync(CancellationToken cancellationToken)
    {
        const string sql = "SELECT" + UsuarioColumnas + @"
FROM AUGE_SISUSUARIO
ORDER BY SISU_APELLIDOS, SISU_NOMBRES, SISU_ID";

        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync(sql);
        return rows.Select(ToDictionaryObject).ToList();
    }

    public async Task<UserMutationRepositoryResult> RegistroAsync(string nombre, string apellido, string correo, string password, int estado, long actorSisuId, CancellationToken cancellationToken)
    {
        if (await EmailExistsAsync(correo, null, cancellationToken))
        {
            return new UserMutationRepositoryResult(true, null, DuplicateEmailMessage);
        }

        var hashedPassword = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 10);
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var id = await connection.ExecuteScalarAsync<long>(new CommandDefinition(NextIdSql, transaction: transaction, cancellationToken: cancellationToken));
        var rowsAffected = await connection.ExecuteAsync(
            new CommandDefinition(RegistroInsertSql, new { id, nombre, apellido, correo, password = hashedPassword, estado }, transaction, cancellationToken: cancellationToken));

        // RF-F5-7/8: the creation, with the readable data of the new user (never the password).
        await AuditoriaEscritura.InsertarAsync(connection, transaction, new RegistroAuditoria(
            AuditoriaTipos.UsuarioCreado, actorSisuId, id, "Usuario", null,
            $"{nombre} {apellido} <{correo}> ({AuditoriaEscritura.Estado(estado)})"), cancellationToken);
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
        if (estadoAnterior != estado)
        {
            var cruzaActivo = (estadoAnterior == 1) != (estado == 1);
            var tipo = !cruzaActivo ? AuditoriaTipos.UsuarioModificado
                : estado == 1 ? AuditoriaTipos.UsuarioActivado : AuditoriaTipos.UsuarioDesactivado;
            cambios.Add(new RegistroAuditoria(tipo, actorSisuId, id, "Estado",
                AuditoriaEscritura.Estado(estadoAnterior), AuditoriaEscritura.Estado(estado)));
            if (cruzaActivo)
            {
                desactivacion = estado == 1 ? ", SISU_FECHA_DESACTIVACION = NULL" : ", SISU_FECHA_DESACTIVACION = SYSDATE";
            }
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
            await AuditoriaEscritura.InsertarAsync(connection, transaction, cambio, cancellationToken);
        }

        transaction.Commit();
        return new UserMutationRepositoryResult(false, new { rowsAffected });
    }

    public async Task<IReadOnlyList<object>> GetUserByIdAsync(long id, CancellationToken cancellationToken)
    {
        const string sql = "SELECT" + UsuarioColumnas + @"
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :id";

        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync(sql, new { id });
        return rows.Select(ToDictionaryObject).ToList();
    }

    public async Task ResetPassAsync(long id, string newPass, long actorSisuId, CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_PASS = :newPass, SISU_FECHA_MODIFICACION = SYSDATE
WHERE SISU_ID = :id";

        var hashedNewPass = BCrypt.Net.BCrypt.HashPassword(newPass, workFactor: 10);

        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var rowsAffected = await connection.ExecuteAsync(
            new CommandDefinition(sql, new { id, newPass = hashedNewPass }, transaction, cancellationToken: cancellationToken));

        // F5: the reset is audited as "Contraseña" without values; neither the password nor its hash.
        if (rowsAffected > 0)
        {
            await AuditoriaEscritura.InsertarAsync(connection, transaction,
                new RegistroAuditoria(AuditoriaTipos.ClaveRestablecida, actorSisuId, id, CampoContrasena, null, null), cancellationToken);
        }

        transaction.Commit();
    }

    private const string DuplicateEmailMessage = "El correo ya se encuentra registrado";
    private const string CampoContrasena = "Contraseña";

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
