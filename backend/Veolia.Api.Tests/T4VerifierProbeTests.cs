using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Usuarios;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// Probes of the independent T4 verifier (odd/tasks/seguridad.md T4, S1, S4), kept as regression tests,
/// plus the two advisories it raised: A1 (an estado change between two non-active values was dropped)
/// and A2 (a user created inactive had no deactivation date).
/// </summary>
public sealed class T4VerifierProbeTests
{
    private const long Actor = 101;
    private const string LockSuperAdmins = "SELECT SISU_ID FROM AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE";
    private const string UsuarioFila = "FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE";
    private static readonly string[] Cols = ["SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO"];

    // A1: estado 0 -> 2 (both non-active, e.g. via direct API) is persisted like before T4 and audited as a
    // modification of "Estado"; it is neither an activation nor a deactivation, so the deactivation date is kept.
    [Fact]
    public async Task P_A_Update_InactiveToOtherInactiveValue_IsWrittenAndAudited()
    {
        var db = new AudRecConnection().Responder(LockSuperAdmins, Ids("SISU_ID", 303)).Responder(UsuarioFila, Tabla(Cols, ["Ada", "Lovelace", "ada@veolia.com", 0m]));

        await new UsuariosRepository(new AudRecFactory(db)).UpdateUsuarioAsync(44, "Ada", "Lovelace", "ada@veolia.com", 2, Actor, default);

        var update = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE AUGE_SISUSUARIO", StringComparison.Ordinal));
        Assert.EndsWith("SISU_ESTADO = :estado, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id", update.Sql);
        Assert.Equal(2, Convert.ToInt32(update.Binds["estado"]));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.UsuarioModificado, Actor, 44, "Estado", "Inactivo", "Inactivo (estado 2)"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // A2: a user created inactive gets its deactivation date at creation (an active one keeps it empty).
    [Fact]
    public async Task P_B_Registro_Inactive_SetsDeactivationDate()
    {
        var db = new AudRecConnection().Responder("SAUGE_SISUSUARIO.NEXTVAL", Ids("NEXTVAL", 900));

        await new UsuariosRepository(new AudRecFactory(db)).RegistroAsync("Ada", "Lovelace", "ada@veolia.com", TestPasswords.Compliant(), 0, Actor, default);

        var insert = Assert.Single(db.Commands, c => c.Sql.StartsWith("INSERT INTO AUGE_SISUSUARIO", StringComparison.Ordinal));
        Assert.Contains("SISU_FECHA_DESACTIVACION) VALUES (", insert.Sql);
        Assert.EndsWith(":estado, SYSDATE, SYSDATE, CASE WHEN :estado = 1 THEN NULL ELSE SYSDATE END)", insert.Sql);
        Assert.Equal(0, Convert.ToInt32(insert.Binds["estado"]));
        Assert.Equal("Ada Lovelace <ada@veolia.com> (Inactivo)", Assert.Single(db.Auditorias).ValorNuevo);
    }

    // No active superadmin yet (seed not applied): deactivating an ordinary user is still allowed.
    [Fact]
    public async Task P_E_Deactivate_WithNoSuperAdmins_IsAllowed()
    {
        var db = new AudRecConnection().Responder(UsuarioFila, Tabla(Cols, ["Ada", "Lovelace", "ada@veolia.com", 1m]));
        var r = await new UsuariosRepository(new AudRecFactory(db)).UpdateUsuarioAsync(44, "Ada", "Lovelace", "ada@veolia.com", 0, Actor, default);
        Assert.False(r.IsUltimoSuperAdmin);
        Assert.Equal(LockSuperAdmins, db.Commands[1].Sql);
        Assert.Contains(db.Sqls, s => s.Contains("SISU_FECHA_DESACTIVACION = SYSDATE"));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // Last active superadmin: editing the name while staying active is allowed and takes no superadmin lock.
    [Fact]
    public async Task P_H_LastSuperAdmin_NameEditStayingActive_IsAllowed()
    {
        var db = new AudRecConnection().Responder(LockSuperAdmins, Ids("SISU_ID", 44)).Responder(UsuarioFila, Tabla(Cols, ["Ada", "Lovelace", "ada@veolia.com", 1m]));
        var r = await new UsuariosRepository(new AudRecFactory(db)).UpdateUsuarioAsync(44, "Ada", "King", "ada@veolia.com", 1, Actor, default);
        Assert.False(r.IsUltimoSuperAdmin);
        Assert.DoesNotContain(LockSuperAdmins, db.Sqls);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.UsuarioModificado, Actor, 44, "Apellidos", "Lovelace", "King"), Assert.Single(db.Auditorias));
    }

    // Revoking the flag of an inactive user while one other superadmin is active is allowed.
    [Fact]
    public async Task P_I_Revoke_InactiveFlaggedUser_WithOneActiveSuperAdmin_IsApplied()
    {
        var db = new AudRecConnection().Responder(LockSuperAdmins, Ids("SISU_ID", 303))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [0m, 1m]));
        var r = await new SuperAdminPerfilRepository(new AudRecFactory(db)).CambiarPerfilAsync(44, false, 303, default);
        Assert.Equal(CambioPerfilResultado.Aplicado, r);
        Assert.Equal(LockSuperAdmins, db.Commands[0].Sql);
        Assert.Contains("SELECT SISU_ESTADO, SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE", db.Commands[1].Sql);
    }

    // Menu response unchanged: rowsAffected counts only the menu statements (baseline formula), not the date/audit writes.
    [Fact]
    public async Task P_G_UptUserMenu_RowsAffected_ExcludesAuditWrites()
    {
        var db = new AudRecConnection().Responder("AND m.MENU_SISTEMA = :sistema ORDER BY um.MENU_ID", Ids("MENU_ID"), Ids("MENU_ID", 11));
        var resp = await new MenuRepository(new AudRecFactory(db)).UptUserMenuAsync(44, [11, 11], 1, Actor, default);
        Assert.Equal(2, (int)resp!.GetType().GetProperty("rowsAffected")!.GetValue(resp)!);
        Assert.Contains(AuditoriaEscritura.UltimoCambioSql, db.Sqls);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.AsignacionMenus, Actor, 44, "Menús del sistema 1", "Ninguno", "11"), Assert.Single(db.Auditorias));
    }
}
