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
/// odd/tasks/seguridad.md T4b (S1, S4, L16, L17) as amended by superadmin-multisistema: every write from the users
/// screen on a superadmin target (reset, edit, deactivate, APS) is refused inside its transaction for EVERY caller —
/// those endpoints only run in a normal system, where being superadmin grants nothing extra (T2, S3); superadmin
/// accounts are managed from Superadministradores (superadmin mode). Systems/menus/roles assignment is allowed (S5);
/// menu assignment only touches (and audits) the request's system; the users read path
/// survives missing F5 columns and the audit write path names the F5 scripts when they are missing.
/// </summary>
public sealed class SuperAdminProteccionTests
{
    private const long Admin = 101;
    private const string Objetivo = "SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :objetivo FOR UPDATE";
    private const string ActorSuperAdmin = "SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :actor AND SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1";

    private static Task Escribir(string operacion, AudRecConnection db) => operacion switch
    {
        "resetPass" => new UsuariosRepository(new AudRecFactory(db)).ResetPassAsync(44, TestPasswords.Compliant(), Admin, default),
        "updateUsuario" => new UsuariosRepository(new AudRecFactory(db)).UpdateUsuarioAsync(44, "Ada", "King", "ada@veolia.com", 1, Admin, default),
        "setApsxUsuario" => new AsignacionesRepository(new AudRecFactory(db)).SetApsxUsuarioAsync(44, [], [2], Admin, default),
        "asignarSistema" => new AsignacionesRepository(new AudRecFactory(db)).AsignarSistemaAsync(44, [10], [], Admin, default),
        _ => new MenuRepository(new AudRecFactory(db)).UptUserMenuAsync(44, [11], 1, Admin, default)
    };

    private static AudRecConnection Db(bool objetivoSuperAdmin, bool actorSuperAdmin) => new AudRecConnection()
        .Responder(Objetivo, Ids("SISU_SUPERADMIN", objetivoSuperAdmin ? 1 : 0))
        .Responder(ActorSuperAdmin, Ids("N", actorSuperAdmin ? 1 : 0))
        .Responder("FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE",
            Tabla(["SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO"], ["Ada", "Lovelace", "ada@veolia.com", 1m]));

    private static bool HayEscrituras(AudRecConnection db)
        => db.Sqls.Any(s => s.StartsWith("UPDATE", StringComparison.Ordinal) || s.StartsWith("MERGE", StringComparison.Ordinal) || s.StartsWith("INSERT", StringComparison.Ordinal));

    // L17 + superadmin-multisistema T2 (S3): nobody — an admin, nor a superadmin working in a normal system — resets,
    // edits or changes the APS of a superadmin from the users screen; the caller is not even read. Nothing is written or
    // audited. Systems and menus are assignable since superadmin-multisistema S5 (test below).
    [Theory]
    [InlineData("resetPass", false)]
    [InlineData("updateUsuario", false)]
    [InlineData("setApsxUsuario", false)]
    [InlineData("resetPass", true)]
    [InlineData("updateUsuario", true)]
    [InlineData("setApsxUsuario", true)]
    public async Task Write_OnSuperAdminTarget_IsRefusedInsideTheTransaction_ForAnyCaller(string operacion, bool actorSuperAdmin)
    {
        var db = Db(objetivoSuperAdmin: true, actorSuperAdmin);

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() => Escribir(operacion, db));

        var bloqueo = db.Commands.FindIndex(c => c.Sql == Objetivo);
        Assert.True(bloqueo >= 0);
        Assert.NotNull(db.CommandTransactions[bloqueo]);
        Assert.Equal(44L, Convert.ToInt64(db.Commands[bloqueo].Binds["objetivo"]));
        Assert.DoesNotContain(ActorSuperAdmin, db.Sqls);
        Assert.False(HayEscrituras(db));
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // An admin may change any other user (the target row is still locked first).
    [Theory]
    [InlineData("resetPass")]
    [InlineData("updateUsuario")]
    [InlineData("setApsxUsuario")]
    public async Task Write_OnAnOrdinaryUser_IsApplied(string operacion)
    {
        var db = Db(objetivoSuperAdmin: false, actorSuperAdmin: false);

        await Escribir(operacion, db);

        Assert.True(HayEscrituras(db));
        Assert.Equal("commit", db.TransactionEvents[^1]);
        Assert.DoesNotContain(ActorSuperAdmin, db.Sqls);
    }

    // superadmin-multisistema S5: an admin or a superadmin may assign systems and menus to a superadmin; the
    // target row is still locked in the transaction, the caller is not checked.
    [Theory]
    [InlineData("asignarSistema", false)]
    [InlineData("uptUserMenu", false)]
    [InlineData("asignarSistema", true)]
    [InlineData("uptUserMenu", true)]
    public async Task Assignment_OnSuperAdminTarget_ByAdminOrSuperAdmin_IsApplied(string operacion, bool actorSuperAdmin)
    {
        var db = Db(objetivoSuperAdmin: true, actorSuperAdmin);

        await Escribir(operacion, db);

        var bloqueo = db.Commands.FindIndex(c => c.Sql == Objetivo);
        Assert.Equal(0, bloqueo);
        Assert.NotNull(db.CommandTransactions[bloqueo]);
        Assert.True(HayEscrituras(db));
        Assert.DoesNotContain(ActorSuperAdmin, db.Sqls);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // R3-menu-audit-scope: only options of the request's system are activated, so the before/after snapshot
    // of that system audits every change.
    [Fact]
    public async Task UptUserMenu_OnlyActivatesOptionsOfTheRequestSystem()
    {
        var db = new AudRecConnection();

        await new MenuRepository(new AudRecFactory(db)).UptUserMenuAsync(44, [11, 900], 1, Admin, default);

        var merges = db.Commands.Where(c => c.Sql.StartsWith("MERGE INTO AUGE_USUAMENU", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, merges.Count);
        Assert.All(merges, m =>
        {
            Assert.Contains("USING ( SELECT :id AS SISU_ID, m.MENU_ID FROM AUGE_MENU m WHERE m.MENU_ID = :menuId AND m.MENU_SISTEMA = :sistema )", m.Sql);
            Assert.Equal(1, Convert.ToInt32(m.Binds["sistema"]));
        });
    }

    // L16: before the F5 scripts the users list and detail still answer, with the legacy columns and null
    // dates, and warn once per process.
    [Fact]
    public async Task UsersReads_MissingF5Columns_FallBackToLegacyColumns_AndWarnOnce()
    {
        var logger = new ListLogger<UsuariosRepository>();
        var latch = new OnceWarningLatch();
        var db = new AudRecConnection
        {
            FailWith = sql => sql.Contains("SISU_FECHA_CREACION", StringComparison.Ordinal) && !sql.Contains("NULL AS", StringComparison.Ordinal)
                ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null
        }
            .Responder("NULL AS SISU_FECHA_CREACION", Tabla(["SISU_ID", "SISU_CORREO", "SISU_FECHA_CREACION"], [44m, "ada@veolia.com", null]))
            .Responder("NULL AS SISU_FECHA_CREACION", Tabla(["SISU_ID", "SISU_CORREO", "SISU_FECHA_CREACION"], [44m, "ada@veolia.com", null]));
        var repository = new UsuariosRepository(new AudRecFactory(db), logger, latch);

        var lista = await repository.GetAllUsersAsync(marcarProtegidos: true, default);
        var detalle = await repository.GetUserByIdAsync(44, default);

        foreach (var filas in new[] { lista, detalle })
        {
            var fila = Assert.IsType<Dictionary<string, object?>>(Assert.Single(filas));
            Assert.Equal(("ada@veolia.com", null), (fila["SISU_CORREO"], fila["SISU_FECHA_CREACION"]));
        }

        Assert.Contains("F5-T4-SISU_FECHAS.sql", Assert.Single(logger.Entries).Message);
    }

    [Fact]
    public async Task UsersReads_OtherOracleErrors_Propagate()
    {
        var db = new AudRecConnection { FailWith = _ => SuperAdminRepositoryFailClosedTests.MakeOra(3135) };

        var ex = await Assert.ThrowsAsync<OracleException>(() => new UsuariosRepository(new AudRecFactory(db)).GetAllUsersAsync(false, default));

        Assert.Equal(3135, ex.Number);
    }

    // L16: a missing audit table (ORA-00942) or sequence (ORA-02289) still fails the change, but the
    // technical log says which F5 script to apply, once per process.
    [Theory]
    [InlineData(942)]
    [InlineData(2289)]
    public async Task AuditWrite_MissingTableOrSequence_WarnsOnceNamingTheScripts_AndRethrows(int numero)
    {
        var logger = new ListLogger<UsuariosRepository>();
        AuditoriaEscritura.AvisoScriptsFaltantes = new OnceWarningLatch();
        AudRecConnection Fallando() => new()
        {
            FailWith = sql => sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(numero) : null
        };

        for (var i = 0; i < 2; i++)
        {
            var db = Fallando();
            var ex = await Assert.ThrowsAsync<OracleException>(() =>
                new UsuariosRepository(new AudRecFactory(db), logger, new OnceWarningLatch()).ResetPassAsync(44, TestPasswords.Compliant(), Admin, default));
            Assert.Equal(numero, ex.Number);
            Assert.Equal(["begin", "rollback"], db.TransactionEvents);
        }

        var aviso = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, aviso.Level);
        Assert.Contains("F5-T4-AUDITORIA.sql", aviso.Message);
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
