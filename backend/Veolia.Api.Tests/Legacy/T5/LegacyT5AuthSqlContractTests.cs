using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Asignaciones;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Tests.Legacy.T5;

/// <summary>
/// SQL behind /api/v1/auth (usuarios, menú, logout, sistemas) against legacy back-tarificador/src/modules/auth/controller.js.
/// The HTTP contract and authorization of the 22 routes are covered by AuthContractSmokeTests/AuthAuthorizationContractTests;
/// this file pins what reaches Oracle. Recorded deviations: R3 getGeneralMenuTree filtered by system, SISU_PASS no longer
/// returned and SISU_NOMBRES/SISU_APELLIDOS aliased SISU_NOMBRE/SISU_APELLIDO as the new screens read them (parity-review-all T13/L19).
/// </summary>
public sealed class LegacyT5AuthSqlContractTests
{
    // Legacy controller.js:220-224: SELECT * FROM AUGE_SISUSUARIO ORDER BY SISU_APELLIDOS ASC.
    [Fact]
    public async Task GetAllUsersSql_ReadsAugeSisusuarioOrderedBySurname()
    {
        var db = new T5AuthRecConnection();

        await new UsuariosRepository(new T5AuthRecFactory(db)).GetAllUsersAsync(false, default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Contains("FROM AUGE_SISUSUARIO ORDER BY SISU_APELLIDOS", sql);
        // F5 RF-F5-6 (odd/tasks/seguridad.md T4): the three user dates are added to the response.
        foreach (var column in new[] { "SISU_ID", "SISU_NOMBRES AS SISU_NOMBRE", "SISU_APELLIDOS AS SISU_APELLIDO", "SISU_CORREO", "SISU_ESTADO",
                     "SISU_FECHA_CREACION", "SISU_FECHA_MODIFICACION", "SISU_FECHA_DESACTIVACION" })
            Assert.Contains(column, sql);
        Assert.Empty(binds);
    }

    // Legacy routes.js:114-118 reads { id }; controller.js:227: SELECT * FROM AUGE_SISUSUARIO WHERE SISU_ID = :1.
    [Fact]
    public async Task GetUserByIdSql_FiltersBySisuId()
    {
        var db = new T5AuthRecConnection();

        await new UsuariosRepository(new T5AuthRecFactory(db)).GetUserByIdAsync(44, default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Matches(@"FROM AUGE_SISUSUARIO WHERE SISU_ID = :\w+$", sql);
        Assert.Equal(new object?[] { 44L }, binds.Values.ToArray());
    }

    // Legacy controller.js:233-238: UPDATE AUGE_SISUSUARIO SET SISU_NOMBRES, SISU_APELLIDOS, SISU_CORREO, SISU_ESTADO WHERE SISU_ID.
    // F5 (odd/tasks/seguridad.md T4): same four columns plus the last-change date, after reading the current row
    // (the audit values and dates are covered by AuditoriaEscrituraTests).
    [Fact]
    public async Task UpdateUsuarioSql_UpdatesTheFourLegacyColumns()
    {
        var table = new DataTable();
        foreach (var column in new[] { "SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO" })
            table.Columns.Add(column, typeof(string));
        table.Columns.Add("SISU_ESTADO", typeof(decimal));
        table.Rows.Add("Ada", "Byron", "ada@veolia.com", 1m);
        // T4b: the superadmin-target check reads its own row, so each query gets its own answer.
        var db = new AudRecConnection().Responder("FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE", table);

        await new UsuariosRepository(new AudRecFactory(db)).UpdateUsuarioAsync(44, "Ada", "Lovelace", "ada@veolia.com", 1, 101, default);

        var (sql, binds) = db.Commands.Single(c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Matches(@"^UPDATE AUGE_SISUSUARIO SET SISU_NOMBRES = :\w+, SISU_APELLIDOS = :\w+, SISU_CORREO = :\w+, SISU_ESTADO = :\w+, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :\w+$", sql);
        Assert.Equal(("Ada", "Lovelace", "ada@veolia.com", 1, 44L),
            ((string)binds["nombre"]!, (string)binds["apellido"]!, (string)binds["correo"]!, (int)binds["estado"]!, (long)binds["id"]!));
    }

    // Legacy controller.js:242-250: new password bcrypt-hashed into SISU_PASS of the user; the clear password is returned.
    // F2 (odd/tasks/seguridad.md S2, RF-F2-5): the controller now generates the password from the active policy
    // (PoliticaClaveGenerador, covered by PoliticaClaveValidatorTests) and the repository stores its hash.
    [Fact]
    public async Task ResetPassSql_StoresTheBcryptHashOfTheGivenPassword()
    {
        var db = new T5AuthRecConnection();
        var newPass = TestPasswords.Compliant();

        await new UsuariosRepository(new T5AuthRecFactory(db)).ResetPassAsync(44, newPass, 101, default);

        // F5 (T4): plus the last-change date, then the audit row (AuditoriaEscrituraTests); T4b checks the
        // superadmin target first (SuperAdminProteccionTests).
        var (sql, binds) = db.Commands.First(c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Matches(@"^UPDATE AUGE_SISUSUARIO SET SISU_PASS = :\w+, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :\w+$", sql);
        Assert.Equal(44L, binds["id"]);
        Assert.True(BCrypt.Net.BCrypt.Verify(newPass, (string)binds["newPass"]!));
    }

    // Legacy controller.js:127-139: a.MENU_ID of AUGE_USUAMENU joined to AUGE_MENU of the system, user's active options of active menus.
    // Recorded deviation (odd/tasks/roles-prevalecen.md S3/S4, superseding the F1 union): in a system where the user's
    // active roles (AUGE_USUAROL/AUGE_ROL/AUGE_ROLMENU) have options, those options; otherwise the user's active
    // options; the legacy filters stay (RolesMenuEfectivoTests).
    [Fact]
    public async Task GetUserMenuSql_FiltersUserSystemAndActiveStates()
    {
        var db = new T5AuthRecConnection();

        await new MenuRepository(new T5AuthRecFactory(db)).GetUserMenuAsync(101, 1, default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.StartsWith("SELECT m.MENU_ID FROM AUGE_MENU m WHERE m.MENU_ESTADO = 1 AND m.MENU_SISTEMA = :idSistema", sql);
        Assert.Contains("SELECT um.MENU_ID FROM AUGE_USUAMENU um WHERE um.SISU_ID = :sisuId AND um.USME_ESTADO = 1", sql);
        foreach (var filter in new[] { "ur.SISU_ID = :sisuId", "r.ROL_ESTADO = 1", "m.MENU_ESTADO = 1", "m.MENU_SISTEMA = :idSistema" })
            Assert.Contains(filter, sql);
        Assert.EndsWith("ORDER BY m.MENU_ID", sql);
        Assert.Equal((101L, 1), ((long)binds["sisuId"]!, (int)binds["idSistema"]!));
    }

    // Legacy controller.js:273-285: MENU_ID of AUGE_USUAMENU WHERE USME_ESTADO = 1 AND SISU_ID = :1 ORDER BY 1.
    [Fact]
    public async Task GetMenuUserOptionsSql_ReturnsTheActiveOptionsOfTheUser()
    {
        var db = new T5AuthRecConnection();

        await new MenuRepository(new T5AuthRecFactory(db)).GetMenuUserOptionsAsync(44, default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Contains("FROM AUGE_USUAMENU um", sql);
        Assert.Contains("um.SISU_ID = :id", sql);
        Assert.Contains("um.USME_ESTADO = 1", sql);
        Assert.EndsWith("ORDER BY um.MENU_ID", sql);
        Assert.Equal(new object?[] { 44L }, binds.Values.ToArray());
    }

    // Legacy controller.js:289-323: disable every AUGE_USUAMENU row of the user in the system (MENU_SISTEMA = :2), then each
    // selected option is re-enabled (USME_ESTADO = 1) or inserted with SAUGE_USUAMENU.NEXTVAL.
    [Fact]
    public async Task UptUserMenuSql_DisablesTheSystemThenEnablesOrInsertsEachOption()
    {
        var db = new T5AuthRecConnection();

        await new MenuRepository(new T5AuthRecFactory(db)).UptUserMenuAsync(44, [11, 22, 11], 1, 101, default);

        // F5 (T4): the active options of the system are read before and after (audit, AuditoriaEscrituraTests).
        var writes = db.Commands.Where(c => !c.Sql.StartsWith("SELECT", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, writes.Count);
        var (disable, disableBinds) = writes[0];
        Assert.Matches(@"^UPDATE AUGE_USUAMENU SET USME_ESTADO = 0 WHERE SISU_ID = :id AND MENU_ID IN \( SELECT MENU_ID FROM AUGE_MENU WHERE MENU_SISTEMA = :sistema \)$", disable);
        Assert.Equal((44L, 1), ((long)disableBinds["id"]!, (int)disableBinds["sistema"]!));
        foreach (var (merge, binds) in writes.Skip(1))
        {
            Assert.Contains("UPDATE SET t.USME_ESTADO = 1", merge);
            Assert.Contains("VALUES (SAUGE_USUAMENU.NEXTVAL, src.SISU_ID, src.MENU_ID, 1)", merge);
            Assert.Equal(44L, binds["id"]);
        }
        Assert.Equal(new object?[] { 11L, 22L }, writes.Skip(1).Select(c => c.Binds["menuId"]).ToArray());
    }

    // Legacy controller.js:326-357: active AUGE_MENU rows ORDER BY MENU_ID turned into [{ id, label, children: [{ id, label }] }].
    [Fact]
    public async Task GeneralMenuTree_BuildsTheLegacyIdLabelChildrenTree()
    {
        var table = new DataTable();
        table.Columns.Add("MENU_ID", typeof(long));
        table.Columns.Add("MENU_NOMBRE", typeof(string));
        table.Columns.Add("MENU_PADRE", typeof(long));
        table.Rows.Add(200L, "Configuración", DBNull.Value);
        table.Rows.Add(204L, "Usuarios", 200L);
        var db = new T5AuthRecConnection { Result = table };

        var tree = await new MenuRepository(new T5AuthRecFactory(db)).GetGeneralMenuTreeAsync(101, 1, default);

        var (sql, _) = Assert.Single(db.Commands);
        Assert.Matches(@"^SELECT MENU_ID, MENU_NOMBRE, MENU_PADRE FROM AUGE_MENU WHERE MENU_ESTADO = 1 AND MENU_SISTEMA = :idSistema ORDER BY MENU_ID$", sql);
        var json = JsonSerializer.SerializeToElement(tree);
        Assert.Equal(1, json.GetArrayLength());
        Assert.Equal((200, "Configuración"), (json[0].GetProperty("id").GetInt64(), json[0].GetProperty("label").GetString()));
        var child = Assert.Single(json[0].GetProperty("children").EnumerateArray());
        Assert.Equal((204, "Usuarios"), (child.GetProperty("id").GetInt64(), child.GetProperty("label").GetString()));
    }

    // Legacy routes.js:70-76 + controller.js:121-124: INSERT INTO AUGE_DEADTOKEN VALUES (SAUGE_DEADTOKEN.NEXTVAL, :token, :usuario, sysdate).
    [Fact]
    public async Task LogoutSql_InsertsTheDeadToken()
    {
        var db = new T5AuthRecConnection();

        await new LoginRepository(new T5AuthRecFactory(db), new ConfigurationBuilder().Build()).LogoutAsync(101, "tok", default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal("INSERT INTO AUGE_DEADTOKEN VALUES (SAUGE_DEADTOKEN.NEXTVAL, :token, :sisuId, SYSDATE)", sql);
        Assert.Equal(("tok", 101L), ((string)binds["token"]!, (long)binds["sisuId"]!));
    }

    // Legacy controller.js:28-29: SELECT SIST_ID, SIST_NOMBRE FROM AUGE_SISTEMA WHERE SIST_ESTADO = 1.
    [Fact]
    public async Task AllSistemasSql_ListsActiveSystems()
    {
        var db = new T5AuthRecConnection();

        await new LoginRepository(new T5AuthRecFactory(db), new ConfigurationBuilder().Build()).AllSistemasAsync(default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.StartsWith("SELECT SIST_ID, SIST_NOMBRE FROM AUGE_SISTEMA WHERE SIST_ESTADO = 1", sql);
        Assert.Empty(binds);
    }

    // Legacy controller.js:440-447 (getSistemasPorUsuario): select sisu_id from auge_sisusuario where sisu_correo = :1 —
    // no SISU_ESTADO filter, so inactive users can be assigned systems (AsignacionSistema.vue).
    [Fact]
    public async Task GetSistemasPorUsuarioSql_FindsTheUserWithoutEstadoFilterLikeLegacy()
    {
        var db = new T5AuthRecConnection();

        await new AsignacionesRepository(new T5AuthRecFactory(db)).GetSistemasPorUsuarioAsync("luis@veolia.com", default);

        var (sql, binds) = db.Commands[0];
        Assert.Matches(@"^SELECT SISU_ID FROM AUGE_SISUSUARIO WHERE LOWER\(SISU_CORREO\) = LOWER\(:correo\)$", sql);
        Assert.DoesNotContain("SISU_ESTADO", sql);
        Assert.Equal("luis@veolia.com", binds["correo"]);
    }
}

file sealed class T5AuthRecFactory(T5AuthRecConnection connection) : IOracleConnectionFactory
{
    public IDbConnection CreateConnection() => connection;
}

/// <summary>Records SQL (whitespace-collapsed) and named binds; queries return <see cref="Result"/> (empty by default).</summary>
file sealed class T5AuthRecConnection : DbConnection
{
    private ConnectionState state = ConnectionState.Closed;
    internal List<(string Sql, Dictionary<string, object?> Binds)> Commands { get; } = [];
    internal DataTable Result { get; set; } = new();

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string ConnectionString { get; set; } = string.Empty;
    public override string Database => "t5";
    public override string DataSource => "t5";
    public override string ServerVersion => "1";
    public override ConnectionState State => state;
    public override void ChangeDatabase(string databaseName) { }
    public override void Close() => state = ConnectionState.Closed;
    public override void Open() => state = ConnectionState.Open;
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new T5AuthRecTransaction(this);
    protected override DbCommand CreateDbCommand() => new T5AuthRecCommand(this);

    internal void Record(DbCommand command)
        => Commands.Add((Regex.Replace(command.CommandText, @"\s+", " ").Trim(),
            command.Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value is DBNull ? null : p.Value)));
}

file sealed class T5AuthRecTransaction(T5AuthRecConnection owner) : DbTransaction
{
    public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
    protected override DbConnection DbConnection => owner;
    public override void Commit() { }
    public override void Rollback() { }
}

file sealed class T5AuthRecCommand(T5AuthRecConnection owner) : DbCommand
{
    private readonly SqliteCommand inner = new();

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string CommandText { get; set; } = string.Empty;
    public override int CommandTimeout { get; set; }
    public override CommandType CommandType { get; set; }
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; }
    protected override DbConnection? DbConnection { get; set; }
    protected override DbParameterCollection DbParameterCollection => inner.Parameters;
    protected override DbTransaction? DbTransaction { get; set; }
    public override void Cancel() { }
    public override void Prepare() { }
    protected override DbParameter CreateDbParameter() => inner.CreateParameter();

    public override int ExecuteNonQuery()
    {
        owner.Record(this);
        return 1;
    }

    public override object? ExecuteScalar()
    {
        owner.Record(this);
        return null;
    }

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
    {
        owner.Record(this);
        return owner.Result.CreateDataReader();
    }
}
