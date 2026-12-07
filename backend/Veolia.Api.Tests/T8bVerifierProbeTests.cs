using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>Verifier probes for odd/tasks/seguridad.md T8b (S1, S2, S4, S6), real SuperAdminPerfilRepository over AudRecConnection.</summary>
public sealed class T8bVerifierProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Lock = "SELECT SISU_ID FROM AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE";
    private const string Objetivo = "SELECT SISU_ESTADO, SISU_SUPERADMIN";
    private const string NotSuperAdmin = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const long Sa = TestJwt.SuperAdminSisuId;

    private HttpClient Real(AudRecConnection db) => factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
    {
        s.RemoveAll<ISuperAdminPerfilRepository>();
        s.AddSingleton<ISuperAdminPerfilRepository>(new SuperAdminPerfilRepository(new AudRecFactory(db)));
    })).CreateClient();

    private static AudRecConnection Db(long[] activos, int estado, int flag) => new AudRecConnection()
        .Responder(Lock, Ids("SISU_ID", activos))
        .Responder(Objetivo, Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [(decimal)estado, (decimal)flag]));

    private static async Task<(HttpStatusCode, string)> Post(HttpClient c, string accion, string json, long sisu)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/superadmin/" + accion) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Add("x-access-token", TestJwt.BuildModoSuperAdmin(sisu)); // superadmin-multisistema T2: the section needs the mode.
        var r = await c.SendAsync(req);
        return (r.StatusCode, await r.Content.ReadAsStringAsync());
    }

    private static string Msg(string body) => JsonDocument.Parse(body).RootElement.GetProperty("message").GetString()!;

    // S1/RF-F6-4: guard first — a non-superadmin gets 403 even with an empty or id-less body; nothing read.
    [Theory]
    [InlineData("restablecerClave", "{}")]
    [InlineData("desactivar", "{}")]
    [InlineData("reactivar", "{\"sisuId\":0}")]
    [InlineData("restablecerClave", "{\"sisuId\":304,\"password\":\"x\"}")]
    public async Task P1_NonSuperAdmin_GuardFirst(string accion, string json)
    {
        var db = Db([Sa, 304], 1, 1);
        var (status, body) = await Post(Real(db), accion, json, TestJwt.AdminSisuId);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(NotSuperAdmin, Msg(body));
        Assert.Empty(db.Commands);
    }

    // S1: actor revoked/deactivated between the guard and the locked rows -> 403, rollback, nothing written.
    [Theory]
    [InlineData("desactivar")]
    [InlineData("reactivar")]
    [InlineData("restablecerClave")]
    public async Task P2_ActorNoLongerActiveSuperAdmin_OnLockedRows_Is403(string accion)
    {
        var db = Db([304, 305], 0, 1);
        var (status, body) = await Post(Real(db), accion, "{\"sisuId\":304,\"password\":\"aaaaaaaaa123#$%\"}", Sa);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(NotSuperAdmin, Msg(body));
        Assert.DoesNotContain(db.Sqls, q => q.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // S1: own-account reset refused end to end (compliant password), nothing written.
    [Fact]
    public async Task P3_OwnAccountReset_Is400_NothingWritten()
    {
        var db = Db([Sa, 304], 1, 1);
        var (status, body) = await Post(Real(db), "restablecerClave", $"{{\"sisuId\":{Sa},\"password\":\"aaaaaaaaa123#$%\"}}", Sa);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(SuperAdminMensajes.MismaCuentaClave, Msg(body));
        Assert.DoesNotContain(db.Sqls, q => q.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // S4/S6: normal accounts are not managed here (reset and deactivate), nothing written.
    [Theory]
    [InlineData("restablecerClave")]
    [InlineData("desactivar")]
    [InlineData("reactivar")]
    public async Task P4_NormalAccountTarget_Is400_NothingWritten(string accion)
    {
        var db = Db([Sa], 1, 0);
        var (status, body) = await Post(Real(db), accion, "{\"sisuId\":44,\"password\":\"aaaaaaaaa123#$%\"}", Sa);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(SuperAdminMensajes.ObjetivoNoSuperAdmin, Msg(body));
        Assert.DoesNotContain(db.Sqls, q => q.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
    }

    // S2: reset writes a wf10 bcrypt hash, audit field only, response and every non-UPDATE bind free of password/hash.
    [Fact]
    public async Task P5_Reset_NoSecretsOutsideTheUpdateBind()
    {
        const string clave = "Zq9!zq9!zq9!xxx";
        var db = Db([Sa, 304], 1, 1);
        var (status, body) = await Post(Real(db), "restablecerClave", $"{{\"sisuId\":304,\"password\":\"{clave}\"}}", Sa);
        Assert.Equal(HttpStatusCode.OK, status);
        var update = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE", StringComparison.Ordinal));
        var hash = (string)update.Binds["newPass"]!;
        Assert.StartsWith("$2", hash);
        Assert.Equal("10", hash.Split('$')[2]);
        Assert.DoesNotContain(clave, body);
        Assert.DoesNotContain(hash, body);
        foreach (var c in db.Commands.Where(c => !c.Sql.StartsWith("UPDATE", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain(c.Binds.Values, v => v is string s && (s.Contains(clave) || s == hash));
        }
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.ClaveRestablecida, Sa, 304, "Contraseña", null, null), Assert.Single(db.Auditorias));
    }

    // S4: no-op estado changes write nothing (200 with the "ya estaba" message).
    [Theory]
    [InlineData("reactivar", 1, "El superadministrador ya estaba activo")]
    [InlineData("desactivar", 0, "El superadministrador ya estaba inactivo")]
    [InlineData("desactivar", 2, "El superadministrador ya estaba inactivo")]
    public async Task P6_NoOpEstado_WritesNothing(string accion, int estado, string mensaje)
    {
        var db = Db([Sa, 304], estado, 1);
        var (status, body) = await Post(Real(db), accion, "{\"sisuId\":304}", Sa);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(mensaje, Msg(body));
        Assert.DoesNotContain(db.Sqls, q => q.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
    }

    // RF-F6-5: self-deactivation as the last active superadmin is 409; with another active it applies.
    [Fact]
    public async Task P7_SelfDeactivation_LastIs409_OtherwiseApplied()
    {
        var last = Db([Sa], 1, 1);
        var (s1, b1) = await Post(Real(last), "desactivar", $"{{\"sisuId\":{Sa}}}", Sa);
        Assert.Equal(HttpStatusCode.Conflict, s1);
        Assert.Equal(SuperAdminMensajes.UltimaDesactivacion, Msg(b1));
        Assert.Empty(last.Auditorias);

        var two = Db([Sa, 304], 1, 1);
        var (s2, _) = await Post(Real(two), "desactivar", $"{{\"sisuId\":{Sa}}}", Sa);
        Assert.Equal(HttpStatusCode.OK, s2);
        Assert.Equal(AuditoriaTipos.UsuarioDesactivado, Assert.Single(two.Auditorias).Tipo);
    }
}
