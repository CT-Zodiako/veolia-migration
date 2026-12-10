using System.Collections.Concurrent;
using System.Data;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Exceptions;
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
        // T3b: the row lock waits at most 5 s (bcrypt may run under a concurrent holder's lock).
        Assert.Equal(SelectSql + " FOR UPDATE WAIT 5", Assert.Single(db.Commands).Sql);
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

    // Two first enrolments race on the missing row: the loser's INSERT hits ORA-00001 on PK_AUGE_SEGUNDOFACTOR; the whole
    // operation is rolled back and run once more in a new transaction, where the row is found and locked.
    [Fact]
    public async Task EnTransaccion_ConcurrentFirstInsert_Ora00001_RetriesOnceInANewTransaction()
    {
        var inserts = 0;
        var db = new AudRecConnection
        {
            FailWith = sql => sql.StartsWith("INSERT INTO AUGE_SEGUNDOFACTOR", StringComparison.Ordinal) && inserts++ == 0 ? OraClaveUnica("VEOLIA_SEG.PK_AUGE_SEGUNDOFACTOR") : null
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
        var db = new AudRecConnection { FailWith = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? OraClaveUnica("VEOLIA_SEG.PK_AUGE_SEGUNDOFACTOR") : null };

        await Assert.ThrowsAsync<OracleException>(() =>
            Repositorio(db).EnTransaccionAsync(42, async (u, _) => { await u.InsertarPendienteAsync(Secreto); return 0; }, default));

        Assert.Equal(["begin", "rollback", "begin", "rollback"], db.TransactionEvents);
    }

    // T3b (L11): only the first-insert race on AUGE_SEGUNDOFACTOR is retried; any other unique violation (another
    // constraint, no constraint name, or the enrolment PK when the row already existed) propagates after one rollback.
    [Theory]
    [InlineData("VEOLIA_SEG.PK_AUGE_CODIGORECUPERACION")]
    [InlineData("VEOLIA_SEG.UQ_OTRA_RESTRICCION")]
    [InlineData("VEOLIA_SEG.PK_AUGE_SEGUNDOFACTOR_HIST")]
    [InlineData(null)]
    public async Task EnTransaccion_Ora00001_OnAnotherConstraint_PropagatesWithoutRetry(string? restriccion)
    {
        var error = restriccion is null ? SuperAdminRepositoryFailClosedTests.MakeOra(1) : OraClaveUnica(restriccion);
        var db = new AudRecConnection { FailWith = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? error : null };
        var ejecuciones = 0;

        var lanzada = await Assert.ThrowsAsync<OracleException>(() => Repositorio(db).EnTransaccionAsync(42, async (u, fila) =>
        {
            ejecuciones++;
            await u.InsertarPendienteAsync(Secreto);
            await u.ReemplazarCodigosAsync(["$2a$10$n1"]);
            return 0;
        }, default));

        Assert.Same(error, lanzada);
        Assert.Equal(1, ejecuciones);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task EnTransaccion_Ora00001_OnTheEnrolmentPk_WhenTheRowWasLocked_PropagatesWithoutRetry()
    {
        var error = OraClaveUnica("VEOLIA_SEG.PK_AUGE_SEGUNDOFACTOR");
        var db = new AudRecConnection { FailWith = sql => sql.StartsWith("INSERT INTO AUGE_SEGUNDOFACTOR", StringComparison.Ordinal) ? error : null }
            .Responder("FROM AUGE_SEGUNDOFACTOR", Fila(0m, null, 0m, null, null), Fila(0m, null, 0m, null, null));

        Assert.Same(error, await Assert.ThrowsAsync<OracleException>(() =>
            Repositorio(db).EnTransaccionAsync(42, async (u, _) => { await u.InsertarPendienteAsync(Secreto); return 0; }, default)));

        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    public const string OcupadoMessage = "Otra operación del doble factor de este usuario está en curso. Intente de nuevo en unos segundos.";

    // T3b (L11, L12): another request holds the user's row longer than the bounded wait (ORA-30006, or ORA-00054):
    // a clear, retryable conflict instead of an unbounded wait or a raw Oracle error; nothing runs, nothing is retried.
    [Theory]
    [InlineData(30006)]
    [InlineData(54)]
    public async Task EnTransaccion_RowLockWaitExpires_IsAClearRetryableConflict(int numero)
    {
        var logger = new ListaLogger();
        var db = new AudRecConnection { FailWith = sql => sql.EndsWith("FOR UPDATE WAIT 5", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(numero) : null };
        var ejecutada = false;

        var error = await Assert.ThrowsAsync<ConflictException>(() => new SegundoFactorRepository(new AudRecFactory(db), logger, new OnceWarningLatch())
            .EnTransaccionAsync(42, (_, _) => { ejecutada = true; return Task.FromResult(0); }, default));

        Assert.Equal(OcupadoMessage, error.Message);
        Assert.False(ejecutada);
        Assert.Equal(SelectSql + " FOR UPDATE WAIT 5", Assert.Single(db.Commands).Sql);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
        var aviso = Assert.Single(logger.Entradas);
        Assert.Equal(LogLevel.Warning, aviso.Level);
        Assert.Contains($"ORA-{numero:00000}", aviso.Message, StringComparison.Ordinal);
        Assert.Contains("42", aviso.Message, StringComparison.Ordinal);
    }

    // PRESERVE: an Oracle error other than the lock wait on the lock statement still propagates unchanged.
    [Fact]
    public async Task EnTransaccion_OtherOracleErrorOnTheLock_Propagates()
    {
        var error = SuperAdminRepositoryFailClosedTests.MakeOra(3113);
        var db = new AudRecConnection { FailWith = sql => sql.EndsWith("FOR UPDATE WAIT 5", StringComparison.Ordinal) ? error : null };

        Assert.Same(error, await Assert.ThrowsAsync<OracleException>(() => Repositorio(db).EnTransaccionAsync(42, (_, _) => Task.FromResult(0), default)));
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // T3b (L12): marking a recovery code used must change exactly that row; otherwise the whole operation is rolled back,
    // so a code is never accepted without being spent.
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task MarcarCodigoUsado_RowNotChanged_FailsAndRollsBack(int filas)
    {
        var db = new AudRecConnection
        {
            FilasAfectadas = (sql, _) => sql.StartsWith("UPDATE AUGE_CODIGORECUPERACION", StringComparison.Ordinal) ? filas : 1
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Repositorio(db).EnTransaccionAsync(42, async (u, _) =>
        {
            await u.MarcarCodigoUsadoAsync(11);
            await u.RegistrarAciertoAsync(null);
            return 0;
        }, default));

        Assert.Equal($"The recovery code 11 of SISU_ID 42 was not marked as used ({filas} rows changed); the operation is rolled back.", error.Message);
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("UPDATE AUGE_SEGUNDOFACTOR", StringComparison.Ordinal));
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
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

    // T3b (L11): a bad lockout configuration stops the API at startup, not at the first second-factor request.
    [Theory]
    [InlineData("IntentosMaximos", "0")]
    [InlineData("VentanaIntentosMinutos", "0")]
    [InlineData("BloqueoMinutos", "-1")]
    public void Startup_InvalidLockoutOptions_FailsWithTheValidationMessage(string opcion, string valor)
    {
        using var factory = new OpcionesFactory(new Dictionary<string, string> { ["SegundoFactor:" + opcion] = valor });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        var validacion = Buscar<Microsoft.Extensions.Options.OptionsValidationException>(exception);
        Assert.NotNull(validacion);
        Assert.Equal(typeof(SegundoFactorOpciones), validacion!.OptionsType);
        Assert.Contains("SegundoFactor:IntentosMaximos, VentanaIntentosMinutos and BloqueoMinutos must be at least 1.", validacion.Failures);
    }

    // PRESERVE: explicit valid lockout options still start the API.
    [Fact]
    public async Task Startup_ValidLockoutOptions_Starts()
    {
        using var factory = new OpcionesFactory(new Dictionary<string, string>
        {
            ["SegundoFactor:IntentosMaximos"] = "3",
            ["SegundoFactor:VentanaIntentosMinutos"] = "1",
            ["SegundoFactor:BloqueoMinutos"] = "1"
        });
        using var client = factory.CreateClient();

        Assert.Equal(System.Net.HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
    }

    private static T? Buscar<T>(Exception? exception) where T : Exception
    {
        while (exception is not null)
        {
            if (exception is T encontrada)
            {
                return encontrada;
            }

            exception = exception is AggregateException { InnerExceptions.Count: > 0 } aggregate ? aggregate.InnerExceptions[0] : exception.InnerException;
        }

        return null;
    }

    private sealed class OpcionesFactory(Dictionary<string, string> valores) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Auth:JwtSecret", TestJwt.Secret);
            foreach (var (clave, valor) in valores)
            {
                builder.UseSetting(clave, valor);
            }
        }
    }

    // "ORA-00001: unique constraint (OWNER.NAME) violated", as the Oracle client reports it.
    private static OracleException OraClaveUnica(string restriccion)
    {
        var mensaje = $"ORA-00001: unique constraint ({restriccion}) violated";
        foreach (var constructor in typeof(OracleException).GetConstructors(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).OrderBy(c => c.GetParameters().Length))
        {
            var parametros = constructor.GetParameters();
            if (parametros.Length == 5 && parametros[0].ParameterType == typeof(int) && parametros[4].ParameterType == typeof(int))
            {
                var ex = (OracleException)constructor.Invoke([1, mensaje, mensaje, mensaje, 0]);
                if (ex.Number == 1 && ex.Message.Contains(mensaje, StringComparison.Ordinal))
                {
                    return ex;
                }
            }
        }

        throw new InvalidOperationException("No OracleException constructor carries the message.");
    }

    // F3-T2-SEGUNDO_FACTOR.sql header: LOAC_EVENTO VARCHAR2(30), LOAC_MOTIVO VARCHAR2(40); F5 audit types with labels.
    [Fact]
    public void LogAndAuditNames_MatchTheScriptHeader_FitTheColumns_AndHaveLabels()
    {
        Assert.Equal(
            ["SEGUNDO_FACTOR", "SEGUNDO_FACTOR_ACTIVADO", "SEGUNDO_FACTOR_DESACTIVADO", "SEGUNDO_FACTOR_RESTABLECIDO", "CODIGOS_REGENERADOS", "CODIGO_RECUPERACION", "BLOQUEO_SEGUNDO_FACTOR"],
            Veolia.Api.Modules.Auth.LogAcceso.LogAccesoEventos.SegundoFactorTodos);
        Assert.All(Veolia.Api.Modules.Auth.LogAcceso.LogAccesoEventos.SegundoFactorTodos, e => Assert.True(e.Length <= 30));
        // T4 (doble-factor): the log filter accepts LOGIN, LOGOUT and every F3 event; politica-clave-parametrizable T2 (S4):
        // and the account lockout.
        Assert.Equal(["LOGIN", "LOGOUT", .. Veolia.Api.Modules.Auth.LogAcceso.LogAccesoEventos.SegundoFactorTodos, "BLOQUEO_CUENTA", "CAMBIO_CLAVE_OBLIGATORIO"], Veolia.Api.Modules.Auth.LogAcceso.LogAccesoEventos.Todos);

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
