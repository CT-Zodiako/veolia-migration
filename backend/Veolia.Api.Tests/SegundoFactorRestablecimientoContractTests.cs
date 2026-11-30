using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T5 (S7; RF-F3-8, RF-F4-4): reset of a user's second factor. Contract:
///   GET  api/v1/auth/getSegundoFactorUsuarios            (user admins, menu 204) → [{ sisuId, estado, activoDesde }]
///   POST api/v1/auth/restablecerSegundoFactor { id }      (user admins) normal accounts; own account 400; superadmin 403
///   GET  api/v1/auth/superadmin/usuarios                  (superadmins) + segundoFactor, segundoFactorActivoDesde
///   POST api/v1/auth/superadmin/restablecerSegundoFactor { sisuId } (superadmins) other superadmin accounts only
/// A reset deletes codes and enrolment, writes the SEGUNDO_FACTOR_RESTABLECIDO audit row with the acting user and the
/// SEGUNDO_FACTOR_RESTABLECIDO access-log event of the target account; a refusal changes nothing.
/// </summary>
public sealed class SegundoFactorRestablecimientoContractTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotAdminMessage = "No tiene permisos para administrar usuarios";
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string ExclusivoMessage = "El perfil superadministrador solo puede acceder a la sección de superadministración.";
    private const string ProtegidoMessage = "Solo un superadministrador puede modificar, restablecer la contraseña o cambiar las asignaciones de otro superadministrador.";
    private const string RestablecidoMessage = "Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.";
    private const string SinSegundoFactorMessage = "El usuario no tiene doble factor activo ni pendiente: no hay nada que restablecer.";
    private const string PropioAdminMessage = "No puede restablecer su propio doble factor: pídaselo a otro administrador.";
    private const string PropioSuperAdminMessage = "No puede restablecer su propio doble factor: pídaselo a otro superadministrador.";
    private const string ObjetivoNoSuperAdminMessage = "El usuario no es superadministrador: su cuenta se administra desde Usuarios.";
    private const string UsuarioObligatorioMessage = "Debe indicar el usuario (id)";

    private const string UrlUsuarios = "/api/v1/auth/restablecerSegundoFactor";
    private const string UrlEstados = "/api/v1/auth/getSegundoFactorUsuarios";
    private const string UrlSuperAdmin = "/api/v1/auth/superadmin/restablecerSegundoFactor";

    private const long Normal = 4501;
    private const long Pendiente = 4502;

    private SegundoFactorRepositorioMemoria Db => factory.SegundoFactorRepository;

    // ---------- Usuarios: listado de estados ----------

    [Fact]
    public async Task Estados_Admin_ListsEveryEnrolledUser_WithStateAndActivationDate_NeverTheSecret()
    {
        Sembrar();
        var client = factory.CreateClient();

        var response = await SendAsync(client, HttpMethod.Get, UrlEstados, null, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));
        var body = await response.Content.ReadAsStringAsync();
        var filas = JsonDocument.Parse(body).RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("sisuId").GetInt64(), e.GetProperty("estado").GetString(),
                e.GetProperty("activoDesde").ValueKind == JsonValueKind.Null ? null : e.GetProperty("activoDesde").GetString()))
            .ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            [(TestJwt.SuperAdminSisuId, "ACTIVO", "2026-11-27T09:15:00"), (TestJwt.AdminSuperAdminSisuId, "ACTIVO", "2026-11-27T09:15:00"),
             (Normal, "ACTIVO", "2026-11-27T09:15:00"), (Pendiente, "PENDIENTE", null)],
            filas);
        Assert.DoesNotContain("v1:", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Estados_NonAdmin_IsDenied()
    {
        Sembrar();
        var response = await SendAsync(factory.CreateClient(), HttpMethod.Get, UrlEstados, null, TestJwt.Build(TestJwt.NonAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotAdminMessage, await MessageAsync(response));
    }

    // ---------- Usuarios: restablecer (admin, cuentas normales) ----------

    [Fact]
    public async Task Restablecer_Admin_NormalUser_DeletesEnrolment_AuditsWithTheAdmin_AndLogsTheEvent()
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlUsuarios, new { id = Normal }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(RestablecidoMessage, await MessageAsync(response));
        Assert.False(Db.Filas.ContainsKey(Normal));
        Assert.False(Db.Codigos.ContainsKey(Normal));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, TestJwt.AdminSisuId, Normal, "Doble factor", "Activo", "Sin enrolar"),
            Assert.Single(Db.Auditorias));
        Assert.Equal($"Proteccion:{Normal}:{TestJwt.AdminSisuId}", Assert.Single(Db.Comprobaciones));
        var evento = Assert.Single(factory.LogAccesoRepository.Registros.Skip(antesLog));
        Assert.Equal((LogAccesoEventos.SegundoFactorRestablecido, LogAccesoResultados.Exitoso, (string?)null, (long?)Normal, (string?)null, false, (int?)null),
            (evento.Evento, evento.Resultado, evento.Motivo, evento.SisuId, evento.Correo, evento.SuperAdmin, evento.IdSistema));
    }

    [Fact]
    public async Task Restablecer_Admin_PendingEnrolment_IsReset_AuditingThePreviousState()
    {
        Sembrar();

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlUsuarios, new { id = Pendiente }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(Db.Filas.ContainsKey(Pendiente));
        Assert.Equal("Pendiente", Assert.Single(Db.Auditorias).ValorAnterior);
    }

    [Fact]
    public async Task Restablecer_NonAdmin_Returns403_AndNothingChanges()
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlUsuarios, new { id = Normal }, TestJwt.Build(TestJwt.NonAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotAdminMessage, await MessageAsync(response));
        AssertSinCambios(antesLog);
    }

    [Fact]
    public async Task Restablecer_Admin_OwnAccount_Returns400_AndNothingIsRead()
    {
        Sembrar();
        Db.Filas[TestJwt.AdminSisuId] = Activa(TestJwt.AdminSisuId);
        var antesLog = factory.LogAccesoRepository.Registros.Count;
        var transacciones = Db.Transacciones;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlUsuarios, new { id = TestJwt.AdminSisuId }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(PropioAdminMessage, await MessageAsync(response));
        Assert.True(Db.Filas.ContainsKey(TestJwt.AdminSisuId));
        Assert.Equal(transacciones, Db.Transacciones);
        AssertSinCambios(antesLog);
    }

    // L17 (SuperAdminProteccion): superadmin accounts are never reset from Usuarios.
    [Fact]
    public async Task Restablecer_Admin_SuperAdminTarget_Returns403_AndNothingChanges()
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlUsuarios, new { id = TestJwt.SuperAdminSisuId }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ProtegidoMessage, await MessageAsync(response));
        Assert.True(Db.Filas.ContainsKey(TestJwt.SuperAdminSisuId));
        AssertSinCambios(antesLog);
    }

    [Fact]
    public async Task Restablecer_Admin_UserWithoutSecondFactor_Returns409_AndWritesNothing()
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlUsuarios, new { id = 4599 }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(SinSegundoFactorMessage, await MessageAsync(response));
        AssertSinCambios(antesLog);
    }

    [Fact]
    public async Task Restablecer_Admin_MissingId_Returns400()
    {
        Sembrar();

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlUsuarios, new { }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(UsuarioObligatorioMessage, await MessageAsync(response));
        Assert.Equal(0, Db.Transacciones);
    }

    // S6: Usuarios stays closed to superadmins (exclusive profile), these routes included.
    [Theory]
    [InlineData("GET", UrlEstados)]
    [InlineData("POST", UrlUsuarios)]
    public async Task UsuariosRoutes_SuperAdmin_StayDenied(string method, string url)
    {
        Sembrar();

        var response = await SendAsync(factory.CreateClient(), new HttpMethod(method), url, method == "POST" ? new { id = Normal } : null,
            TestJwt.Build(TestJwt.SuperAdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ExclusivoMessage, await MessageAsync(response));
        Assert.True(Db.Filas.ContainsKey(Normal));
    }

    // ---------- Superadministradores ----------

    [Fact]
    public async Task SuperAdminList_CarriesTheSecondFactorState()
    {
        Sembrar();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(new ListaPerfiles([
                new UsuarioPerfil(TestJwt.SuperAdminSisuId, "Sara", "Admin", "superadmin@veolia.com", true, true),
                new UsuarioPerfil(TestJwt.AdminSuperAdminSisuId, "Sol", "Admin", "sol@veolia.com", true, true),
                new UsuarioPerfil(Pendiente, "Ada", "Lovelace", "ada@veolia.com", true, false),
                new UsuarioPerfil(4600, "Luis", "Arango", "luis@veolia.com", false, false)
            ]));
        })).CreateClient();

        var response = await SendAsync(client, HttpMethod.Get, "/api/v1/auth/superadmin/usuarios", null, TestJwt.Build(TestJwt.SuperAdminSisuId));
        var filas = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateArray()
            .Select(e => (e.GetProperty("sisuId").GetInt64(), e.GetProperty("superAdmin").GetBoolean(), e.GetProperty("segundoFactor").GetString(),
                e.GetProperty("segundoFactorActivoDesde").ValueKind == JsonValueKind.Null ? null : e.GetProperty("segundoFactorActivoDesde").GetString()))
            .ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            [(TestJwt.SuperAdminSisuId, true, "ACTIVO", "2026-11-27T09:15:00"), (TestJwt.AdminSuperAdminSisuId, true, "ACTIVO", "2026-11-27T09:15:00"),
             (Pendiente, false, "PENDIENTE", null), (4600L, false, "SIN_ENROLAR", null)],
            filas);
    }

    [Fact]
    public async Task SuperAdmin_OtherSuperAdmin_IsReset_AuditedWithTheActingSuperAdmin_AndLogged()
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.AdminSuperAdminSisuId }, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(RestablecidoMessage, await MessageAsync(response));
        Assert.False(Db.Filas.ContainsKey(TestJwt.AdminSuperAdminSisuId));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId, "Doble factor", "Activo", "Sin enrolar"),
            Assert.Single(Db.Auditorias));
        Assert.Equal($"CuentaSuperAdmin:{TestJwt.AdminSuperAdminSisuId}:{TestJwt.SuperAdminSisuId}", Assert.Single(Db.Comprobaciones));
        var evento = Assert.Single(factory.LogAccesoRepository.Registros.Skip(antesLog));
        Assert.Equal((LogAccesoEventos.SegundoFactorRestablecido, LogAccesoResultados.Exitoso, (long?)TestJwt.AdminSuperAdminSisuId, true),
            (evento.Evento, evento.Resultado, evento.SisuId, evento.SuperAdmin));
    }

    [Theory]
    [InlineData(TestJwt.AdminSisuId)]
    [InlineData(TestJwt.NonAdminSisuId)]
    public async Task SuperAdmin_NonSuperAdminCaller_Returns403_AndNothingChanges(long caller)
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.SuperAdminSisuId }, TestJwt.Build(caller, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, await MessageAsync(response));
        Assert.True(Db.Filas.ContainsKey(TestJwt.SuperAdminSisuId));
        AssertSinCambios(antesLog);
    }

    [Fact]
    public async Task SuperAdmin_OwnAccount_Returns400_AndNothingIsRead()
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.SuperAdminSisuId }, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(PropioSuperAdminMessage, await MessageAsync(response));
        Assert.True(Db.Filas.ContainsKey(TestJwt.SuperAdminSisuId));
        Assert.Equal(0, Db.Transacciones);
        AssertSinCambios(antesLog);
    }

    [Theory]
    [InlineData(Normal, HttpStatusCode.BadRequest, ObjetivoNoSuperAdminMessage)]
    [InlineData(404L, HttpStatusCode.NotFound, "Usuario no encontrado")]
    public async Task SuperAdmin_TargetNotASuperAdminAccount_IsRefused_AndNothingChanges(long objetivo, HttpStatusCode status, string message)
    {
        Sembrar();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlSuperAdmin, new { sisuId = objetivo }, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, await MessageAsync(response));
        Assert.True(Db.Filas.ContainsKey(Normal));
        AssertSinCambios(antesLog);
    }

    [Fact]
    public async Task SuperAdmin_MissingSisuId_Returns400()
    {
        Sembrar();

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlSuperAdmin, new { }, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SuperAdminMensajes.UsuarioObligatorio, await MessageAsync(response));
        Assert.Equal(0, Db.Transacciones);
    }

    [Fact]
    public async Task SuperAdmin_TargetWithoutSecondFactor_Returns409()
    {
        Sembrar();
        Db.Filas.Remove(TestJwt.AdminSuperAdminSisuId);

        var response = await SendAsync(factory.CreateClient(), HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.AdminSuperAdminSisuId }, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(SinSegundoFactorMessage, await MessageAsync(response));
        Assert.Empty(Db.Auditorias);
    }

    // ---------- End to end through the real repository (SQL, locks, audit, rollback) ----------

    [Fact]
    public async Task Usuarios_EndToEnd_LocksEnrolmentThenUser_DeletesCodesThenRow_AuditsAndCommits()
    {
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SEGUNDOFACTOR", FilaSefa(Normal, 1m))
            .Responder("SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO", Tabla(["SISU_SUPERADMIN"], [0m]));

        var response = await SendAsync(Real(db), HttpMethod.Post, UrlUsuarios, new { id = Normal }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            [
                "SELECT SISU_ID, SEFA_SECRETO, SEFA_ESTADO, SEFA_ULTIMO_PASO, SEFA_INTENTOS_FALLIDOS, SEFA_FECHA_ULTIMO_FALLO, SEFA_BLOQUEADO_HASTA FROM AUGE_SEGUNDOFACTOR WHERE SISU_ID = :sisuId FOR UPDATE WAIT 5",
                SuperAdminProteccion.ObjetivoSql,
                "DELETE FROM AUGE_CODIGORECUPERACION WHERE SISU_ID = :sisuId",
                "DELETE FROM AUGE_SEGUNDOFACTOR WHERE SISU_ID = :sisuId"
            ],
            db.Sqls.Take(4));
        Assert.Equal(Normal, Convert.ToInt64(db.Commands[1].Binds["objetivo"]));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, TestJwt.AdminSisuId, Normal, "Doble factor", "Activo", "Sin enrolar"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
        Assert.DoesNotContain(db.Commands, c => c.Binds.Values.OfType<string>().Any(v => v.StartsWith("v1:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Usuarios_EndToEnd_SuperAdminTarget_Returns403_RollsBack_AndDeletesNothing()
    {
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SEGUNDOFACTOR", FilaSefa(TestJwt.SuperAdminSisuId, 1m))
            .Responder("SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO", Tabla(["SISU_SUPERADMIN"], [1m]));

        var response = await SendAsync(Real(db), HttpMethod.Post, UrlUsuarios, new { id = TestJwt.SuperAdminSisuId }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(ProtegidoMessage, await MessageAsync(response));
        Assert.Contains(SuperAdminProteccion.ActorSql, db.Sqls);
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("DELETE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task SuperAdmin_EndToEnd_LocksActiveSuperAdminsThenTarget_ResetsAndAudits()
    {
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SEGUNDOFACTOR", FilaSefa(TestJwt.AdminSuperAdminSisuId, 0m))
            .Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 1m]));

        var response = await SendAsync(Real(db), HttpMethod.Post, UrlSuperAdmin, new { sisuId = TestJwt.AdminSuperAdminSisuId }, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sqls = db.Sqls.ToList();
        Assert.StartsWith("SELECT SISU_ID, SEFA_SECRETO", sqls[0], StringComparison.Ordinal);
        Assert.Equal(SuperAdminBloqueo.BloquearActivosSql, sqls[1]);
        Assert.Equal("SELECT SISU_ESTADO, SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE", sqls[2]);
        Assert.Equal(["DELETE FROM AUGE_CODIGORECUPERACION WHERE SISU_ID = :sisuId", "DELETE FROM AUGE_SEGUNDOFACTOR WHERE SISU_ID = :sisuId"], sqls.Skip(3).Take(2));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId, "Doble factor", "Pendiente", "Sin enrolar"),
            Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // The refusal is a returned outcome: the repository ends the transaction (T3 contract: commit on return) having run
    // only the locking SELECTs, so no row is written.
    [Fact]
    public async Task SuperAdmin_EndToEnd_NormalTarget_Returns400_AndWritesNothing()
    {
        var db = new AudRecConnection()
            .Responder("FROM AUGE_SEGUNDOFACTOR", FilaSefa(Normal, 1m))
            .Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", TestJwt.SuperAdminSisuId))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 0m]));

        var response = await SendAsync(Real(db), HttpMethod.Post, UrlSuperAdmin, new { sisuId = Normal }, TestJwt.Build(TestJwt.SuperAdminSisuId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ObjetivoNoSuperAdminMessage, await MessageAsync(response));
        Assert.All(db.Sqls, s => Assert.StartsWith("SELECT", s, StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(2, db.TransactionEvents.Count);
    }

    // ---------- helpers ----------

    /// <summary>Fresh state: active 303, 515 and <see cref="Normal"/> (with codes), pending <see cref="Pendiente"/>.</summary>
    private void Sembrar()
    {
        Db.Reiniciar();
        foreach (var id in new[] { TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId, Normal })
        {
            Db.Filas[id] = Activa(id);
            Db.ActivoDesde[id] = SegundoFactorRepositorioMemoria.FechaActivacion;
            Db.Codigos[id] = [new CodigoRecuperacionFila(id * 10, "$2a$10$hash", false)];
        }

        Db.Filas[Pendiente] = new SegundoFactorFila(Pendiente, "v1:pendiente", 0, null, 0, null, null);
    }

    private static SegundoFactorFila Activa(long id) => new(id, "v1:secreto-cifrado", 1, 37037037, 0, null, null);

    private void AssertSinCambios(int antesLog)
    {
        Assert.Empty(Db.Auditorias);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
        Assert.True(Db.Filas.ContainsKey(Normal));
        Assert.True(Db.Codigos.ContainsKey(Normal));
    }

    private HttpClient Real(AudRecConnection db)
        => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISegundoFactorRepository>();
            services.AddSingleton<ISegundoFactorRepository>(new SegundoFactorRepository(new AudRecFactory(db), NullLogger<SegundoFactorRepository>.Instance));
        })).CreateClient();

    private static DataTable FilaSefa(long sisuId, decimal estado)
        => Tabla(["SISU_ID", "SEFA_SECRETO", "SEFA_ESTADO", "SEFA_ULTIMO_PASO", "SEFA_INTENTOS_FALLIDOS", "SEFA_FECHA_ULTIMO_FALLO", "SEFA_BLOQUEADO_HASTA"],
            [(decimal)sisuId, "v1:c2VjcmV0bw==", estado, null, 0m, null, null]);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, object? body, string token)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("x-access-token", token);
        return await client.SendAsync(request);
    }

    private static async Task<string?> MessageAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement.GetProperty("message").GetString();
    }

    private sealed class ListaPerfiles(IReadOnlyList<UsuarioPerfil> usuarios) : ISuperAdminPerfilRepository
    {
        public Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken) => Task.FromResult(usuarios);

        public Task<CambioPerfilResultado> CambiarPerfilAsync(long objetivoSisuId, bool superAdmin, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<CuentaSuperAdminResultado> RestablecerClaveAsync(long objetivoSisuId, string nuevaClave, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<CuentaSuperAdminResultado> CambiarEstadoAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<CambioDobleFactorResultado> CambiarDobleFactorAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
