using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Asignaciones;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Usuarios;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// F5 Auditoría y fechas de usuario (docs/requerimientos-seguridad-accesos.md §7, odd/tasks/seguridad.md
/// S4) and F6 grant/revoke (§8 RF-F6-3, -5, -6): every change writes its audit rows (who, target, type,
/// field, previous and new value; the date-time is SYSTIMESTAMP in the insert) in the same transaction
/// as the change, so a failed change leaves no audit row and a failed audit leaves no change. Passwords
/// and hashes never reach the audit. User dates follow RF-F5-2..5 with D11 (reactivation clears the
/// deactivation date).
/// </summary>
public sealed class AuditoriaEscrituraTests
{
    private const long Actor = 101;
    private const string LockSuperAdmins = "SELECT SISU_ID FROM AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE";
    private const string UsuarioFila = "FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE";
    private static readonly string[] UsuarioColumnas = ["SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO"];

    private static UsuariosRepository Usuarios(AudRecConnection db) => new(new AudRecFactory(db));

    // ---------- Usuarios (RF-F5-2..5, RF-F5-8) ----------

    // Criterio: un usuario nuevo queda con fecha de creación y de último cambio.
    [Fact]
    public async Task Registro_InsertsUserWithDates_AndAuditsCreation_InOneTransaction_NeverThePassword()
    {
        var db = new AudRecConnection().Responder("SAUGE_SISUSUARIO.NEXTVAL", Ids("NEXTVAL", 900));
        var password = TestPasswords.Compliant();

        var result = await Usuarios(db).RegistroAsync("Ada", "Lovelace", "ada@veolia.com", password, 1, Actor, default);

        Assert.False(result.IsDuplicateEmail);
        var insert = Assert.Single(db.Commands, c => c.Sql.StartsWith("INSERT INTO AUGE_SISUSUARIO", StringComparison.Ordinal));
        Assert.Contains("SISU_FECHA_CREACION, SISU_FECHA_MODIFICACION, SISU_FECHA_DESACTIVACION) VALUES (:id, :nombre, :apellido, :correo, :password, :estado, SYSDATE, SYSDATE, CASE WHEN :estado = 1 THEN NULL ELSE SYSDATE END)", insert.Sql);
        Assert.Equal(900L, Convert.ToInt64(insert.Binds["id"]));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.UsuarioCreado, Actor, 900, "Usuario", null, "Ada Lovelace <ada@veolia.com> (Activo)"),
            Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions.Skip(1), Assert.NotNull);
        AssertSinSecretos(db, password);
    }

    // A failed change writes no audit row.
    [Fact]
    public async Task Registro_InsertFails_RollsBack_AndWritesNoAudit()
    {
        var db = new AudRecConnection { FailWith = sql => sql.StartsWith("INSERT INTO AUGE_SISUSUARIO", StringComparison.Ordinal) ? new InvalidOperationException("ORA-12899") : null };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Usuarios(db).RegistroAsync("Ada", "Lovelace", "ada@veolia.com", TestPasswords.Compliant(), 1, Actor, default));

        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // RF-F5-3, RF-F5-4, RF-F5-8: one row per changed field with exact previous/new values; deactivation date set.
    [Fact]
    public async Task Update_DataAndDeactivation_AuditsEachChange_AndSetsLastChangeAndDeactivationDates()
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", 303))
            .Responder(UsuarioFila, Tabla(UsuarioColumnas, ["Ada", "Lovelace", "ada@veolia.com", 1m]));

        var result = await Usuarios(db).UpdateUsuarioAsync(44, "Ada", "King", "ada.king@veolia.com", 0, Actor, default);

        Assert.False(result.IsUltimoSuperAdmin);
        var update = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE AUGE_SISUSUARIO", StringComparison.Ordinal));
        Assert.Equal("UPDATE AUGE_SISUSUARIO SET SISU_NOMBRES = :nombre, SISU_APELLIDOS = :apellido, SISU_CORREO = :correo, SISU_ESTADO = :estado, SISU_FECHA_MODIFICACION = SYSDATE, SISU_FECHA_DESACTIVACION = SYSDATE WHERE SISU_ID = :id", update.Sql);
        Assert.Equal(
            [
                new RegistroAuditoria(AuditoriaTipos.UsuarioModificado, Actor, 44, "Apellidos", "Lovelace", "King"),
                new RegistroAuditoria(AuditoriaTipos.UsuarioModificado, Actor, 44, "Correo", "ada@veolia.com", "ada.king@veolia.com"),
                new RegistroAuditoria(AuditoriaTipos.UsuarioDesactivado, Actor, 44, "Estado", "Activo", "Inactivo")
            ],
            db.Auditorias);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // RF-F5-5 / D11: reactivating clears the deactivation date; the event stays in the audit.
    [Fact]
    public async Task Update_Reactivation_ClearsDeactivationDate_AndAuditsActivation()
    {
        var db = new AudRecConnection().Responder(UsuarioFila, Tabla(UsuarioColumnas, ["Ada", "Lovelace", "ada@veolia.com", 0m]));

        await Usuarios(db).UpdateUsuarioAsync(44, "Ada", "Lovelace", "ada@veolia.com", 1, Actor, default);

        Assert.DoesNotContain(LockSuperAdmins, db.Sqls);
        Assert.Contains(db.Sqls, sql => sql.Contains("SISU_FECHA_MODIFICACION = SYSDATE, SISU_FECHA_DESACTIVACION = NULL WHERE", StringComparison.Ordinal));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.UsuarioActivado, Actor, 44, "Estado", "Inactivo", "Activo"), Assert.Single(db.Auditorias));
    }

    // RF-F6-5: the last active superadmin cannot be deactivated; the superadmin rows are locked first so
    // a concurrent revocation/deactivation waits and then sees the committed state.
    [Fact]
    public async Task Update_DeactivatingLastActiveSuperAdmin_IsRejected_NothingWritten()
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", 44))
            .Responder(UsuarioFila, Tabla(UsuarioColumnas, ["Ada", "Lovelace", "ada@veolia.com", 1m]));

        var result = await Usuarios(db).UpdateUsuarioAsync(44, "Ada", "Lovelace", "ada@veolia.com", 0, Actor, default);

        Assert.True(result.IsUltimoSuperAdmin);
        Assert.Equal(LockSuperAdmins, db.Commands[1].Sql); // first statement of the transaction, after the e-mail check
        Assert.Null(db.CommandTransactions[0]);
        Assert.NotNull(db.CommandTransactions[1]);
        Assert.DoesNotContain(db.Sqls, sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task Update_DeactivatingSuperAdmin_WithAnotherActiveSuperAdmin_IsAllowed()
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", 44, 303))
            .Responder(UsuarioFila, Tabla(UsuarioColumnas, ["Ada", "Lovelace", "ada@veolia.com", 1m]));

        var result = await Usuarios(db).UpdateUsuarioAsync(44, "Ada", "Lovelace", "ada@veolia.com", 0, Actor, default);

        Assert.False(result.IsUltimoSuperAdmin);
        Assert.Equal(AuditoriaTipos.UsuarioDesactivado, Assert.Single(db.Auditorias).Tipo);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    [Fact]
    public async Task Update_NoChange_WritesNothing()
    {
        var db = new AudRecConnection().Responder(UsuarioFila, Tabla(UsuarioColumnas, ["Ada", "Lovelace", "ada@veolia.com", 1m]));

        await Usuarios(db).UpdateUsuarioAsync(44, "Ada", "Lovelace", "ada@veolia.com", 1, Actor, default);

        Assert.DoesNotContain(db.Sqls, sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
    }

    // The audit and the change share the transaction: an audit that cannot be written undoes the change.
    [Fact]
    public async Task Update_AuditInsertFails_RollsBackTheChange()
    {
        var db = new AudRecConnection
        {
            FailWith = sql => sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal) ? new InvalidOperationException("ORA-00942") : null
        }.Responder(UsuarioFila, Tabla(UsuarioColumnas, ["Ada", "Lovelace", "ada@veolia.com", 1m]));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Usuarios(db).UpdateUsuarioAsync(44, "Ada", "King", "ada@veolia.com", 1, Actor, default));

        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // Admin reset (RF-F5-3): last-change date updated; the audit says "Contraseña" with no values at all.
    [Fact]
    public async Task ResetPass_TouchesLastChangeDate_AndAuditsWithoutPasswordOrHash()
    {
        var db = new AudRecConnection();
        var newPass = TestPasswords.Compliant();

        await Usuarios(db).ResetPassAsync(44, newPass, Actor, default);

        Assert.Contains(db.Sqls, sql => sql == "UPDATE AUGE_SISUSUARIO SET SISU_PASS = :newPass, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id");
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.ClaveRestablecida, Actor, 44, "Contraseña", null, null), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        AssertSinSecretos(db, newPass);
    }

    [Fact]
    public async Task SetChangePass_TouchesLastChangeDate_AndAuditsTheOwnChange_WithoutPasswords()
    {
        var oldPass = TestPasswords.Compliant();
        var newPass = TestPasswords.Compliant(14);
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(oldPass, workFactor: 4)]));

        var (status, _, _) = await Usuarios(db).SetChangePassAsync(44, oldPass, newPass, newPass, default);

        Assert.Equal(200, status);
        Assert.Contains(db.Sqls, sql => sql.StartsWith("UPDATE AUGE_SISUSUARIO SET SISU_PASS = :newPass, SISU_FECHA_MODIFICACION = SYSDATE WHERE", StringComparison.Ordinal));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.ClaveCambiada, 44, 44, "Contraseña", null, null), Assert.Single(db.Auditorias));
        AssertSinSecretos(db, oldPass, newPass);
    }

    // ---------- Asignaciones (RF-F5-7 for the current per-user permissions; F1 roles are an extension point) ----------

    [Fact]
    public async Task AsignarSistema_AuditsPreviousAndNewSystems_AndTouchesLastChangeDate()
    {
        const string activos = "SELECT SIST_ID FROM AUGE_USUASISTEMA WHERE USUA_ID = :sisuId AND USSI_ESTADO = 1 ORDER BY SIST_ID";
        var db = new AudRecConnection().Responder(activos, Ids("SIST_ID", 10, 1), Ids("SIST_ID", 1, 20));

        await new AsignacionesRepository(new AudRecFactory(db)).AsignarSistemaAsync(44, [20], [10], Actor, default);

        // [0] is the T4b superadmin-target check, then the snapshot, two writes and the snapshot again.
        Assert.Equal(activos, db.Commands[1].Sql);
        Assert.Equal(activos, db.Commands[4].Sql);
        Assert.Contains(db.Sqls, sql => sql == "UPDATE AUGE_SISUSUARIO SET SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :sisuId");
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.AsignacionSistemas, Actor, 44, "Sistemas", "1, 10", "1, 20"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    [Fact]
    public async Task AsignarSistema_NoEffectiveChange_WritesNoAuditNorDate()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_USUASISTEMA WHERE USUA_ID", Ids("SIST_ID", 10), Ids("SIST_ID", 10));

        await new AsignacionesRepository(new AudRecFactory(db)).AsignarSistemaAsync(44, [10], [], Actor, default);

        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain(db.Sqls, sql => sql.Contains("SISU_FECHA_MODIFICACION", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SetApsxUsuario_AuditsPreviousAndNewAps()
    {
        var db = new AudRecConnection().Responder("SELECT APSA_ID FROM AUCO_APSUSUARIOS WHERE SISU_ID = :id AND APSI_ESTADO = 1 ORDER BY APSA_ID",
            Ids("APSA_ID", 3), Ids("APSA_ID"));

        await new AsignacionesRepository(new AudRecFactory(db)).SetApsxUsuarioAsync(44, [3], [], Actor, default);

        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.AsignacionAps, Actor, 44, "APS", "3", "Ninguno"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    [Fact]
    public async Task UptUserMenu_AuditsPreviousAndNewMenusOfTheSystem()
    {
        var db = new AudRecConnection().Responder("AND m.MENU_SISTEMA = :sistema ORDER BY um.MENU_ID", Ids("MENU_ID", 11), Ids("MENU_ID", 11, 22));

        await new MenuRepository(new AudRecFactory(db)).UptUserMenuAsync(44, [11, 22], 1, Actor, default);

        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.AsignacionMenus, Actor, 44, "Menús del sistema 1", "11", "11, 22"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // ---------- Superadministrador (RF-F6-3, RF-F6-5, RF-F6-6) ----------

    [Fact]
    public async Task Otorgar_ActiveUser_SetsFlag_TouchesDate_AndAudits()
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", 303))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 0m]));

        var resultado = await Perfil(db).CambiarPerfilAsync(44, superAdmin: true, actorSisuId: 303, default);

        Assert.Equal(CambioPerfilResultado.Aplicado, resultado);
        Assert.Equal(LockSuperAdmins, db.Commands[0].Sql);
        Assert.NotNull(db.CommandTransactions[0]);
        var update = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal("UPDATE AUGE_SISUSUARIO SET SISU_SUPERADMIN = :valor, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id", update.Sql);
        Assert.Equal((1, 44L), (Convert.ToInt32(update.Binds["valor"]), Convert.ToInt64(update.Binds["id"])));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SuperAdminOtorgado, 303, 44, "Superadministrador", "No", "Sí"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    [Fact]
    public async Task Retirar_WithAnotherActiveSuperAdmin_ClearsFlag_AndAudits()
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", 44, 303))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));

        var resultado = await Perfil(db).CambiarPerfilAsync(44, superAdmin: false, actorSisuId: 303, default);

        Assert.Equal(CambioPerfilResultado.Aplicado, resultado);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SuperAdminRetirado, 303, 44, "Superadministrador", "Sí", "No"), Assert.Single(db.Auditorias));
    }

    // RF-F6-5 (incl. revoking oneself): decided on the locked rows, nothing written, rolled back.
    [Fact]
    public async Task Retirar_LastActiveSuperAdmin_IsRejected_NothingWritten()
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", 303))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));

        var resultado = await Perfil(db).CambiarPerfilAsync(303, superAdmin: false, actorSisuId: 303, default);

        Assert.Equal(CambioPerfilResultado.UltimoSuperAdmin, resultado);
        Assert.Equal(LockSuperAdmins, db.Commands[0].Sql);
        Assert.DoesNotContain(db.Sqls, sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // The acting user is re-checked on the locked rows: a superadmin revoked meanwhile cannot act.
    [Theory]
    [InlineData(true, 1, 0, 101L, CambioPerfilResultado.ActorNoSuperAdmin)]
    [InlineData(true, 0, 0, 303L, CambioPerfilResultado.UsuarioInactivo)]
    [InlineData(true, 1, 1, 303L, CambioPerfilResultado.SinCambio)]
    [InlineData(false, 1, 0, 303L, CambioPerfilResultado.SinCambio)]
    public async Task CambiarPerfil_Rejections_WriteNothing(bool otorgar, int estado, int flag, long actor, CambioPerfilResultado esperado)
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", 303, 55))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [(decimal)estado, (decimal)flag]));

        var resultado = await Perfil(db).CambiarPerfilAsync(44, otorgar, actor, default);

        Assert.Equal(esperado, resultado);
        Assert.DoesNotContain(db.Sqls, sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task CambiarPerfil_UnknownUser_IsNotFound()
    {
        var db = new AudRecConnection().Responder(LockSuperAdmins, Ids("SISU_ID", 303));

        Assert.Equal(CambioPerfilResultado.UsuarioNoEncontrado, await Perfil(db).CambiarPerfilAsync(999, true, 303, default));
        Assert.Empty(db.Auditorias);
    }

    [Fact]
    public async Task ListarUsuarios_ReadsFlagAndState()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_SISUSUARIO ORDER BY",
            Tabla(["SISU_ID", "SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO", "SISU_SUPERADMIN"],
                [303m, "Sara", "Admin", "superadmin@veolia.com", 1m, 1m], [44m, "Ada", "Lovelace", "ada@veolia.com", 0m, 0m]));

        var usuarios = await Perfil(db).ListarUsuariosAsync(default);

        Assert.Equal(
            [new UsuarioPerfil(303, "Sara", "Admin", "superadmin@veolia.com", true, true), new UsuarioPerfil(44, "Ada", "Lovelace", "ada@veolia.com", false, false)],
            usuarios);
    }

    // ---------- Consulta (RF-F5-10) ----------

    [Fact]
    public async Task Consultar_FiltersByDateActorAndType_WithPaging_NewestFirst()
    {
        var db = new AudRecConnection();
        var filtro = new AuditoriaFiltro(new DateTime(2026, 11, 1), new DateTime(2026, 11, 26), "Ad_a", AuditoriaTipos.PoliticaClave);

        await new AuditoriaRepository(new AudRecFactory(db), new ListLogger(), new OnceWarningLatch()).ConsultarAsync(filtro, 3, 20, default);

        const string where = @" WHERE AUDI_FECHA >= :desde AND AUDI_FECHA < :hasta AND LOWER(AUDI_ACTOR_CORREO) LIKE :usuario ESCAPE '\' AND AUDI_TIPO = :tipo";
        Assert.Equal("SELECT COUNT(*) FROM AUGE_AUDITORIA" + where, db.Commands[0].Sql);
        Assert.StartsWith("SELECT AUDI_ID, AUDI_FECHA, AUDI_TIPO,", db.Commands[1].Sql);
        Assert.EndsWith(where + " ORDER BY AUDI_FECHA DESC, AUDI_ID DESC OFFSET :offset ROWS FETCH NEXT :tamano ROWS ONLY", db.Commands[1].Sql);
        var binds = db.Commands[1].Binds;
        Assert.Equal(("%ad\\_a%", AuditoriaTipos.PoliticaClave, 40L, 20), ((string)binds["usuario"]!, (string)binds["tipo"]!, Convert.ToInt64(binds["offset"]), Convert.ToInt32(binds["tamano"])));
    }

    // Script not applied yet (ORA-00942): empty page and one warning per latch.
    [Fact]
    public async Task Consultar_TableMissing_ReturnsEmpty_AndWarnsOnce()
    {
        var logger = new ListLogger();
        var latch = new OnceWarningLatch();
        var factory = new ThrowingOpenFactory(SuperAdminRepositoryFailClosedTests.MakeOra(942));
        var filtro = new AuditoriaFiltro(null, null, null, null);

        var pagina = await new AuditoriaRepository(factory, logger, latch).ConsultarAsync(filtro, 1, 10, default);
        await new AuditoriaRepository(factory, logger, latch).ExportarAsync(filtro, 10, default);

        Assert.Equal((0L, 0), (pagina.Total, pagina.Filas.Count));
        Assert.Contains("F5-T4-AUDITORIA.sql", Assert.Single(logger.Entries).Message);
    }

    private static SuperAdminPerfilRepository Perfil(AudRecConnection db) => new(new AudRecFactory(db));

    /// <summary>No bind of any audit row carries the clear password or a bcrypt hash.</summary>
    private static void AssertSinSecretos(AudRecConnection db, params string[] passwords)
    {
        foreach (var command in db.Commands.Where(c => c.Sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("PASS", command.Sql, StringComparison.OrdinalIgnoreCase);
            foreach (var value in command.Binds.Values.OfType<string>())
            {
                Assert.DoesNotContain("$2", value);
                Assert.All(passwords, p => Assert.DoesNotContain(p, value));
            }
        }
    }

    private sealed class ThrowingOpenFactory(Exception ex) : Veolia.Api.Infrastructure.Data.IOracleConnectionFactory
    {
        public System.Data.IDbConnection CreateConnection() => throw ex;
    }

    private sealed class ListLogger : ILogger<AuditoriaRepository>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
