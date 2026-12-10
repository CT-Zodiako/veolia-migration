using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Tests;

/// <summary>
/// SQL behind the F2 policy (Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql, single row POCL_ID = 1) with the
/// counts and lockout attempts of F9-T1-POLITICACLAVE_CANTIDADES.sql (odd/tasks/politica-clave-parametrizable.md
/// S1-S4, S8). Reading falls back to the defaults (15 characters, 3 numbers, 3 specials, 3 attempts) when the row,
/// the table (ORA-00942, F2 not applied) or the F9 columns (ORA-00904, F9 not applied) are missing, with a warning
/// logged once; any other error propagates so a password is never stored under an unknown policy. Updating locks
/// the row, writes the values with the acting user and audits every changed field (previous and new value).
/// </summary>
public sealed class PoliticaClaveRepositoryTests
{
    private const string SelectSql = "SELECT POCL_LONGMIN, POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS FROM AUGE_POLITICACLAVE WHERE POCL_ID = 1";
    private const string SelectLongitudSql = "SELECT POCL_LONGMIN FROM AUGE_POLITICACLAVE WHERE POCL_ID = 1";

    [Fact]
    public async Task Get_ReadsTheSingleRow()
    {
        var db = new PoliticaRecConnection { Result = Row(14, 0, 2, 5) };

        var politica = await Repository(db).GetAsync(default);

        Assert.Equal(new PoliticaClave(14, MinimoNumeros: 0, MinimoEspeciales: 2, IntentosBloqueo: 5), politica);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal(SelectSql, sql);
        Assert.Empty(binds);
    }

    [Fact]
    public async Task Get_NoRow_ReturnsTheDefaults()
    {
        var politica = await Repository(new PoliticaRecConnection()).GetAsync(default);

        Assert.Equal(new PoliticaClave(15, 3, 3, 3), politica);
    }

    // Defensive: the CHECK constraints keep the S7 limits, but a stored value outside them never weakens the floor.
    [Fact]
    public async Task Get_StoredValuesOutsideTheLimits_AreClampedToThem()
    {
        var politica = await Repository(new PoliticaRecConnection { Result = Row(6, -1, -2, 0) }).GetAsync(default);

        Assert.Equal(new PoliticaClave(10, 0, 0, 1), politica);
        Assert.Equal(72, (await Repository(new PoliticaRecConnection { Result = Row(80, 3, 3, 11) }).GetAsync(default)).LongitudMinima);
        Assert.Equal(10, (await Repository(new PoliticaRecConnection { Result = Row(15, 3, 3, 11) }).GetAsync(default)).IntentosBloqueo);
    }

    // T1b (S7): a stored row whose counts exceed the length (no CK_POCL_CANTIDADES yet) is reduced on read so the
    // policy is always satisfiable: digits capped at the length, then specials at what is left; a warning is logged.
    [Theory]
    [InlineData(10, 8, 5, 10, 8, 2)]
    [InlineData(10, 12, 4, 10, 10, 0)]
    [InlineData(6, 9, 3, 10, 9, 1)]
    [InlineData(80, 70, 70, 72, 70, 2)]
    public async Task Get_StoredCountsAboveTheLength_AreReducedDeterministically_AndLogged(
        int longitud, int numeros, int especiales, int longitudLeida, int numerosLeidos, int especialesLeidos)
    {
        var logger = new ListLogger();
        var repository = new PoliticaClaveRepository(new RecFactory(new PoliticaRecConnection { Result = Row(longitud, numeros, especiales, 3) }), logger, new OnceWarningLatch());

        var politica = await repository.GetAsync(default);

        Assert.Equal(new PoliticaClave(longitudLeida, numerosLeidos, especialesLeidos, 3), politica);
        Assert.True(politica.MinimoNumeros + politica.MinimoEspeciales <= politica.LongitudMinima);
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(
            $"La política guardada en AUGE_POLITICACLAVE exige {numeros} números y {especiales} caracteres especiales con longitud mínima {longitud}: la suma supera la longitud. Se aplican {numerosLeidos} números y {especialesLeidos} caracteres especiales con longitud mínima {longitudLeida}; corríjala en el Módulo de Seguridad. Este aviso se registra una sola vez por proceso.",
            warning.Message);
    }

    // T2 (L6 follow-up of T1b): the reduced-counts warning repeats on every read until the policy is corrected, so it is
    // logged once per process (latch shared by every repository instance), apart from the missing-script warning.
    [Fact]
    public async Task Get_StoredCountsAboveTheLength_WarnOncePerProcess_NotOnEveryRead()
    {
        var logger = new ListLogger();
        var suma = new OnceWarningLatch();
        PoliticaClaveRepository Nuevo() => new(new RecFactory(new PoliticaRecConnection { Result = Row(10, 8, 5, 3) }), logger, new OnceWarningLatch(), suma);
        var repository = Nuevo();

        await repository.GetAsync(default);
        await repository.GetAsync(default);
        var politica = await Nuevo().GetAsync(default);

        Assert.Equal(new PoliticaClave(10, 8, 2, 3), politica);
        var warning = Assert.Single(logger.Entries);
        Assert.Contains("la suma supera la longitud", warning.Message);
        Assert.Contains("Este aviso se registra una sola vez por proceso.", warning.Message);
    }

    // T1b: a compliant stored row is read as is, without any warning.
    [Fact]
    public async Task Get_StoredCountsWithinTheLength_LogNothing()
    {
        var logger = new ListLogger();
        var repository = new PoliticaClaveRepository(new RecFactory(new PoliticaRecConnection { Result = Row(10, 5, 5, 3) }), logger, new OnceWarningLatch());

        Assert.Equal(new PoliticaClave(10, 5, 5, 3), await repository.GetAsync(default));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task Get_Ora942TableMissing_ReturnsTheDefaults_AndLogsWarning()
    {
        var logger = new ListLogger();
        var repository = new PoliticaClaveRepository(new ThrowingFactory(SuperAdminRepositoryFailClosedTests.MakeOra(942)), logger, new OnceWarningLatch());

        var politica = await repository.GetAsync(default);

        Assert.Equal(PoliticaClave.PorDefecto, politica);
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("AUGE_POLITICACLAVE", warning.Message);
        Assert.Contains("F2-T2-POLITICACLAVE.sql", warning.Message);
        Assert.Contains("F9-T1-POLITICACLAVE_CANTIDADES.sql", warning.Message);
        Assert.Contains("15 caracteres, 3 números, 3 caracteres especiales y 3 intentos", warning.Message);
    }

    // T1b: F9 not applied yet, the query answers ORA-00904: POCL_LONGMIN (F2) is read alone and the stored length is
    // kept when stricter than the default 15 (never lowered), with the default counts and attempts; warned once.
    [Theory]
    [InlineData(20, 20)]
    [InlineData(72, 72)]
    [InlineData(15, 15)]
    [InlineData(12, 15)]
    [InlineData(10, 15)]
    public async Task Get_Ora904FromTheQuery_ReadsTheStoredLengthAlone_AndNeverLowersIt(int guardada, int aplicada)
    {
        var logger = new ListLogger();
        var latch = new OnceWarningLatch();
        PoliticaRecConnection Db() => new() { Result = LongitudRow(guardada), FailWith = sql => sql == SelectSql ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null };
        var db = Db();

        var politica = await new PoliticaClaveRepository(new RecFactory(db), logger, latch).GetAsync(default);

        Assert.Equal(new PoliticaClave(aplicada, 3, 3, 3), politica);
        Assert.Equal(new[] { SelectSql, SelectLongitudSql }, db.Commands.Select(c => c.Sql).ToArray());
        Assert.Equal(politica, await new PoliticaClaveRepository(new RecFactory(Db()), logger, latch).GetAsync(default));
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("ORA-00904", warning.Message);
        Assert.Contains("F9-T1-POLITICACLAVE_CANTIDADES.sql", warning.Message);
        Assert.Contains("15 caracteres, 3 números, 3 caracteres especiales y 3 intentos", warning.Message);
        Assert.Contains("la longitud mínima guardada si es mayor", warning.Message);
    }

    // T1b: ORA-00904 and no row yet: the defaults.
    [Fact]
    public async Task Get_Ora904FromTheQuery_NoRow_ReturnsTheDefaults()
    {
        var db = new PoliticaRecConnection { FailWith = sql => sql == SelectSql ? SuperAdminRepositoryFailClosedTests.MakeOra(904) : null };

        Assert.Equal(PoliticaClave.PorDefecto, await new PoliticaClaveRepository(new RecFactory(db), new ListLogger(), new OnceWarningLatch()).GetAsync(default));
    }

    // ORA-00904 before any row can be read (e.g. on open): the defaults apply (logged once).
    [Fact]
    public async Task Get_Ora904ColumnsMissing_ReturnsTheDefaults_AndLogsWarningOnce()
    {
        var logger = new ListLogger();
        var latch = new OnceWarningLatch();
        var factory = new ThrowingFactory(SuperAdminRepositoryFailClosedTests.MakeOra(904));

        Assert.Equal(PoliticaClave.PorDefecto, await new PoliticaClaveRepository(factory, logger, latch).GetAsync(default));
        Assert.Equal(PoliticaClave.PorDefecto, await new PoliticaClaveRepository(factory, logger, latch).GetAsync(default));

        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("ORA-00904", warning.Message);
        Assert.Contains("F9-T1-POLITICACLAVE_CANTIDADES.sql", warning.Message);
        Assert.Contains("15 caracteres, 3 números, 3 caracteres especiales y 3 intentos", warning.Message);
    }

    // T2b (L9 R4-003): the fallback keeps returning the defaults on every call, but the warning is
    // logged once per latch; scoped repositories share it, so production logs it once per process.
    [Fact]
    public async Task Get_Ora942_WarnsOncePerLatch_AcrossRepositoryInstances()
    {
        var latch = new OnceWarningLatch();
        var first = new ListLogger();
        var second = new ListLogger();
        var factory = new ThrowingFactory(SuperAdminRepositoryFailClosedTests.MakeOra(942));

        Assert.Equal(PoliticaClave.PorDefecto, await new PoliticaClaveRepository(factory, first, latch).GetAsync(default));
        Assert.Equal(PoliticaClave.PorDefecto, await new PoliticaClaveRepository(factory, first, latch).GetAsync(default));
        Assert.Equal(PoliticaClave.PorDefecto, await new PoliticaClaveRepository(factory, second, latch).GetAsync(default));

        Assert.Single(first.Entries);
        Assert.Empty(second.Entries);
    }

    // The DI constructor shares one process-wide latch: once any instance warned, later ones stay silent.
    [Fact]
    public async Task Get_Ora942_DefaultConstructor_SharesProcessWideLatch()
    {
        var factory = new ThrowingFactory(SuperAdminRepositoryFailClosedTests.MakeOra(942));
        var first = new ListLogger();
        var second = new ListLogger();

        await new PoliticaClaveRepository(factory, first).GetAsync(default);
        await new PoliticaClaveRepository(factory, second).GetAsync(default);

        Assert.True(first.Entries.Count <= 1);
        Assert.Empty(second.Entries);
    }

    [Theory]
    [InlineData(1017)]
    [InlineData(3135)]
    [InlineData(1400)]
    public async Task Get_OtherOracleErrors_Propagate(int number)
    {
        var logger = new ListLogger();
        var repository = new PoliticaClaveRepository(new ThrowingFactory(SuperAdminRepositoryFailClosedTests.MakeOra(number)), logger);

        var ex = await Assert.ThrowsAsync<OracleException>(() => repository.GetAsync(default));

        Assert.Equal(number, ex.Number);
        Assert.Empty(logger.Entries);
    }

    // The fallback is read-only: a save against missing F9 columns propagates ORA-00904 and nothing is committed.
    [Fact]
    public async Task Update_Ora904ColumnsMissing_Propagates()
    {
        var repository = new PoliticaClaveRepository(new ThrowingFactory(SuperAdminRepositoryFailClosedTests.MakeOra(904)), new ListLogger());

        var ex = await Assert.ThrowsAsync<OracleException>(() => repository.UpdateAsync(new PoliticaClave(15, 3, 3, 3), 101, default));

        Assert.Equal(904, ex.Number);
    }

    [Fact]
    public async Task Update_LocksRow_WritesValuesAndActingUser_AuditsEveryChangedField_Commits_AndReturnsPrevious()
    {
        var db = new PoliticaRecConnection { Result = Row(15, 3, 3, 3) };

        var cambio = await Repository(db).UpdateAsync(new PoliticaClave(16, MinimoNumeros: 0, MinimoEspeciales: 4, IntentosBloqueo: 5), 101, default);

        Assert.Equal(new PoliticaClaveCambio(PoliticaClave.PorDefecto, new PoliticaClave(16, 0, 4, 5), 101), cambio);
        Assert.Equal(6, db.Commands.Count);
        Assert.Equal(SelectSql + " FOR UPDATE", db.Commands[0].Sql);
        Assert.Equal(
            "UPDATE AUGE_POLITICACLAVE SET POCL_LONGMIN = :longitudMinima, POCL_MINNUMEROS = :minimoNumeros, POCL_MINESPECIALES = :minimoEspeciales, POCL_INTENTOS = :intentosBloqueo, POCL_NUMEROS = :exigirNumeros, POCL_ESPECIAL = :exigirEspecial, POCL_SISU_MOD = :sisuId, POCL_FECHA_MOD = SYSDATE WHERE POCL_ID = 1",
            db.Commands[1].Sql);
        Assert.Equal(16, Convert.ToInt32(db.Commands[1].Binds["longitudMinima"]));
        Assert.Equal(0, Convert.ToInt32(db.Commands[1].Binds["minimoNumeros"]));
        Assert.Equal(4, Convert.ToInt32(db.Commands[1].Binds["minimoEspeciales"]));
        Assert.Equal(5, Convert.ToInt32(db.Commands[1].Binds["intentosBloqueo"]));
        // T1b: the F2 switches follow the counts (1 when above 0) so a rolled-back API enforces what the admin set.
        Assert.Equal(0, Convert.ToInt32(db.Commands[1].Binds["exigirNumeros"]));
        Assert.Equal(1, Convert.ToInt32(db.Commands[1].Binds["exigirEspecial"]));
        Assert.Equal(101L, Convert.ToInt64(db.Commands[1].Binds["sisuId"]));
        // S8 / RF-F2-9 / RF-F5-9: one audit row per changed field (previous and new value), same transaction.
        Assert.Equal(
            new[]
            {
                ("Longitud mínima", "15", "16"),
                ("Mínimo de números", "3", "0"),
                ("Mínimo de caracteres especiales", "3", "4"),
                ("Intentos fallidos antes del bloqueo", "3", "5")
            },
            db.Commands.Skip(2).Select(c => ((string)c.Binds["campo"]!, (string)c.Binds["anterior"]!, (string)c.Binds["nuevo"]!)).ToArray());
        Assert.All(db.Commands.Skip(2), c =>
        {
            Assert.StartsWith("INSERT INTO AUGE_AUDITORIA", c.Sql);
            Assert.Equal((Veolia.Api.Modules.Auth.Auditoria.AuditoriaTipos.PoliticaClave, 101L, null),
                ((string)c.Binds["tipo"]!, Convert.ToInt64(c.Binds["actor"]), c.Binds["objetivo"]));
        });
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions, transaction => Assert.NotNull(transaction));
    }

    // S8: only the fields that changed are audited.
    [Fact]
    public async Task Update_OnlyAttemptsChanged_AuditsOnlyThatField()
    {
        var db = new PoliticaRecConnection { Result = Row(15, 3, 3, 3) };

        await Repository(db).UpdateAsync(new PoliticaClave(15, 3, 3, 4), 101, default);

        var audit = Assert.Single(db.Commands.Skip(2));
        Assert.Equal(("Intentos fallidos antes del bloqueo", "3", "4"), ((string)audit.Binds["campo"]!, (string)audit.Binds["anterior"]!, (string)audit.Binds["nuevo"]!));
    }

    // RF-F2-9: saving the same values changes no parameter, so nothing is audited.
    [Fact]
    public async Task Update_SameValues_WritesNoAudit()
    {
        var db = new PoliticaRecConnection { Result = Row(12, 1, 0, 3) };

        await Repository(db).UpdateAsync(new PoliticaClave(12, 1, 0, 3), 101, default);

        Assert.Equal(2, db.Commands.Count);
    }

    [Fact]
    public async Task Update_NoRow_InsertsTheSingleRow_AndReportsDefaultsAsPrevious()
    {
        var db = new PoliticaRecConnection();

        var cambio = await Repository(db).UpdateAsync(new PoliticaClave(12, 1, 0, 4), 101, default);

        Assert.Equal(PoliticaClave.PorDefecto, cambio.Anterior);
        Assert.Equal(
            "INSERT INTO AUGE_POLITICACLAVE (POCL_ID, POCL_LONGMIN, POCL_MINNUMEROS, POCL_MINESPECIALES, POCL_INTENTOS, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD) VALUES (1, :longitudMinima, :minimoNumeros, :minimoEspeciales, :intentosBloqueo, :exigirNumeros, :exigirEspecial, :sisuId, SYSDATE)",
            db.Commands[1].Sql);
        Assert.Equal(12, Convert.ToInt32(db.Commands[1].Binds["longitudMinima"]));
        Assert.Equal(1, Convert.ToInt32(db.Commands[1].Binds["minimoNumeros"]));
        Assert.Equal(0, Convert.ToInt32(db.Commands[1].Binds["minimoEspeciales"]));
        Assert.Equal(4, Convert.ToInt32(db.Commands[1].Binds["intentosBloqueo"]));
        Assert.Equal(1, Convert.ToInt32(db.Commands[1].Binds["exigirNumeros"]));
        Assert.Equal(0, Convert.ToInt32(db.Commands[1].Binds["exigirEspecial"]));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // T2b (L9 R3-002/R4-004): two first saves race on the missing row; the loser's INSERT hits
    // ORA-00001 and is retried once as a locked UPDATE inside the same transaction.
    [Fact]
    public async Task Update_ConcurrentFirstInsert_Ora00001_RetriesAsUpdate()
    {
        var db = new PoliticaRecConnection();
        db.Results.Enqueue(new DataTable());
        db.Results.Enqueue(Row(12, 1, 0, 3));
        db.FailWith = sql => sql.StartsWith("INSERT INTO AUGE_POLITICACLAVE", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(1) : null;

        var cambio = await Repository(db).UpdateAsync(new PoliticaClave(16, 0, 1, 3), 101, default);

        Assert.Equal(new PoliticaClave(12, MinimoNumeros: 1, MinimoEspeciales: 0, IntentosBloqueo: 3), cambio.Anterior);
        Assert.Equal(new PoliticaClave(16, 0, 1, 3), cambio.Nueva);
        Assert.Equal(
            new[] { SelectSql + " FOR UPDATE", "INSERT", SelectSql + " FOR UPDATE", "UPDATE", "INSERT", "INSERT", "INSERT" },
            db.Commands.Select(c => c.Sql.StartsWith("SELECT", StringComparison.Ordinal) ? c.Sql : c.Sql.Split(' ')[0]).ToArray());
        Assert.Equal(3, db.Commands.Count(c => c.Sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal)));
        Assert.Equal(16, Convert.ToInt32(db.Commands[3].Binds["longitudMinima"]));
        Assert.Equal(101L, Convert.ToInt64(db.Commands[3].Binds["sisuId"]));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    [Fact]
    public async Task Update_InsertFailsWithOtherOracleError_Propagates_AndRollsBack()
    {
        var db = new PoliticaRecConnection { FailWith = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(1400) : null };

        var ex = await Assert.ThrowsAsync<OracleException>(() => Repository(db).UpdateAsync(new PoliticaClave(12, 1, 1, 3), 101, default));

        Assert.Equal(1400, ex.Number);
        Assert.Equal(2, db.Commands.Count);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // Only one retry: if the row is still missing after ORA-00001 the error propagates.
    [Fact]
    public async Task Update_Ora00001Twice_Propagates_AndRollsBack()
    {
        var db = new PoliticaRecConnection { FailWith = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(1) : null };

        var ex = await Assert.ThrowsAsync<OracleException>(() => Repository(db).UpdateAsync(new PoliticaClave(12, 1, 1, 3), 101, default));

        Assert.Equal(1, ex.Number);
        Assert.Equal(4, db.Commands.Count);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // T2b: the latch constructor is for tests; the container must still build both repositories
    // through their DI constructor (the latch type is not registered).
    [Fact]
    public void AuthModule_ResolvesRepositoriesThroughTheirDiConstructor()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        services.AddSingleton<IOracleConnectionFactory>(new RecFactory(new PoliticaRecConnection()));
        services.AddAuthModule();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = provider.CreateScope();

        Assert.IsType<PoliticaClaveRepository>(scope.ServiceProvider.GetRequiredService<IPoliticaClaveRepository>());
        Assert.IsType<SuperAdminRepository>(scope.ServiceProvider.GetRequiredService<ISuperAdminRepository>());
    }

    private static PoliticaClaveRepository Repository(PoliticaRecConnection db)
        => new(new RecFactory(db), new ListLogger());

    private static DataTable Row(decimal longitud, decimal numeros, decimal especiales, decimal intentos)
    {
        var table = new DataTable();
        table.Columns.Add("POCL_LONGMIN", typeof(decimal));
        table.Columns.Add("POCL_MINNUMEROS", typeof(decimal));
        table.Columns.Add("POCL_MINESPECIALES", typeof(decimal));
        table.Columns.Add("POCL_INTENTOS", typeof(decimal));
        table.Rows.Add(longitud, numeros, especiales, intentos);
        return table;
    }

    private static DataTable LongitudRow(decimal longitud)
    {
        var table = new DataTable();
        table.Columns.Add("POCL_LONGMIN", typeof(decimal));
        table.Rows.Add(longitud);
        return table;
    }

    private sealed class ListLogger : ILogger<PoliticaClaveRepository>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, formatter(state, exception)));
    }

    private sealed class ThrowingFactory(Exception ex) : IOracleConnectionFactory
    {
        public IDbConnection CreateConnection() => new PoliticaRecConnection { OpenError = ex };
    }

    private sealed class RecFactory(PoliticaRecConnection connection) : IOracleConnectionFactory
    {
        public IDbConnection CreateConnection() => connection;
    }

    /// <summary>Records SQL (whitespace-collapsed), named binds and transaction events; queries return <see cref="Result"/>.</summary>
    private sealed class PoliticaRecConnection : DbConnection
    {
        private ConnectionState state = ConnectionState.Closed;
        internal List<(string Sql, Dictionary<string, object?> Binds)> Commands { get; } = [];
        internal List<DbTransaction?> CommandTransactions { get; } = [];
        internal List<string> TransactionEvents { get; } = [];
        internal DataTable Result { get; set; } = new();
        /// <summary>Per-query results, consumed in order before falling back to <see cref="Result"/>.</summary>
        internal Queue<DataTable> Results { get; } = new();
        /// <summary>Exception to throw (after recording) for a command whose collapsed SQL matches.</summary>
        internal Func<string, Exception?>? FailWith { get; set; }
        internal Exception? OpenError { get; init; }

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "f2";
        public override string DataSource => "f2";
        public override string ServerVersion => "1";
        public override ConnectionState State => state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => state = ConnectionState.Closed;

        public override void Open()
        {
            if (OpenError is not null)
            {
                throw OpenError;
            }

            state = ConnectionState.Open;
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            TransactionEvents.Add("begin");
            return new RecTransaction(this);
        }

        protected override DbCommand CreateDbCommand() => new RecCommand(this);

        internal void Record(DbCommand command)
        {
            Commands.Add((Regex.Replace(command.CommandText, @"\s+", " ").Trim(),
                command.Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value is DBNull ? null : p.Value)));
            CommandTransactions.Add(command.Transaction);
        }
    }

    private sealed class RecTransaction(PoliticaRecConnection owner) : DbTransaction
    {
        private bool done;

        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => owner;

        public override void Commit()
        {
            done = true;
            owner.TransactionEvents.Add("commit");
        }

        public override void Rollback()
        {
            done = true;
            owner.TransactionEvents.Add("rollback");
        }

        protected override void Dispose(bool disposing)
        {
            if (!done)
            {
                owner.TransactionEvents.Add("rollback");
                done = true;
            }

            base.Dispose(disposing);
        }
    }

    private sealed class RecCommand(PoliticaRecConnection owner) : DbCommand
    {
        private readonly SqliteCommand inner = new();

        [System.Diagnostics.CodeAnalysis.AllowNull]
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => inner.Parameters;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => inner.CreateParameter();

        public override int ExecuteNonQuery()
        {
            owner.Record(this);
            if (owner.FailWith?.Invoke(owner.Commands[^1].Sql) is { } error)
            {
                throw error;
            }

            return 1;
        }

        public override object? ExecuteScalar()
        {
            owner.Record(this);
            return null;
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            owner.Record(this);
            if (owner.FailWith?.Invoke(owner.Commands[^1].Sql) is { } error)
            {
                throw error;
            }

            return (owner.Results.Count > 0 ? owner.Results.Dequeue() : owner.Result).CreateDataReader();
        }
    }
}
