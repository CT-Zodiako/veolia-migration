using System.Collections.Concurrent;
using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor-por-usuario.md T3 (S4, S5, S7): the superadmin decides per user whether the login asks for the
/// second factor. Contract:
///   GET  api/v1/auth/superadmin/usuarios                      + dobleFactor (SISU_DOBLEFACTOR = 1) next to segundoFactor
///   POST api/v1/auth/superadmin/activarDobleFactor    { sisuId } → 200 { message }; enrolment untouched
///   POST api/v1/auth/superadmin/desactivarDobleFactor { sisuId } → 200 { message }; enrolment and recovery codes deleted
/// Superadmins only (an admin gets the superadmin guard's 403 and nothing runs); any user but the caller's own account
/// (400); unknown user 404; a value already set is 200 with a "ya" message and writes nothing (otorgar/retirar
/// convention). One transaction (enrolment row, active superadmins, then the target), audited with who, target and
/// old/new value; turning it off also writes the SEGUNDO_FACTOR_DESACTIVADO access event. Native review R3-002 of T2: an
/// applied change revokes the user's outstanding login proofs and pending steps, so a flag-0 proof minted before
/// activar cannot open a session.
/// </summary>
public sealed class DobleFactorUsuarioSuperAdminTests(AuthApiSmokeFactory factory) : IClassFixture<AuthApiSmokeFactory>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string ActivadoMessage = "Doble factor activado: se pedirá en el próximo ingreso del usuario (si no está enrolado, deberá escanear el código QR).";
    private const string DesactivadoMessage = "Doble factor desactivado: se borró su enrolamiento; si se activa de nuevo deberá escanear un nuevo código QR.";
    private const string YaActivoMessage = "El usuario ya tenía el doble factor activado";
    private const string YaInactivoMessage = "El usuario ya tenía el doble factor desactivado";
    private const string PropioMessage = "No puede cambiar su propio doble factor: pídaselo a otro superadministrador.";
    private const string NoEncontradoMessage = "Usuario no encontrado";
    private const string UsuarioObligatorioMessage = "Debe indicar el usuario (sisuId)";
    private const string SegundoFactorRequerido = "Complete la verificación en dos pasos para iniciar sesión.";

    private const string Activar = "activarDobleFactor";
    private const string Desactivar = "desactivarDobleFactor";

    private const long Normal = 4501;

    private const string LockSuperAdmins = "SELECT SISU_ID FROM AUGE_SISUSUARIO WHERE SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE";
    private const string ObjetivoSql = "SELECT SISU_SUPERADMIN, SISU_DOBLEFACTOR FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE";
    private const string UpdateSql = "UPDATE AUGE_SISUSUARIO SET SISU_DOBLEFACTOR = :valor, SISU_FECHA_MODIFICACION = SYSDATE WHERE SISU_ID = :id";
    private const string SefaLockSql = "SELECT SISU_ID, SEFA_SECRETO, SEFA_ESTADO, SEFA_ULTIMO_PASO, SEFA_INTENTOS_FALLIDOS, SEFA_FECHA_ULTIMO_FALLO, SEFA_BLOQUEADO_HASTA FROM AUGE_SEGUNDOFACTOR WHERE SISU_ID = :sisuId FOR UPDATE WAIT 5";
    private const string BorrarCodigosSql = "DELETE FROM AUGE_CODIGORECUPERACION WHERE SISU_ID = :sisuId";
    private const string BorrarSefaSql = "DELETE FROM AUGE_SEGUNDOFACTOR WHERE SISU_ID = :sisuId";
    private const string InsertAuditoria = "INSERT INTO AUGE_AUDITORIA";

    // ---------- List ----------

    [Fact]
    public async Task Usuarios_ExposesTheFlag_NextToTheSecondFactorState()
    {
        var perfil = new PerfilDobleFactor
        {
            Usuarios =
            [
                new UsuarioPerfil(TestJwt.SuperAdminSisuId, "Sara", "Admin", "superadmin@veolia.com", true, true, DobleFactor: true),
                new UsuarioPerfil(Normal, "Ada", "Lovelace", "ada@veolia.com", true, false)
            ]
        };
        var sf = new SegundoFactorRepositorioMemoria();
        sf.Filas[TestJwt.SuperAdminSisuId] = new SegundoFactorFila(TestJwt.SuperAdminSisuId, "v1:x", 1, null, 0, null, null);
        var client = Cliente(perfil, sf);

        var response = await SendAsync(client, HttpMethod.Get, "/api/v1/auth/superadmin/usuarios", null, TestJwt.BuildModoSuperAdmin());
        var filas = (await ReadJsonAsync(response)).EnumerateArray()
            .Select(e => (e.GetProperty("sisuId").GetInt64(), e.GetProperty("dobleFactor").GetBoolean(), e.GetProperty("segundoFactor").GetString()))
            .ToList();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([(TestJwt.SuperAdminSisuId, true, "ACTIVO"), (Normal, false, "SIN_ENROLAR")], filas);
    }

    [Fact]
    public async Task Repository_ListarUsuarios_ReadsSisuDobleFactor()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_SISUSUARIO ORDER BY",
            Tabla(["SISU_ID", "SISU_NOMBRES", "SISU_APELLIDOS", "SISU_CORREO", "SISU_ESTADO", "SISU_SUPERADMIN", "SISU_DOBLEFACTOR"],
                [303m, "Sara", "Admin", "superadmin@veolia.com", 1m, 1m, 1m], [44m, "Ada", "Lovelace", "ada@veolia.com", 1m, 0m, 0m]));

        var usuarios = await new SuperAdminPerfilRepository(new AudRecFactory(db)).ListarUsuariosAsync(default);

        Assert.Equal(
            [new UsuarioPerfil(303, "Sara", "Admin", "superadmin@veolia.com", true, true, DobleFactor: true),
             new UsuarioPerfil(44, "Ada", "Lovelace", "ada@veolia.com", true, false, DobleFactor: false)],
            usuarios);
        Assert.Equal(
            // politica-clave-parametrizable T2 (S5): the lockout flag is listed too.
            "SELECT SISU_ID, SISU_NOMBRES, SISU_APELLIDOS, SISU_CORREO, SISU_ESTADO, SISU_SUPERADMIN, SISU_DOBLEFACTOR, SISU_BLOQUEADO FROM AUGE_SISUSUARIO ORDER BY SISU_APELLIDOS, SISU_NOMBRES, SISU_ID",
            Assert.Single(db.Sqls));
    }

    // ---------- Controller contract (stub repository) ----------

    [Theory]
    [InlineData(Activar, true, ActivadoMessage)]
    [InlineData(Desactivar, false, DesactivadoMessage)]
    public async Task Applied_Returns200_WithTheMessage_AndPassesTargetValueAndActor(string accion, bool activo, string message)
    {
        var perfil = new PerfilDobleFactor();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await PostAsync(Cliente(perfil), accion, new { sisuId = Normal }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["message"], (await ReadJsonAsync(response)).EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(message, await MessageAsync(response));
        Assert.Equal($"DobleFactor:{Normal}:{activo}:{TestJwt.SuperAdminSisuId}", Assert.Single(perfil.Calls));
        // Activar writes only the audit row (in the repository); desactivar also logs the access event of the target.
        var eventos = factory.LogAccesoRepository.Registros.Skip(antesLog).ToList();
        if (activo)
        {
            Assert.Empty(eventos);
        }
        else
        {
            var evento = Assert.Single(eventos);
            Assert.Equal((LogAccesoEventos.SegundoFactorDesactivado, LogAccesoResultados.Exitoso, (string?)null, (long?)Normal, (string?)null, false, (int?)null),
                (evento.Evento, evento.Resultado, evento.Motivo, evento.SisuId, evento.Correo, evento.SuperAdmin, evento.IdSistema));
        }
    }

    [Fact]
    public async Task Desactivar_OtherSuperAdminAccount_LogsTheEventAsASuperAdminAccount()
    {
        var perfil = new PerfilDobleFactor { Resultado = new CambioDobleFactorResultado(CuentaSuperAdminResultado.Aplicado, ObjetivoSuperAdmin: true) };
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await PostAsync(Cliente(perfil), Desactivar, new { sisuId = TestJwt.AdminSuperAdminSisuId }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var evento = Assert.Single(factory.LogAccesoRepository.Registros.Skip(antesLog));
        Assert.Equal((LogAccesoEventos.SegundoFactorDesactivado, (long?)TestJwt.AdminSuperAdminSisuId, true), (evento.Evento, evento.SisuId, evento.SuperAdmin));
    }

    [Theory]
    [InlineData(Activar, CuentaSuperAdminResultado.SinCambio, HttpStatusCode.OK, YaActivoMessage)]
    [InlineData(Desactivar, CuentaSuperAdminResultado.SinCambio, HttpStatusCode.OK, YaInactivoMessage)]
    [InlineData(Activar, CuentaSuperAdminResultado.UsuarioNoEncontrado, HttpStatusCode.NotFound, NoEncontradoMessage)]
    [InlineData(Desactivar, CuentaSuperAdminResultado.UsuarioNoEncontrado, HttpStatusCode.NotFound, NoEncontradoMessage)]
    [InlineData(Activar, CuentaSuperAdminResultado.MismaCuenta, HttpStatusCode.BadRequest, PropioMessage)]
    [InlineData(Desactivar, CuentaSuperAdminResultado.MismaCuenta, HttpStatusCode.BadRequest, PropioMessage)]
    [InlineData(Activar, CuentaSuperAdminResultado.ActorNoSuperAdmin, HttpStatusCode.Forbidden, NotSuperAdminMessage)]
    [InlineData(Desactivar, CuentaSuperAdminResultado.ActorNoSuperAdmin, HttpStatusCode.Forbidden, NotSuperAdminMessage)]
    public async Task NotApplied_MapsTheOutcome_AndLogsNothing(string accion, CuentaSuperAdminResultado resultado, HttpStatusCode status, string message)
    {
        var perfil = new PerfilDobleFactor { Resultado = new CambioDobleFactorResultado(resultado) };
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await PostAsync(Cliente(perfil), accion, new { sisuId = Normal }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(message, await MessageAsync(response));
        Assert.Single(perfil.Calls);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
    }

    // S5 "Solo el superadministrador": an admin (menu 204) or a plain user gets the superadmin guard's 403, nothing is called.
    [Theory]
    [InlineData(Activar, TestJwt.AdminSisuId)]
    [InlineData(Desactivar, TestJwt.AdminSisuId)]
    [InlineData(Activar, TestJwt.NonAdminSisuId)]
    [InlineData(Desactivar, TestJwt.NonAdminSisuId)]
    public async Task NonSuperAdminCaller_Returns403_AndNothingRuns(string accion, long caller)
    {
        var perfil = new PerfilDobleFactor();
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await PostAsync(Cliente(perfil), accion, new { sisuId = Normal }, TestJwt.Build(caller, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, await MessageAsync(response));
        Assert.Empty(perfil.Calls);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
    }

    [Theory]
    [InlineData(Activar)]
    [InlineData(Desactivar)]
    public async Task MissingSisuId_Returns400_AndNothingRuns(string accion)
    {
        var perfil = new PerfilDobleFactor();

        var response = await PostAsync(Cliente(perfil), accion, new { }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(UsuarioObligatorioMessage, await MessageAsync(response));
        Assert.Empty(perfil.Calls);
    }

    // ---------- End to end through the real repository (SQL, locks, audit, rollback) ----------

    // Another superadmin account can be changed too; activar never reads nor locks the enrolment.
    [Fact]
    public async Task Activar_EndToEnd_SetsTheFlag_AuditsIt_AndLeavesTheEnrolmentAlone()
    {
        var db = Db([TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId], superAdmin: 1, flag: 0);

        var response = await PostAsync(Real(db), Activar, new { sisuId = TestJwt.AdminSuperAdminSisuId }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ActivadoMessage, await MessageAsync(response));
        Assert.Equal([LockSuperAdmins, ObjetivoSql, UpdateSql], db.Sqls.Take(3));
        Assert.Equal(4, db.Commands.Count);
        Assert.Equal(TestJwt.AdminSuperAdminSisuId, Convert.ToInt64(db.Commands[1].Binds["id"]));
        Assert.Equal((1L, TestJwt.AdminSuperAdminSisuId), (Convert.ToInt64(db.Commands[2].Binds["valor"]), Convert.ToInt64(db.Commands[2].Binds["id"])));
        Assert.DoesNotContain(db.Sqls, s => s.Contains("AUGE_SEGUNDOFACTOR", StringComparison.Ordinal) || s.Contains("AUGE_CODIGORECUPERACION", StringComparison.Ordinal));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorHabilitado, TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId, "Doble factor exigido", "No", "Sí"),
            Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
    }

    // S4 "Se borra": codes, then the enrolment row (FK order), in the transaction of the flag change, both audited.
    [Fact]
    public async Task Desactivar_EndToEnd_SetsZero_DeletesCodesAndEnrolment_AuditsBoth_InOneTransaction()
    {
        var db = Db([TestJwt.SuperAdminSisuId], superAdmin: 0, flag: 1).Responder("FROM AUGE_SEGUNDOFACTOR", FilaSefa(Normal, 1m));
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await PostAsync(Real(db), Desactivar, new { sisuId = Normal }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DesactivadoMessage, await MessageAsync(response));
        Assert.Equal([SefaLockSql, LockSuperAdmins, ObjetivoSql, UpdateSql, BorrarCodigosSql, BorrarSefaSql], db.Sqls.Take(6));
        Assert.Equal(8, db.Commands.Count);
        Assert.Equal((0L, Normal), (Convert.ToInt64(db.Commands[3].Binds["valor"]), Convert.ToInt64(db.Commands[3].Binds["id"])));
        Assert.All(db.Commands.Where(c => c.Sql.StartsWith("DELETE", StringComparison.Ordinal) || c.Sql == SefaLockSql),
            c => Assert.Equal(Normal, Convert.ToInt64(c.Binds["sisuId"])));
        Assert.Equal(
            [
                new RegistroAuditoria(AuditoriaTipos.SegundoFactorDeshabilitado, TestJwt.SuperAdminSisuId, Normal, "Doble factor exigido", "Sí", "No"),
                new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, TestJwt.SuperAdminSisuId, Normal, "Doble factor", "Activo", "Sin enrolar")
            ],
            db.Auditorias);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
        Assert.DoesNotContain(db.Commands, c => c.Binds.Values.OfType<string>().Any(v => v.StartsWith("v1:", StringComparison.Ordinal)));
        var evento = Assert.Single(factory.LogAccesoRepository.Registros.Skip(antesLog));
        Assert.Equal((LogAccesoEventos.SegundoFactorDesactivado, (long?)Normal, false), (evento.Evento, evento.SisuId, evento.SuperAdmin));
    }

    // T3b (native review R3-003 of T3): the deletes run even when the locking read found no enrolment (a no-op then), so
    // an enrolment inserted after that read cannot survive with the flag at 0; only the flag change is audited.
    [Fact]
    public async Task Desactivar_EndToEnd_NotEnrolled_SetsZero_StillDeletes_AuditsTheFlagOnly()
    {
        var db = Db([TestJwt.SuperAdminSisuId], superAdmin: 0, flag: 1);

        var response = await PostAsync(Real(db), Desactivar, new { sisuId = Normal }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DesactivadoMessage, await MessageAsync(response));
        Assert.Equal([SefaLockSql, LockSuperAdmins, ObjetivoSql, UpdateSql, BorrarCodigosSql, BorrarSefaSql], db.Sqls.Take(6));
        Assert.Equal(7, db.Commands.Count);
        Assert.All(db.Commands.Where(c => c.Sql.StartsWith("DELETE", StringComparison.Ordinal)), c => Assert.Equal(Normal, Convert.ToInt64(c.Binds["sisuId"])));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorDeshabilitado, TestJwt.SuperAdminSisuId, Normal, "Doble factor exigido", "Sí", "No"),
            Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
    }

    // T3b (native review R4-001/R3-001 of T3): the enrolment row stays locked by another request past the bounded wait →
    // the reset's 409 with its retry message; nothing else is read or written, rolled back, nothing logged, and the
    // user's outstanding proofs and steps are not revoked.
    [Theory]
    [InlineData(30006)]
    [InlineData(54)]
    public async Task Desactivar_EnrolmentRowBusy_EndToEnd_Returns409_AndWritesRevokesAndLogsNothing(int ora)
    {
        var db = Db([TestJwt.SuperAdminSisuId], superAdmin: 0, flag: 1);
        db.FailWith = sql => sql.EndsWith("FOR UPDATE WAIT 5", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(ora) : null;
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(new SuperAdminPerfilRepository(new AudRecFactory(db)));
        }));
        var client = app.CreateClient();
        var sesiones = app.Services.GetRequiredService<SegundoFactorSesiones>();
        var comprobante = sesiones.EmitirComprobanteSinSegundoFactor(Normal);
        var paso = sesiones.IniciarPaso(Normal, "ada@veolia.com", false);
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await PostAsync(client, Desactivar, new { sisuId = Normal }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var cuerpo = await response.Content.ReadAsStringAsync();
        Assert.Equal(SegundoFactorRepository.OcupadoMessage, JsonDocument.Parse(cuerpo).RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain("ORA-", cuerpo, StringComparison.Ordinal);
        Assert.Equal([SefaLockSql], db.Sqls);
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
        Assert.True(sesiones.ComprobanteValido(comprobante, Normal, dobleFactorRequerido: false));
        Assert.NotNull(sesiones.LeerPaso(paso));
    }

    // Already set: 200 with the "ya" message, only the locking reads ran, rolled back; a leftover pending enrolment of a
    // flag-0 user is not touched by a desactivar that changes nothing.
    [Theory]
    [InlineData(Activar, 1, YaActivoMessage)]
    [InlineData(Desactivar, 0, YaInactivoMessage)]
    public async Task AlreadySet_EndToEnd_Returns200_AndWritesNothing(string accion, int flag, string message)
    {
        var db = Db([TestJwt.SuperAdminSisuId], superAdmin: 0, flag: flag).Responder("FROM AUGE_SEGUNDOFACTOR", FilaSefa(Normal, 0m));
        var antesLog = factory.LogAccesoRepository.Registros.Count;

        var response = await PostAsync(Real(db), accion, new { sisuId = Normal }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(message, await MessageAsync(response));
        AssertSoloLecturas(db);
        Assert.Equal(antesLog, factory.LogAccesoRepository.Registros.Count);
    }

    [Theory]
    [InlineData(Activar)]
    [InlineData(Desactivar)]
    public async Task UnknownUser_EndToEnd_Returns404_AndWritesNothing(string accion)
    {
        var db = new AudRecConnection().Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", TestJwt.SuperAdminSisuId));

        var response = await PostAsync(Real(db), accion, new { sisuId = 987654 }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(NoEncontradoMessage, await MessageAsync(response));
        Assert.Contains(ObjetivoSql, db.Sqls);
        AssertSoloLecturas(db);
    }

    // Like restablecerSegundoFactor: the own account is refused before anything is read.
    [Theory]
    [InlineData(Activar)]
    [InlineData(Desactivar)]
    public async Task OwnAccount_EndToEnd_Returns400_AndNothingIsRead(string accion)
    {
        var db = Db([TestJwt.SuperAdminSisuId], superAdmin: 1, flag: 1);

        var response = await PostAsync(Real(db), accion, new { sisuId = TestJwt.SuperAdminSisuId }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(PropioMessage, await MessageAsync(response));
        Assert.Empty(db.Commands);
        Assert.Empty(db.TransactionEvents);
    }

    // A superadmin revoked meanwhile cannot act: decided on the locked set, before the target is read.
    [Theory]
    [InlineData(Activar)]
    [InlineData(Desactivar)]
    public async Task ActorRevokedMeanwhile_EndToEnd_Returns403_AndWritesNothing(string accion)
    {
        var db = Db([TestJwt.AdminSuperAdminSisuId], superAdmin: 0, flag: 0);

        var response = await PostAsync(Real(db), accion, new { sisuId = Normal }, TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, await MessageAsync(response));
        Assert.DoesNotContain(ObjetivoSql, db.Sqls);
        AssertSoloLecturas(db);
    }

    // ---------- R3-002: login proofs and steps issued before the change are revoked ----------

    [Fact]
    public async Task Activar_RevokesAFlagOffProofMintedBefore_LoginGets401_OtherUsersKeepTheirs()
    {
        var e = Entorno(new PerfilDobleFactor());
        var comprobante = await ComprobanteAsync(e, LoginConBandera.Ana);
        var ajeno = await ComprobanteAsync(e, AuthApiSmokeFactory.SuperAdminCorreo);

        var activar = await PostAsync(e.Client, Activar, new { sisuId = LoginConBandera.AnaId }, TestJwt.BuildModoSuperAdmin());
        Assert.Equal(HttpStatusCode.OK, activar.StatusCode);

        await AssertRequeridoAsync(await LoginAsync(e, LoginConBandera.Ana, comprobante));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, AuthApiSmokeFactory.SuperAdminCorreo, ajeno)).StatusCode);
    }

    // politica-clave-parametrizable T3c (L11 item 4): a pending forced-change token of the user (issued while the second factor
    // was off, so without a code) dies when the second factor is turned on: cambioClaveObligatorio answers 401
    // CAMBIO_CLAVE_VENCIDO; other users keep theirs.
    [Fact]
    public async Task Activar_RevokesThePendingPasswordChangeTokensOfThatUser_OtherUsersKeepTheirs()
    {
        using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(new PerfilDobleFactor());
        }));
        var client = app.CreateClient();
        var cambios = app.Services.GetRequiredService<CambioClaveSesiones>();
        var token = cambios.Emitir(LoginConBandera.AnaId);
        var ajeno = cambios.Emitir(LoginConBandera.BetoId);

        var activar = await PostAsync(client, Activar, new { sisuId = LoginConBandera.AnaId }, TestJwt.BuildModoSuperAdmin());
        Assert.Equal(HttpStatusCode.OK, activar.StatusCode);

        var nueva = TestPasswords.Compliant(18);
        var cambio = await client.PostAsJsonAsync("/api/v1/auth/cambioClaveObligatorio", new { cambioClaveToken = token, newPass = nueva, confirmPass = nueva });
        Assert.Equal(HttpStatusCode.Unauthorized, cambio.StatusCode);
        Assert.Equal("CAMBIO_CLAVE_VENCIDO", (await ReadJsonAsync(cambio)).GetProperty("codigo").GetString());
        Assert.Null(cambios.Leer(token));
        Assert.Equal(LoginConBandera.BetoId, cambios.Leer(ajeno));
    }

    // A refused or no-op request revokes nothing.
    [Fact]
    public async Task RefusedOrUnchangedActivar_KeepsTheProof()
    {
        var perfil = new PerfilDobleFactor { Resultado = new CambioDobleFactorResultado(CuentaSuperAdminResultado.SinCambio) };
        var e = Entorno(perfil);
        var comprobante = await ComprobanteAsync(e, LoginConBandera.Ana);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await PostAsync(e.Client, Activar, new { sisuId = LoginConBandera.AnaId }, TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await PostAsync(e.Client, Activar, new { sisuId = LoginConBandera.AnaId }, TestJwt.BuildModoSuperAdmin())).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(e, LoginConBandera.Ana, comprobante)).StatusCode);
    }

    [Fact]
    public async Task Desactivar_RevokesThePendingStepOfTheDeletedEnrolment()
    {
        var e = Entorno(new PerfilDobleFactor());
        var validar = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo = LoginConBandera.Beto, pass = LoginConBandera.Pass });
        var paso = (await ReadJsonAsync(validar)).GetProperty("segundoFactor").GetProperty("token").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await EstadoAsync(e, paso)).StatusCode);

        var desactivar = await PostAsync(e.Client, Desactivar, new { sisuId = LoginConBandera.BetoId }, TestJwt.BuildModoSuperAdmin());
        Assert.Equal(HttpStatusCode.OK, desactivar.StatusCode);

        var estado = await EstadoAsync(e, paso);
        Assert.Equal(HttpStatusCode.Unauthorized, estado.StatusCode);
        Assert.Equal("PASO_VENCIDO", (await ReadJsonAsync(estado)).GetProperty("codigo").GetString());
    }

    // ---------- helpers ----------

    private static AudRecConnection Db(long[] activos, int superAdmin, int flag)
        => new AudRecConnection()
            .Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", activos))
            .Responder("SELECT SISU_SUPERADMIN, SISU_DOBLEFACTOR", Tabla(["SISU_SUPERADMIN", "SISU_DOBLEFACTOR"], [(decimal)superAdmin, (decimal)flag]));

    private static DataTable FilaSefa(long sisuId, decimal estado)
        => Tabla(["SISU_ID", "SEFA_SECRETO", "SEFA_ESTADO", "SEFA_ULTIMO_PASO", "SEFA_INTENTOS_FALLIDOS", "SEFA_FECHA_ULTIMO_FALLO", "SEFA_BLOQUEADO_HASTA"],
            [(decimal)sisuId, "v1:c2VjcmV0bw==", estado, null, 0m, null, null]);

    private static void AssertSoloLecturas(AudRecConnection db)
    {
        Assert.All(db.Sqls, s => Assert.StartsWith("SELECT", s, StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    private HttpClient Cliente(PerfilDobleFactor perfil, SegundoFactorRepositorioMemoria? sf = null)
        => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(perfil);
            services.RemoveAll<ISegundoFactorRepository>();
            services.AddSingleton<ISegundoFactorRepository>(sf ?? new SegundoFactorRepositorioMemoria());
        })).CreateClient();

    private HttpClient Real(AudRecConnection db)
        => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(new SuperAdminPerfilRepository(new AudRecFactory(db)));
        })).CreateClient();

    private sealed record Contexto(HttpClient Client);

    private Contexto Entorno(PerfilDobleFactor perfil)
        => new(factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ILoginRepository>();
            services.AddSingleton<ILoginRepository>(new LoginConBandera());
            services.RemoveAll<ISegundoFactorRepository>();
            services.AddSingleton<ISegundoFactorRepository>(new SegundoFactorRepositorioMemoria());
            services.RemoveAll<ISuperAdminPerfilRepository>();
            services.AddSingleton<ISuperAdminPerfilRepository>(perfil);
        })).CreateClient());

    private static async Task<string> ComprobanteAsync(Contexto e, string correo)
    {
        var respuesta = await e.Client.PostAsJsonAsync("/api/v1/auth/validate-credentials", new { correo, pass = LoginConBandera.Pass });
        Assert.Equal(HttpStatusCode.OK, respuesta.StatusCode);
        var sf = (await ReadJsonAsync(respuesta)).GetProperty("segundoFactor");
        Assert.False(sf.GetProperty("requerido").GetBoolean());
        return sf.GetProperty("segundoFactorToken").GetString()!;
    }

    private static Task<HttpResponseMessage> LoginAsync(Contexto e, string correo, string comprobante)
        => e.Client.PostAsJsonAsync("/api/v1/auth/login", new { correo, pass = LoginConBandera.Pass, idSistema = 1, segundoFactorToken = comprobante });

    private static async Task<HttpResponseMessage> EstadoAsync(Contexto e, string paso)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/segundoFactor/estado");
        request.Headers.TryAddWithoutValidation("x-segundo-factor-token", paso);
        return await e.Client.SendAsync(request);
    }

    private static async Task AssertRequeridoAsync(HttpResponseMessage respuesta)
    {
        var texto = await respuesta.Content.ReadAsStringAsync();
        Assert.True(respuesta.StatusCode == HttpStatusCode.Unauthorized, $"expected 401, got {(int)respuesta.StatusCode}: {texto}");
        using var doc = JsonDocument.Parse(texto);
        Assert.Equal((SegundoFactorRequerido, "SEGUNDO_FACTOR_REQUERIDO"),
            (doc.RootElement.GetProperty("message").GetString(), doc.RootElement.GetProperty("codigo").GetString()));
        Assert.DoesNotContain("auth_token", texto);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string accion, object body, string token)
        => SendAsync(client, HttpMethod.Post, "/api/v1/auth/superadmin/" + accion, body, token);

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
        => (await ReadJsonAsync(response)).GetProperty("message").GetString();

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        return doc.RootElement.Clone();
    }

    private sealed class PerfilDobleFactor : ISuperAdminPerfilRepository
    {
        internal ConcurrentQueue<string> Calls { get; } = new();
        internal CambioDobleFactorResultado Resultado { get; set; } = new(CuentaSuperAdminResultado.Aplicado);
        internal IReadOnlyList<UsuarioPerfil> Usuarios { get; set; } = [];

        public Task<IReadOnlyList<UsuarioPerfil>> ListarUsuariosAsync(CancellationToken cancellationToken) => Task.FromResult(Usuarios);

        public Task<CambioDobleFactorResultado> CambiarDobleFactorAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"DobleFactor:{objetivoSisuId}:{activo}:{actorSisuId}");
            return Task.FromResult(Resultado);
        }

        public Task<CambioPerfilResultado> CambiarPerfilAsync(long objetivoSisuId, bool superAdmin, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<CuentaSuperAdminResultado> RestablecerClaveAsync(long objetivoSisuId, string nuevaClave, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<CuentaSuperAdminResultado> CambiarEstadoAsync(long objetivoSisuId, bool activo, long actorSisuId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    /// <summary>Login outcomes plus SISU_DOBLEFACTOR, as in the T2 tests: Ana and the superadmin 0, Beto 1.</summary>
    private sealed class LoginConBandera : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository
    {
        internal const string Ana = "ana@veolia.com";
        internal const long AnaId = TestJwt.AdminSisuId;
        internal const string Beto = "beto@veolia.com";
        internal const long BetoId = 202;
        internal static readonly string Pass = TestPasswords.Compliant();

        private static (long Id, bool DobleFactor) Usuario(string correo) => correo.Trim().ToLowerInvariant() switch
        {
            Beto => (BetoId, true),
            AuthApiSmokeFactory.SuperAdminCorreo => (TestJwt.SuperAdminSisuId, false),
            _ => (AnaId, false)
        };

        public Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
        {
            var (id, dobleFactor) = Usuario(correo);
            var validacion = pass == Pass
                ? new ValidacionCredencialesResult([new Dictionary<string, object> { ["SIST_ID"] = 1, ["SIST_NOMBRE"] = "Regulator" }], null, id, correo)
                : new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, id);
            return Task.FromResult(new ValidacionDobleFactorResult(validacion, dobleFactor));
        }

        public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion;

        public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
            => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;

        public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        {
            var (id, dobleFactor) = Usuario(correo);
            return Task.FromResult<object?>(new LoginRepositoryResult(LoginOutcomeKind.Success, "OK",
                new Dictionary<string, object?> { ["SISU_ID"] = id, ["SISU_NOMBRE"] = "Ana", ["SISU_CORREO"] = correo },
                new Dictionary<string, object> { ["SIST_ID"] = idSistema, ["SIST_NOMBRE"] = "Regulator" },
                "header.payload.signature", DobleFactorRequerido: dobleFactor));
        }

        public Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken) => throw new NotImplementedException();
    }
}
