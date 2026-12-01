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
/// transaction and the change is audited as for any user. Every other protection on a superadmin account
/// (password reset, edit, deactivate, APS, second-factor reset) keeps the seguridad L17 rule.
/// </summary>
public sealed class SuperAdminAsignacionesTests
{
    private const long Admin = 101;
    private const long SuperAdminActor = 515;
    private const long Objetivo = 303;

    private static AudRecConnection Db(bool actorSuperAdmin) => new AudRecConnection()
        .Responder(SuperAdminProteccion.ObjetivoSql, Ids("SISU_SUPERADMIN", 1))
        .Responder(SuperAdminProteccion.ActorSql, Ids("N", actorSuperAdmin ? 1 : 0))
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
        Assert.DoesNotContain(SuperAdminProteccion.ActorSql, db.Sqls);
        Assert.True(HayEscrituras(db));
        Assert.Equal(auditoria, Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, Assert.NotNull);
    }

    // S5: "Other protections on superadmin accounts (password reset, deactivate, second-factor reset, superadmin
    // flag) are unchanged" — an admin is still refused inside the transaction; nothing is written or audited.
    [Theory]
    [InlineData("resetPass")]
    [InlineData("updateUsuario")]
    [InlineData("desactivar")]
    [InlineData("setApsxUsuario")]
    public async Task OtherWrites_OnSuperAdminTarget_ByAdmin_AreStillRefused(string operacion)
    {
        var db = Db(actorSuperAdmin: false);
        var usuarios = new UsuariosRepository(new AudRecFactory(db));

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() => operacion switch
        {
            "resetPass" => usuarios.ResetPassAsync(Objetivo, TestPasswords.Compliant(), Admin, default),
            "updateUsuario" => usuarios.UpdateUsuarioAsync(Objetivo, "Sara", "King", "superadmin@veolia.com", 1, Admin, default),
            "desactivar" => usuarios.UpdateUsuarioAsync(Objetivo, "Sara", "Admin", "superadmin@veolia.com", 0, Admin, default),
            _ => new AsignacionesRepository(new AudRecFactory(db)).SetApsxUsuarioAsync(Objetivo, [], [2], Admin, default)
        });

        Assert.Contains(SuperAdminProteccion.ActorSql, db.Sqls);
        Assert.False(HayEscrituras(db));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // Second-factor reset from Usuarios keeps the L17 check on the locked target row.
    [Fact]
    public async Task SecondFactorReset_OnSuperAdminTarget_ByAdmin_IsStillRefused()
    {
        var db = Db(actorSuperAdmin: false);
        var repositorio = new SegundoFactorRepository(new AudRecFactory(db), NullLogger<SegundoFactorRepository>.Instance, new OnceWarningLatch());

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() => repositorio.EnTransaccionAsync(Objetivo, async (u, _) =>
        {
            await u.ExigirPermisoSobreObjetivoAsync(Admin);
            return 0;
        }, default));

        Assert.Contains(SuperAdminProteccion.ActorSql, db.Sqls);
        Assert.False(HayEscrituras(db));
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }
}
