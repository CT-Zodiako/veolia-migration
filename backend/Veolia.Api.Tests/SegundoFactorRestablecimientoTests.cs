using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.SuperAdmin;
using static Veolia.Api.Tests.AudRecConnection;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T5 (S7): the service and repository side of the admin / superadmin reset and of the
/// state list. The own account is refused before any transaction; the account rule runs on the locked rows of the
/// same transaction as the delete (SuperAdminProteccion for Usuarios, the T8b superadmin-account rule for
/// Superadministradores); the state list reads state and activation date only, never the secret.
/// </summary>
public sealed class SegundoFactorRestablecimientoTests
{
    private const long Usuario = 42;
    private const long Admin = 7;
    private static readonly DateTime Confirmacion = new(2026, 11, 20, 14, 5, 0);

    private readonly SegundoFactorRepositorioMemoria db = new();
    private readonly SegundoFactorService servicio;

    public SegundoFactorRestablecimientoTests()
        => servicio = new SegundoFactorService(db, new SegundoFactorCifrado(SegundoFactorTestHost.Clave), new SegundoFactorReloj(new DateTime(2026, 11, 27, 8, 0, 0)),
            Options.Create(new SegundoFactorOpciones()));

    // ---------- Service ----------

    [Fact]
    public async Task PorAdministrador_OwnAccount_IsRefused_WithoutOpeningATransaction()
    {
        db.Filas[Admin] = Fila(Admin, 1);

        Assert.IsType<R.MismaCuenta>(await servicio.RestablecerPorAdministradorAsync(Admin, Admin, default));

        Assert.Equal(0, db.Transacciones);
        Assert.True(db.Filas.ContainsKey(Admin));
        Assert.Empty(db.Auditorias);
    }

    [Fact]
    public async Task PorAdministrador_ChecksTheProtectionInTheTransaction_ThenResets()
    {
        db.Filas[Usuario] = Fila(Usuario, 1);

        Assert.IsType<R.Restablecido>(await servicio.RestablecerPorAdministradorAsync(Usuario, Admin, default));

        Assert.Equal([$"Proteccion:{Usuario}"], db.Comprobaciones);
        Assert.False(db.Filas.ContainsKey(Usuario));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, Admin, Usuario, "Doble factor", "Activo", "Sin enrolar"), Assert.Single(db.Auditorias));
    }

    [Fact]
    public async Task PorAdministrador_SuperAdminTarget_ThrowsTheProtection_AndRollsBack()
    {
        db.Filas[TestJwt.SuperAdminSisuId] = Fila(TestJwt.SuperAdminSisuId, 1);

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() => servicio.RestablecerPorAdministradorAsync(TestJwt.SuperAdminSisuId, Admin, default));

        Assert.True(db.Filas.ContainsKey(TestJwt.SuperAdminSisuId));
        Assert.Empty(db.Auditorias);
    }

    [Fact]
    public async Task PorAdministrador_WithoutRow_IsSinEnrolamiento_AfterTheProtection()
    {
        Assert.IsType<R.SinEnrolamiento>(await servicio.RestablecerPorAdministradorAsync(Usuario, Admin, default));

        Assert.Equal([$"Proteccion:{Usuario}"], db.Comprobaciones);
        Assert.Empty(db.Auditorias);
    }

    [Fact]
    public async Task SuperAdmin_OwnAccount_IsRefused_WithoutOpeningATransaction()
    {
        Assert.IsType<R.MismaCuenta>(await servicio.RestablecerSuperAdminAsync(TestJwt.SuperAdminSisuId, TestJwt.SuperAdminSisuId, default));

        Assert.Equal(0, db.Transacciones);
    }

    [Theory]
    [InlineData(CuentaSuperAdminResultado.ObjetivoNoSuperAdmin)]
    [InlineData(CuentaSuperAdminResultado.UsuarioNoEncontrado)]
    [InlineData(CuentaSuperAdminResultado.ActorNoSuperAdmin)]
    public async Task SuperAdmin_AccountRuleRefuses_NothingIsDeleted(CuentaSuperAdminResultado motivo)
    {
        db.Filas[Usuario] = Fila(Usuario, 1);
        db.CuentaSuperAdmin = (_, _) => motivo;

        Assert.Equal(new R.CuentaRechazada(motivo), await servicio.RestablecerSuperAdminAsync(Usuario, TestJwt.SuperAdminSisuId, default));

        Assert.True(db.Filas.ContainsKey(Usuario));
        Assert.Empty(db.Auditorias);
    }

    [Fact]
    public async Task SuperAdmin_OtherSuperAdminAccount_IsReset_WithTheActor()
    {
        db.Filas[TestJwt.AdminSuperAdminSisuId] = Fila(TestJwt.AdminSuperAdminSisuId, 0);

        Assert.IsType<R.Restablecido>(await servicio.RestablecerSuperAdminAsync(TestJwt.AdminSuperAdminSisuId, TestJwt.SuperAdminSisuId, default));

        Assert.Equal([$"CuentaSuperAdmin:{TestJwt.AdminSuperAdminSisuId}:{TestJwt.SuperAdminSisuId}"], db.Comprobaciones);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, TestJwt.SuperAdminSisuId, TestJwt.AdminSuperAdminSisuId, "Doble factor", "Pendiente", "Sin enrolar"),
            Assert.Single(db.Auditorias));
    }

    // PRESERVE: the core reset (T3) keeps its behaviour and performs no account check.
    [Fact]
    public async Task CoreReset_IsUnchanged_AndChecksNoAccountRule()
    {
        db.Filas[Usuario] = Fila(Usuario, 1);

        Assert.IsType<R.Restablecido>(await servicio.RestablecerAsync(Usuario, Admin, default));

        Assert.Empty(db.Comprobaciones);
        Assert.Single(db.Auditorias);
    }

    [Fact]
    public async Task ListarEstados_ReturnsTheRepositoryStates()
    {
        db.Filas[Usuario] = Fila(Usuario, 1);
        db.ActivoDesde[Usuario] = Confirmacion;
        db.Filas[Admin] = Fila(Admin, 0);

        Assert.Equal(
            [new EstadoSegundoFactorUsuario(Admin, EstadoSegundoFactor.Pendiente, null), new EstadoSegundoFactorUsuario(Usuario, EstadoSegundoFactor.Activo, Confirmacion)],
            await servicio.ListarEstadosAsync(default));
    }

    // ---------- Repository SQL ----------

    [Fact]
    public async Task Repository_ListarEstados_ReadsStateAndConfirmationDate_Unlocked_NeverTheSecret()
    {
        var conexion = new AudRecConnection().Responder("FROM AUGE_SEGUNDOFACTOR",
            Tabla(["SISU_ID", "SEFA_ESTADO", "SEFA_FECHA_CONFIRMACION"], [42m, 1m, Confirmacion], [43m, 0m, null]));

        var estados = await Repositorio(conexion).ListarEstadosAsync(default);

        Assert.Equal(
            [new EstadoSegundoFactorUsuario(42, EstadoSegundoFactor.Activo, Confirmacion), new EstadoSegundoFactorUsuario(43, EstadoSegundoFactor.Pendiente, null)],
            estados);
        var (sql, binds) = Assert.Single(conexion.Commands);
        Assert.Equal("SELECT SISU_ID, SEFA_ESTADO, SEFA_FECHA_CONFIRMACION FROM AUGE_SEGUNDOFACTOR", sql);
        Assert.Empty(binds);
        Assert.DoesNotContain("SEFA_SECRETO", sql, StringComparison.Ordinal);
        Assert.Empty(conexion.TransactionEvents);
    }

    [Fact]
    public async Task Repository_ListarEstados_MissingTable_WarnsAndPropagates()
    {
        var conexion = new AudRecConnection { FailWith = _ => SuperAdminRepositoryFailClosedTests.MakeOra(942) };

        await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(() => Repositorio(conexion).ListarEstadosAsync(default));
    }

    [Fact]
    public async Task Repository_ExigirPermisoSobreObjetivo_LocksTheTargetInTheTransaction_AndThrowsForAProtectedTarget()
    {
        var conexion = new AudRecConnection().Responder("SELECT SISU_SUPERADMIN FROM AUGE_SISUSUARIO", Tabla(["SISU_SUPERADMIN"], [1m]));

        await Assert.ThrowsAsync<SuperAdminProtegidoException>(() => Repositorio(conexion).EnTransaccionAsync(42, async (u, _) =>
        {
            await u.ExigirPermisoSobreObjetivoAsync();
            return 0;
        }, default));

        // superadmin-multisistema T2 (S3): a superadmin target is refused whoever the caller is; the caller is not read.
        var c = conexion.Commands.Skip(1).ToList();
        Assert.Equal([SuperAdminProteccion.ObjetivoSql], c.Select(x => x.Sql));
        Assert.Equal(42L, Convert.ToInt64(c[0].Binds["objetivo"]));
        Assert.Equal(["begin", "rollback"], conexion.TransactionEvents);
        Assert.All(conexion.CommandTransactions, t => Assert.NotNull(t));
    }

    [Fact]
    public async Task Repository_ExigirCuentaSuperAdmin_LocksActiveSuperAdminsThenTarget()
    {
        var conexion = new AudRecConnection()
            .Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", TestJwt.SuperAdminSisuId))
            .Responder("SELECT SISU_ESTADO, SISU_SUPERADMIN", Tabla(["SISU_ESTADO", "SISU_SUPERADMIN"], [1m, 0m]));

        var rechazo = await Repositorio(conexion).EnTransaccionAsync(42, (u, _) => u.ExigirCuentaSuperAdminAsync(TestJwt.SuperAdminSisuId), default);

        Assert.Equal(CuentaSuperAdminResultado.ObjetivoNoSuperAdmin, rechazo);
        var c = conexion.Commands.Skip(1).ToList();
        Assert.Equal([SuperAdminBloqueo.BloquearActivosSql, "SELECT SISU_ESTADO, SISU_SUPERADMIN FROM AUGE_SISUSUARIO WHERE SISU_ID = :id FOR UPDATE"], c.Select(x => x.Sql));
        Assert.Equal(42L, Convert.ToInt64(c[1].Binds["id"]));
    }

    [Fact]
    public async Task Repository_ExigirCuentaSuperAdmin_ActorNotAnActiveSuperAdmin_StopsBeforeTheTarget()
    {
        var conexion = new AudRecConnection().Responder("SISU_SUPERADMIN = 1 AND SISU_ESTADO = 1 FOR UPDATE", Ids("SISU_ID", 515));

        var rechazo = await Repositorio(conexion).EnTransaccionAsync(42, (u, _) => u.ExigirCuentaSuperAdminAsync(TestJwt.SuperAdminSisuId), default);

        Assert.Equal(CuentaSuperAdminResultado.ActorNoSuperAdmin, rechazo);
        Assert.DoesNotContain(conexion.Sqls, s => s.Contains("SELECT SISU_ESTADO, SISU_SUPERADMIN", StringComparison.Ordinal));
    }

    private static SegundoFactorFila Fila(long sisuId, int estado) => new(sisuId, "v1:secreto", estado, null, 0, null, null);

    private static SegundoFactorRepository Repositorio(AudRecConnection conexion)
        => new(new AudRecFactory(conexion), NullLogger<SegundoFactorRepository>.Instance, new OnceWarningLatch());
}
