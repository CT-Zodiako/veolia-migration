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
    private const string Actor = SuperAdminProteccion.ActorSql;

    private static AudRecConnection Db(bool objetivoSuperAdmin, bool actorSuperAdmin, decimal estado = 1m) => new AudRecConnection()
        .Responder(SuperAdminBloqueo.BloquearActivosSql, Ids("SISU_ID", 303, 404))
        .Responder(Objetivo, Ids("SISU_SUPERADMIN", objetivoSuperAdmin ? 1 : 0))
        .Responder(Actor, Ids("N", actorSuperAdmin ? 1 : 0))
        .Responder("FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE",
            Tabla(["SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO"], ["Ada", "Lovelace", "ada@veolia.com", estado]));

    private static bool HayEscrituras(AudRecConnection db) => db.Sqls.Any(s =>
        s.StartsWith("UPDATE", StringComparison.Ordinal) || s.StartsWith("MERGE", StringComparison.Ordinal) || s.StartsWith("INSERT", StringComparison.Ordinal));

    // L17 + lock order: a deactivation locks the active superadmin set first, then the target, then reads the actor.
    [Fact]
    public async Task P1_Deactivation_ByAdmin_OnSuperAdmin_LocksSetThenTarget_AndRefuses()
    {
        var db = Db(objetivoSuperAdmin: true, actorSuperAdmin: false);

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() =>
            new UsuariosRepository(new AudRecFactory(db)).UpdateUsuarioAsync(303, "Ada", "King", "ada@veolia.com", 0, 101, default));

        var sqls = db.Sqls.ToList();
        var set = sqls.FindIndex(s => s == SuperAdminBloqueo.BloquearActivosSql);
        var target = sqls.FindIndex(s => s == Objetivo);
        var actor = sqls.FindIndex(s => s == Actor);
        Assert.True(set >= 0 && set < target && target < actor, string.Join(" | ", sqls));
        Assert.All(new[] { set, target, actor }, i => Assert.NotNull(db.CommandTransactions[i]));
        Assert.False(HayEscrituras(db));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // Without deactivation the target lock is the first statement of the transaction.
    [Fact]
    public async Task P2_ResetPass_TargetLockIsFirstStatementInTransaction()
    {
        var db = Db(objetivoSuperAdmin: true, actorSuperAdmin: true);

        await new UsuariosRepository(new AudRecFactory(db)).ResetPassAsync(303, TestPasswords.Compliant(), 515, default);

        var first = db.Commands.FindIndex(c => db.CommandTransactions[db.Commands.IndexOf(c)] is not null);
        Assert.Equal(Objetivo, db.Commands[first].Sql);
        Assert.Equal(515L, Convert.ToInt64(db.Commands.Single(c => c.Sql == Actor).Binds["actor"]));
        Assert.Single(db.Auditorias);
        Assert.Equal("commit", db.TransactionEvents[^1]);
    }

    // Self reset of a superadmin (actor == target) passes; missing target does not query the actor.
    [Fact]
    public async Task P3_SelfReset_Allowed_AndMissingTarget_SkipsActorCheck()
    {
        var self = Db(objetivoSuperAdmin: true, actorSuperAdmin: true);
        await new UsuariosRepository(new AudRecFactory(self)).ResetPassAsync(303, TestPasswords.Compliant(), 303, default);
        Assert.Equal("commit", self.TransactionEvents[^1]);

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
        Assert.Equal(5, db.Commands.Count(c => c.Binds.ContainsKey("sistema"))); // before, disable, 2 merges, after
    }

    // HTTP: an admin may not change a superadmin (L17). T8 (S6) supersedes the old "admin+superadmin may" half:
    // a superadmin caller is denied the users screen endpoints by the exclusive profile, even with menu 204.
    [Fact]
    public async Task P7_Http_AdminSuperAdmin_DeniedByExclusiveProfile_AdminGets403()
    {
        var client = factory.CreateClient();
        const string exclusivo = "El perfil superadministrador solo puede acceder a la sección de superadministración.";

        var reset = await Send(client, "/api/v1/auth/resetPass", new { id = TestJwt.SuperAdminSisuId, password = TestPasswords.Compliant() }, TestJwt.AdminSuperAdminSisuId);
        Assert.Equal(HttpStatusCode.Forbidden, reset.StatusCode);
        Assert.Equal(exclusivo, JsonDocument.Parse(await reset.Content.ReadAsStringAsync()).RootElement.GetProperty("message").GetString());

        var denied = await Send(client, "/api/v1/auth/updateUsuario", new { id = TestJwt.SuperAdminSisuId, nombre = "S", apellido = "A", correo = "superadmin@veolia.com", estado = 1 }, TestJwt.AdminSisuId);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var body = JsonDocument.Parse(await denied.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(SuperAdminMensajes.ObjetivoProtegido, body.GetProperty("message").GetString());

        using var get = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/getAllUsers");
        get.Headers.Add("x-access-token", TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(get)).StatusCode);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, string url, object body, long sisuId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("x-access-token", TestJwt.Build(sisuId, idSistema: 1));
        return await client.SendAsync(request);
    }
}
