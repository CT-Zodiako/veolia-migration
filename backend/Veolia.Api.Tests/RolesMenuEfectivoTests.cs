using System.Collections.Concurrent;
using System.Data;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Menu;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/roles-prevalecen.md T1/T3 (S3, S4 as rewritten by L14, S6; supersedes the union of odd/tasks/roles.md
/// S1/S2). The effective menu of a user in a system (getUserMenu, and the admin check of menu 204 that reads it): when
/// the user has at least one ACTIVE role (AUGE_ROL.ROL_ESTADO = 1), exactly the union of the active roles' options
/// (active AUGE_MENU rows) of that system, in every system (nothing where the roles have no options; the individual
/// permissions add nothing anywhere); otherwise the individual permissions (AUGE_USUAMENU, USME_ESTADO = 1). An inactive
/// role counts as no role. The screens that show or edit the individual
/// permissions (getMenuUserOptions for Permisos, getMenuByUser for MenuxUsuario) keep reading AUGE_USUAMENU only.
/// The semantics run on an in-memory SQLite copy of the five tables; no Oracle is involved.
/// </summary>
public sealed class RolesMenuEfectivoTests : IDisposable
{
    private const int Regulator = 1;
    private const long Usuarios = 204;
    private readonly MenuDb db = new();

    public void Dispose() => db.Dispose();

    private Task<IReadOnlyList<long>> MenuAsync(long sisuId, int sistema = Regulator)
        => new MenuRepository(db.Factory).GetUserMenuAsync(sisuId, sistema, CancellationToken.None);

    // Criterio: un usuario con permisos directos ve exactamente el mismo menú que antes (RT-2); inactive direct rows
    // (USME_ESTADO = 0) stay hidden.
    [Fact]
    public async Task DirectOnly_SameMenuAsBefore()
    {
        db.Directo(1, 100).Directo(1, 201).Directo(1, 202, estado: 0);

        Assert.Equal([100L, 201L], await MenuAsync(1));
    }

    // Criterio: un rol con A y B asignado a un usuario sin permisos directos -> ve A y B.
    [Fact]
    public async Task RoleOnly_SeesTheItemsOfTheActiveRole()
    {
        db.Rol(10, activo: true, 100, 201).Asignar(2, 10);

        Assert.Equal([100L, 201L], await MenuAsync(2));
    }

    // S3: with an active role the effective options are exactly the union of the active roles' options (an option of
    // two roles counts once); the individual permissions add nothing, even an individual option the role lacks (202).
    // S4 "Queda sin nada ahí": in a system where the roles have no options (3) the user has nothing.
    [Fact]
    public async Task ActiveRole_RolesPrevailInEverySystem_NothingWhereTheyHaveNoOptions()
    {
        db.Directo(3, 100).Directo(3, 202).Directo(3, 301)
            .Rol(10, activo: true, 100, 201).Rol(11, activo: true, 201, 203).Asignar(3, 10).Asignar(3, 11);

        Assert.Equal([100L, 201L, 203L], await MenuAsync(3));
        Assert.Empty(await MenuAsync(3, sistema: 3));
    }

    // S3: an inactive role counts as no role: once the only active role is deactivated the individual permissions
    // apply again at the next menu query (RF-F1-6); while another active role keeps options there, it still prevails.
    [Fact]
    public async Task InactiveRole_CountsAsNoRole_AtTheNextMenuQuery()
    {
        db.Directo(4, 100).Directo(4, 202).Rol(10, activo: true, 201).Rol(12, activo: true, 203).Asignar(4, 10).Asignar(4, 12);
        Assert.Equal([201L, 203L], await MenuAsync(4));

        db.Ejecutar("UPDATE AUGE_ROL SET ROL_ESTADO = 0 WHERE ROL_ID = 12");
        Assert.Equal([201L], await MenuAsync(4));

        db.Ejecutar("UPDATE AUGE_ROL SET ROL_ESTADO = 0 WHERE ROL_ID = 10");
        Assert.Equal([100L, 202L], await MenuAsync(4));
    }

    // S4: an active role without active options (only the inactive menu 299, or none) still prevails: nothing anywhere.
    [Theory]
    [InlineData(new long[] { 299 })]
    [InlineData(new long[0])]
    public async Task ActiveRoleWithoutActiveOptions_LeavesNothing(long[] items)
    {
        db.Directo(5, 100).Directo(5, 301).Rol(10, activo: true, items).Asignar(5, 10);

        Assert.Empty(await MenuAsync(5));
        Assert.Empty(await MenuAsync(5, sistema: 3));
    }

    // S3 with several roles: a role without options of the system does not make the other role's system prevail
    // elsewhere; role options follow the session system and active menus only; another user's roles never leak.
    [Fact]
    public async Task RoleItems_AreFilteredBySystemAndActiveMenu_AndBelongToTheUser()
    {
        db.Rol(10, activo: true, 100, 301, 299).Asignar(6, 10).Rol(13, activo: true, 202).Asignar(7, 13).Directo(6, 202);

        Assert.Equal([100L], await MenuAsync(6));
        Assert.Equal([301L], await MenuAsync(6, sistema: 3));
        Assert.Equal([202L], await MenuAsync(7));
    }

    // RF-F1-8 on the server-side admin check (RF-F1-10, S10): menu 204 granted only through an active role makes the
    // caller an administrator; once the role is deactivated it does not.
    [Fact]
    public async Task AdminCheck_ThroughAnActiveRole()
    {
        db.Rol(20, activo: true, Usuarios).Asignar(8, 20);
        var authorization = new UserAdminAuthorization(new MenuRepository(db.Factory));

        Assert.True(await authorization.IsAdminAsync(8, CancellationToken.None));
        var context = new DefaultHttpContext();
        context.Request.Headers["x-access-token"] = TestJwt.Build(8);
        Assert.Null(await authorization.RequireAdminAsync(context.Request, CancellationToken.None));

        db.Ejecutar("UPDATE AUGE_ROL SET ROL_ESTADO = 0 WHERE ROL_ID = 20");

        Assert.False(await authorization.IsAdminAsync(8, CancellationToken.None));
        var denied = Assert.IsType<Microsoft.AspNetCore.Mvc.ObjectResult>(await authorization.RequireAdminAsync(context.Request, CancellationToken.None));
        Assert.Equal(StatusCodes.Status403Forbidden, denied.StatusCode);
    }

    // S6 "El rol manda también para admins" with S4: an individual menu 204 is lost as soon as the user has an active
    // role without 204, even a role with options of another system only (3); a role with 204 gives it; deactivating
    // every role gives the individual 204 back (inactive role = no role).
    [Fact]
    public async Task AdminCheck_ActiveRoleWithout204_RemovesTheIndividualAdmin_InAnySystem()
    {
        db.Directo(8, Usuarios);
        var authorization = new UserAdminAuthorization(new MenuRepository(db.Factory));
        Assert.True(await authorization.IsAdminAsync(8, CancellationToken.None));

        db.Rol(21, activo: true, 301).Asignar(8, 21);
        Assert.False(await authorization.IsAdminAsync(8, CancellationToken.None));

        db.Rol(22, activo: true, Usuarios).Asignar(8, 22);
        Assert.True(await authorization.IsAdminAsync(8, CancellationToken.None));

        db.Ejecutar("UPDATE AUGE_ROL SET ROL_ESTADO = 0 WHERE ROL_ID IN (21, 22)");
        Assert.True(await authorization.IsAdminAsync(8, CancellationToken.None));
        db.Ejecutar("DELETE FROM AUGE_USUAMENU WHERE SISU_ID = 8");
        Assert.False(await authorization.IsAdminAsync(8, CancellationToken.None));
    }

    // PRESERVE: the Permisos (getMenuUserOptions) and MenuxUsuario (getMenuByUser) screens show and save DIRECT
    // permissions only; a role item never appears there.
    [Fact]
    public async Task DirectPermissionScreens_KeepReadingAugeUsuamenuOnly()
    {
        db.Directo(9, 100).Rol(10, activo: true, 201).Asignar(9, 10);
        var repository = new MenuRepository(db.Factory);

        Assert.Equal([100L], await repository.GetMenuUserOptionsAsync(9, CancellationToken.None));
        Assert.Equal([100L], await repository.GetMenuByUserAsync(Regulator, 9, CancellationToken.None));
    }

    // RNF rendimiento: one statement driven by the user's keys, binds only, no extra round trip.
    [Fact]
    public async Task GetUserMenu_IsOneStatement_WithBindVariablesOnly()
    {
        var rec = new AudRecConnection().Responder("FROM AUGE_MENU", Ids("MENU_ID", 100, 204));

        var ids = await new MenuRepository(new AudRecFactory(rec)).GetUserMenuAsync(42, Regulator, CancellationToken.None);

        Assert.Equal([100L, 204L], ids);
        var (sql, binds) = Assert.Single(rec.Commands);
        Assert.Equal(new Dictionary<string, object?> { ["sisuId"] = 42L, ["idSistema"] = Regulator }, binds);
        Assert.Contains("um.SISU_ID = :sisuId AND um.USME_ESTADO = 1", sql);
        Assert.DoesNotContain("UNION", sql);
        Assert.Contains("FROM AUGE_USUAROL ur INNER JOIN AUGE_ROL r ON r.ROL_ID = ur.ROL_ID INNER JOIN AUGE_ROLMENU rm ON rm.ROL_ID = ur.ROL_ID", sql);
        Assert.Contains("ur.SISU_ID = :sisuId AND r.ROL_ESTADO = 1", sql);
        Assert.Contains("NOT EXISTS", sql);
        Assert.Contains("m.MENU_ESTADO = 1 AND m.MENU_SISTEMA = :idSistema", sql);
        Assert.DoesNotContain("42", sql);
    }

    // Compatibility before F1-T2-ROLES.sql is applied in a database (ORA-00942 on the role tables): the menu and the
    // admin check fall back to the direct permissions (never more access), with one warning per latch.
    [Fact]
    public async Task GetUserMenu_RoleTablesMissing_FallsBackToDirectPermissions_AndWarnsOnce()
    {
        var rec = new AudRecConnection
        {
            FailWith = sql => sql.Contains("AUGE_USUAROL", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(942) : null
        }.Responder("FROM AUGE_USUAMENU", Ids("MENU_ID", 100), Ids("MENU_ID", 100));
        var logger = new ListLogger<MenuRepository>();
        var latch = new OnceWarningLatch();

        Assert.Equal([100L], await new MenuRepository(new AudRecFactory(rec), logger, latch).GetUserMenuAsync(1, Regulator, CancellationToken.None));
        Assert.Equal([100L], await new MenuRepository(new AudRecFactory(rec), logger, latch).GetUserMenuAsync(1, Regulator, CancellationToken.None));

        var fallback = rec.Commands.Where(c => !c.Sql.Contains("AUGE_USUAROL", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, fallback.Count);
        Assert.All(fallback, c => Assert.Contains("FROM AUGE_USUAMENU um INNER JOIN AUGE_MENU m ON m.MENU_ID = um.MENU_ID WHERE um.SISU_ID = :sisuId AND um.USME_ESTADO = 1", c.Sql));
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("F1-T2-ROLES.sql", warning.Message);
    }

    // Any other error still propagates (no silent degradation).
    [Fact]
    public async Task GetUserMenu_OtherOracleError_Propagates()
    {
        var rec = new AudRecConnection { FailWith = _ => SuperAdminRepositoryFailClosedTests.MakeOra(1017) };

        var ex = await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(
            () => new MenuRepository(new AudRecFactory(rec)).GetUserMenuAsync(1, Regulator, CancellationToken.None));
        Assert.Equal(1017, ex.Number);
        Assert.Single(rec.Commands);
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}

/// <summary>
/// In-memory SQLite copy of AUGE_MENU, AUGE_USUAMENU and the F1 role tables (same column names as TARIFICADOR). The
/// keeper connection holds the shared in-memory database alive for the repositories' own connections.
/// </summary>
internal sealed class MenuDb : IDisposable
{
    private readonly string connectionString = $"Data Source=file:roles-{Guid.NewGuid():N}?mode=memory&cache=shared";
    private readonly SqliteConnection keeper;

    internal MenuDb()
    {
        keeper = new SqliteConnection(connectionString);
        keeper.Open();
        Ejecutar(@"
CREATE TABLE AUGE_MENU (MENU_ID INTEGER PRIMARY KEY, MENU_NOMBRE TEXT, MENU_PADRE INTEGER, MENU_ESTADO INTEGER, MENU_SISTEMA INTEGER);
CREATE TABLE AUGE_USUAMENU (USME_ID INTEGER PRIMARY KEY, SISU_ID INTEGER, MENU_ID INTEGER, USME_ESTADO INTEGER);
CREATE TABLE AUGE_ROL (ROL_ID INTEGER PRIMARY KEY, ROL_NOMBRE TEXT, ROL_ESTADO INTEGER);
CREATE TABLE AUGE_ROLMENU (ROL_ID INTEGER, MENU_ID INTEGER, PRIMARY KEY (ROL_ID, MENU_ID));
CREATE TABLE AUGE_USUAROL (SISU_ID INTEGER, ROL_ID INTEGER, PRIMARY KEY (SISU_ID, ROL_ID));
INSERT INTO AUGE_MENU VALUES (100, 'Inicio', NULL, 1, 1);
INSERT INTO AUGE_MENU VALUES (200, 'Configuración', NULL, 1, 1);
INSERT INTO AUGE_MENU VALUES (201, 'Sistemas', 200, 1, 1);
INSERT INTO AUGE_MENU VALUES (202, 'APS', 200, 1, 1);
INSERT INTO AUGE_MENU VALUES (203, 'Menús', 200, 1, 1);
INSERT INTO AUGE_MENU VALUES (204, 'Usuarios', 200, 1, 1);
INSERT INTO AUGE_MENU VALUES (299, 'Inactiva', 200, 0, 1);
INSERT INTO AUGE_MENU VALUES (301, 'Otro sistema', NULL, 1, 3);");
    }

    internal IOracleConnectionFactory Factory => new Fabrica(connectionString);

    internal MenuDb Directo(long sisuId, long menuId, int estado = 1)
    {
        Ejecutar($"INSERT INTO AUGE_USUAMENU (SISU_ID, MENU_ID, USME_ESTADO) VALUES ({sisuId}, {menuId}, {estado})");
        return this;
    }

    internal MenuDb Rol(long rolId, bool activo, params long[] items)
    {
        Ejecutar($"INSERT INTO AUGE_ROL VALUES ({rolId}, 'Rol {rolId}', {(activo ? 1 : 0)})");
        foreach (var item in items)
        {
            Ejecutar($"INSERT INTO AUGE_ROLMENU VALUES ({rolId}, {item})");
        }

        return this;
    }

    internal MenuDb Asignar(long sisuId, long rolId)
    {
        Ejecutar($"INSERT INTO AUGE_USUAROL VALUES ({sisuId}, {rolId})");
        return this;
    }

    internal void Ejecutar(string sql) => keeper.Execute(sql);

    public void Dispose() => keeper.Dispose();

    private sealed class Fabrica(string connectionString) : IOracleConnectionFactory
    {
        public IDbConnection CreateConnection() => new SqliteConnection(connectionString);
    }
}
