using System.Data;
using Dapper;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Modules.Auth.Auditoria;

/// <summary>
/// F5 audit writes (RF-F5-3, -7, -8, -9, RF-F2-9, RF-F6-6): every repository that changes a user, its
/// assignments, the password policy or the superadmin profile calls this inside its own transaction,
/// so the change and its audit rows commit or roll back together (RNF: "en la misma operación").
/// </summary>
public static class AuditoriaEscritura
{
    // Column sizes of AUGE_AUDITORIA in bytes (F5-T4-AUDITORIA.sql).
    internal const int CampoMax = 100;
    internal const int ValorMax = 4000;

    public const string Ninguno = "Ninguno";

    // The e-mails are snapshots read in the same statement (no extra round trip); the target's is the
    // value after the change because the insert runs after it in the transaction.
    public const string InsertSql = @"
INSERT INTO AUGE_AUDITORIA (AUDI_ID, AUDI_FECHA, AUDI_TIPO, AUDI_SISU_ACTOR, AUDI_ACTOR_CORREO,
    AUDI_SISU_OBJETIVO, AUDI_OBJETIVO_CORREO, AUDI_CAMPO, AUDI_VALOR_ANTERIOR, AUDI_VALOR_NUEVO)
VALUES (SAUGE_AUDITORIA.NEXTVAL, SYSTIMESTAMP, :tipo, :actor,
    (SELECT SISU_CORREO FROM AUGE_SISUSUARIO WHERE SISU_ID = :actor),
    :objetivo, (SELECT SISU_CORREO FROM AUGE_SISUSUARIO WHERE SISU_ID = :objetivo),
    :campo, :anterior, :nuevo)";

    /// <summary>RF-F5-3: last-change date of a user whose assignments or profile changed.</summary>
    public const string UltimoCambioSql = "UPDATE AUGE_SISUSUARIO SET SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :sisuId";

    public static Task InsertarAsync(IDbConnection connection, IDbTransaction transaction, RegistroAuditoria registro, CancellationToken cancellationToken)
        => connection.ExecuteAsync(new CommandDefinition(InsertSql, new
        {
            tipo = registro.Tipo,
            actor = registro.ActorSisuId,
            objetivo = registro.ObjetivoSisuId,
            campo = LogAccesoRegistrador.CortarBytes(registro.Campo, CampoMax),
            anterior = Cortar(registro.ValorAnterior),
            nuevo = Cortar(registro.ValorNuevo)
        }, transaction, cancellationToken: cancellationToken));

    /// <summary>Active ids of an assignment (one id column), read inside the transaction.</summary>
    public static async Task<IReadOnlyList<long>> LeerIdsAsync(IDbConnection connection, IDbTransaction transaction, string sql, object parameters, CancellationToken cancellationToken)
        => (await connection.QueryAsync<long>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken))).ToList();

    /// <summary>
    /// Audits an assignment when the active set really changed (compared as sets) and updates the user's
    /// last-change date; an assignment that ends where it started writes nothing.
    /// </summary>
    public static async Task AuditarAsignacionAsync(IDbConnection connection, IDbTransaction transaction, string tipo, long actorSisuId,
        long objetivoSisuId, string campo, IReadOnlyList<long> antes, IReadOnlyList<long> despues, CancellationToken cancellationToken)
    {
        var anterior = Lista(antes);
        var nuevo = Lista(despues);
        if (anterior == nuevo)
        {
            return;
        }

        await connection.ExecuteAsync(new CommandDefinition(UltimoCambioSql, new { sisuId = objetivoSisuId }, transaction, cancellationToken: cancellationToken));
        await InsertarAsync(connection, transaction, new RegistroAuditoria(tipo, actorSisuId, objetivoSisuId, campo, anterior, nuevo), cancellationToken);
    }

    /// <summary>Sorted distinct ids ("1, 10"); an empty set is "Ninguno".</summary>
    public static string Lista(IEnumerable<long> ids)
    {
        var ordenados = ids.Distinct().Order().ToList();
        return ordenados.Count == 0 ? Ninguno : string.Join(", ", ordenados);
    }

    /// <summary>1 = Activo, 0 = Inactivo; any other stored value is non-active and keeps its number visible.</summary>
    public static string Estado(int estado) => estado switch
    {
        1 => "Activo",
        0 => "Inactivo",
        _ => $"Inactivo (estado {estado})"
    };

    public static string SiNo(bool valor) => valor ? "Sí" : "No";

    private static string? Cortar(string? valor) => valor is null ? null : LogAccesoRegistrador.CortarBytes(valor, ValorMax);
}
