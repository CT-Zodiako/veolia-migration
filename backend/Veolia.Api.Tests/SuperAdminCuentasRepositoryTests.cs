using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/seguridad.md T8b (S1, S4, S6; L57 user decision "Desde Superadministradores (recomendado)"): a superadmin
/// resets the password of, and deactivates or reactivates, another superadmin account from the Superadministradores
/// screen. One transaction per change with the single lock order of every superadmin path (active superadmins, then the
/// target), the acting superadmin re-checked on the locked rows, the target must be a superadmin account, the last active
/// superadmin is never deactivated (RF-F6-5), and the change and its audit row commit together. The password is stored
/// as a bcrypt hash (work factor 10) and never reaches the audit (field name only).
/// </summary>
public sealed class SuperAdminCuentasRepositoryTests
{
    private const long Actor = 303;
    private const string LockSuperAdmins = "SELECT SISU_ID FROM AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE";
    private const string ObjetivoSql = "SELECT SISU_ESTADO, SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE";
    private static readonly string[] ObjetivoColumnas = ["SISU_ESTADO", "SISU_SUPERADMIN"];

    private static SuperAdminPerfilRepository Perfil(AudRecConnection db) => new(new AudRecFactory(db));

    private static AudRecConnection Db(long[] activos, int? estado, int? flag)
    {
        var db = new AudRecConnection().Responder(LockSuperAdmins, Ids("SISU_ID", activos));
        return estado is null ? db : db.Responder(ObjetivoSql, Tabla(ObjetivoColumnas, [(decimal)estado, (decimal)flag!]));
    }

    // ---------- Restablecer contraseña ----------

    [Fact]
    public async Task RestablecerClave_OtherSuperAdmin_StoresBcryptHash_TouchesDate_AndAuditsFieldOnly_InOneTransaction()
    {
        var db = Db([Actor, 44], estado: 1, flag: 1);
        var clave = TestPasswords.Compliant();

        var resultado = await Perfil(db).RestablecerClaveAsync(44, clave, Actor, default);

        Assert.Equal(CuentaSuperAdminResultado.Aplicado, resultado);
        Assert.Equal(LockSuperAdmins, db.Commands[0].Sql);
        Assert.Equal(ObjetivoSql, db.Commands[1].Sql);
        Assert.All(db.CommandTransactions, Assert.NotNull);
        var (sql, binds) = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal("UPDATE AUGE_SISUSUARIO SET SISU_PASS = :newPass, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id", sql);
        Assert.Equal(44L, Convert.ToInt64(binds["id"]));
        var hash = (string)binds["newPass"]!;
        Assert.StartsWith("$2", hash);
        Assert.Contains("$10$", hash);
        Assert.True(BCrypt.Net.BCrypt.Verify(clave, hash));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.ClaveRestablecida, Actor, 44, "Contraseña", null, null), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        AssertSinSecretos(db, clave);
    }

    // An inactive superadmin account can get a new password (e.g. before being reactivated).
    [Fact]
    public async Task RestablecerClave_InactiveSuperAdmin_IsApplied()
    {
        var db = Db([Actor], estado: 0, flag: 1);

        Assert.Equal(CuentaSuperAdminResultado.Aplicado, await Perfil(db).RestablecerClaveAsync(44, TestPasswords.Compliant(), Actor, default));
        Assert.Equal(AuditoriaTipos.ClaveRestablecida, Assert.Single(db.Auditorias).Tipo);
    }

    // Normal accounts stay with the admins in Usuarios; the own account uses Cambiar contraseña (current password);
    // a superadmin revoked meanwhile cannot act (decided on the locked rows). Nothing written, rolled back.
    [Theory]
    [InlineData(new long[] { Actor, 55 }, 1, 0, 44L, Actor, CuentaSuperAdminResultado.ObjetivoNoSuperAdmin)]
    [InlineData(new long[] { Actor, 55 }, 1, 1, Actor, Actor, CuentaSuperAdminResultado.MismaCuenta)]
    [InlineData(new long[] { 55 }, 1, 1, 44L, Actor, CuentaSuperAdminResultado.ActorNoSuperAdmin)]
    public async Task RestablecerClave_Rejections_WriteNothing(long[] activos, int estado, int flag, long objetivo, long actor, CuentaSuperAdminResultado esperado)
    {
        var db = Db(activos, estado, flag);

        var resultado = await Perfil(db).RestablecerClaveAsync(objetivo, TestPasswords.Compliant(), actor, default);

        Assert.Equal(esperado, resultado);
        Assert.Equal(LockSuperAdmins, db.Commands[0].Sql);
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task RestablecerClave_UnknownUser_IsNotFound_NothingWritten()
    {
        var db = Db([Actor], estado: null, flag: null);

        Assert.Equal(CuentaSuperAdminResultado.UsuarioNoEncontrado, await Perfil(db).RestablecerClaveAsync(999, TestPasswords.Compliant(), Actor, default));
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task RestablecerClave_AuditInsertFails_RollsBackTheChange()
    {
        var db = Db([Actor, 44], estado: 1, flag: 1);
        db.FailWith = sql => sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal) ? new InvalidOperationException("ORA-00942") : null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Perfil(db).RestablecerClaveAsync(44, TestPasswords.Compliant(), Actor, default));

        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // ---------- Desactivar / reactivar ----------

    // RF-F5-3/4/8: deactivation date and last-change date, audited as USUARIO_DESACTIVADO (same as updateUsuario).
    [Fact]
    public async Task Desactivar_ActiveSuperAdmin_WithAnotherActive_SetsDates_AndAudits()
    {
        var db = Db([Actor, 44], estado: 1, flag: 1);

        var resultado = await Perfil(db).CambiarEstadoAsync(44, activo: false, Actor, default);

        Assert.Equal(CuentaSuperAdminResultado.Aplicado, resultado);
        Assert.Equal(LockSuperAdmins, db.Commands[0].Sql);
        Assert.Equal(ObjetivoSql, db.Commands[1].Sql);
        Assert.All(db.CommandTransactions, Assert.NotNull);
        var (sql, binds) = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal("UPDATE AUGE_SISUSUARIO SET SISU_ESTADO = :estado, SISU_FECHA_MODIFICACION = SYSDATE, SISU_FECHA_DESACTIVACION = SYSDATE WHERE SISU_ID = :id", sql);
        Assert.Equal((0, 44L), (Convert.ToInt32(binds["estado"]), Convert.ToInt64(binds["id"])));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.UsuarioDesactivado, Actor, 44, "Estado", "Activo", "Inactivo"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // D11: reactivation clears the deactivation date; the audit keeps the history.
    [Theory]
    [InlineData(0, "Inactivo")]
    [InlineData(2, "Inactivo (estado 2)")]
    public async Task Reactivar_InactiveSuperAdmin_ClearsDeactivationDate_AndAudits(int estado, string anterior)
    {
        var db = Db([Actor], estado, flag: 1);

        var resultado = await Perfil(db).CambiarEstadoAsync(44, activo: true, Actor, default);

        Assert.Equal(CuentaSuperAdminResultado.Aplicado, resultado);
        var (sql, binds) = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal("UPDATE AUGE_SISUSUARIO SET SISU_ESTADO = :estado, SISU_FECHA_MODIFICACION = SYSDATE, SISU_FECHA_DESACTIVACION = NULL WHERE SISU_ID = :id", sql);
        Assert.Equal(1, Convert.ToInt32(binds["estado"]));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.UsuarioActivado, Actor, 44, "Estado", anterior, "Activo"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // RF-F6-5: a superadmin may deactivate their own account only when another active superadmin remains.
    [Fact]
    public async Task Desactivar_Self_WithAnotherActive_IsApplied()
    {
        var db = Db([Actor, 44], estado: 1, flag: 1);

        Assert.Equal(CuentaSuperAdminResultado.Aplicado, await Perfil(db).CambiarEstadoAsync(Actor, activo: false, Actor, default));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.UsuarioDesactivado, Actor, Actor, "Estado", "Activo", "Inactivo"), Assert.Single(db.Auditorias));
    }

    [Fact]
    public async Task Desactivar_LastActiveSuperAdmin_IsRejected_NothingWritten()
    {
        var db = Db([Actor], estado: 1, flag: 1);

        var resultado = await Perfil(db).CambiarEstadoAsync(Actor, activo: false, Actor, default);

        Assert.Equal(CuentaSuperAdminResultado.UltimoSuperAdmin, resultado);
        Assert.Equal(LockSuperAdmins, db.Commands[0].Sql);
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Theory]
    [InlineData(new long[] { Actor, 44 }, false, 0, 1, Actor, CuentaSuperAdminResultado.SinCambio)]
    [InlineData(new long[] { Actor, 44 }, true, 1, 1, Actor, CuentaSuperAdminResultado.SinCambio)]
    [InlineData(new long[] { Actor }, false, 1, 0, Actor, CuentaSuperAdminResultado.ObjetivoNoSuperAdmin)]
    [InlineData(new long[] { Actor }, true, 0, 0, Actor, CuentaSuperAdminResultado.ObjetivoNoSuperAdmin)]
    [InlineData(new long[] { 55, 44 }, false, 1, 1, Actor, CuentaSuperAdminResultado.ActorNoSuperAdmin)]
    public async Task CambiarEstado_Rejections_WriteNothing(long[] activos, bool activo, int estado, int flag, long actor, CuentaSuperAdminResultado esperado)
    {
        var db = Db(activos, estado, flag);

        var resultado = await Perfil(db).CambiarEstadoAsync(44, activo, actor, default);

        Assert.Equal(esperado, resultado);
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task CambiarEstado_UnknownUser_IsNotFound()
    {
        var db = Db([Actor], estado: null, flag: null);

        Assert.Equal(CuentaSuperAdminResultado.UsuarioNoEncontrado, await Perfil(db).CambiarEstadoAsync(999, false, Actor, default));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task CambiarEstado_AuditInsertFails_RollsBackTheChange()
    {
        var db = Db([Actor, 44], estado: 1, flag: 1);
        db.FailWith = sql => sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal) ? new InvalidOperationException("ORA-00942") : null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => Perfil(db).CambiarEstadoAsync(44, false, Actor, default));

        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    /// <summary>No bind of any audit row carries the clear password or a bcrypt hash.</summary>
    private static void AssertSinSecretos(AudRecConnection db, string password)
    {
        foreach (var command in db.Commands.Where(c => c.Sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("PASS", command.Sql, StringComparison.OrdinalIgnoreCase);
            foreach (var value in command.Binds.Values.OfType<string>())
            {
                Assert.DoesNotContain("$2", value);
                Assert.DoesNotContain(password, value);
            }
        }
    }
}
