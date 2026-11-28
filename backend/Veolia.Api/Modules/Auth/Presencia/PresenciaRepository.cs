using System.Data;
using System.Data.Common;
using Dapper;
using Veolia.Api.Infrastructure.Data;

namespace Veolia.Api.Modules.Auth.Presencia;

/// <summary>
/// The one read behind a presence (odd/tasks/conectados.md T2, S5): AUGE_SISUSUARIO by primary key plus the system
/// name by primary key, run when a presence starts or the session's system changes, never per heartbeat. Bounded to
/// <see cref="TiempoMaximoSegundos"/> so a slow database never holds heartbeats. Deactivated (SISU_ESTADO != 1) or
/// deleted users yield null.
/// </summary>
public sealed class PresenciaRepository(IOracleConnectionFactory connectionFactory) : IPresenciaRepository
{
    public const int TiempoMaximoSegundos = 5;

    private const string Sql = @"
SELECT su.SISU_CORREO, su.SISU_NOMBRES, su.SISU_APELLIDOS, su.SISU_ESTADO, su.SISU_SUPERADMIN,
       (SELECT s.SIST_NOMBRE FROM AUGE_SISTEMA s WHERE s.SIST_ID = :idSistema) AS SIST_NOMBRE
FROM AUGE_SISUSUARIO su
WHERE su.SISU_ID = :sisuId";

    public async Task<PresenciaDatosUsuario?> LeerAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection is DbConnection dbConnection)
        {
            await dbConnection.OpenAsync(cancellationToken);
        }
        else
        {
            connection.Open();
        }

        var row = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(Sql, new { sisuId, idSistema },
            commandTimeout: TiempoMaximoSegundos, cancellationToken: cancellationToken));
        if (row is null)
        {
            return null;
        }

        var values = (IDictionary<string, object?>)row;
        if (Entero(values, "SISU_ESTADO") != 1)
        {
            return null;
        }

        var correo = Texto(values, "SISU_CORREO");
        var nombre = string.Join(' ', new[] { Texto(values, "SISU_NOMBRES"), Texto(values, "SISU_APELLIDOS") }
            .Where(parte => !string.IsNullOrEmpty(parte)));
        return new PresenciaDatosUsuario(
            correo,
            string.IsNullOrEmpty(nombre) ? correo ?? string.Empty : nombre,
            Texto(values, "SIST_NOMBRE"),
            Entero(values, "SISU_SUPERADMIN") == 1);
    }

    private static string? Texto(IDictionary<string, object?> values, string columna)
    {
        var texto = values.TryGetValue(columna, out var valor) ? Convert.ToString(valor)?.Trim() : null;
        return string.IsNullOrEmpty(texto) ? null : texto;
    }

    private static int Entero(IDictionary<string, object?> values, string columna)
        => values.TryGetValue(columna, out var valor) && valor is not null and not DBNull ? Convert.ToInt32(valor) : 0;
}
