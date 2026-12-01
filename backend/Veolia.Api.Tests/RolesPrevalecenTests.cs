using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.Roles;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/roles-prevalecen.md T1 (S2, S3, S4) on an in-memory SQLite copy of the tables: the statements that decide
/// in which systems a role prevails, which individual permissions a role assignment deactivates, and the uptUserMenu
/// refusal check. No Oracle is involved.
/// </summary>
public sealed class RolesPrevalecenSqlTests : IDisposable
{
    private readonly MenuDb db = new();

    public void Dispose() => db.Dispose();

    private List<long> Activos(long sisuId)
    {
        using var connection = db.Factory.CreateConnection();
        return connection.Query<long>("SELECT MENU_ID FROM AUGE_USUAMENU WHERE SISU_ID = :sisuId AND USME_ESTADO = 1 ORDER BY MENU_ID", new { sisuId }).ToList();
    }

    private List<(long Menu, long Sistema)> Snapshot(long sisuId)
    {
        using var connection = db.Factory.CreateConnection();
        return connection.Query(RolesRepository.MenusIndividualesConRolSql, new { sisuId })
            .Select(row => (IDictionary<string, object?>)row)
            .Select(v => (Convert.ToInt64(v["MENU_ID"]), Convert.ToInt64(v["MENU_SISTEMA"])))
            .ToList();
    }

    // S2: after the link is inserted, in every system where the user's ACTIVE roles have options, the individual
    // permissions that are not options of those roles are deactivated; the ones the roles keep stay active, a system
    // without role options (3) is untouched, an inactive role's option (202) does not protect it, and another user's rows
    // never change.
    [Fact]
    public void Assignment_DeactivatesExactlyTheOutOfRoleRowsOfTheRoleSystems()
    {
        db.Directo(5, 100).Directo(5, 202).Directo(5, 204).Directo(5, 301).Directo(5, 203, estado: 0).Directo(6, 202)
            .Rol(10, activo: true, 100, 201).Rol(11, activo: false, 202).Asignar(5, 10).Asignar(5, 11);
        Assert.Equal([(100L, 1L), (202L, 1L), (204L, 1L)], Snapshot(5));

        using (var connection = db.Factory.CreateConnection())
        {
            Assert.Equal(2, connection.Execute(RolesRepository.DesactivarMenusFueraDeRolesSql, new { sisuId = 5L }));
        }

        Assert.Equal([100L, 301L], Activos(5));
        Assert.Equal([(100L, 1L)], Snapshot(5));
        Assert.Equal([202L], Activos(6));
    }

    // S4: a role with options only of system 3 deactivates only the out-of-role rows of system 3.
    [Fact]
    public void Assignment_OnlyTouchesTheSystemsOfTheRoleOptions()
    {
        db.Directo(5, 100).Directo(5, 204).Directo(5, 301).Rol(10, activo: true, 299).Rol(12, activo: true, 301).Asignar(5, 10).Asignar(5, 12);
        db.Ejecutar("INSERT INTO AUGE_MENU VALUES (302, 'Otro sistema 2', NULL, 1, 3)");
        db.Directo(5, 302);

        using (var connection = db.Factory.CreateConnection())
        {
            connection.Execute(RolesRepository.DesactivarMenusFueraDeRolesSql, new { sisuId = 5L });
        }

        Assert.Equal([100L, 204L, 301L], Activos(5));
    }

    // S5/S3: uptUserMenu is refused for a system where an active role of the user has options, allowed elsewhere.
    [Theory]
    [InlineData(1, true)]
    [InlineData(3, false)]
    public void RolPrevaleceEnSistema_CountsOnlyActiveRoleOptionsOfTheSystem(int sistema, bool prevalece)
    {
        db.Rol(10, activo: true, 100).Rol(11, activo: false, 301).Rol(12, activo: true, 299).Asignar(5, 10).Asignar(5, 11).Asignar(5, 12);
        using var connection = db.Factory.CreateConnection();

        Assert.Equal(prevalece, connection.ExecuteScalar<long>(MenuRepository.RolPrevaleceEnSistemaSql, new { sisuId = 5L, sistema }) > 0);
        Assert.Equal(0, connection.ExecuteScalar<long>(MenuRepository.RolPrevaleceEnSistemaSql, new { sisuId = 6L, sistema }));
    }
}

/// <summary>
/// odd/tasks/roles-prevalecen.md T1 (S2, S5) on the recorded connection: the role assignment deactivates the
/// individual permissions outside the user's active roles in the same transaction, audited per system like
/// uptUserMenu (ASIGNACION_MENUS); removing a role restores nothing; uptUserMenu refuses a system where a role prevails.
/// </summary>
public sealed class RolesPrevalecenRepositoryTests
{
    private const long Actor = 101;
    private const string Snapshot = "ORDER BY m.MENU_SISTEMA, um.MENU_ID";
    private const string RolPrevalece = "WHERE o.MENU_SISTEMA = :sistema";
    private static readonly string[] SnapshotColumnas = ["MENU_ID", "MENU_SISTEMA"];

    private static AudRecConnection Asignacion() => new AudRecConnection()
        .Responder(SuperAdminProteccion.ObjetivoSql, Tabla(["SISU_SUPERADMIN"], [0m]))
        .Responder("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId", Ids("COUNT", 1))
        .Responder("SELECT ROL_NOMBRE, ROL_ESTADO FROM AUGE_ROL WHERE ROL_ID = :rolId FOR UPDATE", Tabla(["ROL_NOMBRE", "ROL_ESTADO"], ["Analistas", 1m]))
        .Responder("SELECT COUNT(*) FROM AUGE_USUAROL WHERE SISU_ID = :sisuId AND ROL_ID = :rolId", Ids("COUNT", 0));

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    // S2: lock the target first, insert the link, snapshot, deactivate, snapshot; one ASIGNACION_MENUS row per system
    // whose individual permissions changed (system 7 kept its rows: no row), all in the role assignment transaction.
    [Fact]
    public async Task Asignar_DeactivatesTheOutOfRoleIndividualMenus_AndAuditsEachChangedSystem()
    {
        var db = Asignacion().Responder(Snapshot,
            Tabla(SnapshotColumnas, [100m, 1m], [202m, 1m], [204m, 1m], [500m, 7m]),
            Tabla(SnapshotColumnas, [100m, 1m], [500m, 7m]));

        Assert.Equal(RolResultado.Aplicado, (await new RolesRepository(new AudRecFactory(db)).AsignarAsync(44, 7, Actor, default)).Resultado);

        var sqls = db.Sqls.ToList();
        Assert.Equal(SuperAdminProteccion.ObjetivoSql, sqls[0]);
        var insert = sqls.FindIndex(s => s.StartsWith("INSERT INTO AUGE_USUAROL", StringComparison.Ordinal));
        var update = sqls.FindIndex(s => s == Collapse(RolesRepository.DesactivarMenusFueraDeRolesSql));
        var snapshots = Enumerable.Range(0, sqls.Count).Where(i => sqls[i] == Collapse(RolesRepository.MenusIndividualesConRolSql)).ToList();
        Assert.Equal(2, snapshots.Count);
        Assert.True(insert < snapshots[0] && snapshots[0] < update && update < snapshots[1]);
        Assert.Equal(new Dictionary<string, object?> { ["sisuId"] = 44L }, db.Commands[update].Binds);
        Assert.Equal(
            [
                new RegistroAuditoria(AuditoriaTipos.RolAsignado, Actor, 44, "Rol 7 (Analistas)", "No", "Sí"),
                new RegistroAuditoria(AuditoriaTipos.AsignacionMenus, Actor, 44, "Menús del sistema 1", "100, 202, 204", "100"),
            ],
            db.Auditorias);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, Assert.NotNull);
    }

    // A role whose systems hold no individual permission outside it: only the role assignment is audited.
    [Fact]
    public async Task Asignar_NothingOutsideTheRole_AuditsOnlyTheAssignment()
    {
        var db = Asignacion();

        Assert.Equal(RolResultado.Aplicado, (await new RolesRepository(new AudRecFactory(db)).AsignarAsync(44, 7, Actor, default)).Resultado);

        Assert.Contains(Collapse(RolesRepository.DesactivarMenusFueraDeRolesSql), db.Sqls);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.RolAsignado, Actor, 44, "Rol 7 (Analistas)", "No", "Sí"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // S2: "Removing the role later does not bring them back" — the removal never touches AUGE_USUAMENU.
    [Fact]
    public async Task Retirar_RestoresNothing()
    {
        var db = Asignacion();

        Assert.Equal(RolResultado.Aplicado, (await new RolesRepository(new AudRecFactory(db)).RetirarAsync(44, 7, Actor, default)).Resultado);

        Assert.DoesNotContain(db.Sqls, sql => sql.Contains("AUGE_USUAMENU", StringComparison.Ordinal));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.RolRetirado, Actor, 44, "Rol 7 (Analistas)", "Sí", "No"), Assert.Single(db.Auditorias));
    }

    // S5: a system where an active role of the user has options is refused after the target lock: nothing written,
    // no audit, rolled back.
    [Fact]
    public async Task UptUserMenu_RoleSystem_IsRefused_NothingWritten()
    {
        var db = new AudRecConnection().Responder(RolPrevalece, Ids("COUNT", 1));

        var resultado = await new MenuRepository(new AudRecFactory(db)).UptUserMenuAsync(44, [11, 22], 1, Actor, default);

        Assert.Equal(new UptUserMenuResultado(0, RolPrevalece: true), resultado);
        Assert.Equal(2, db.Commands.Count);
        Assert.Equal(SuperAdminProteccion.ObjetivoSql, db.Commands[0].Sql);
        Assert.Equal(Collapse(MenuRepository.RolPrevaleceEnSistemaSql), db.Commands[1].Sql);
        Assert.Equal(new Dictionary<string, object?> { ["sisuId"] = 44L, ["sistema"] = 1 }, db.Commands[1].Binds);
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // PRESERVE: a system without role options is saved as before (disable, merges, audited, committed).
    [Fact]
    public async Task UptUserMenu_SystemWithoutRole_IsSaved()
    {
        var db = new AudRecConnection().Responder(RolPrevalece, Ids("COUNT", 0));

        var resultado = await new MenuRepository(new AudRecFactory(db)).UptUserMenuAsync(44, [11, 22], 3, Actor, default);

        Assert.Equal(new UptUserMenuResultado(3, RolPrevalece: false), resultado);
        Assert.Equal(2, db.Sqls.Count(s => s.StartsWith("MERGE INTO AUGE_USUAMENU", StringComparison.Ordinal)));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // R3-001: without the role tables (ORA-00942) nobody holds a role, so the save goes on as before F1 (audited,
    // committed); the missing-tables cache then skips the role check on the next save.
    [Fact]
    public async Task UptUserMenu_RoleTablesMissing_IsSaved()
    {
        var intentos = 0;
        var db = new AudRecConnection
        {
            FailWith = sql => sql.Contains("AUGE_USUAROL", StringComparison.Ordinal) && ++intentos > 0 ? SuperAdminRepositoryFailClosedTests.MakeOra(942) : null
        }.Responder("FROM AUGE_USUAMENU", Ids("MENU_ID", 11), Ids("MENU_ID", 11, 22));
        var repository = new MenuRepository(new AudRecFactory(db), new ListaLogger<MenuRepository>(), new OnceWarningLatch(),
            new RoleTablesMissingCache(TimeProvider.System, RoleTablesMissingCache.DefaultDuration));

        Assert.Equal(new UptUserMenuResultado(3, RolPrevalece: false), await repository.UptUserMenuAsync(44, [11, 22], 1, Actor, default));
        Assert.Equal(new UptUserMenuResultado(3, RolPrevalece: false), await repository.UptUserMenuAsync(44, [11, 22], 1, Actor, default));

        Assert.Equal(1, intentos);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.AsignacionMenus, Actor, 44, "Menús del sistema 1", "11", "11, 22"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit", "begin", "commit"], db.TransactionEvents);
    }
}

/// <summary>odd/tasks/roles-prevalecen.md T1 (S5): uptUserMenu answers the role refusal as a 409 with a clear message.</summary>
public sealed class RolesPrevalecenContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task UptUserMenu_RoleSystem_Is409_WithTheMessage()
    {
        var response = await SendAsync(StubMenuRepository.SistemaConRol);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(
            "Este usuario tiene un rol con opciones en este sistema: sus permisos los define el rol. Retire el rol para editar los permisos individuales.",
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("message").GetString());
    }

    // PRESERVE: any other system keeps the 200 { rowsAffected } answer.
    [Fact]
    public async Task UptUserMenu_OtherSystem_Is200_WithRowsAffected()
    {
        var response = await SendAsync(10);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["rowsAffected"], JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateObject().Select(p => p.Name));
    }

    private async Task<HttpResponseMessage> SendAsync(int sistema)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/uptUserMenu")
        {
            Content = JsonContent.Create(new { id = 44, options = new[] { 11L }, sistema })
        };
        request.Headers.Add("x-access-token", TestJwt.Build(TestJwt.AdminSisuId));
        return await client.SendAsync(request);
    }
}
