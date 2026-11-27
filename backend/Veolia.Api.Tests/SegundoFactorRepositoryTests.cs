using System.Collections.Concurrent;
using System.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T3: SQL of the second-factor store against AUGE_SEGUNDOFACTOR /
/// AUGE_CODIGORECUPERACION (unqualified, TARIFICADOR synonyms of F3-T2-SEGUNDO_FACTOR.sql). Values only as
/// bind variables; every change in one transaction that first locks the user's row; codes deleted before
/// the row (FK_CORE_SEFA); audit rows in the same transaction. No real Oracle is involved.
/// </summary>
public sealed class SegundoFactorRepositoryTests
{
    private const string SelectSql = "SELECT SISU_ID, SEFA_SECRETO, SEFA_ESTADO, SEFA_ULTIMO_PASO, SEFA_INTENTOS_FALLIDOS, SEFA_FECHA_ULTIMO_FALLO, SEFA_BLOQUEADO_HASTA FROM AUGE_SEGUNDOFACTOR WHERE SISU_ID = :sisuId";
    private const string Secreto = "v1:c2VjcmV0by1jaWZyYWRvLWRlLXBydWViYQ==";
    private static readonly DateTime Fallo = new(2026, 11, 27, 8, 1, 0);
    private static readonly DateTime Hasta = new(2026, 11, 27, 8, 6, 0);

    [Fact]
    public async Task Leer_UnlockedRead_MapsTheRow()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_SEGUNDOFACTOR", Fila(1m, 37037037m, 3m, Fallo, Hasta));

        var fila = await Repositorio(db).LeerAsync(42, default);

        Assert.Equal(new SegundoFactorFila(42, Secreto, 1, 37037037, 3, Fallo, Hasta), fila);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal(SelectSql, sql);
        Assert.Equal(42L, Convert.ToInt64(binds["sisuId"]));
        Assert.Empty(db.TransactionEvents);
    }

    [Fact]
    public async Task Leer_NoRow_IsNull_NullColumnsMapToNull()
    {
        Assert.Null(await Repositorio(new AudRecConnection()).LeerAsync(42, default));

        var db = new AudRecConnection().Responder("FROM AUGE_SEGUNDOFACTOR", Fila(0m, null, 0m, null, null));
        Assert.Equal(new SegundoFactorFila(42, Secreto, 0, null, 0, null, null), await Repositorio(db).LeerAsync(42, default));
    }

    [Fact]
    public async Task EnTransaccion_LocksTheRowFirst_PassesIt_AndCommits()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_SEGUNDOFACTOR", Fila(1m, 5m, 0m, null, null));
        SegundoFactorFila? leida = null;

        var resultado = await Repositorio(db).EnTransaccionAsync(42, (_, fila) => { leida = fila; return Task.FromResult("ok"); }, default);

        Assert.Equal("ok", resultado);
        Assert.Equal(new SegundoFactorFila(42, Secreto, 1, 5, 0, null, null), leida);
        Assert.Equal(SelectSql + " FOR UPDATE", Assert.Single(db.Commands).Sql);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
    }

    [Fact]
    public async Task EnTransaccion_OperationThrows_RollsBack()
    {
        var db = new AudRecConnection();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Repositorio(db).EnTransaccionAsync<int>(42, async (u, _) =>
        {
            await u.InsertarPendienteAsync(Secreto);
            throw new InvalidOperationException("x");
        }, default));

        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task InsertarPendiente_And_ReemplazarPendiente_BindTheEncryptedSecret()
    {
        var db = new AudRecConnection();

        await Repositorio(db).EnTransaccionAsync(42, async (u, _) =>
        {
            await u.InsertarPendienteAsync(Secreto);
            await u.ReemplazarPendienteAsync(Secreto);
            return 0;
        }, default);

        Assert.Equal(
            [
                "INSERT INTO AUGE_SEGUNDOFACTOR (SISU_ID, SEFA_SECRETO, SEFA_ESTADO, SEFA_FECHA_ALTA, SEFA_INTENTOS_FALLIDOS) VALUES (:sisuId, :secreto, 0, SYSTIMESTAMP, 0)",
                "UPDATE AUGE_SEGUNDOFACTOR SET SEFA_SECRETO = :secreto, SEFA_FECHA_ALTA = SYSTIMESTAMP, SEFA_ULTIMO_PASO = NULL WHERE SISU_ID = :sisuId AND SEFA_ESTADO = 0"
            ],
            db.Sqls.Skip(1));
        Assert.All(db.Commands.Skip(1), c =>
        {
            Assert.Equal((42L, Secreto), (Convert.ToInt64(c.Binds["sisuId"]), (string)c.Binds["secreto"]!));
            Assert.DoesNotContain(Secreto, c.Sql, StringComparison.Ordinal);
        });
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    [Fact]
    public async Task Activar_Acierto_Fallo_UpdateTheLockedRow()
    {
        var db = new AudRecConnection();

        await Repositorio(db).EnTransaccionAsync(42, async (u, _) =>
        {
            await u.ActivarAsync(37037037);
            await u.RegistrarAciertoAsync(37037038);
            await u.RegistrarAciertoAsync(null);
            await u.RegistrarFalloAsync(5, Fallo, Hasta);
            await u.RegistrarFalloAsync(1, Fallo, null);
            return 0;
        }, default);

        var c = db.Commands.Skip(1).ToList();
        Assert.Equal("UPDATE AUGE_SEGUNDOFACTOR SET SEFA_ESTADO = 1, SEFA_FECHA_CONFIRMACION = SYSTIMESTAMP, SEFA_ULTIMO_PASO = :paso, SEFA_INTENTOS_FALLIDOS = 0, SEFA_FECHA_ULTIMO_FALLO = NULL, SEFA_BLOQUEADO_HASTA = NULL WHERE SISU_ID = :sisuId AND SEFA_ESTADO = 0", c[0].Sql);
        Assert.Equal((37037037L, 42L), (Convert.ToInt64(c[0].Binds["paso"]), Convert.ToInt64(c[0].Binds["sisuId"])));
        Assert.Equal("UPDATE AUGE_SEGUNDOFACTOR SET SEFA_ULTIMO_PASO = :paso, SEFA_INTENTOS_FALLIDOS = 0, SEFA_FECHA_ULTIMO_FALLO = NULL, SEFA_BLOQUEADO_HASTA = NULL WHERE SISU_ID = :sisuId", c[1].Sql);
        Assert.Equal(37037038L, Convert.ToInt64(c[1].Binds["paso"]));
        Assert.Equal("UPDATE AUGE_SEGUNDOFACTOR SET SEFA_INTENTOS_FALLIDOS = 0, SEFA_FECHA_ULTIMO_FALLO = NULL, SEFA_BLOQUEADO_HASTA = NULL WHERE SISU_ID = :sisuId", c[2].Sql);
        Assert.False(c[2].Binds.ContainsKey("paso"));
        const string falloSql = "UPDATE AUGE_SEGUNDOFACTOR SET SEFA_INTENTOS_FALLIDOS = :intentos, SEFA_FECHA_ULTIMO_FALLO = :fechaFallo, SEFA_BLOQUEADO_HASTA = :bloqueadoHasta WHERE SISU_ID = :sisuId";
        Assert.Equal([falloSql, falloSql], [c[3].Sql, c[4].Sql]);
        Assert.Equal((5, Fallo, (object?)Hasta), (Convert.ToInt32(c[3].Binds["intentos"]), Convert.ToDateTime(c[3].Binds["fechaFallo"]), c[3].Binds["bloqueadoHasta"]));
        Assert.Null(c[4].Binds["bloqueadoHasta"]);
        Assert.All(c, x => Assert.Equal(42L, Convert.ToInt64(x.Binds["sisuId"])));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
    }

    [Fact]
    public async Task Codigos_Read_MarkUsed_Replace_InTheTransaction()
    {
        var db = new AudRecConnection().Responder("FROM AUGE_CODIGORECUPERACION",
            AudRecConnection.Tabla(["CORE_ID", "CORE_HASH", "CORE_USADO"], [11m, "$2a$10$h1", 0m], [12m, "$2a$10$h2", 1m]));
        IReadOnlyList<CodigoRecuperacionFila>? codigos = null;

        await Repositorio(db).EnTransaccionAsync(42, async (u, _) =>
        {
            codigos = await u.LeerCodigosAsync();
            await u.MarcarCodigoUsadoAsync(11);
            await u.ReemplazarCodigosAsync(["$2a$10$n1", "$2a$10$n2"]);
            return 0;
        }, default);

        Assert.Equal([new CodigoRecuperacionFila(11, "$2a$10$h1", false), new CodigoRecuperacionFila(12, "$2a$10$h2", true)], codigos);
        var c = db.Commands.Skip(1).ToList();
        Assert.Equal("SELECT CORE_ID, CORE_HASH, CORE_USADO FROM AUGE_CODIGORECUPERACION WHERE SISU_ID = :sisuId ORDER BY CORE_ID", c[0].Sql);
        Assert.Equal("UPDATE AUGE_CODIGORECUPERACION SET CORE_USADO = 1, CORE_FECHA_USO = SYSTIMESTAMP WHERE CORE_ID = :id AND SISU_ID = :sisuId AND CORE_USADO = 0", c[1].Sql);
        Assert.Equal((11L, 42L), (Convert.ToInt64(c[1].Binds["id"]), Convert.ToInt64(c[1].Binds["sisuId"])));
        Assert.Equal("DELETE FROM AUGE_CODIGORECUPERACION WHERE SISU_ID = :sisuId", c[2].Sql);
        const string insertSql = "INSERT INTO AUGE_CODIGORECUPERACION (CORE_ID, SISU_ID, CORE_HASH, CORE_USADO, CORE_FECHA_CREACION) VALUES (SAUGE_CODIGORECUPERACION.NEXTVAL, :sisuId, :hash, 0, SYSTIMESTAMP)";
        Assert.Equal([insertSql, insertSql], c.Skip(3).Select(x => x.Sql));
        Assert.Equal(["$2a$10$n1", "$2a$10$n2"], c.Skip(3).Select(x => (string)x.Binds["hash"]!));
        Assert.All(c, x => Assert.Equal(42L, Convert.ToInt64(x.Binds["sisuId"])));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
    }

    [Fact]
    public async Task Eliminar_DeletesCodesThenRow_AndAuditsInTheSameTransaction()
    {
        var db = new AudRecConnection();
        var registro = new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, 7, 42, "Doble factor", "Activo", "Sin enrolar");

        await Repositorio(db).EnTransaccionAsync(42, async (u, _) =>
        {
            await u.EliminarAsync();
            await u.AuditarAsync(registro);
            return 0;
        }, default);

        Assert.Equal(
            ["DELETE FROM AUGE_CODIGORECUPERACION WHERE SISU_ID = :sisuId", "DELETE FROM AUGE_SEGUNDOFACTOR WHERE SISU_ID = :sisuId"],
            db.Sqls.Skip(1).Take(2));
        Assert.StartsWith("INSERT INTO AUGE_AUDITORIA", db.Commands[3].Sql, StringComparison.Ordinal);
        Assert.Equal(registro, Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, t => Assert.NotNull(t));
    }

    // Two first enrolments race on the missing row: the loser's INSERT hits ORA-00001; the whole operation is
    // rolled back and run once more in a new transaction, where the row is found and locked.
    [Fact]
    public async Task EnTransaccion_ConcurrentFirstInsert_Ora00001_RetriesOnceInANewTransaction()
    {
        var inserts = 0;
        var db = new AudRecConnection
        {
            FailWith = sql => sql.StartsWith("INSERT INTO AUGE_SEGUNDOFACTOR", StringComparison.Ordinal) && inserts++ == 0 ? SuperAdminRepositoryFailClosedTests.MakeOra(1) : null
        }.Responder("FROM AUGE_SEGUNDOFACTOR", new DataTable(), Fila(0m, null, 0m, null, null));
        var filas = new List<SegundoFactorFila?>();

        await Repositorio(db).EnTransaccionAsync(42, async (u, fila) =>
        {
            filas.Add(fila);
            if (fila is null)
            {
                await u.InsertarPendienteAsync(Secreto);
            }
            else
            {
                await u.ReemplazarPendienteAsync(Secreto);
            }

            return 0;
        }, default);

        Assert.Equal([null, new SegundoFactorFila(42, Secreto, 0, null, 0, null, null)], filas);
        Assert.Equal(["begin", "rollback", "begin", "commit"], db.TransactionEvents);
    }

    [Fact]
    public async Task EnTransaccion_Ora00001Twice_Propagates()
    {
        var db = new AudRecConnection { FailWith = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(1) : null };

        await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(() =>
            Repositorio(db).EnTransaccionAsync(42, async (u, _) => { await u.InsertarPendienteAsync(Secreto); return 0; }, default));

        Assert.Equal(["begin", "rollback", "begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task MissingTables_Ora00942_WarnsOncePerLatch_NamingTheScript_AndPropagates()
    {
        var logger = new ListaLogger();
        var latch = new OnceWarningLatch();
        var db = new AudRecConnection { FailWith = _ => SuperAdminRepositoryFailClosedTests.MakeOra(942) };
        var repositorio = new SegundoFactorRepository(new AudRecFactory(db), logger, latch);

        await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(() => repositorio.LeerAsync(42, default));
        await Assert.ThrowsAsync<Oracle.ManagedDataAccess.Client.OracleException>(() => repositorio.EnTransaccionAsync(42, (_, _) => Task.FromResult(0), default));

        var aviso = Assert.Single(logger.Entradas);
        Assert.Equal(LogLevel.Warning, aviso.Level);
        Assert.Contains("F3-T2-SEGUNDO_FACTOR.sql", aviso.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AuthModule_RegistersTheCore_KeyFromConfiguration()
    {
        using var provider = Proveedor(new Dictionary<string, string?> { [SegundoFactorClave.ConfigurationKey] = SegundoFactorTestHost.ClaveBase64 });
        using var scope = provider.CreateScope();

        Assert.IsType<SegundoFactorService>(scope.ServiceProvider.GetRequiredService<ISegundoFactorService>());
        Assert.IsType<SegundoFactorRepository>(scope.ServiceProvider.GetRequiredService<ISegundoFactorRepository>());
        var cifrado = scope.ServiceProvider.GetRequiredService<SegundoFactorCifrado>();
        Assert.Equal([1, 2, 3], new SegundoFactorCifrado(SegundoFactorTestHost.Clave).Descifrar(cifrado.Cifrar([1, 2, 3], 9), 9));
    }

    [Fact]
    public void AuthModule_InvalidLockoutOptions_FailOnResolve()
    {
        using var provider = Proveedor(new Dictionary<string, string?>
        {
            [SegundoFactorClave.ConfigurationKey] = SegundoFactorTestHost.ClaveBase64,
            ["SegundoFactor:IntentosMaximos"] = "0"
        });
        using var scope = provider.CreateScope();

        Assert.ThrowsAny<Microsoft.Extensions.Options.OptionsValidationException>(() => scope.ServiceProvider.GetRequiredService<ISegundoFactorService>());
    }

    // F3-T2-SEGUNDO_FACTOR.sql header: LOAC_EVENTO VARCHAR2(30), LOAC_MOTIVO VARCHAR2(40); F5 audit types with labels.
    [Fact]
    public void LogAndAuditNames_MatchTheScriptHeader_FitTheColumns_AndHaveLabels()
    {
        Assert.Equal(
            ["SEGUNDO_FACTOR", "SEGUNDO_FACTOR_ACTIVADO", "SEGUNDO_FACTOR_DESACTIVADO", "SEGUNDO_FACTOR_RESTABLECIDO", "CODIGOS_REGENERADOS", "CODIGO_RECUPERACION", "BLOQUEO_SEGUNDO_FACTOR"],
            Veolia.Api.Modules.Auth.LogAcceso.LogAccesoEventos.SegundoFactorTodos);
        Assert.All(Veolia.Api.Modules.Auth.LogAcceso.LogAccesoEventos.SegundoFactorTodos, e => Assert.True(e.Length <= 30));
        // T4 (doble-factor): the log filter accepts LOGIN, LOGOUT and every F3 event.
        Assert.Equal(["LOGIN", "LOGOUT", .. Veolia.Api.Modules.Auth.LogAcceso.LogAccesoEventos.SegundoFactorTodos], Veolia.Api.Modules.Auth.LogAcceso.LogAccesoEventos.Todos);

        Assert.Equal(
            [("SEGUNDO_FACTOR_INVALIDO", "Segundo factor inválido"), ("CODIGO_RECUPERACION_INVALIDO", "Código de recuperación inválido"), ("SEGUNDO_FACTOR_BLOQUEADO", "Segundo factor bloqueado por intentos")],
            new[] { Veolia.Api.Modules.Auth.LogAcceso.LogAccesoMotivos.SegundoFactorInvalido, Veolia.Api.Modules.Auth.LogAcceso.LogAccesoMotivos.CodigoRecuperacionInvalido, Veolia.Api.Modules.Auth.LogAcceso.LogAccesoMotivos.SegundoFactorBloqueado }
                .Select(m => (m, Veolia.Api.Modules.Auth.LogAcceso.LogAccesoMotivos.Etiqueta(m)!)));

        Assert.Equal(
            [("SEGUNDO_FACTOR_ACTIVADO", "Doble factor activado"), ("SEGUNDO_FACTOR_RESTABLECIDO", "Doble factor restablecido"), ("CODIGOS_REGENERADOS", "Códigos de recuperación regenerados")],
            new[] { AuditoriaTipos.SegundoFactorActivado, AuditoriaTipos.SegundoFactorRestablecido, AuditoriaTipos.CodigosRegenerados }.Select(t => (t, AuditoriaTipos.Etiqueta(t))));
        Assert.Contains(AuditoriaTipos.CodigosRegenerados, AuditoriaTipos.Todos);
    }

    private static ServiceProvider Proveedor(Dictionary<string, string?> valores)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(valores).Build());
        services.AddSingleton<IOracleConnectionFactory>(new AudRecFactory(new AudRecConnection()));
        services.AddAuthModule();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private static SegundoFactorRepository Repositorio(AudRecConnection db) => new(new AudRecFactory(db), new ListaLogger(), new OnceWarningLatch());

    private static DataTable Fila(decimal estado, decimal? paso, decimal intentos, DateTime? fallo, DateTime? hasta)
    {
        var table = new DataTable();
        table.Columns.Add("SISU_ID", typeof(decimal));
        table.Columns.Add("SEFA_SECRETO", typeof(string));
        table.Columns.Add("SEFA_ESTADO", typeof(decimal));
        table.Columns.Add("SEFA_ULTIMO_PASO", typeof(decimal));
        table.Columns.Add("SEFA_INTENTOS_FALLIDOS", typeof(decimal));
        table.Columns.Add("SEFA_FECHA_ULTIMO_FALLO", typeof(DateTime));
        table.Columns.Add("SEFA_BLOQUEADO_HASTA", typeof(DateTime));
        table.Rows.Add(42m, Secreto, estado, (object?)paso ?? DBNull.Value, intentos, (object?)fallo ?? DBNull.Value, (object?)hasta ?? DBNull.Value);
        return table;
    }

    private sealed class ListaLogger : ILogger<SegundoFactorRepository>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entradas { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entradas.Enqueue((logLevel, formatter(state, exception)));
    }
}
