using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Usuarios;
using Veolia.Api.Modules.Auth.Menu;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

// odd/tasks/seguridad.md T4b verifier probes (S1, S4, L17).
public sealed class T4bVerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Objetivo = SuperAdminProteccion.ObjetivoSql;
    // The caller read of the former L17 check; never run since superadmin-multisistema T2 (S3).
    private const string Actor = "SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :actor AND SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1";

    private static AudRecConnection Db(bool objetivoSuperAdmin, bool actorSuperAdmin, decimal estado = 1m) => new AudRecConnection()
        .Responder(SuperAdminBloqueo.BloquearActivosSql, Ids("SISU_ID", 303, 404))
        .Responder(Objetivo, Ids("SISU_SUPERADMIN", objetivoSuperAdmin ? 1 : 0))
        .Responder(Actor, Ids("N", actorSuperAdmin ? 1 : 0))
        .Responder("FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE",
            Tabla(["SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO"], ["Ada", "Lovelace", "ada@veolia.com", estado]));

    private static bool HayEscrituras(AudRecConnection db) => db.Sqls.Any(s =>
        s.StartsWith("UPDATE", StringComparison.Ordinal) || s.StartsWith("MERGE", StringComparison.Ordinal) || s.StartsWith("INSERT", StringComparison.Ordinal));

    // L17 + lock order: a deactivation locks the active superadmin set first, then the target, and refuses (T2: the
    // caller is not read any more).
    [Fact]
    public async Task P1_Deactivation_ByAdmin_OnSuperAdmin_LocksSetThenTarget_AndRefuses()
    {
        var db = Db(objetivoSuperAdmin: true, actorSuperAdmin: false);

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() =>
            new UsuariosRepository(new AudRecFactory(db)).UpdateUsuarioAsync(303, "Ada", "King", "ada@veolia.com", 0, 101, default));

        var sqls = db.Sqls.ToList();
        var set = sqls.FindIndex(s => s == SuperAdminBloqueo.BloquearActivosSql);
        var target = sqls.FindIndex(s => s == Objetivo);
        Assert.True(set >= 0 && set < target, string.Join(" | ", sqls));
        Assert.DoesNotContain(Actor, sqls);
        Assert.All(new[] { set, target }, i => Assert.NotNull(db.CommandTransactions[i]));
        Assert.False(HayEscrituras(db));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // Without deactivation the target lock is the first statement of the transaction. T2 (S3): a superadmin working in
    // a normal system (515) is refused like an admin on a superadmin target; nothing is written.
    [Fact]
    public async Task P2_ResetPass_TargetLockIsFirstStatementInTransaction_SuperAdminCallerRefusedToo()
    {
        var db = Db(objetivoSuperAdmin: true, actorSuperAdmin: true);

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() =>
            new UsuariosRepository(new AudRecFactory(db)).ResetPassAsync(303, TestPasswords.Compliant(), 515, default));

        var first = db.Commands.FindIndex(c => db.CommandTransactions[db.Commands.IndexOf(c)] is not null);
        Assert.Equal(Objetivo, db.Commands[first].Sql);
        Assert.DoesNotContain(Actor, db.Sqls);
        Assert.Empty(db.Auditorias);
        Assert.Equal("rollback", db.TransactionEvents[^1]);
    }

    // T2: the own superadmin account is refused from the users screen too (own password: setChangePass, P5); a missing
    // target never reads the caller.
    [Fact]
    public async Task P3_SelfReset_Refused_AndMissingTarget_SkipsActorCheck()
    {
        var self = Db(objetivoSuperAdmin: true, actorSuperAdmin: true);
        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() =>
            new UsuariosRepository(new AudRecFactory(self)).ResetPassAsync(303, TestPasswords.Compliant(), 303, default));
        Assert.Equal("rollback", self.TransactionEvents[^1]);

        var missing = new AudRecConnection();
        await new UsuariosRepository(new AudRecFactory(missing)).ResetPassAsync(999, TestPasswords.Compliant(), 101, default);
        Assert.DoesNotContain(Actor, missing.Sqls);
    }

    // Inactive superadmin target (flag 1) is still protected from an admin.
    [Fact]
    public async Task P4_InactiveSuperAdminTarget_IsProtected()
    {
        var db = Db(objetivoSuperAdmin: true, actorSuperAdmin: false, estado: 0m);
        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() =>
            new UsuariosRepository(new AudRecFactory(db)).UpdateUsuarioAsync(303, "Ada", "King", "ada@veolia.com", 1, 101, default));
        Assert.False(HayEscrituras(db));
    }

    // A superadmin's own setChangePass is not subject to the L17 check.
    [Fact]
    public async Task P5_SetChangePass_DoesNotRunTheTargetCheck()
    {
        var pass = TestPasswords.Compliant();
        var db = new AudRecConnection().Responder("SELECT SISU_PASS", Tabla(["SISU_PASS"], [BCrypt.Net.BCrypt.HashPassword(pass, 4)]));

        var result = await new UsuariosRepository(new AudRecFactory(db)).SetChangePassAsync(303, pass, TestPasswords.Compliant(14), TestPasswords.Compliant(14), default);

        Assert.Equal(200, result.Status);
        Assert.DoesNotContain(Objetivo, db.Sqls);
        Assert.DoesNotContain(Actor, db.Sqls);
    }

    // Menu: options of another system are not activated; disable and snapshots use the same system.
    [Fact]
    public async Task P6_UptUserMenu_SnapshotsAndMergesShareTheRequestSystem()
    {
        var db = new AudRecConnection();
        await new MenuRepository(new AudRecFactory(db)).UptUserMenuAsync(44, [11, 900], 7, 515, default);
        Assert.All(db.Commands.Where(c => c.Binds.ContainsKey("sistema")), c => Assert.Equal(7, Convert.ToInt32(c.Binds["sistema"])));
        Assert.Equal(5, db.Commands.Count(c => c.Binds.ContainsKey("sistema"))); // before, disable, 2 merges, after (the role check of roles-prevalecen S4/S5 binds no system)
    }

    // HTTP, superadmin-multisistema T2: an admin may not change a superadmin (L17), and neither may a superadmin who is
    // also admin while working in a normal system (S3: being superadmin grants nothing extra there) — they see the
    // superadmin rows protected too. In the superadmin mode the users screen is the exclusive 403.
    [Fact]
    public async Task P7_Http_SuperAdminTarget_RefusedInNormalMode_ExclusiveInSuperAdminMode()
    {
        var client = factory.CreateClient();
        const string exclusivo = "El perfil superadministrador solo puede acceder a la sección de superadministración.";

        foreach (var actor in new[] { TestJwt.AdminSuperAdminSisuId, TestJwt.AdminSisuId })
        {
            var reset = await Send(client, "/api/v1/auth/resetPass", new { id = TestJwt.SuperAdminSisuId, password = TestPasswords.Compliant() }, TestJwt.Build(actor, idSistema: 1));
            var update = await Send(client, "/api/v1/auth/updateUsuario", new { id = TestJwt.SuperAdminSisuId, nombre = "S", apellido = "A", correo = "superadmin@veolia.com", estado = 1 }, TestJwt.Build(actor, idSistema: 1));
            foreach (var denied in new[] { reset, update })
            {
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                Assert.Equal(SuperAdminMensajes.ObjetivoProtegido, JsonDocument.Parse(await denied.Content.ReadAsStringAsync()).RootElement.GetProperty("message").GetString());
            }
        }

        using var get = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/getAllUsers");
        get.Headers.Add("x-access-token", TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(get)).StatusCode);
        Assert.True(factory.UsuariosRepository.UltimoMarcarProtegidos);

        var enModo = await Send(client, "/api/v1/auth/resetPass", new { id = TestJwt.SuperAdminSisuId, password = TestPasswords.Compliant() }, TestJwt.BuildModoSuperAdmin(TestJwt.AdminSuperAdminSisuId));
        Assert.Equal(HttpStatusCode.Forbidden, enModo.StatusCode);
        Assert.Equal(exclusivo, JsonDocument.Parse(await enModo.Content.ReadAsStringAsync()).RootElement.GetProperty("message").GetString());
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, string url, object body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }
}
