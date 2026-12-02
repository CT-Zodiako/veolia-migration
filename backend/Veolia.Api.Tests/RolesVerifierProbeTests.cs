using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Dapper;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.Roles;

namespace Veolia.Api.Tests;

/// <summary>
/// Independent verifier probes for odd/tasks/roles.md T3, updated for odd/tasks/roles-prevalecen.md S3/S4 (L14): a user
/// with an ACTIVE role gets the options of their active roles in every system (nothing where they have none), otherwise
/// the direct permissions (USME_ESTADO = 1); against
/// the baseline (8e42e05) getUserMenu SQL and a LINQ oracle; request validation limits.
/// </summary>
public sealed class RolesVerifierProbeTests
{
    // Baseline 8e42e05 MenuRepository.GetUserMenuAsync SQL, verbatim.
    private const string BaselineSql = @"
SELECT um.MENU_ID
FROM AUGE_USUAMENU um
INNER JOIN AUGE_MENU m ON m.MENU_ID = um.MENU_ID
WHERE um.SISU_ID = :sisuId
  AND um.USME_ESTADO = 1
  AND m.MENU_ESTADO = 1
  AND m.MENU_SISTEMA = :idSistema
ORDER BY um.MENU_ID";

    private static string Nl(string s) => s.Replace("\r\n", "\n");

    // S2 (compatibility, ORA-00942 fallback): the fallback is exactly the pre-F1 query, so it never grants more.
    [Fact]
    public void Fallback_IsExactlyTheBaselineQuery()
    {
        var field = typeof(MenuRepository).GetField("MenuDirectoSql", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal(Nl(BaselineSql), Nl((string)field.GetRawConstantValue()!));
    }

    private static readonly long[] Fixed = [100, 200, 201, 202, 203, 204, 299, 301, 999];

    // S2 criterio "ve exactamente el mismo menú que antes": users with only direct permissions (no duplicate rows).
    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public async Task DirectOnly_NewEqualsBaseline_Randomized(int seed)
    {
        using var db = new MenuDb();
        var rnd = new Random(seed);
        for (var id = 400; id < 440; id++)
        {
            db.Ejecutar($"INSERT INTO AUGE_MENU VALUES ({id}, 'M{id}', NULL, {(rnd.Next(3) == 0 ? 0 : 1)}, {rnd.Next(1, 4)})");
        }

        var used = new HashSet<(long, long)>();
        for (var i = 0; i < 250; i++)
        {
            long u = rnd.Next(1, 11);
            long m = rnd.Next(5) == 0 ? Fixed[rnd.Next(Fixed.Length)] : rnd.Next(400, 440);
            if (used.Add((u, m)))
            {
                db.Directo(u, m, estado: rnd.Next(4) == 0 ? 0 : rnd.Next(10) == 0 ? 2 : 1);
            }
        }

        using var conn = db.Factory.CreateConnection();
        var repo = new MenuRepository(db.Factory);
        for (long u = 1; u <= 11; u++)
        {
            for (var sistema = 1; sistema <= 3; sistema++)
            {
                var antes = conn.Query<long>(BaselineSql, new { sisuId = u, idSistema = sistema }).ToList();
                Assert.Equal(antes, await repo.GetUserMenuAsync(u, sistema, CancellationToken.None));
            }
        }
    }

    // Documents the only direct-only difference: legacy duplicate active rows of the same (user, menu) were listed twice
    // before; now once (business rule "se cuenta una sola vez"). Same set, same order.
    [Fact]
    public async Task DirectOnly_DuplicateLegacyRows_AreDeduplicated()
    {
        using var db = new MenuDb();
        db.Directo(30, 100).Directo(30, 100).Directo(30, 201);
        using var conn = db.Factory.CreateConnection();

        Assert.Equal([100L, 100L, 201L], conn.Query<long>(BaselineSql, new { sisuId = 30L, idSistema = 1 }).ToList());
        Assert.Equal([100L, 201L], await new MenuRepository(db.Factory).GetUserMenuAsync(30, 1, CancellationToken.None));
    }

    // roles-prevalecen S3/S4 (L14; RF-F1-6, "se cuenta una sola vez"): randomized users/roles vs an independent LINQ oracle;
    // only ROL_ESTADO = 1 counts as a role (0, 2 and NULL are no role); menu state/system filters apply to role items too.
    [Theory]
    [InlineData(11)] [InlineData(12)] [InlineData(13)] [InlineData(14)] [InlineData(15)]
    public async Task RolePrevails_MatchesOracle_Randomized(int seed)
    {
        using var db = new MenuDb();
        var rnd = new Random(seed);
        var menus = new Dictionary<long, (int Estado, int Sistema)>
        {
            [100] = (1, 1), [200] = (1, 1), [201] = (1, 1), [202] = (1, 1), [203] = (1, 1), [204] = (1, 1), [299] = (0, 1), [301] = (1, 3)
        };
        for (var id = 400; id < 430; id++)
        {
            var row = (rnd.Next(3) == 0 ? 0 : 1, rnd.Next(1, 4));
            menus[id] = row;
            db.Ejecutar($"INSERT INTO AUGE_MENU VALUES ({id}, 'M{id}', NULL, {row.Item1}, {row.Item2})");
        }

        var ids = menus.Keys.Append(999).ToArray();
        var direct = new List<(long U, long M, int E)>();
        var seen = new HashSet<(long, long)>();
        for (var i = 0; i < 120; i++)
        {
            long u = rnd.Next(1, 9), m = ids[rnd.Next(ids.Length)];
            if (!seen.Add((u, m))) continue;
            var e = rnd.Next(3) == 0 ? 0 : 1;
            direct.Add((u, m, e));
            db.Directo(u, m, e);
        }

        var roleEstado = new Dictionary<long, int?>();
        var roleItems = new Dictionary<long, HashSet<long>>();
        for (long r = 1; r <= 8; r++)
        {
            int? estado = (r % 4) switch { 0 => null, 1 => 0, 2 => 2, _ => 1 };
            if (r > 4) estado = 1;
            roleEstado[r] = estado;
            db.Ejecutar($"INSERT INTO AUGE_ROL VALUES ({r}, 'Rol {r}', {(estado is null ? "NULL" : estado.ToString())})");
            roleItems[r] = [];
            foreach (var m in ids.Where(m => m != 999).OrderBy(_ => rnd.Next()).Take(rnd.Next(0, 8)))
            {
                roleItems[r].Add(m);
                db.Ejecutar($"INSERT INTO AUGE_ROLMENU VALUES ({r}, {m})");
            }
        }

        var assigned = new HashSet<(long U, long R)>();
        for (var i = 0; i < 30; i++)
        {
            long u = rnd.Next(1, 9), r = rnd.Next(1, 9);
            if (assigned.Add((u, r))) db.Asignar(u, r);
        }

        var repo = new MenuRepository(db.Factory);
        for (long u = 1; u <= 9; u++)
        {
            for (var sistema = 1; sistema <= 3; sistema++)
            {
                bool DelSistema(long m) => menus.TryGetValue(m, out var info) && info.Estado == 1 && info.Sistema == sistema;
                var deRoles = assigned.Where(a => a.U == u && roleEstado[a.R] == 1).SelectMany(a => roleItems[a.R]).Where(DelSistema).ToList();
                var tieneRolActivo = assigned.Any(a => a.U == u && roleEstado[a.R] == 1);
                var granted = tieneRolActivo ? deRoles : direct.Where(d => d.U == u && d.E == 1).Select(d => d.M).Where(DelSistema);
                var expected = granted.Distinct().Order().ToList();
                Assert.Equal(expected, await repo.GetUserMenuAsync(u, sistema, CancellationToken.None));
            }
        }
    }

    // A deactivated direct row (USME_ESTADO = 0) is still granted when an active role holds the item, and is not
    // re-activated: the direct screens keep showing nothing for it.
    [Fact]
    public async Task InactiveDirect_PlusActiveRole_GrantedOnlyThroughTheRole()
    {
        using var db = new MenuDb();
        db.Directo(40, 201, estado: 0).Rol(50, activo: true, 201).Asignar(40, 50);
        var repo = new MenuRepository(db.Factory);

        Assert.Equal([201L], await repo.GetUserMenuAsync(40, 1, CancellationToken.None));
        Assert.Empty(await repo.GetMenuUserOptionsAsync(40, CancellationToken.None));
        Assert.Empty(await repo.GetMenuByUserAsync(1, 40, CancellationToken.None));
    }

    // S1 RF-F1-1 + column sizes (VARCHAR2(100)/(250) bytes): trimming, inner blank collapse, byte limits, items.
    [Theory]
    [InlineData("  Analistas   SUI ", "Analistas SUI")]
    [InlineData("\tAnalistas SUI\n", "Analistas SUI")]
    public void Name_IsTrimmedAndCollapsed(string raw, string expected)
    {
        Assert.True(RolesValidacion.TryValidar(raw, null, null, out var datos, out _));
        Assert.Equal(expected, datos.Nombre);
        Assert.Null(datos.Items);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\n ")]
    public void BlankName_IsRequired(string? raw)
    {
        Assert.False(RolesValidacion.TryValidar(raw, null, [], out _, out var error));
        Assert.Equal("El nombre del rol es obligatorio", error);
    }

    [Theory]
    [InlineData('a', 100, true)]
    [InlineData('a', 101, false)]
    [InlineData('á', 50, true)]
    [InlineData('á', 51, false)]
    public void Name_ByteLimit(char c, int count, bool ok)
    {
        Assert.Equal(ok, RolesValidacion.TryValidar(new string(c, count), null, [], out _, out var error));
        if (!ok) Assert.Equal(RolesMensajes.NombreLargo, error);
    }

    [Theory]
    [InlineData('a', 250, true)]
    [InlineData('a', 251, false)]
    [InlineData('é', 125, true)]
    [InlineData('é', 126, false)]
    public void Description_ByteLimit(char c, int count, bool ok)
    {
        Assert.Equal(ok, RolesValidacion.TryValidar("Rol", "  " + new string(c, count) + "  ", [], out _, out var error));
        if (!ok) Assert.Equal(RolesMensajes.DescripcionLarga, error);
    }

    [Fact]
    public void Items_PositiveDistinctSorted_BlankDescriptionIsNull()
    {
        Assert.True(RolesValidacion.TryValidar("Rol", "   ", [204, 100, 204], out var datos, out _));
        Assert.Equal([100L, 204L], datos.Items);
        Assert.Null(datos.Descripcion);
        Assert.False(RolesValidacion.TryValidar("Rol", null, [100, 0], out _, out var e0));
        Assert.Equal("Los ítems de menú deben ser identificadores positivos", e0);
        Assert.False(RolesValidacion.TryValidar("Rol", null, [-5], out _, out _));
    }
}

/// <summary>HTTP probes on the roles endpoints (S1 RF-F1-10, RNF seguridad; request validation before the repository).</summary>
public sealed class RolesVerifierHttpProbeTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Base = "/api/v1/auth/roles";
    private readonly HttpClient client = factory.CreateClient();

    // A non-admin cannot read or change their OWN roles either (RequireAdmin, not self-or-admin): no self-escalation.
    [Theory]
    [InlineData("GET", "", null)]
    [InlineData("POST", "/asignar", "{\"rolId\":7}")]
    [InlineData("POST", "/retirar", "{\"rolId\":7}")]
    public async Task NonAdmin_OnTheirOwnAccount_Gets403(string method, string suffix, string? body)
    {
        var before = factory.RolesRepository.Calls.Count;
        var response = await SendAsync(method, $"{Base}/usuarios/{TestJwt.NonAdminSisuId}{suffix}", body, TestJwt.Build(TestJwt.NonAdminSisuId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, factory.RolesRepository.Calls.Count);
    }

    [Theory]
    [InlineData("POST", Base, "{\"nombre\":\"   \"}", "El nombre del rol es obligatorio")]
    [InlineData("PUT", Base + "/7", "{\"nombre\":\"Rol\",\"items\":[0]}", "Los ítems de menú deben ser identificadores positivos")]
    [InlineData("POST", Base, "{not json", "La solicitud no tiene un formato válido")]
    [InlineData("POST", Base + "/usuarios/777/asignar", "{\"rolId\":0}", "Debe indicar el rol (rolId)")]
    [InlineData("POST", Base + "/usuarios/777/retirar", "{}", "Debe indicar el rol (rolId)")]
    public async Task Admin_InvalidRequest_Is400_AndNeverReachesTheRepository(string method, string url, string body, string message)
    {
        var before = factory.RolesRepository.Calls.Count;
        var response = await SendAsync(method, url, body, TestJwt.Build(TestJwt.AdminSisuId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("message").GetString());
        Assert.Equal(before, factory.RolesRepository.Calls.Count);
    }

    private async Task<HttpResponseMessage> SendAsync(string method, string url, string? body, string token)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }
}
