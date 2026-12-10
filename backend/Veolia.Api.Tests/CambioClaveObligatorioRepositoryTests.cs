using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Usuarios;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T3 (S6): the forced change stores the new password through the same write as
/// the user's own change (setChangePass): bcrypt hash, last-change date, CLAVE_CAMBIADA audit row "Contraseña" without
/// values, one transaction. The same password is refused before anything is written, and the single-use change token is
/// claimed only then, right before the write (a refused attempt keeps it).
/// T3b (L10 item 4): the forced change reads and writes only an unlocked account (SISU_BLOQUEADO = 0), so a locked account
/// is refused like a missing one, even when it was locked after the change token was issued; before F9-T2 (ORA-00904 on the
/// lockout column) there is no lockout and the plain statements are used.
/// </summary>
public sealed class CambioClaveObligatorioRepositoryTests
{
    private const string LeerClaveSql = "SELECT SISU_PASS FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId AND SISU_ESTADO = 1";
    private const string CambiarClaveSql = "UPDATE AUGE_SISUSUARIO SET SISU_PASS = :newPass, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :sisuId AND SISU_ESTADO = 1";
    private const string LeerClaveDesbloqueadaSql = LeerClaveSql + " AND SISU_BLOQUEADO = 0";
    private const string CambiarClaveDesbloqueadaSql = CambiarClaveSql + " AND SISU_BLOQUEADO = 0";
    private static readonly string Actual = TestPasswords.LettersOnly(12);
    private static readonly string Nueva = TestPasswords.Compliant(18);

    [Fact]
    public async Task Change_ClaimsTheTokenBeforeTheWrite_StoresTheHash_AndAuditsLikeTheOwnChange()
    {
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(Actual, workFactor: 4)]));
        var comandosAlReclamar = new List<int>();
        var alConfirmar = new List<(int Comandos, string[] Transaccion)>();

        var resultado = await Repositorio(db).CambiarClaveObligatoriaAsync(44, Nueva, () => { comandosAlReclamar.Add(db.Commands.Count); return true; },
            () => alConfirmar.Add((db.Commands.Count, db.TransactionEvents.ToArray())), default);

        Assert.Equal(CambioClaveObligatorioResultado.Cambiada, resultado);
        Assert.Equal([1], comandosAlReclamar);
        // T3c (L11 items 1, 2): signalled once, after the write and its audit row, right before the commit.
        var confirmacion = Assert.Single(alConfirmar);
        Assert.Equal(3, confirmacion.Comandos);
        Assert.Equal(["begin"], confirmacion.Transaccion);
        Assert.Equal([LeerClaveDesbloqueadaSql, CambiarClaveDesbloqueadaSql], db.Sqls.Where(s => !s.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal)).ToArray());
        var hash = Assert.IsType<string>(db.Commands[1].Binds["newPass"]);
        Assert.True(BCrypt.Net.BCrypt.Verify(Nueva, hash));
        Assert.Equal(44L, db.Commands[1].Binds["sisuId"]);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.ClaveCambiada, 44, 44, "Contraseña", null, null), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.Same(db.CommandTransactions[1], db.CommandTransactions[2]);
        Assert.All(db.Commands.SelectMany(c => c.Binds.Values).OfType<string>(), v => Assert.DoesNotContain(Nueva, v));
        Assert.All(db.Auditorias, a => Assert.Null(a.ValorNuevo));
    }

    [Fact]
    public async Task SamePassword_IsRefused_BeforeClaimingOrWriting()
    {
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(Actual, workFactor: 4)]));
        var reclamado = false;

        var resultado = await Repositorio(db).CambiarClaveObligatoriaAsync(44, Actual, () => reclamado = true, () => { }, default);

        Assert.Equal(CambioClaveObligatorioResultado.ClaveRepetida, resultado);
        Assert.False(reclamado);
        Assert.Equal([LeerClaveDesbloqueadaSql], db.Sqls.ToArray());
        Assert.Empty(db.TransactionEvents);
    }

    // Another request spent the token first: nothing is written.
    [Fact]
    public async Task TokenAlreadySpent_WritesNothing()
    {
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(Actual, workFactor: 4)]));

        var resultado = await Repositorio(db).CambiarClaveObligatoriaAsync(44, Nueva, () => false, () => { }, default);

        Assert.Equal(CambioClaveObligatorioResultado.CambioNoVigente, resultado);
        Assert.Equal([LeerClaveDesbloqueadaSql], db.Sqls.ToArray());
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    // Inactive, missing or (T3b) locked account (the read filters SISU_ESTADO = 1 and SISU_BLOQUEADO = 0): nothing is claimed nor written.
    [Fact]
    public async Task InactiveOrMissingUser_IsNotFound_AndNothingIsClaimed()
    {
        var db = new AudRecConnection();
        var reclamado = false;

        var resultado = await Repositorio(db).CambiarClaveObligatoriaAsync(44, Nueva, () => reclamado = true, () => { }, default);

        Assert.Equal(CambioClaveObligatorioResultado.UsuarioNoEncontrado, resultado);
        Assert.False(reclamado);
        Assert.Equal([LeerClaveDesbloqueadaSql], db.Sqls.ToArray());
    }

    // PRESERVE: the user's own change keeps its statement and audit row (now the shared write).
    [Fact]
    public async Task SetChangePass_KeepsItsStatementAndAudit()
    {
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(Actual, workFactor: 4)]));

        var (status, response, msg) = await Repositorio(db).SetChangePassAsync(44, Actual, Nueva, Nueva, default);

        Assert.Equal((200, "OK", "Contraseña actualizada"), (status, response, msg));
        Assert.Equal([LeerClaveSql, CambiarClaveSql], db.Sqls.Where(s => !s.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal)).ToArray());
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.ClaveCambiada, 44, 44, "Contraseña", null, null), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // T3b (L10 item 4): locked after the read (a wrong password elsewhere reached the limit): the guarded write changes no row,
    // nothing is audited nor committed.
    [Fact]
    public async Task LockedBetweenTheReadAndTheWrite_WritesNothing()
    {
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(Actual, workFactor: 4)]));
        db.FilasAfectadas = (sql, _) => sql.StartsWith("UPDATE", StringComparison.Ordinal) ? 0 : 1;

        var resultado = await Repositorio(db).CambiarClaveObligatoriaAsync(44, Nueva, () => true, () => { }, default);

        Assert.Equal(CambioClaveObligatorioResultado.UsuarioNoEncontrado, resultado);
        Assert.Equal([LeerClaveDesbloqueadaSql, CambiarClaveDesbloqueadaSql], db.Sqls.ToArray());
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    // T3c (L11 item 1): a write that fails before the commit stored nothing: the error propagates without the commit signal,
    // so the caller gives the token back without a replay mark.
    [Fact]
    public async Task WriteFailsBeforeTheCommit_PropagatesWithoutTheCommitSignal()
    {
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(Actual, workFactor: 4)]));
        db.FailWith = sql => sql.StartsWith("UPDATE", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(3135) : null;
        var reclamado = false;
        var confirmado = false;

        await Assert.ThrowsAnyAsync<Exception>(() => Repositorio(db).CambiarClaveObligatoriaAsync(44, Nueva, () => reclamado = true, () => confirmado = true, default));

        Assert.True(reclamado);
        Assert.False(confirmado);
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    // T3b: before F9-T2 (ORA-00904 on SISU_BLOQUEADO) there is no lockout: the plain read and write, as before.
    [Fact]
    public async Task WithoutTheLockoutColumns_UsesThePlainStatements()
    {
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(Actual, workFactor: 4)]));
        db.FailWith = sql => sql.Contains("SISU_BLOQUEADO", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null;

        var resultado = await Repositorio(db).CambiarClaveObligatoriaAsync(44, Nueva, () => true, () => { }, default);

        Assert.Equal(CambioClaveObligatorioResultado.Cambiada, resultado);
        Assert.Equal([LeerClaveDesbloqueadaSql, LeerClaveSql, CambiarClaveSql],
            db.Sqls.Where(s => !s.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal)).ToArray());
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    private static UsuariosRepository Repositorio(AudRecConnection db) => new(new AudRecFactory(db));
}
