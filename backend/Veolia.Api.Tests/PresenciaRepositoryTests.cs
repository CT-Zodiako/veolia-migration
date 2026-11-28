using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Presencia;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/conectados.md T2 (S5, S7): the single cheap lookup done when a presence starts — the user's e-mail,
/// name and superadmin flag plus the name of the session's system, one indexed read. A deactivated or deleted user
/// yields null (not shown). Runs the repository SQL on SQLite (same bind-variable syntax).
/// </summary>
public sealed class PresenciaRepositoryTests : IDisposable
{
    private readonly string ruta = Path.Combine(Path.GetTempPath(), $"veolia-presencia-{Guid.NewGuid():N}.db");
    private readonly PresenciaRepository repositorio;

    public PresenciaRepositoryTests()
    {
        var fabrica = new FabricaSqlite($"Data Source={ruta}");
        using (var conexion = fabrica.CreateConnection())
        {
            conexion.Open();
            conexion.Execute(@"
CREATE TABLE AUGE_SISUSUARIO (SISU_ID INTEGER PRIMARY KEY, SISU_NOMBRES TEXT, SISU_APELLIDOS TEXT, SISU_CORREO TEXT, SISU_ESTADO INTEGER, SISU_SUPERADMIN INTEGER);
CREATE TABLE AUGE_SISTEMA (SIST_ID INTEGER PRIMARY KEY, SIST_NOMBRE TEXT);
INSERT INTO AUGE_SISTEMA VALUES (10, 'Operaciones');
INSERT INTO AUGE_SISUSUARIO VALUES (101, 'Ada', 'Lovelace', 'ada@veolia.com', 1, 0);
INSERT INTO AUGE_SISUSUARIO VALUES (303, ' Grace ', NULL, 'grace@veolia.com', 1, 1);
INSERT INTO AUGE_SISUSUARIO VALUES (404, NULL, NULL, 'sin.nombre@veolia.com', 1, NULL);
INSERT INTO AUGE_SISUSUARIO VALUES (616, 'Inactiva', 'Cuenta', 'inactiva@veolia.com', 0, 1);");
        }

        repositorio = new PresenciaRepository(fabrica);
    }

    [Fact]
    public async Task ActiveUser_ReturnsCorreoNombreSistemaAndFlag()
    {
        var datos = await repositorio.LeerAsync(101, 10, CancellationToken.None);

        Assert.Equal(new PresenciaDatosUsuario("ada@veolia.com", "Ada Lovelace", "Operaciones", false), datos);
    }

    [Fact]
    public async Task SuperAdmin_WithOnlyFirstName_IsTrimmed()
    {
        var datos = await repositorio.LeerAsync(303, 10, CancellationToken.None);

        Assert.Equal(new PresenciaDatosUsuario("grace@veolia.com", "Grace", "Operaciones", true), datos);
    }

    [Fact]
    public async Task UserWithoutName_UsesTheEmail_AndUnknownSystemIsNull()
    {
        var datos = await repositorio.LeerAsync(404, 99, CancellationToken.None);

        Assert.Equal(new PresenciaDatosUsuario("sin.nombre@veolia.com", "sin.nombre@veolia.com", null, false), datos);
    }

    [Theory]
    [InlineData(616)]
    [InlineData(999)]
    public async Task DeactivatedOrDeletedUser_ReturnsNull(long sisuId)
    {
        Assert.Null(await repositorio.LeerAsync(sisuId, 10, CancellationToken.None));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(ruta);
    }

    private sealed class FabricaSqlite(string cadena) : IOracleConnectionFactory
    {
        public IDbConnection CreateConnection() => new SqliteConnection(cadena);
    }
}
