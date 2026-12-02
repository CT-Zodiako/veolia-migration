using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Asignaciones;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.Roles;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Usuarios;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/superadmin-multisistema.md T3 (S5, user choice "Admins y superadmins"): admins and superadmins may
/// assign systems, menus and roles to a superadmin account — the target row is still locked first in the same
/// transaction and the change is audited as for any user. Every other write on a superadmin account from the users
/// screen (password reset, edit, deactivate, APS, second-factor reset) is refused for any caller (L17 as amended by T2,
/// S3: those endpoints only run in a normal system, where being superadmin grants nothing extra).
/// </summary>
public sealed class SuperAdminAsignacionesTests
{
    private const long Admin = 101;
    private const long SuperAdminActor = 515;
    private const long Objetivo = 303;

    // The caller read of the former L17 check; never run since superadmin-multisistema T2.
    private const string ActorSql = "SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :actor AND SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1";

    private static AudRecConnection Db(bool actorSuperAdmin) => new AudRecConnection()
        .Responder(SuperAdminProteccion.ObjetivoSql, Ids("SISU_SUPERADMIN", 1))
        .Responder(ActorSql, Ids("N", actorSuperAdmin ? 1 : 0))
        // Systems: before / after snapshots.
        .Responder("SELECT SIST_ID FROM AUGE_USUASISTEMA WHERE USUA_ID = :sisuId", Ids("SIST_ID", 1), Ids("SIST_ID", 1, 20))
        // Menus of the system: before / after snapshots.
        .Responder("AND m.MENU_SISTEMA = :sistema ORDER BY um.MENU_ID", Ids("MENU_ID", 11), Ids("MENU_ID", 11, 22))
        // Roles: user exists, role active, link state (0 for asignar, 1 for retirar is set per case).
        .Responder("SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId", Ids("COUNT", 1))
        .Responder("SELECT ROL_NOMBRE, ROL_ESTADO FROM AUGE_ROL WHERE ROL_ID = :rolId FOR UPDATE", Tabla(["ROL_NOMBRE", "ROL_ESTADO"], ["Analistas", 1m]))
        // Users / APS writes (preserved refusals never get here).
        .Responder("FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE",
            Tabla(["SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO"], ["Sara", "Admin", "superadmin@veolia.com", 1m]));

    private static async Task<RegistroAuditoria> Asignar(string operacion, AudRecConnection db, long actor)
    {
        switch (operacion)
        {
            case "asignarSistema":
                await new AsignacionesRepository(new AudRecFactory(db)).AsignarSistemaAsync(Objetivo, [20], [], actor, default);
                return new RegistroAuditoria(AuditoriaTipos.AsignacionSistemas, actor, Objetivo, "Sistemas", "1", "1, 20");
            case "uptUserMenu":
                await new MenuRepository(new AudRecFactory(db)).UptUserMenuAsync(Objetivo, [11, 22], 1, actor, default);
                return new RegistroAuditoria(AuditoriaTipos.AsignacionMenus, actor, Objetivo, "Menús del sistema 1", "11", "11, 22");
            case "asignarRol":
                db.Responder("SELECT COUNT(*) FROM AUGE_USUAROL WHERE SISU_ID = :sisuId AND ROL_ID = :rolId", Ids("COUNT", 0));
                Assert.Equal(RolResultado.Aplicado, (await new RolesRepository(new AudRecFactory(db)).AsignarAsync(Objetivo, 7, actor, default)).Resultado);
                return new RegistroAuditoria(AuditoriaTipos.RolAsignado, actor, Objetivo, "Rol 7 (Analistas)", "No", "Sí");
            default:
                db.Responder("SELECT COUNT(*) FROM AUGE_USUAROL WHERE SISU_ID = :sisuId AND ROL_ID = :rolId", Ids("COUNT", 1));
                Assert.Equal(RolResultado.Aplicado, (await new RolesRepository(new AudRecFactory(db)).RetirarAsync(Objetivo, 7, actor, default)).Resultado);
                return new RegistroAuditoria(AuditoriaTipos.RolRetirado, actor, Objetivo, "Rol 7 (Analistas)", "Sí", "No");
        }
    }

    private static bool HayEscrituras(AudRecConnection db) => db.Sqls.Any(s =>
        s.StartsWith("UPDATE", StringComparison.Ordinal) || s.StartsWith("MERGE", StringComparison.Ordinal)
        || s.StartsWith("INSERT", StringComparison.Ordinal) || s.StartsWith("DELETE", StringComparison.Ordinal));

    // S5: an admin (not superadmin) and a superadmin may assign systems, menus and roles to a superadmin account.
    // The target row is locked first in the transaction, the actor is not checked, and the change is audited.
    [Theory]
    [InlineData("asignarSistema", Admin, false)]
    [InlineData("uptUserMenu", Admin, false)]
    [InlineData("asignarRol", Admin, false)]
    [InlineData("retirarRol", Admin, false)]
    [InlineData("asignarSistema", SuperAdminActor, true)]
    [InlineData("uptUserMenu", SuperAdminActor, true)]
    [InlineData("asignarRol", SuperAdminActor, true)]
    [InlineData("retirarRol", SuperAdminActor, true)]
    public async Task Assignment_OnSuperAdminTarget_ByAdminOrSuperAdmin_IsAppliedAndAudited(string operacion, long actor, bool actorSuperAdmin)
    {
        var db = Db(actorSuperAdmin);

        var auditoria = await Asignar(operacion, db, actor);

        Assert.Equal(SuperAdminProteccion.ObjetivoSql, db.Sqls.First());
        Assert.Equal(Objetivo, Convert.ToInt64(db.Commands[0].Binds["objetivo"]));
        Assert.DoesNotContain(ActorSql, db.Sqls);
        Assert.True(HayEscrituras(db));
        Assert.Equal(auditoria, Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, Assert.NotNull);
    }

    // S5: "Other protections on superadmin accounts (password reset, deactivate, second-factor reset, superadmin
    // flag) are unchanged" — refused inside the transaction, for an admin and (T2, S3) for a superadmin working in a
    // normal system alike; the caller is not read; nothing is written or audited.
    [Theory]
    [InlineData("resetPass", Admin)]
    [InlineData("updateUsuario", Admin)]
    [InlineData("desactivar", Admin)]
    [InlineData("setApsxUsuario", Admin)]
    [InlineData("resetPass", SuperAdminActor)]
    [InlineData("updateUsuario", SuperAdminActor)]
    [InlineData("desactivar", SuperAdminActor)]
    [InlineData("setApsxUsuario", SuperAdminActor)]
    public async Task OtherWrites_OnSuperAdminTarget_AreRefused_ForAnyCaller(string operacion, long actor)
    {
        var db = Db(actorSuperAdmin: actor == SuperAdminActor);
        var usuarios = new UsuariosRepository(new AudRecFactory(db));

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() => operacion switch
        {
            "resetPass" => usuarios.ResetPassAsync(Objetivo, TestPasswords.Compliant(), actor, default),
            "updateUsuario" => usuarios.UpdateUsuarioAsync(Objetivo, "Sara", "King", "superadmin@veolia.com", 1, actor, default),
            "desactivar" => usuarios.UpdateUsuarioAsync(Objetivo, "Sara", "Admin", "superadmin@veolia.com", 0, actor, default),
            _ => new AsignacionesRepository(new AudRecFactory(db)).SetApsxUsuarioAsync(Objetivo, [], [2], actor, default)
        });

        Assert.DoesNotContain(ActorSql, db.Sqls);
        Assert.False(HayEscrituras(db));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // superadmin-multisistema T6 (verifier advisory, L11): MenuRepository only locks the target (BloquearObjetivoAsync)
    // and never throws SuperAdminProtegidoException, so MenuController no longer carries the dead exception filter.
    [Fact]
    public void MenuRepository_NeverCallsTheCallerCheckingProtection_AndTheControllerMapsNoProtectionError()
    {
        var fuente = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Modules", "Auth", "Menu", "MenuRepository.cs"));

        Assert.DoesNotContain("ExigirPermisoSobreObjetivoAsync", fuente);
        Assert.Contains("SuperAdminProteccion.BloquearObjetivoAsync(connection, transaction, id, cancellationToken)", fuente);
        Assert.Empty(typeof(MenuController).GetCustomAttributes(typeof(SuperAdminProtegidoFilterAttribute), inherit: true));
    }

    // Second-factor reset from Usuarios keeps the L17 check on the locked target row (any caller, the caller is not read).
    [Fact]
    public async Task SecondFactorReset_OnSuperAdminTarget_IsStillRefused()
    {
        var db = Db(actorSuperAdmin: true);
        var repositorio = new SegundoFactorRepository(new AudRecFactory(db), NullLogger<SegundoFactorRepository>.Instance, new OnceWarningLatch());

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() => repositorio.EnTransaccionAsync(Objetivo, async (u, _) =>
        {
            await u.ExigirPermisoSobreObjetivoAsync();
            return 0;
        }, default));

        Assert.DoesNotContain(ActorSql, db.Sqls);
        Assert.False(HayEscrituras(db));
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }
}
