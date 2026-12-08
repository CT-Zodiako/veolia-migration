using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Usuarios;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2 (S5, decision "Solo manual por el admin"): a locked account stays locked
/// until it is unlocked by hand; no time-based unlock. Unlocking clears SISU_BLOQUEADO, the counter and the lock date
/// (and stamps the last-change date) and writes one USUARIO_DESBLOQUEADO audit row in the same transaction.
///   POST api/v1/auth/desbloquearUsuario { id }            user admins (menu 204); a superadmin account answers 403, like
///                                                         every other users-screen write (L17).
///   POST api/v1/auth/superadmin/desbloquear { sisuId }    superadmins only, on another superadmin account (the own
///                                                         account and normal accounts answer 400).
/// Resetting a password does not unlock (the unlock is its own explicit action).
/// </summary>
public sealed class CuentaDesbloqueoTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string DesbloquearSql = "UPDATE AUGE_SISUSUARIO SET SISU_BLOQUEADO = 0, SISU_INTENTOS_FALLIDOS = 0, SISU_FECHA_BLOQUEO = NULL, "
        + "SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id AND SISU_BLOQUEADO = 1";
    private const string ObjetivoProtegidoSql = "SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :objetivo FOR UPDATE";
    private const string LockSuperAdmins = "SELECT SISU_ID FROM AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE";
    private const string ObjetivoSuperAdminSql = "SELECT SISU_ESTADO, SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE";

    private const string NotAdminMessage = "No tiene permisos para administrar usuarios";
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string ObjetivoProtegidoMessage = "Esta cuenta es de superadministrador: se gestiona desde Superadministradores, en el modo Control. Desde Usuarios solo se le pueden asignar sistemas, menús y roles.";
    private const string ObjetivoNoSuperAdminMessage = "El usuario no es superadministrador: su cuenta se administra desde Usuarios.";

    // ---------- repository: users screen ----------

    [Fact]
    public async Task Usuario_Locked_IsUnlocked_AndAudited_InOneTransaction()
    {
        var db = new AudRecConnection().Responder(ObjetivoProtegidoSql, Tabla(["SISU_SUPERADMIN"], [0m]));

        var resultado = await Repositorio(db).DesbloquearUsuarioAsync(44, TestJwt.AdminSisuId, default);

        Assert.Equal(DesbloqueoResultado.Desbloqueado, resultado);
        Assert.Equal([ObjetivoProtegidoSql, DesbloquearSql], db.Sqls.Where(s => !s.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal)).ToArray());
        Assert.Equal(new Dictionary<string, object?> { ["id"] = 44L }, db.Commands[1].Binds);
        Assert.Equal([new RegistroAuditoria("USUARIO_DESBLOQUEADO", TestJwt.AdminSisuId, 44, "Bloqueo por intentos fallidos", "Sí", "No")], db.Auditorias);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.Equal("Usuario desbloqueado", AuditoriaTipos.Etiqueta(AuditoriaTipos.UsuarioDesbloqueado));
    }

    [Fact]
    public async Task Usuario_NotLocked_WritesNothing()
    {
        var db = new AudRecConnection { FilasAfectadas = (sql, _) => sql == DesbloquearSql ? 0 : 1 }
            .Responder(ObjetivoProtegidoSql, Tabla(["SISU_SUPERADMIN"], [0m]));

        Assert.Equal(DesbloqueoResultado.NoBloqueado, await Repositorio(db).DesbloquearUsuarioAsync(44, TestJwt.AdminSisuId, default));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task Usuario_Unknown_IsNotFound_AndNothingIsWritten()
    {
        var db = new AudRecConnection();

        Assert.Equal(DesbloqueoResultado.UsuarioNoEncontrado, await Repositorio(db).DesbloquearUsuarioAsync(999, TestJwt.AdminSisuId, default));
        Assert.Equal([ObjetivoProtegidoSql], db.Sqls.ToArray());
        Assert.Empty(db.Auditorias);
    }

    // L17: from the users screen a superadmin account is refused whoever asks, before anything is written.
    [Fact]
    public async Task Usuario_SuperAdminTarget_IsRefused_BeforeAnyWrite()
    {
        var db = new AudRecConnection().Responder(ObjetivoProtegidoSql, Tabla(["SISU_SUPERADMIN"], [1m]));

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() => Repositorio(db).DesbloquearUsuarioAsync(303, TestJwt.AdminSisuId, default));
        Assert.Equal([ObjetivoProtegidoSql], db.Sqls.ToArray());
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // T2b (L7): before F9-T2 (ORA-00904 on the unlock) the outcome says so; nothing is written and the transaction rolls back.
    [Fact]
    public async Task Usuario_MissingLockoutColumns_IsBloqueoNoDisponible_AndNothingIsWritten()
    {
        var db = new AudRecConnection { FailWith = sql => sql == DesbloquearSql ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null }
            .Responder(ObjetivoProtegidoSql, Tabla(["SISU_SUPERADMIN"], [0m]));

        Assert.Equal(DesbloqueoResultado.BloqueoNoDisponible, await Repositorio(db).DesbloquearUsuarioAsync(44, TestJwt.AdminSisuId, default));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task SuperAdmin_MissingLockoutColumns_IsBloqueoNoDisponible_AndNothingIsWritten()
    {
        var db = new AudRecConnection { FailWith = sql => sql == DesbloquearSql ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null }
            .Responder(LockSuperAdmins, Ids("SISU_ID", 303, 304))
            .Responder(ObjetivoSuperAdminSql, Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));

        Assert.Equal(CuentaSuperAdminResultado.BloqueoNoDisponible, await Repositorio(db).DesbloquearSuperAdminAsync(304, 303, default));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // T3 (L9): the ORA-00904 fallback covers only the unlock UPDATE (the F9-T2 columns); the same error on the audit write
    // is not "lockout unavailable": it propagates and the transaction rolls back.
    [Fact]
    public async Task Usuario_Ora904OnTheAuditWrite_Propagates_AndRollsBack()
    {
        var db = new AudRecConnection
        {
            FailWith = sql => sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null
        }.Responder(ObjetivoProtegidoSql, Tabla(["SISU_SUPERADMIN"], [0m]));

        var ex = await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(() => Repositorio(db).DesbloquearUsuarioAsync(44, TestJwt.AdminSisuId, default));

        Assert.Equal(904, ex.Number);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task SuperAdmin_Ora904OnTheAuditWrite_Propagates_AndRollsBack()
    {
        var db = new AudRecConnection
            {
                FailWith = sql => sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null
            }
            .Responder(LockSuperAdmins, Ids("SISU_ID", 303, 304))
            .Responder(ObjetivoSuperAdminSql, Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));

        var ex = await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(() => Repositorio(db).DesbloquearSuperAdminAsync(304, 303, default));

        Assert.Equal(904, ex.Number);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // Any other Oracle error still propagates (no silent fallback).
    [Fact]
    public async Task Usuario_OtherOracleErrors_Propagate()
    {
        var db = new AudRecConnection { FailWith = sql => sql == DesbloquearSql ? SuperAdminRepositoryFailClosedTests.MakeOra(3135) : null }
            .Responder(ObjetivoProtegidoSql, Tabla(["SISU_SUPERADMIN"], [0m]));

        var ex = await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(() => Repositorio(db).DesbloquearUsuarioAsync(44, TestJwt.AdminSisuId, default));
        Assert.Equal(3135, ex.Number);
    }

    // ---------- repository: Superadministradores ----------

    [Fact]
    public async Task SuperAdmin_OtherLockedSuperAdmin_IsUnlocked_AndAudited()
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", 303, 304))
            .Responder(ObjetivoSuperAdminSql, Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));

        var resultado = await Repositorio(db).DesbloquearSuperAdminAsync(304, 303, default);

        Assert.Equal(CuentaSuperAdminResultado.Aplicado, resultado);
        Assert.Equal([LockSuperAdmins, ObjetivoSuperAdminSql, DesbloquearSql],
            db.Sqls.Where(s => !s.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal)).ToArray());
        Assert.Equal([new RegistroAuditoria("USUARIO_DESBLOQUEADO", 303, 304, "Bloqueo por intentos fallidos", "Sí", "No")], db.Auditorias);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    [Theory]
    [InlineData(303L, new long[] { 303, 304 }, 1, CuentaSuperAdminResultado.MismaCuenta)]
    [InlineData(44L, new long[] { 303, 304 }, 0, CuentaSuperAdminResultado.ObjetivoNoSuperAdmin)]
    [InlineData(304L, new long[] { 304 }, 1, CuentaSuperAdminResultado.ActorNoSuperAdmin)]
    public async Task SuperAdmin_Refusals_WriteNothing(long objetivo, long[] activos, int objetivoSuperAdmin, CuentaSuperAdminResultado esperado)
    {
        var db = new AudRecConnection()
            .Responder(LockSuperAdmins, Ids("SISU_ID", activos))
            .Responder(ObjetivoSuperAdminSql, Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, (decimal)objetivoSuperAdmin]));

        Assert.Equal(esperado, await Repositorio(db).DesbloquearSuperAdminAsync(objetivo, 303, default));
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
    }

    [Fact]
    public async Task SuperAdmin_NotLocked_IsSinCambio()
    {
        var db = new AudRecConnection { FilasAfectadas = (sql, _) => sql == DesbloquearSql ? 0 : 1 }
            .Responder(LockSuperAdmins, Ids("SISU_ID", 303, 304))
            .Responder(ObjetivoSuperAdminSql, Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));

        Assert.Equal(CuentaSuperAdminResultado.SinCambio, await Repositorio(db).DesbloquearSuperAdminAsync(304, 303, default));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // ---------- lists show the locked state ----------

    [Fact]
    public async Task UsersList_CarriesTheLockedFlag()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_SISUSUARIO ORDER BY",
            Tabla(["SISU_ID", "SISU_CORREO", "SISU_BLOQUEADO"], [44m, "ada@veolia.com", 1m]));

        var lista = await new UsuariosRepository(new AudRecFactory(db)).GetAllUsersAsync(marcarProtegidos: true, default);

        var fila = Assert.IsType<Dictionary<string, object?>>(Assert.Single(lista));
        Assert.Equal(1m, fila["SISU_BLOQUEADO"]);
        var sql = Assert.Single(db.Sqls);
        Assert.Contains("SISU_FECHA_DESACTIVACION, SISU_BLOQUEADO, CASE WHEN SISU_SUPERADMIN = 1", sql);
    }

    // Before F9-T2 the list keeps its dates (only the lockout columns read as 0 / null), warned once naming the script.
    [Fact]
    public async Task UsersList_MissingLockoutColumns_KeepsTheDates_AndWarnsOnce()
    {
        var logger = new ListLogger<UsuariosRepository>();
        var db = new AudRecConnection
        {
            FailWith = sql => sql.Contains("SISU_FECHA_DESACTIVACION, SISU_BLOQUEADO", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null
        }.Responder("0 AS SISU_BLOQUEADO", Tabla(["SISU_ID", "SISU_FECHA_CREACION", "SISU_BLOQUEADO"], [44m, new DateTime(2026, 1, 2), 0m]));
        var repository = new UsuariosRepository(new AudRecFactory(db), logger, new Veolia.Api.Infrastructure.Auth.OnceWarningLatch());

        var fila = Assert.IsType<Dictionary<string, object?>>(Assert.Single(await repository.GetAllUsersAsync(false, default)));
        await repository.GetAllUsersAsync(false, default);

        Assert.Equal((new DateTime(2026, 1, 2), 0m), (fila["SISU_FECHA_CREACION"], fila["SISU_BLOQUEADO"]));
        Assert.Contains("SISU_FECHA_CREACION, SISU_FECHA_MODIFICACION, SISU_FECHA_DESACTIVACION, 0 AS SISU_BLOQUEADO", db.Sqls.ElementAt(1));
        Assert.Contains("F9-T2-SISU_BLOQUEO.sql", Assert.Single(logger.Entries));
    }

    [Fact]
    public async Task SuperAdminList_CarriesTheLockedFlag_AndWorksWithoutTheColumn()
    {
        var conColumna = new AudRecConnection().Responder("FROM AUGE_SISUSUARIO ORDER BY",
            Tabla(["SISU_ID", "SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO", "SISU_SUPERADMIN", "SISU_DOBLEFACTOR", "SISU_BLOQUEADO"],
                [304m, "Sol", "Admin", "sol@veolia.com", 1m, 1m, 0m, 1m]));
        var sinColumna = new AudRecConnection
        {
            FailWith = sql => sql.Contains("SISU_BLOQUEADO", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null
        }.Responder("FROM AUGE_SISUSUARIO ORDER BY",
            Tabla(["SISU_ID", "SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO", "SISU_SUPERADMIN", "SISU_DOBLEFACTOR"],
                [304m, "Sol", "Admin", "sol@veolia.com", 1m, 1m, 0m]));

        var bloqueado = Assert.Single(await new SuperAdminPerfilRepository(new AudRecFactory(conColumna)).ListarUsuariosAsync(default));
        var sinDato = Assert.Single(await new SuperAdminPerfilRepository(new AudRecFactory(sinColumna)).ListarUsuariosAsync(default));

        Assert.Equal(new UsuarioPerfil(304, "Sol", "Admin", "sol@veolia.com", true, true, Bloqueado: true), bloqueado);
        Assert.Equal(new UsuarioPerfil(304, "Sol", "Admin", "sol@veolia.com", true, true, Bloqueado: false), sinDato);
        Assert.Contains("SISU_DOBLEFACTOR, SISU_BLOQUEADO FROM AUGE_SISUSUARIO", conColumna.Sqls.Single());
    }

    // ---------- HTTP: users screen ----------

    [Fact]
    public async Task Http_Admin_UnlocksAUser()
    {
        var (client, repo) = Build();

        var respuesta = await PostAsync(client, "/api/v1/auth/desbloquearUsuario", new { id = 44 }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal("Usuario desbloqueado: ya puede ingresar con su contraseña.", await MessageAsync(respuesta));
        Assert.Equal([$"Usuario:44:{TestJwt.AdminSisuId}"], repo.Calls);
    }

    [Theory]
    [InlineData(DesbloqueoResultado.NoBloqueado, HttpStatusCode.OK, "El usuario no estaba bloqueado")]
    [InlineData(DesbloqueoResultado.UsuarioNoEncontrado, HttpStatusCode.NotFound, "Usuario no encontrado")]
    public async Task Http_Admin_OtherOutcomes(DesbloqueoResultado resultado, HttpStatusCode status, string mensaje)
    {
        var (client, repo) = Build();
        repo.ResultadoUsuario = resultado;

        var respuesta = await PostAsync(client, "/api/v1/auth/desbloquearUsuario", new { id = 44 }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(status, respuesta.StatusCode);
        Assert.Equal(mensaje, await MessageAsync(respuesta));
    }

    [Fact]
    public async Task Http_NonAdmin_Is403_AndNothingIsTouched()
    {
        var (client, repo) = Build();

        var respuesta = await PostAsync(client, "/api/v1/auth/desbloquearUsuario", new { id = 44 }, TestJwt.Build(TestJwt.NonAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
        Assert.Equal(NotAdminMessage, await MessageAsync(respuesta));
        Assert.Empty(repo.Calls);
    }

    // An admin cannot unlock a superadmin account (only another superadmin can, from Superadministradores).
    [Fact]
    public async Task Http_Admin_SuperAdminTarget_Is403()
    {
        var (client, repo) = Build();

        var respuesta = await PostAsync(client, "/api/v1/auth/desbloquearUsuario", new { id = TestJwt.SuperAdminSisuId }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
        Assert.Equal(ObjetivoProtegidoMessage, await MessageAsync(respuesta));
        Assert.Empty(repo.Calls);
    }

    // L8 ("Prohibirlo también al admin"): nobody unlocks their own account; nothing is touched.
    [Fact]
    public async Task Http_Admin_OwnAccount_Is400_AndNothingIsTouched()
    {
        var (client, repo) = Build();

        var respuesta = await PostAsync(client, "/api/v1/auth/desbloquearUsuario", new { id = TestJwt.AdminSisuId }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        Assert.Equal("No puede desbloquear su propia cuenta: pídaselo a otro administrador.", await MessageAsync(respuesta));
        Assert.Empty(repo.Calls);
    }

    // T2b (L7): F9-T2 not applied gives a clear 409, never a 500, on both unlock routes.
    [Fact]
    public async Task Http_MissingLockoutColumns_Is409_WithAClearMessage()
    {
        const string Mensaje = "El desbloqueo no está disponible: falta aplicar en la base de datos el script F9-T2-SISU_BLOQUEO.sql "
            + "(bloqueo por intentos fallidos). Solicítelo al administrador de la base de datos.";
        var (client, repo) = Build();
        repo.ResultadoUsuario = DesbloqueoResultado.BloqueoNoDisponible;
        repo.ResultadoSuperAdmin = CuentaSuperAdminResultado.BloqueoNoDisponible;

        var usuario = await PostAsync(client, "/api/v1/auth/desbloquearUsuario", new { id = 44 }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));
        var superAdmin = await PostAsync(client, "/api/v1/auth/superadmin/desbloquear", new { sisuId = 304 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal((HttpStatusCode.Conflict, Mensaje), (usuario.StatusCode, await MessageAsync(usuario)));
        Assert.Equal((HttpStatusCode.Conflict, Mensaje), (superAdmin.StatusCode, await MessageAsync(superAdmin)));
    }

    [Fact]
    public async Task Http_Admin_MissingId_Is400()
    {
        var (client, repo) = Build();

        var respuesta = await PostAsync(client, "/api/v1/auth/desbloquearUsuario", new { }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.BadRequest, respuesta.StatusCode);
        Assert.Equal("Debe indicar el usuario (id)", await MessageAsync(respuesta));
        Assert.Empty(repo.Calls);
    }

    // ---------- HTTP: Superadministradores ----------

    [Fact]
    public async Task Http_SuperAdmin_UnlocksAnotherSuperAdmin()
    {
        var (client, repo) = Build();

        var respuesta = await PostAsync(client, "/api/v1/auth/superadmin/desbloquear", new { sisuId = 304 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Equal("Superadministrador desbloqueado: ya puede ingresar con su contraseña.", await MessageAsync(respuesta));
        Assert.Equal([$"SuperAdmin:304:{TestJwt.SuperAdminSisuId}"], repo.Calls);
    }

    [Theory]
    [InlineData(CuentaSuperAdminResultado.SinCambio, HttpStatusCode.OK, "El superadministrador no estaba bloqueado")]
    [InlineData(CuentaSuperAdminResultado.MismaCuenta, HttpStatusCode.BadRequest, "No puede desbloquear su propia cuenta: pídaselo a otro superadministrador.")]
    [InlineData(CuentaSuperAdminResultado.ObjetivoNoSuperAdmin, HttpStatusCode.BadRequest, ObjetivoNoSuperAdminMessage)]
    [InlineData(CuentaSuperAdminResultado.UsuarioNoEncontrado, HttpStatusCode.NotFound, "Usuario no encontrado")]
    public async Task Http_SuperAdmin_OtherOutcomes(CuentaSuperAdminResultado resultado, HttpStatusCode status, string mensaje)
    {
        var (client, repo) = Build();
        repo.ResultadoSuperAdmin = resultado;

        var respuesta = await PostAsync(client, "/api/v1/auth/superadmin/desbloquear", new { sisuId = 304 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(status, respuesta.StatusCode);
        Assert.Equal(mensaje, await MessageAsync(respuesta));
    }

    [Theory]
    [InlineData(TestJwt.AdminSisuId)]
    [InlineData(TestJwt.NonAdminSisuId)]
    public async Task Http_NonSuperAdmin_SuperAdminUnlock_Is403(long sisuId)
    {
        var (client, repo) = Build();

        var respuesta = await PostAsync(client, "/api/v1/auth/superadmin/desbloquear", new { sisuId = 304 }, TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, respuesta.StatusCode);
        Assert.Equal(NotSuperAdminMessage, await MessageAsync(respuesta));
        Assert.Empty(repo.Calls);
    }

    // The unlock is an explicit action: an admin password reset leaves the lock as it is.
    [Fact]
    public async Task Http_ResetPass_DoesNotUnlock()
    {
        var (client, repo) = Build();

        var respuesta = await PostAsync(client, "/api/v1/auth/resetPass", new { id = 44 }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        Assert.Empty(repo.Calls);
        Assert.DoesNotContain("SISU_BLOQUEADO", UsuarioEscritura.RestablecerClaveSql);
    }

    // ---------- helpers ----------

    private static CuentaDesbloqueoRepository Repositorio(AudRecConnection db) => new(new AudRecFactory(db));

    private (HttpClient Client, StubDesbloqueo Repo) Build()
    {
        var repo = new StubDesbloqueo();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ICuentaDesbloqueoRepository>();
            services.AddSingleton<ICuentaDesbloqueoRepository>(repo);
        })).CreateClient();
        return (client, repo);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }

    private static async Task<string?> MessageAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        return doc.RootElement.TryGetProperty("message", out var message) ? message.GetString() : null;
    }

    private sealed class ListLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public ConcurrentQueue<string> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue(formatter(state, exception));
    }

    /// <summary>Records each unlock; the users-screen one refuses a superadmin target like the repository (L17).</summary>
    private sealed class StubDesbloqueo : ICuentaDesbloqueoRepository
    {
        internal ConcurrentQueue<string> Calls { get; } = new();
        internal DesbloqueoResultado ResultadoUsuario { get; set; } = DesbloqueoResultado.Desbloqueado;
        internal CuentaSuperAdminResultado ResultadoSuperAdmin { get; set; } = CuentaSuperAdminResultado.Aplicado;

        public Task<DesbloqueoResultado> DesbloquearUsuarioAsync(long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken)
        {
            StubUsuariosRepository.ExigirPermiso(objetivoSisuId);
            Calls.Enqueue($"Usuario:{objetivoSisuId}:{actorSisuId}");
            return Task.FromResult(ResultadoUsuario);
        }

        public Task<CuentaSuperAdminResultado> DesbloquearSuperAdminAsync(long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"SuperAdmin:{objetivoSisuId}:{actorSisuId}");
            return Task.FromResult(ResultadoSuperAdmin);
        }
    }
}
