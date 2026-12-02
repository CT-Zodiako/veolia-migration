using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.Roles;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/roles.md T3b (S1, S2): review advisories of T3 (L11) — ORA-00001 is a duplicate name only on
/// UX_ROL_NOMBRE (any other unique violation is logged and propagated) and the ORA-00942 fallback of the effective menu
/// (role prevails per system, odd/tasks/roles-prevalecen.md S3) does not re-run the failing effective statement on every
/// call while it stays fail-closed (direct permissions only).
/// </summary>
public sealed class RolesT3bRepositoryTests
{
    private const long Actor = 101;
    private const string RolBloqueado = "FROM AUGE_ROL WHERE ROL_ID = :rolId FOR UPDATE";
    private static readonly string[] RolColumnas = ["ROL_NOMBRE", "ROL_DESCRIPCION", "ROL_ESTADO"];

    internal const string UxRolNombre = "ORA-00001: unique constraint (TARIFICADOR.UX_ROL_NOMBRE) violated";
    internal const string PkAugeRol = "ORA-00001: unique constraint (TARIFICADOR.PK_AUGE_ROL) violated";

    // ---------- ORA-00001 (L11 advisory 4) ----------

    // A concurrent create/rename that won the name loses on UX_ROL_NOMBRE: the same 409 answer, rolled back.
    [Fact]
    public async Task Crear_UniqueViolationOnUxRolNombre_IsADuplicateName_RolledBack()
    {
        var db = new AudRecConnection { FailWith = InsertRolFalla(UxRolNombre) }.Responder("SAUGE_ROL.NEXTVAL", Ids("NEXTVAL", 7));
        var logger = new ListaLogger<RolesRepository>();

        var result = await new RolesRepository(new AudRecFactory(db), logger).CrearAsync(new RolDatos("Analistas", null, []), Actor, default);

        Assert.Equal(new RolCambio(RolResultado.NombreDuplicado), result);
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain("commit", db.TransactionEvents);
        Assert.Empty(logger.Entries);
    }

    // Any other unique constraint (PK_AUGE_ROL: sequence behind the data, PK_AUGE_ROLMENU...) is not a duplicate
    // name: it is logged with the constraint and propagated (500 by the global handler), never committed.
    [Fact]
    public async Task Crear_UniqueViolationOnAnotherConstraint_IsLoggedAndPropagated()
    {
        var db = new AudRecConnection { FailWith = InsertRolFalla(PkAugeRol) }.Responder("SAUGE_ROL.NEXTVAL", Ids("NEXTVAL", 7));
        var logger = new ListaLogger<RolesRepository>();

        var ex = await Assert.ThrowsAsync<OracleException>(
            () => new RolesRepository(new AudRecFactory(db), logger).CrearAsync(new RolDatos("Analistas", null, []), Actor, default));

        Assert.Equal(1, ex.Number);
        Assert.DoesNotContain("commit", db.TransactionEvents);
        Assert.Empty(db.Auditorias);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("PK_AUGE_ROL", entry.Message);
    }

    [Fact]
    public async Task Editar_UniqueViolationOnUxRolNombre_IsADuplicateName()
    {
        var db = new AudRecConnection { FailWith = sql => sql.StartsWith("UPDATE AUGE_ROL", StringComparison.Ordinal) ? Ora(1, UxRolNombre) : null }
            .Responder(RolBloqueado, Tabla(RolColumnas, ["Analistas", null, 1m]));

        var result = await new RolesRepository(new AudRecFactory(db)).EditarAsync(7, new RolDatos("Auditores", null, null), Actor, default);

        Assert.Equal(new RolCambio(RolResultado.NombreDuplicado, RolId: 7), result);
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    [Fact]
    public async Task Editar_UniqueViolationOnAnotherConstraint_IsLoggedAndPropagated()
    {
        const string pkRolMenu = "ORA-00001: unique constraint (TARIFICADOR.PK_AUGE_ROLMENU) violated";
        var db = new AudRecConnection { FailWith = sql => sql.StartsWith("INSERT INTO AUGE_ROLMENU", StringComparison.Ordinal) ? Ora(1, pkRolMenu) : null }
            .Responder(RolBloqueado, Tabla(RolColumnas, ["Analistas", null, 1m]));
        var logger = new ListaLogger<RolesRepository>();

        var ex = await Assert.ThrowsAsync<OracleException>(
            () => new RolesRepository(new AudRecFactory(db), logger).EditarAsync(7, new RolDatos("Analistas", null, [100]), Actor, default));

        Assert.Equal(1, ex.Number);
        Assert.DoesNotContain("commit", db.TransactionEvents);
        Assert.Contains("PK_AUGE_ROLMENU", Assert.Single(logger.Entries).Message);
    }

    // ---------- ORA-00942 fallback of the effective menu (L11 advisory 5) ----------

    // The failing effective statement runs once; the next calls go straight to the direct permissions (fail-closed:
    // never more access than the pre-F1 query), and the warning is still logged once.
    [Fact]
    public async Task GetUserMenu_RoleTablesMissing_DoesNotRerunTheFailingEffectiveStatement()
    {
        var rec = SinTablasDeRoles(out var efectivo);
        var logger = new ListaLogger<MenuRepository>();
        var repository = new MenuRepository(new AudRecFactory(rec), logger, new OnceWarningLatch());

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal([100L], await repository.GetUserMenuAsync(1, 1, CancellationToken.None));
        }

        Assert.Equal(1, efectivo());
        Assert.Equal(3, rec.Commands.Count(c => c.Sql.StartsWith("SELECT um.MENU_ID FROM AUGE_USUAMENU um", StringComparison.Ordinal)));
        Assert.Single(logger.Entries);
    }

    internal static AudRecConnection SinTablasDeRoles(out Func<int> intentosEfectivo)
    {
        var intentos = 0;
        var rec = new AudRecConnection
        {
            FailWith = sql =>
            {
                if (!sql.Contains("AUGE_USUAROL", StringComparison.Ordinal))
                {
                    return null;
                }

                intentos++;
                return SuperAdminRepositoryFailClosedTests.MakeOra(942);
            }
        };
        for (var i = 0; i < 6; i++)
        {
            rec.Responder("FROM AUGE_USUAMENU", Ids("MENU_ID", 100));
        }

        intentosEfectivo = () => intentos;
        return rec;
    }

    private static Func<string, Exception?> InsertRolFalla(string mensaje)
        => sql => sql.StartsWith("INSERT INTO AUGE_ROL ", StringComparison.Ordinal) ? Ora(1, mensaje) : null;

    /// <summary>An <see cref="OracleException"/> with the given number and the server message (constraint name).</summary>
    internal static OracleException Ora(int number, string mensaje)
    {
        foreach (var constructor in typeof(OracleException).GetConstructors(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
                     .OrderBy(c => c.GetParameters().Length))
        {
            var parameters = constructor.GetParameters();
            if (parameters.Length == 5 && parameters[0].ParameterType == typeof(int) && parameters[4].ParameterType == typeof(int))
            {
                var ex = (OracleException)constructor.Invoke([number, mensaje, mensaje, mensaje, 0]);
                if (ex.Number == number && ex.Message.Contains(mensaje, StringComparison.Ordinal))
                {
                    return ex;
                }
            }
        }

        throw new InvalidOperationException("No usable OracleException constructor");
    }
}

internal sealed class ListaLogger<T> : ILogger<T>
{
    public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Entries.Enqueue((logLevel, formatter(state, exception)));
}

/// <summary>
/// T3b: the ORA-00942 cache expires after a short period, so applying F1-T2-ROLES.sql takes effect without a restart;
/// it is shared by the scoped repositories; any other error is never cached.
/// </summary>
public sealed class MenuRoleTablesCacheTests
{
    private static readonly TimeSpan Ventana = TimeSpan.FromMinutes(5);

    [Fact]
    public async Task MissingRoleTables_AreRetriedOnlyAfterTheCachePeriod_AndSharedAcrossInstances()
    {
        var rec = RolesT3bRepositoryTests.SinTablasDeRoles(out var efectivo);
        var reloj = new RelojPrueba();
        var cache = new RoleTablesMissingCache(reloj, Ventana);
        var latch = new OnceWarningLatch();
        MenuRepository Nuevo() => new(new AudRecFactory(rec), new ListaLogger<MenuRepository>(), latch, cache);

        Assert.Equal([100L], await Nuevo().GetUserMenuAsync(1, 1, CancellationToken.None));
        reloj.Avanzar(Ventana - TimeSpan.FromSeconds(1));
        Assert.Equal([100L], await Nuevo().GetUserMenuAsync(1, 1, CancellationToken.None));
        Assert.Equal(1, efectivo());

        reloj.Avanzar(TimeSpan.FromSeconds(2));
        Assert.Equal([100L], await Nuevo().GetUserMenuAsync(1, 1, CancellationToken.None));
        Assert.Equal(2, efectivo());
    }

    // Once the script is applied, the next call after the period uses the effective statement (role items granted again).
    [Fact]
    public async Task AfterThePeriod_AppliedRoleTables_GrantTheRoleItems()
    {
        var aplicadas = false;
        var rec = new AudRecConnection
        {
            FailWith = sql => !aplicadas && sql.Contains("AUGE_USUAROL", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(942) : null
        }
            .Responder("AUGE_USUAROL", Ids("MENU_ID", 100, 201))
            .Responder("FROM AUGE_USUAMENU", Ids("MENU_ID", 100), Ids("MENU_ID", 100));
        var reloj = new RelojPrueba();
        var repository = new MenuRepository(new AudRecFactory(rec), new ListaLogger<MenuRepository>(), new OnceWarningLatch(), new RoleTablesMissingCache(reloj, Ventana));

        Assert.Equal([100L], await repository.GetUserMenuAsync(1, 1, CancellationToken.None));
        aplicadas = true;
        Assert.Equal([100L], await repository.GetUserMenuAsync(1, 1, CancellationToken.None));
        reloj.Avanzar(Ventana);
        Assert.Equal([100L, 201L], await repository.GetUserMenuAsync(1, 1, CancellationToken.None));
    }

    // Any other Oracle error propagates and is not cached: the next call tries the effective statement again.
    [Fact]
    public async Task OtherOracleError_IsNotCached()
    {
        var intentos = 0;
        var rec = new AudRecConnection
        {
            FailWith = sql => sql.Contains("AUGE_USUAROL", StringComparison.Ordinal) && ++intentos == 1 ? SuperAdminRepositoryFailClosedTests.MakeOra(1017) : null
        }.Responder("AUGE_USUAROL", Ids("MENU_ID", 100, 201));
        var repository = new MenuRepository(new AudRecFactory(rec), new ListaLogger<MenuRepository>(), new OnceWarningLatch(), new RoleTablesMissingCache(new RelojPrueba(), Ventana));

        Assert.Equal(1017, (await Assert.ThrowsAsync<OracleException>(() => repository.GetUserMenuAsync(1, 1, CancellationToken.None))).Number);
        Assert.Equal([100L, 201L], await repository.GetUserMenuAsync(1, 1, CancellationToken.None));
        Assert.Equal(2, intentos);
    }

    private sealed class RelojPrueba : TimeProvider
    {
        private DateTimeOffset ahora = new(2026, 11, 27, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => ahora;

        public void Avanzar(TimeSpan lapso) => ahora += lapso;
    }
}

/// <summary>T3b (L11 advisory 6): request checks of the roles screen at unit level (column sizes in bytes).</summary>
public sealed class RolesValidacionTests
{
    [Theory]
    [InlineData("  Analistas   SUI ", "Analistas SUI")]
    [InlineData("Analistas\t\tSUI", "Analistas SUI")]
    [InlineData("\nConsulta\r\n", "Consulta")]
    public void Nombre_IsTrimmedAndCollapsed(string nombre, string esperado)
    {
        Assert.True(RolesValidacion.TryValidar(nombre, null, null, out var datos, out var error));
        Assert.Equal(esperado, datos.Nombre);
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Nombre_Blank_IsRequired(string? nombre)
    {
        Assert.False(RolesValidacion.TryValidar(nombre, "Descripción", [100], out var datos, out var error));
        Assert.Equal("El nombre del rol es obligatorio", error);
        Assert.Equal(new RolDatos(string.Empty, null, null), datos);
    }

    // VARCHAR2(100 BYTE): counted in UTF-8 bytes after normalization (a letter with an accent counts 2).
    [Theory]
    [InlineData(100, 0, true)]
    [InlineData(101, 0, false)]
    [InlineData(98, 1, true)]
    [InlineData(99, 1, false)]
    [InlineData(0, 50, true)]
    [InlineData(0, 51, false)]
    public void Nombre_ByteLimit100(int ascii, int acentos, bool valido)
    {
        var nombre = "   " + new string('a', ascii) + new string('á', acentos) + "   ";

        Assert.Equal(valido, RolesValidacion.TryValidar(nombre, null, null, out _, out var error));
        Assert.Equal(valido ? string.Empty : "El nombre del rol es demasiado largo: máximo 100 caracteres (las letras con tilde cuentan como 2)", error);
    }

    [Theory]
    [InlineData(250, 0, true)]
    [InlineData(251, 0, false)]
    [InlineData(248, 1, true)]
    [InlineData(249, 1, false)]
    [InlineData(0, 125, true)]
    [InlineData(0, 126, false)]
    public void Descripcion_ByteLimit250_AfterTrim(int ascii, int acentos, bool valido)
    {
        var descripcion = "  " + new string('d', ascii) + new string('é', acentos) + "  ";

        Assert.Equal(valido, RolesValidacion.TryValidar("Rol", descripcion, null, out var datos, out var error));
        Assert.Equal(valido ? string.Empty : "La descripción del rol es demasiado larga: máximo 250 caracteres (las letras con tilde cuentan como 2)", error);
        if (valido)
        {
            Assert.Equal(descripcion.Trim(), datos.Descripcion);
        }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("  Consulta SUI  ", "Consulta SUI")]
    public void Descripcion_BlankIsNull_OtherwiseTrimmed(string? descripcion, string? esperada)
    {
        Assert.True(RolesValidacion.TryValidar("Rol", descripcion, null, out var datos, out _));
        Assert.Equal(esperada, datos.Descripcion);
    }

    [Fact]
    public void Items_DistinctAndSorted_NullKeepsTheCurrentSet_EmptyClearsIt()
    {
        Assert.True(RolesValidacion.TryValidar("Rol", null, [204, 100, 204, 201], out var datos, out _));
        Assert.Equal([100L, 201L, 204L], datos.Items);

        Assert.True(RolesValidacion.TryValidar("Rol", null, null, out var sinItems, out _));
        Assert.Null(sinItems.Items);

        Assert.True(RolesValidacion.TryValidar("Rol", null, [], out var vacios, out _));
        Assert.NotNull(vacios.Items);
        Assert.Empty(vacios.Items);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void Items_MustBePositive(long invalido)
    {
        Assert.False(RolesValidacion.TryValidar("Rol", null, [100, invalido], out var datos, out var error));
        Assert.Equal("Los ítems de menú deben ser identificadores positivos", error);
        Assert.Null(datos.Items);
    }
}

/// <summary>
/// T3b (L11 advisory 8): every repository outcome maps to a client answer; an outcome an endpoint did not expect
/// (or an unknown value) is a 409 with a clear message, never an exception (500).
/// </summary>
public sealed class RolesRechazoTests
{
    public static TheoryData<RolResultado> TodosLosResultados()
    {
        var data = new TheoryData<RolResultado>();
        foreach (var resultado in Enum.GetValues<RolResultado>())
        {
            data.Add(resultado);
        }

        data.Add((RolResultado)999);
        return data;
    }

    [Theory]
    [MemberData(nameof(TodosLosResultados))]
    public void Rechazo_NeverThrows_AndIsAClientAnswer(RolResultado resultado)
    {
        var respuesta = Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.ObjectResult>(RolesRespuestas.Rechazo(new RolCambio(resultado)));

        Assert.InRange(respuesta.StatusCode!.Value, 400, 499);
        Assert.False(string.IsNullOrWhiteSpace(Mensaje(respuesta)));
    }

    [Theory]
    [InlineData(RolResultado.NoEncontrado, 404, "Rol no encontrado")]
    [InlineData(RolResultado.UsuarioNoEncontrado, 404, "Usuario no encontrado")]
    [InlineData(RolResultado.NombreDuplicado, 409, "Ya existe un rol con ese nombre")]
    [InlineData(RolResultado.RolInactivo, 400, "No se puede asignar un rol desactivado: reactívelo primero")]
    [InlineData(RolResultado.Aplicado, 409, "No se pudo aplicar el cambio del rol. Actualice la pantalla e intente de nuevo.")]
    [InlineData(RolResultado.SinCambio, 409, "No se pudo aplicar el cambio del rol. Actualice la pantalla e intente de nuevo.")]
    [InlineData((RolResultado)999, 409, "No se pudo aplicar el cambio del rol. Actualice la pantalla e intente de nuevo.")]
    public void Rechazo_Maps(RolResultado resultado, int status, string mensaje)
    {
        var respuesta = Assert.IsAssignableFrom<Microsoft.AspNetCore.Mvc.ObjectResult>(RolesRespuestas.Rechazo(new RolCambio(resultado)));

        Assert.Equal(status, respuesta.StatusCode);
        Assert.Equal(mensaje, Mensaje(respuesta));
    }

    [Fact]
    public void Rechazo_EnUsoAndItemsInexistentes_NameTheirData()
    {
        Assert.Equal("No se puede eliminar el rol porque está asignado a 3 usuario(s). Desactívelo en su lugar.",
            Mensaje((Microsoft.AspNetCore.Mvc.ObjectResult)RolesRespuestas.Rechazo(new RolCambio(RolResultado.EnUso, UsuariosAsignados: 3))));
        var items = (Microsoft.AspNetCore.Mvc.ObjectResult)RolesRespuestas.Rechazo(new RolCambio(RolResultado.ItemsInexistentes, ItemsInexistentes: [998, 999]));
        Assert.Equal(400, items.StatusCode);
        Assert.Equal("Estos ítems de menú no existen: 998, 999", Mensaje(items));
    }

    private static string? Mensaje(Microsoft.AspNetCore.Mvc.ObjectResult respuesta)
        => System.Text.Json.JsonSerializer.SerializeToElement(respuesta.Value).GetProperty("message").GetString();
}

/// <summary>
/// T3b (L16 known limit): the roles of every user in one query for the chips column of Usuarios
/// (GET api/v1/auth/roles/usuarios) instead of one request per user.
/// </summary>
public sealed class RolesPorUsuarioRepositoryTests
{
    private static readonly string[] Columnas = ["SISU_ID", "ROL_ID", "ROL_NOMBRE", "ROL_ESTADO"];

    [Fact]
    public async Task RolesPorUsuario_OneStatement_NoLiterals_GroupedByUser()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_USUAROL ur", Tabla(Columnas,
            [1m, 3m, "Analistas", 1m], [1m, 9m, "Histórico", 0m], [44m, 3m, "Analistas", 1m]));

        var usuarios = await new RolesRepository(new AudRecFactory(db)).RolesPorUsuarioAsync(default);

        Assert.Equal(2, usuarios.Count);
        Assert.Equal(1L, usuarios[0].SisuId);
        Assert.Equal([new RolChip(3, "Analistas", true), new RolChip(9, "Histórico", false)], usuarios[0].Roles);
        Assert.Equal(44L, usuarios[1].SisuId);
        Assert.Equal([new RolChip(3, "Analistas", true)], usuarios[1].Roles);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal("SELECT ur.SISU_ID, r.ROL_ID, r.ROL_NOMBRE, r.ROL_ESTADO FROM AUGE_USUAROL ur INNER JOIN AUGE_ROL r ON r.ROL_ID = ur.ROL_ID "
            + "ORDER BY ur.SISU_ID, UPPER(r.ROL_NOMBRE), r.ROL_ID", sql);
        Assert.Empty(binds);
        Assert.Empty(db.TransactionEvents);
    }

    [Fact]
    public async Task RolesPorUsuario_NobodyHasRoles_IsEmpty()
    {
        Assert.Empty(await new RolesRepository(new AudRecFactory(new AudRecConnection())).RolesPorUsuarioAsync(default));
    }
}

/// <summary>T3b: GET api/v1/auth/roles/usuarios — admin only (checked first), { sisuId, roles: [{ id, nombre, activo }] }.</summary>
public sealed class RolesPorUsuarioContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string Url = "/api/v1/auth/roles/usuarios";
    private readonly HttpClient client = factory.CreateClient();

    private int Llamadas() => factory.RolesRepository.Calls.Count(c => c == "RolesPorUsuario");

    [Fact]
    public async Task Admin_GetsTheRolesOfEveryUser_InOneCall()
    {
        var antes = Llamadas();

        var response = await SendAsync(TestJwt.Build(TestJwt.AdminSisuId));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var usuarios = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateArray().ToList();
        Assert.Equal(["sisuId", "roles"], usuarios[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal([1L, 44L], usuarios.Select(u => u.GetProperty("sisuId").GetInt64()));
        var roles = usuarios[0].GetProperty("roles").EnumerateArray().ToList();
        Assert.Equal(["id", "nombre", "activo"], roles[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal([(1L, "Analistas", true), (9L, "Rol 9", false)],
            roles.Select(r => (r.GetProperty("id").GetInt64(), r.GetProperty("nombre").GetString()!, r.GetProperty("activo").GetBoolean())));
        Assert.Equal(antes + 1, Llamadas());
    }

    // RF-F1-10: a non-admin (a superadmin without menu 204 in a normal system included, superadmin-multisistema S3), a
    // superadmin-mode session (exclusive 403, even with menu 204) or no token never reach the repository.
    [Theory]
    [InlineData(TestJwt.NonAdminSisuId, false, "No tiene permisos para administrar usuarios")]
    [InlineData(TestJwt.SuperAdminSisuId, false, "No tiene permisos para administrar usuarios")]
    [InlineData(TestJwt.SuperAdminSisuId, true, "El perfil superadministrador solo puede acceder a la sección de superadministración.")]
    [InlineData(TestJwt.AdminSuperAdminSisuId, true, "El perfil superadministrador solo puede acceder a la sección de superadministración.")]
    public async Task NotAnAdmin_Gets403_AndNothingIsRead(long sisuId, bool modoSuperAdmin, string mensaje)
    {
        var antes = Llamadas();

        var response = await SendAsync(modoSuperAdmin ? TestJwt.BuildModoSuperAdmin(sisuId) : TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(mensaje, System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("message").GetString());
        Assert.Equal(antes, Llamadas());
    }

    // superadmin-multisistema T2 (S3): in a normal system a superadmin holding menu 204 is any admin.
    [Fact]
    public async Task SuperAdminWithMenu204_NormalMode_IsServedLikeAnyAdmin()
    {
        var antes = Llamadas();

        var response = await SendAsync(TestJwt.Build(TestJwt.AdminSuperAdminSisuId, idSistema: 1));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(antes + 1, Llamadas());
    }

    [Fact]
    public async Task WithoutToken_Gets403_AndNothingIsRead()
    {
        var antes = Llamadas();

        var response = await SendAsync(null);

        Assert.Equal(System.Net.HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(antes, Llamadas());
    }

    private async Task<HttpResponseMessage> SendAsync(string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url);
        if (token is not null)
        {
            request.Headers.Add("x-access-token", token);
        }

        return await client.SendAsync(request);
    }
}
