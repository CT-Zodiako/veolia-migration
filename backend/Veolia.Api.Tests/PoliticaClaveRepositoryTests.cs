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
/// SQL behind the F2 policy (Database/SeguridadAccesos/F2-T2-POLITICACLAVE.sql, single row POCL_ID = 1).
/// Reading falls back to the doc defaults (the strictest floor) when the row or the table is
/// missing (ORA-00942, script not applied yet) with a warning; any other error propagates so a
/// password is never stored under an unknown policy. Updating locks the row, writes the values
/// with the acting user and returns the previous values for the F5 audit.
/// </summary>
public sealed class PoliticaClaveRepositoryTests
{
    private const string SelectSql = "SELECT POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL FROM AUGE_POLITICACLAVE WHERE POCL_ID = 1";

    [Fact]
    public async Task Get_ReadsTheSingleRow()
    {
        var db = new PoliticaRecConnection { Result = Row(14, 0, 1) };

        var politica = await Repository(db).GetAsync(default);

        Assert.Equal(new PoliticaClave(14, ExigirNumeros: false, ExigirEspecial: true), politica);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal(SelectSql, sql);
        Assert.Empty(binds);
    }

    [Fact]
    public async Task Get_NoRow_ReturnsDocDefaults()
    {
        var politica = await Repository(new PoliticaRecConnection()).GetAsync(default);

        Assert.Equal(PoliticaClave.PorDefecto, politica);
    }

    // Defensive: the CHECK constraint keeps 10..72, but a stored value outside it never weakens the floor.
    [Fact]
    public async Task Get_StoredMinimumBelowFloor_AppliesTheFloor()
    {
        var politica = await Repository(new PoliticaRecConnection { Result = Row(6, 1, 1) }).GetAsync(default);

        Assert.Equal(10, politica.LongitudMinima);
    }

    [Fact]
    public async Task Get_Ora942TableMissing_ReturnsDocDefaults_AndLogsWarning()
    {
        var logger = new ListLogger();
        var repository = new PoliticaClaveRepository(new ThrowingFactory(SuperAdminRepositoryFailClosedTests.MakeOra(942)), logger, new OnceWarningLatch());

        var politica = await repository.GetAsync(default);

        Assert.Equal(PoliticaClave.PorDefecto, politica);
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("AUGE_POLITICACLAVE", warning.Message);
        Assert.Contains("F2-T2-POLITICACLAVE.sql", warning.Message);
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
    [InlineData(904)]
    [InlineData(1017)]
    [InlineData(3135)]
    public async Task Get_OtherOracleErrors_Propagate(int number)
    {
        var logger = new ListLogger();
        var repository = new PoliticaClaveRepository(new ThrowingFactory(SuperAdminRepositoryFailClosedTests.MakeOra(number)), logger);

        var ex = await Assert.ThrowsAsync<OracleException>(() => repository.GetAsync(default));

        Assert.Equal(number, ex.Number);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task Update_LocksRow_WritesValuesAndActingUser_Commits_AndReturnsPrevious()
    {
        var db = new PoliticaRecConnection { Result = Row(10, 1, 1) };

        var cambio = await Repository(db).UpdateAsync(new PoliticaClave(16, ExigirNumeros: false, ExigirEspecial: true), 101, default);

        Assert.Equal(new PoliticaClaveCambio(PoliticaClave.PorDefecto, new PoliticaClave(16, false, true), 101), cambio);
        Assert.Equal(4, db.Commands.Count);
        Assert.Equal(SelectSql + " FOR UPDATE", db.Commands[0].Sql);
        Assert.Equal(
            "UPDATE AUGE_POLITICACLAVE SET POCL_LONGMIN = :longitudMinima, POCL_NUMEROS = :exigirNumeros, POCL_ESPECIAL = :exigirEspecial, POCL_SISU_MOD = :sisuId, POCL_FECHA_MOD = SYSDATE WHERE POCL_ID = 1",
            db.Commands[1].Sql);
        Assert.Equal(16, Convert.ToInt32(db.Commands[1].Binds["longitudMinima"]));
        Assert.Equal(0, Convert.ToInt32(db.Commands[1].Binds["exigirNumeros"]));
        Assert.Equal(1, Convert.ToInt32(db.Commands[1].Binds["exigirEspecial"]));
        Assert.Equal(101L, Convert.ToInt64(db.Commands[1].Binds["sisuId"]));
        // RF-F2-9 / RF-F5-9 (odd/tasks/seguridad.md T4): one audit row per changed parameter, same transaction.
        Assert.Equal(
            new[] { ("Longitud mínima", "10", "16"), ("Exigir números", "Sí", "No") },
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

    // RF-F2-9: saving the same values changes no parameter, so nothing is audited.
    [Fact]
    public async Task Update_SameValues_WritesNoAudit()
    {
        var db = new PoliticaRecConnection { Result = Row(12, 1, 0) };

        await Repository(db).UpdateAsync(new PoliticaClave(12, true, false), 101, default);

        Assert.Equal(2, db.Commands.Count);
    }

    [Fact]
    public async Task Update_NoRow_InsertsTheSingleRow_AndReportsDefaultsAsPrevious()
    {
        var db = new PoliticaRecConnection();

        var cambio = await Repository(db).UpdateAsync(new PoliticaClave(12, true, false), 101, default);

        Assert.Equal(PoliticaClave.PorDefecto, cambio.Anterior);
        Assert.Equal(
            "INSERT INTO AUGE_POLITICACLAVE (POCL_ID, POCL_LONGMIN, POCL_NUMEROS, POCL_ESPECIAL, POCL_SISU_MOD, POCL_FECHA_MOD) VALUES (1, :longitudMinima, :exigirNumeros, :exigirEspecial, :sisuId, SYSDATE)",
            db.Commands[1].Sql);
        Assert.Equal(12, Convert.ToInt32(db.Commands[1].Binds["longitudMinima"]));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
    }

    // T2b (L9 R3-002/R4-004): two first saves race on the missing row; the loser's INSERT hits
    // ORA-00001 and is retried once as a locked UPDATE inside the same transaction.
    [Fact]
    public async Task Update_ConcurrentFirstInsert_Ora00001_RetriesAsUpdate()
    {
        var db = new PoliticaRecConnection();
        db.Results.Enqueue(new DataTable());
        db.Results.Enqueue(Row(12, 1, 0));
        db.FailWith = sql => sql.StartsWith("INSERT INTO AUGE_POLITICACLAVE", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(1) : null;

        var cambio = await Repository(db).UpdateAsync(new PoliticaClave(16, false, true), 101, default);

        Assert.Equal(new PoliticaClave(12, ExigirNumeros: true, ExigirEspecial: false), cambio.Anterior);
        Assert.Equal(new PoliticaClave(16, false, true), cambio.Nueva);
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

        var ex = await Assert.ThrowsAsync<OracleException>(() => Repository(db).UpdateAsync(new PoliticaClave(12, true, true), 101, default));

        Assert.Equal(1400, ex.Number);
        Assert.Equal(2, db.Commands.Count);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // Only one retry: if the row is still missing after ORA-00001 the error propagates.
    [Fact]
    public async Task Update_Ora00001Twice_Propagates_AndRollsBack()
    {
        var db = new PoliticaRecConnection { FailWith = sql => sql.StartsWith("INSERT", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(1) : null };

        var ex = await Assert.ThrowsAsync<OracleException>(() => Repository(db).UpdateAsync(new PoliticaClave(12, true, true), 101, default));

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

    private static DataTable Row(decimal longitud, decimal numeros, decimal especial)
    {
        var table = new DataTable();
        table.Columns.Add("POCL_LONGMIN", typeof(decimal));
        table.Columns.Add("POCL_NUMEROS", typeof(decimal));
        table.Columns.Add("POCL_ESPECIAL", typeof(decimal));
        table.Rows.Add(longitud, numeros, especial);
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
        /// <summary>Exception to throw (after recording) for a non-query whose collapsed SQL matches.</summary>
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
            return (owner.Results.Count > 0 ? owner.Results.Dequeue() : owner.Result).CreateDataReader();
        }
    }
}
