using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Roles;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// F1 roles store, T3 (odd/tasks/roles.md S1, S2, S4; docs/requerimientos-seguridad-accesos.md §3, §7 RF-F5-3, -7, -8).
/// Every change runs in one transaction with bind variables only: the change, the role dates/actors of
/// F1-T2-ROLES.sql and its AUGE_AUDITORIA rows (types ROL_*) commit or roll back together. Role links are physically
/// deleted (no cascades in the schema), a role with users is never deleted (RF-F1-5), and removing a role from a user
/// never touches AUGE_USUAMENU (S2). Recorded connection, no Oracle involved.
/// </summary>
public sealed class RolesRepositoryTests
{
    private const long Actor = 101;
    private const string RolBloqueado = "FROM AUGE_ROL WHERE ROL_ID = :rolId FOR UPDATE";
    private const string NombreOcupado = "SELECT COUNT(*) FROM AUGE_ROL WHERE UPPER(ROL_NOMBRE) = UPPER(:nombre) AND ROL_ID <> :rolId";
    private const string ItemsDelRol = "SELECT MENU_ID FROM AUGE_ROLMENU WHERE ROL_ID = :rolId ORDER BY MENU_ID";
    private const string InsertItem = "INSERT INTO AUGE_ROLMENU (ROL_ID, MENU_ID, ROME_FECHA_CREACION, ROME_SISU_CREACION) SELECT :rolId, m.MENU_ID, SYSDATE, :actor FROM AUGE_MENU m WHERE m.MENU_ID = :menuId";
    private static readonly string[] RolColumnas = ["ROL_NOMBRE", "ROL_DESCRIPCION", "ROL_ESTADO"];
    private static readonly string[] AsignacionColumnas = ["ROL_NOMBRE", "ROL_ESTADO"];

    private static RolesRepository Repo(AudRecConnection db) => new(new AudRecFactory(db));

    private static AudRecConnection RolExistente(string nombre, string? descripcion, int estado, params long[] items)
        => new AudRecConnection()
            .Responder(RolBloqueado, Tabla(RolColumnas, [nombre, descripcion, (decimal)estado]))
            .Responder(ItemsDelRol, Ids("MENU_ID", items));

    private static void AssertTodoEnLaTransaccion(AudRecConnection db, bool commit = true)
    {
        Assert.Equal(commit ? ["begin", "commit"] : ["begin", "rollback"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, Assert.NotNull);
    }

    private static void AssertSinEscrituras(AudRecConnection db)
    {
        Assert.DoesNotContain(db.Sqls, sql => sql.StartsWith("INSERT", StringComparison.Ordinal) || sql.StartsWith("UPDATE", StringComparison.Ordinal)
            || sql.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
    }

    // ---------- Crear (RF-F1-1, RF-F1-3, RF-F5-7) ----------

    [Fact]
    public async Task Crear_InsertsRoleAndItems_WithDatesAndActor_AndAuditsCreation_InOneTransaction()
    {
        var db = new AudRecConnection().Responder("SAUGE_ROL.NEXTVAL", Ids("NEXTVAL", 7));

        var result = await Repo(db).CrearAsync(new RolDatos("Analistas", "Consulta SUI", [100, 201]), Actor, default);

        Assert.Equal(new RolCambio(RolResultado.Aplicado, RolId: 7), result);
        var duplicado = Assert.Single(db.Commands, c => c.Sql == NombreOcupado);
        Assert.Equal("Analistas", duplicado.Binds["nombre"]);
        Assert.Equal(0L, Convert.ToInt64(duplicado.Binds["rolId"]));
        var insert = Assert.Single(db.Commands, c => c.Sql.StartsWith("INSERT INTO AUGE_ROL ", StringComparison.Ordinal));
        Assert.Equal("INSERT INTO AUGE_ROL (ROL_ID, ROL_NOMBRE, ROL_DESCRIPCION, ROL_ESTADO, ROL_FECHA_CREACION, ROL_FECHA_MODIFICACION, ROL_SISU_CREACION, ROL_SISU_MODIFICACION) "
            + "VALUES (:rolId, :nombre, :descripcion, 1, SYSDATE, SYSDATE, :actor, :actor)", insert.Sql);
        Assert.Equal(new Dictionary<string, object?> { ["rolId"] = 7L, ["nombre"] = "Analistas", ["descripcion"] = "Consulta SUI", ["actor"] = Actor }, insert.Binds);
        Assert.Equal([100L, 201L], db.Commands.Where(c => c.Sql == InsertItem).Select(c => Convert.ToInt64(c.Binds["menuId"])));
        Assert.All(db.Commands.Where(c => c.Sql == InsertItem), c => Assert.Equal((7L, Actor), (Convert.ToInt64(c.Binds["rolId"]), Convert.ToInt64(c.Binds["actor"]))));
        Assert.Equal(
            new RegistroAuditoria(AuditoriaTipos.RolCreado, Actor, null, "Rol 7 (Analistas)", null,
                "Nombre: Analistas; Descripción: Consulta SUI; Estado: Activo; Ítems: 100, 201"),
            Assert.Single(db.Auditorias));
        AssertTodoEnLaTransaccion(db);
    }

    // RF-F1-1: the name is unique ignoring case (UX_ROL_NOMBRE on UPPER); nothing is written.
    [Fact]
    public async Task Crear_DuplicateName_WritesNothing()
    {
        var db = new AudRecConnection().Responder(NombreOcupado, Ids("COUNT", 1));

        var result = await Repo(db).CrearAsync(new RolDatos("analistas", null, []), Actor, default);

        Assert.Equal(RolResultado.NombreDuplicado, result.Resultado);
        AssertSinEscrituras(db);
        AssertTodoEnLaTransaccion(db, commit: false);
    }

    // A concurrent create with the same name loses on the unique index (ORA-00001 on UX_ROL_NOMBRE): same answer,
    // rolled back. T3b: another unique constraint is not a duplicate name (RolesT3bRepositoryTests).
    [Fact]
    public async Task Crear_UniqueIndexRace_IsADuplicateName()
    {
        var db = new AudRecConnection
        {
            FailWith = sql => sql.StartsWith("INSERT INTO AUGE_ROL ", StringComparison.Ordinal) ? RolesT3bRepositoryTests.Ora(1, RolesT3bRepositoryTests.UxRolNombre) : null
        }.Responder("SAUGE_ROL.NEXTVAL", Ids("NEXTVAL", 7));

        var result = await Repo(db).CrearAsync(new RolDatos("Analistas", null, []), Actor, default);

        Assert.Equal(RolResultado.NombreDuplicado, result.Resultado);
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    // RF-F1-3: items must exist in AUGE_MENU; every missing one is reported and nothing is kept.
    [Fact]
    public async Task Crear_UnknownItems_RollsBack_ReportingThem()
    {
        var db = new AudRecConnection
        {
            FilasAfectadas = (sql, binds) => sql == InsertItem && Convert.ToInt64(binds["menuId"]) >= 900 ? 0 : 1
        }.Responder("SAUGE_ROL.NEXTVAL", Ids("NEXTVAL", 7));

        var result = await Repo(db).CrearAsync(new RolDatos("Analistas", null, [100, 901, 902]), Actor, default);

        Assert.Equal(RolResultado.ItemsInexistentes, result.Resultado);
        Assert.Equal([901L, 902L], result.ItemsInexistentes);
        Assert.Empty(db.Auditorias);
        AssertTodoEnLaTransaccion(db, commit: false);
    }

    // The audit field holds the role name cut to the 100-byte column, keeping the field suffix.
    [Fact]
    public async Task Crear_LongName_AuditFieldFitsTheColumn()
    {
        var nombre = new string('ñ', 50);
        var db = new AudRecConnection().Responder("SAUGE_ROL.NEXTVAL", Ids("NEXTVAL", 12345));

        await Repo(db).CrearAsync(new RolDatos(nombre, null, []), Actor, default);

        var campo = Assert.Single(db.Auditorias).Campo;
        Assert.StartsWith("Rol 12345 (ñññ", campo);
        Assert.EndsWith(")", campo);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(campo) <= 100, campo);
    }

    // ---------- Editar (RF-F1-2, RF-F1-3, RF-F5-8) ----------

    // One audit row per changed field; the item set is replaced in the same transaction (added inserted, removed
    // deleted, kept untouched), with the role's last-change date and actor.
    [Fact]
    public async Task Editar_ReplacesItems_AndAuditsEachChangedField()
    {
        var db = RolExistente("Analistas", "Consulta SUI", 1, 100, 201, 202);

        var result = await Repo(db).EditarAsync(7, new RolDatos("Analistas SUI", null, [201, 202, 203, 204]), Actor, default);

        Assert.Equal(RolResultado.Aplicado, result.Resultado);
        Assert.StartsWith("SELECT ROL_NOMBRE, ROL_DESCRIPCION, ROL_ESTADO " + RolBloqueado, db.Commands[0].Sql);
        Assert.Equal(7L, Convert.ToInt64(Assert.Single(db.Commands, c => c.Sql == NombreOcupado).Binds["rolId"]));
        Assert.Equal([203L, 204L], db.Commands.Where(c => c.Sql == InsertItem).Select(c => Convert.ToInt64(c.Binds["menuId"])));
        var delete = Assert.Single(db.Commands, c => c.Sql.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.Equal("DELETE FROM AUGE_ROLMENU WHERE ROL_ID = :rolId AND MENU_ID = :menuId", delete.Sql);
        Assert.Equal((7L, 100L), (Convert.ToInt64(delete.Binds["rolId"]), Convert.ToInt64(delete.Binds["menuId"])));
        var update = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal("UPDATE AUGE_ROL SET ROL_NOMBRE = :nombre, ROL_DESCRIPCION = :descripcion, ROL_FECHA_MODIFICACION = SYSDATE, ROL_SISU_MODIFICACION = :actor WHERE ROL_ID = :rolId", update.Sql);
        Assert.Equal(new Dictionary<string, object?> { ["nombre"] = "Analistas SUI", ["descripcion"] = null, ["actor"] = Actor, ["rolId"] = 7L }, update.Binds);
        Assert.Equal(
            [
                new RegistroAuditoria(AuditoriaTipos.RolEditado, Actor, null, "Rol 7 (Analistas SUI): Nombre", "Analistas", "Analistas SUI"),
                new RegistroAuditoria(AuditoriaTipos.RolEditado, Actor, null, "Rol 7 (Analistas SUI): Descripción", "Consulta SUI", null),
                new RegistroAuditoria(AuditoriaTipos.RolEditado, Actor, null, "Rol 7 (Analistas SUI): Ítems agregados", null, "203, 204"),
                new RegistroAuditoria(AuditoriaTipos.RolEditado, Actor, null, "Rol 7 (Analistas SUI): Ítems retirados", "100", null),
            ],
            db.Auditorias);
        AssertTodoEnLaTransaccion(db);
    }

    // Items omitted (null) keep the current set: no item statement, only the changed field is audited; the same name
    // is not re-checked for duplicates.
    [Fact]
    public async Task Editar_ItemsNull_KeepsTheItems()
    {
        var db = RolExistente("Analistas", null, 1, 100);

        await Repo(db).EditarAsync(7, new RolDatos("Analistas", "Nueva", null), Actor, default);

        Assert.DoesNotContain(db.Sqls, sql => sql.Contains("AUGE_ROLMENU", StringComparison.Ordinal));
        Assert.DoesNotContain(NombreOcupado, db.Sqls);
        Assert.Equal([new RegistroAuditoria(AuditoriaTipos.RolEditado, Actor, null, "Rol 7 (Analistas): Descripción", null, "Nueva")], db.Auditorias);
    }

    [Fact]
    public async Task Editar_NothingChanged_WritesNothing()
    {
        var db = RolExistente("Analistas", "Consulta SUI", 1, 100, 201);

        var result = await Repo(db).EditarAsync(7, new RolDatos("Analistas", "Consulta SUI", [201, 100]), Actor, default);

        Assert.Equal(RolResultado.SinCambio, result.Resultado);
        AssertSinEscrituras(db);
    }

    [Fact]
    public async Task Editar_Missing_IsNotFound()
    {
        var db = new AudRecConnection();

        Assert.Equal(RolResultado.NoEncontrado, (await Repo(db).EditarAsync(404, new RolDatos("X", null, null), Actor, default)).Resultado);
        AssertSinEscrituras(db);
    }

    [Fact]
    public async Task Editar_NameTakenByAnotherRole_WritesNothing()
    {
        var db = RolExistente("Analistas", null, 1).Responder(NombreOcupado, Ids("COUNT", 1));

        Assert.Equal(RolResultado.NombreDuplicado, (await Repo(db).EditarAsync(7, new RolDatos("Auditores", null, null), Actor, default)).Resultado);
        AssertSinEscrituras(db);
    }

    // Only the letter case of the own name changes: allowed (the duplicate check excludes the role itself).
    [Fact]
    public async Task Editar_CaseOnlyRename_IsAudited()
    {
        var db = RolExistente("analistas", null, 1);

        Assert.Equal(RolResultado.Aplicado, (await Repo(db).EditarAsync(7, new RolDatos("Analistas", null, null), Actor, default)).Resultado);
        Assert.Equal("analistas", Assert.Single(db.Auditorias).ValorAnterior);
    }

    [Fact]
    public async Task Editar_UnknownAddedItem_RollsBack()
    {
        var db = RolExistente("Analistas", null, 1, 100);
        db.FilasAfectadas = (sql, binds) => sql == InsertItem ? 0 : 1;

        var result = await Repo(db).EditarAsync(7, new RolDatos("Analistas", null, [100, 999]), Actor, default);

        Assert.Equal(RolResultado.ItemsInexistentes, result.Resultado);
        Assert.Equal([999L], result.ItemsInexistentes);
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    // ---------- Desactivar / reactivar (RF-F1-4, RF-F1-6) ----------

    [Fact]
    public async Task Desactivar_SetsStateAndDates_AndAudits()
    {
        var db = RolExistente("Analistas", null, 1);

        Assert.Equal(RolResultado.Aplicado, (await Repo(db).CambiarEstadoAsync(7, activo: false, Actor, default)).Resultado);

        var update = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal("UPDATE AUGE_ROL SET ROL_ESTADO = 0, ROL_FECHA_DESACTIVACION = SYSDATE, ROL_FECHA_MODIFICACION = SYSDATE, ROL_SISU_MODIFICACION = :actor WHERE ROL_ID = :rolId", update.Sql);
        Assert.Equal(new Dictionary<string, object?> { ["actor"] = Actor, ["rolId"] = 7L }, update.Binds);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.RolDesactivado, Actor, null, "Rol 7 (Analistas): Estado", "Activo", "Inactivo"), Assert.Single(db.Auditorias));
        // RF-F1-6 / S2: deactivating never touches the users' assignments nor their direct permissions.
        Assert.DoesNotContain(db.Sqls, sql => sql.Contains("AUGE_USUAROL", StringComparison.Ordinal) || sql.Contains("AUGE_USUAMENU", StringComparison.Ordinal));
        AssertTodoEnLaTransaccion(db);
    }

    [Fact]
    public async Task Reactivar_ClearsTheDeactivationDate_AndAudits()
    {
        var db = RolExistente("Analistas", null, 0);

        Assert.Equal(RolResultado.Aplicado, (await Repo(db).CambiarEstadoAsync(7, activo: true, Actor, default)).Resultado);

        Assert.Contains("UPDATE AUGE_ROL SET ROL_ESTADO = 1, ROL_FECHA_DESACTIVACION = NULL, ROL_FECHA_MODIFICACION = SYSDATE, ROL_SISU_MODIFICACION = :actor WHERE ROL_ID = :rolId", db.Sqls);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.RolReactivado, Actor, null, "Rol 7 (Analistas): Estado", "Inactivo", "Activo"), Assert.Single(db.Auditorias));
        AssertTodoEnLaTransaccion(db);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task CambiarEstado_AlreadyInThatState_WritesNothing(int estado, bool activo)
    {
        var db = RolExistente("Analistas", null, estado);

        Assert.Equal(RolResultado.SinCambio, (await Repo(db).CambiarEstadoAsync(7, activo, Actor, default)).Resultado);
        AssertSinEscrituras(db);
    }

    [Fact]
    public async Task CambiarEstado_Missing_IsNotFound()
    {
        Assert.Equal(RolResultado.NoEncontrado, (await Repo(new AudRecConnection()).CambiarEstadoAsync(404, false, Actor, default)).Resultado);
    }

    // ---------- Eliminar (RF-F1-5) ----------

    [Fact]
    public async Task Eliminar_RoleWithUsers_IsRefused_WithTheCount()
    {
        var db = RolExistente("Analistas", null, 1, 100).Responder("SELECT COUNT(*) FROM AUGE_USUAROL WHERE ROL_ID = :rolId", Ids("COUNT", 3));

        var result = await Repo(db).EliminarAsync(7, Actor, default);

        Assert.Equal(new RolCambio(RolResultado.EnUso, RolId: 7, UsuariosAsignados: 3), result);
        AssertSinEscrituras(db);
    }

    // Links first (no cascades in the schema), then the role, then the audit row with what was deleted.
    [Fact]
    public async Task Eliminar_Unassigned_DeletesItemsThenRole_AndAudits()
    {
        var db = RolExistente("Analistas", "Consulta SUI", 0, 100, 201);

        Assert.Equal(RolResultado.Aplicado, (await Repo(db).EliminarAsync(7, Actor, default)).Resultado);

        Assert.Equal(
            ["DELETE FROM AUGE_ROLMENU WHERE ROL_ID = :rolId", "DELETE FROM AUGE_ROL WHERE ROL_ID = :rolId"],
            db.Sqls.Where(sql => sql.StartsWith("DELETE", StringComparison.Ordinal)));
        Assert.Equal(
            new RegistroAuditoria(AuditoriaTipos.RolEliminado, Actor, null, "Rol 7 (Analistas)",
                "Nombre: Analistas; Descripción: Consulta SUI; Estado: Inactivo; Ítems: 100, 201", null),
            Assert.Single(db.Auditorias));
        AssertTodoEnLaTransaccion(db);
    }

    // A user assigned concurrently makes FK_USRO_ROL refuse the delete (ORA-02292): same answer, rolled back.
    [Fact]
    public async Task Eliminar_ConcurrentAssignment_IsInUse()
    {
        var db = RolExistente("Analistas", null, 1);
        db.FailWith = sql => sql == "DELETE FROM AUGE_ROL WHERE ROL_ID = :rolId" ? SuperAdminRepositoryFailClosedTests.MakeOra(2292) : null;

        Assert.Equal(RolResultado.EnUso, (await Repo(db).EliminarAsync(7, Actor, default)).Resultado);
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    // ---------- Asignar / retirar (RF-F1-7, D1, RF-F5-3, S2, L17) ----------

    private static AudRecConnection Asignacion(int rolEstado = 1, long yaAsignado = 0, int? superAdminObjetivo = 0)
        => new AudRecConnection()
            .Responder(SuperAdminProteccion.ObjetivoSql, Tabla(["SISU_SUPERADMIN"], [superAdminObjetivo is null ? null : (decimal)superAdminObjetivo]))
            .Responder("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId", Ids("COUNT", 1))
            .Responder("SELECT ROL_NOMBRE, ROL_ESTADO FROM AUGE_ROL WHERE ROL_ID = :rolId FOR UPDATE", Tabla(AsignacionColumnas, ["Analistas", (decimal)rolEstado]))
            .Responder("SELECT COUNT(*) FROM AUGE_USUAROL WHERE SISU_ID = :sisuId AND ROL_ID = :rolId", Ids("COUNT", yaAsignado));

    [Fact]
    public async Task Asignar_ChecksTheSuperAdminRuleFirst_InsertsTheLink_UpdatesTheUserAndAudits()
    {
        var db = Asignacion();

        Assert.Equal(RolResultado.Aplicado, (await Repo(db).AsignarAsync(44, 7, Actor, default)).Resultado);

        Assert.Equal(SuperAdminProteccion.ObjetivoSql, db.Commands[0].Sql);
        Assert.Equal(44L, Convert.ToInt64(db.Commands[0].Binds["objetivo"]));
        var insert = Assert.Single(db.Commands, c => c.Sql.StartsWith("INSERT INTO AUGE_USUAROL", StringComparison.Ordinal));
        Assert.Equal("INSERT INTO AUGE_USUAROL (SISU_ID, ROL_ID, USRO_FECHA_CREACION, USRO_SISU_CREACION) VALUES (:sisuId, :rolId, SYSDATE, :actor)", insert.Sql);
        Assert.Equal(new Dictionary<string, object?> { ["sisuId"] = 44L, ["rolId"] = 7L, ["actor"] = Actor }, insert.Binds);
        Assert.Contains(db.Commands, c => c.Sql == Collapse(AuditoriaEscritura.UltimoCambioSql) && Convert.ToInt64(c.Binds["sisuId"]) == 44);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.RolAsignado, Actor, 44, "Rol 7 (Analistas)", "No", "Sí"), Assert.Single(db.Auditorias));
        // roles-prevalecen S2: the individual permissions outside the user's active roles are deactivated in the same
        // transaction (RolesPrevalecenTests).
        Assert.Contains(Collapse(RolesRepository.DesactivarMenusFueraDeRolesSql), db.Sqls);
        AssertTodoEnLaTransaccion(db);
    }

    // superadmin-multisistema S5 (supersedes T4b L17 on this path): an admin may assign a role to a superadmin
    // target; the target is still locked first, the caller is not checked, and the change is audited.
    [Fact]
    public async Task Asignar_SuperAdminTarget_ByANonSuperAdmin_IsApplied_AndAudited()
    {
        var db = Asignacion(superAdminObjetivo: 1);

        Assert.Equal(RolResultado.Aplicado, (await Repo(db).AsignarAsync(303, 7, Actor, default)).Resultado);

        Assert.Equal(SuperAdminProteccion.ObjetivoSql, db.Commands[0].Sql);
        Assert.DoesNotContain("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :actor AND SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1", db.Sqls);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.RolAsignado, Actor, 303, "Rol 7 (Analistas)", "No", "Sí"), Assert.Single(db.Auditorias));
        AssertTodoEnLaTransaccion(db);
    }

    [Fact]
    public async Task Asignar_InactiveRole_IsRefused()
    {
        var db = Asignacion(rolEstado: 0);

        Assert.Equal(RolResultado.RolInactivo, (await Repo(db).AsignarAsync(44, 7, Actor, default)).Resultado);
        AssertSinEscrituras(db);
    }

    [Fact]
    public async Task Asignar_AlreadyAssigned_WritesNothing()
    {
        var db = Asignacion(yaAsignado: 1);

        Assert.Equal(RolResultado.SinCambio, (await Repo(db).AsignarAsync(44, 7, Actor, default)).Resultado);
        AssertSinEscrituras(db);
    }

    [Fact]
    public async Task Asignar_MissingUserOrRole()
    {
        var sinUsuario = new AudRecConnection().Responder(SuperAdminProteccion.ObjetivoSql, Tabla(["SISU_SUPERADMIN"], [0m]));
        Assert.Equal(RolResultado.UsuarioNoEncontrado, (await Repo(sinUsuario).AsignarAsync(404, 7, Actor, default)).Resultado);
        AssertSinEscrituras(sinUsuario);

        var sinRol = new AudRecConnection().Responder("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId", Ids("COUNT", 1));
        Assert.Equal(RolResultado.NoEncontrado, (await Repo(sinRol).AsignarAsync(44, 404, Actor, default)).Resultado);
        AssertSinEscrituras(sinRol);
    }

    // S2: removing a role deletes only the link; the direct permissions (AUGE_USUAMENU) are never touched.
    [Fact]
    public async Task Retirar_DeletesOnlyTheLink_UpdatesTheUserAndAudits()
    {
        var db = Asignacion(rolEstado: 0);

        Assert.Equal(RolResultado.Aplicado, (await Repo(db).RetirarAsync(44, 7, Actor, default)).Resultado);

        Assert.Equal(SuperAdminProteccion.ObjetivoSql, db.Commands[0].Sql);
        var delete = Assert.Single(db.Commands, c => c.Sql.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.Equal("DELETE FROM AUGE_USUAROL WHERE SISU_ID = :sisuId AND ROL_ID = :rolId", delete.Sql);
        Assert.Equal(new Dictionary<string, object?> { ["sisuId"] = 44L, ["rolId"] = 7L }, delete.Binds);
        Assert.Contains(db.Commands, c => c.Sql == Collapse(AuditoriaEscritura.UltimoCambioSql));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.RolRetirado, Actor, 44, "Rol 7 (Analistas)", "Sí", "No"), Assert.Single(db.Auditorias));
        Assert.DoesNotContain(db.Sqls, sql => sql.Contains("AUGE_USUAMENU", StringComparison.Ordinal));
        AssertTodoEnLaTransaccion(db);
    }

    [Fact]
    public async Task Retirar_NotAssigned_WritesNoAudit()
    {
        var db = Asignacion();
        db.FilasAfectadas = (sql, _) => sql.StartsWith("DELETE FROM AUGE_USUAROL", StringComparison.Ordinal) ? 0 : 1;

        Assert.Equal(RolResultado.SinCambio, (await Repo(db).RetirarAsync(44, 7, Actor, default)).Resultado);
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain(db.Sqls, sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    // superadmin-multisistema S5: an admin may also remove a role from a superadmin target (audited).
    [Fact]
    public async Task Retirar_SuperAdminTarget_ByANonSuperAdmin_IsApplied_AndAudited()
    {
        var db = Asignacion(yaAsignado: 1, superAdminObjetivo: 1);

        Assert.Equal(RolResultado.Aplicado, (await Repo(db).RetirarAsync(303, 7, Actor, default)).Resultado);

        Assert.Equal(SuperAdminProteccion.ObjetivoSql, db.Commands[0].Sql);
        Assert.DoesNotContain("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :actor AND SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1", db.Sqls);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.RolRetirado, Actor, 303, "Rol 7 (Analistas)", "Sí", "No"), Assert.Single(db.Auditorias));
        AssertTodoEnLaTransaccion(db);
    }

    // ---------- Lecturas (RF-F1-9, RF-F1-7) ----------

    private static readonly string[] ListaColumnas =
        ["ROL_ID", "ROL_NOMBRE", "ROL_DESCRIPCION", "ROL_ESTADO", "ROL_FECHA_CREACION", "ROL_FECHA_MODIFICACION", "ROL_FECHA_DESACTIVACION", "USUARIOS", "ITEMS"];

    [Fact]
    public async Task Listar_ReturnsStateUserCountAndItemCount_InOneQuery()
    {
        var creado = new DateTime(2026, 11, 27, 9, 0, 0);
        var db = new AudRecConnection().Responder("FROM AUGE_ROL r", Tabla(ListaColumnas,
            [1m, "Analistas", "Consulta SUI", 1m, creado, creado, null, 3m, 2m],
            [2m, "Auditores", null, 0m, creado, creado, creado, 0m, 0m]));

        var roles = await Repo(db).ListarAsync(default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Contains("(SELECT COUNT(*) FROM AUGE_USUAROL ur WHERE ur.ROL_ID = r.ROL_ID) AS USUARIOS", sql);
        Assert.Contains("(SELECT COUNT(*) FROM AUGE_ROLMENU rm WHERE rm.ROL_ID = r.ROL_ID) AS ITEMS", sql);
        Assert.EndsWith("ORDER BY UPPER(r.ROL_NOMBRE), r.ROL_ID", sql);
        Assert.Empty(binds);
        Assert.Equal(
            [
                new RolResumen(1, "Analistas", "Consulta SUI", true, 3, 2, creado, creado, null),
                new RolResumen(2, "Auditores", null, false, 0, 0, creado, creado, creado),
            ],
            roles);
    }

    [Fact]
    public async Task Obtener_ReturnsTheRoleAndItsItems_OrNull()
    {
        var creado = new DateTime(2026, 11, 27, 9, 0, 0);
        var db = new AudRecConnection()
            .Responder("WHERE r.ROL_ID = :rolId", Tabla(ListaColumnas, [7m, "Analistas", null, 1m, creado, null, null, 0m, 2m]))
            .Responder(ItemsDelRol, Ids("MENU_ID", 100, 201));

        var rol = await Repo(db).ObtenerAsync(7, default);

        Assert.NotNull(rol);
        Assert.Equal(new RolResumen(7, "Analistas", null, true, 0, 2, creado, null, null), rol.Rol);
        Assert.Equal([100L, 201L], rol.Items);
        Assert.All(db.Commands, c => Assert.Equal(7L, Convert.ToInt64(c.Binds["rolId"])));
        Assert.Null(await Repo(new AudRecConnection()).ObtenerAsync(404, default));
    }

    [Fact]
    public async Task RolesDeUsuario_GroupsTheItemsPerRole_OrNullForAMissingUser()
    {
        var db = new AudRecConnection()
            .Responder("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId", Ids("COUNT", 1))
            .Responder("FROM AUGE_USUAROL ur", Tabla(["ROL_ID", "ROL_NOMBRE", "ROL_DESCRIPCION", "ROL_ESTADO", "MENU_ID", "MENU_SISTEMA"],
                [1m, "Analistas", "Consulta SUI", 1m, 100m, 1m],
                [1m, "Analistas", "Consulta SUI", 1m, 201m, 1m],
                [1m, "Analistas", "Consulta SUI", 1m, 299m, null],
                [1m, "Analistas", "Consulta SUI", 1m, 301m, 3m],
                [2m, "Vacío", null, 0m, null, null]));

        var roles = await Repo(db).RolesDeUsuarioAsync(44, default);

        Assert.NotNull(roles);
        Assert.Equal(2, roles.Count);
        Assert.Equal((1L, "Analistas", "Consulta SUI", true), (roles[0].Id, roles[0].Nombre, roles[0].Descripcion, roles[0].Activo));
        Assert.Equal([100L, 201L, 299L, 301L], roles[0].Items);
        // roles-prevalecen S3/S4: the systems of the role's ACTIVE options (an inactive menu, 299, counts for none).
        Assert.Equal([1, 3], roles[0].Sistemas);
        Assert.Equal((2L, false), (roles[1].Id, roles[1].Activo));
        Assert.Empty(roles[1].Items);
        Assert.Empty(roles[1].Sistemas);
        Assert.Contains("LEFT JOIN AUGE_ROLMENU rm ON rm.ROL_ID = r.ROL_ID LEFT JOIN AUGE_MENU m ON m.MENU_ID = rm.MENU_ID AND m.MENU_ESTADO = 1 WHERE ur.SISU_ID = :sisuId", db.Sqls.Last());

        Assert.Null(await Repo(new AudRecConnection()).RolesDeUsuarioAsync(404, default));
    }

    // superadmin-multisistema T3 review advisory R3-001: RolesController no longer maps SuperAdminProtegidoException
    // (its filter was removed with S5), so no roles write may call the caller-checking protection: a superadmin target
    // would turn into a 500. Role assignment only locks the target (BloquearObjetivoAsync).
    [Fact]
    public void RolesRepository_NeverCallsTheCallerCheckingProtection_AndTheControllerMapsNoProtectionError()
    {
        var fuente = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Modules", "Auth", "Roles", "RolesRepository.cs"));

        Assert.DoesNotContain("ExigirPermisoSobreObjetivoAsync", fuente);
        Assert.Contains("SuperAdminProteccion.BloquearObjetivoAsync(connection, transaction, sisuId, cancellationToken)", fuente);
        Assert.Empty(typeof(Veolia.Api.Modules.Auth.Roles.RolesController).GetCustomAttributes(typeof(SuperAdminProtegidoFilterAttribute), inherit: true));
    }

    private static string Collapse(string sql) => System.Text.RegularExpressions.Regex.Replace(sql, @"\s+", " ").Trim();
}
