using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;

namespace Veolia.Api.Tests;

/// <summary>
/// F5 (odd/tasks/seguridad.md T4): recording connection for the repositories that write the audit in
/// the same transaction as the change. Records SQL (whitespace-collapsed), named binds and transaction
/// events; queries answer from <see cref="Responder"/> (first registered fragment the SQL contains, in
/// order, then an empty table). No real Oracle is involved.
/// </summary>
internal sealed class AudRecConnection : DbConnection
{
    private ConnectionState state = ConnectionState.Closed;
    private readonly List<(string Fragmento, Queue<DataTable> Tablas)> respuestas = [];

    internal List<(string Sql, Dictionary<string, object?> Binds)> Commands { get; } = [];
    internal List<DbTransaction?> CommandTransactions { get; } = [];
    internal List<string> TransactionEvents { get; } = [];

    /// <summary>Exception to throw (after recording) for any command whose collapsed SQL matches.</summary>
    internal Func<string, Exception?>? FailWith { get; set; }

    /// <summary>F1 roles T3: rows a non-query reports for its (collapsed) SQL and binds; 1 when unset.</summary>
    internal Func<string, Dictionary<string, object?>, int>? FilasAfectadas { get; set; }

    internal AudRecConnection Responder(string fragmento, params DataTable[] tablas)
    {
        respuestas.Add((fragmento, new Queue<DataTable>(tablas)));
        return this;
    }

    /// <summary>Audit rows inserted, read back from the binds of each INSERT INTO AUGE_AUDITORIA.</summary>
    internal IReadOnlyList<RegistroAuditoria> Auditorias => Commands
        .Where(c => c.Sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal))
        .Select(c => new RegistroAuditoria(
            (string)c.Binds["tipo"]!,
            Convert.ToInt64(c.Binds["actor"]),
            c.Binds["objetivo"] is null ? null : Convert.ToInt64(c.Binds["objetivo"]),
            (string)c.Binds["campo"]!,
            c.Binds["anterior"] as string,
            c.Binds["nuevo"] as string))
        .ToList();

    internal IEnumerable<string> Sqls => Commands.Select(c => c.Sql);

    internal static DataTable Tabla(string[] columnas, params object?[][] filas)
    {
        var table = new DataTable();
        for (var i = 0; i < columnas.Length; i++)
        {
            var tipo = filas.Select(f => f[i]).FirstOrDefault(v => v is not null)?.GetType() ?? typeof(string);
            table.Columns.Add(columnas[i], tipo);
        }

        foreach (var fila in filas)
        {
            table.Rows.Add(fila.Select(v => v ?? DBNull.Value).ToArray());
        }

        return table;
    }

    internal static DataTable Ids(string columna, params long[] ids)
        => Tabla([columna], ids.Select(id => new object?[] { (decimal)id }).ToArray());

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string ConnectionString { get; set; } = string.Empty;
    public override string Database => "f5";
    public override string DataSource => "f5";
    public override string ServerVersion => "1";
    public override ConnectionState State => state;
    public override void ChangeDatabase(string databaseName) { }
    public override void Close() => state = ConnectionState.Closed;
    public override void Open() => state = ConnectionState.Open;

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        TransactionEvents.Add("begin");
        return new AudRecTransaction(this);
    }

    protected override DbCommand CreateDbCommand() => new AudRecCommand(this);

    internal void Record(DbCommand command)
    {
        Commands.Add((Regex.Replace(command.CommandText, @"\s+", " ").Trim(),
            command.Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value is DBNull ? null : p.Value)));
        CommandTransactions.Add(command.Transaction);
    }

    internal DataTable Respuesta(string sql)
    {
        foreach (var (fragmento, tablas) in respuestas)
        {
            if (sql.Contains(fragmento, StringComparison.Ordinal) && tablas.Count > 0)
            {
                return tablas.Dequeue();
            }
        }

        return new DataTable();
    }

    private sealed class AudRecTransaction(AudRecConnection owner) : DbTransaction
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

    private sealed class AudRecCommand(AudRecConnection owner) : DbCommand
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
            Fallar();
            var (sql, binds) = owner.Commands[^1];
            return owner.FilasAfectadas?.Invoke(sql, binds) ?? 1;
        }

        private void Fallar()
        {
            if (owner.FailWith?.Invoke(owner.Commands[^1].Sql) is { } error)
            {
                throw error;
            }
        }

        public override object? ExecuteScalar()
        {
            owner.Record(this);
            Fallar();
            var table = owner.Respuesta(owner.Commands[^1].Sql);
            return table.Rows.Count > 0 ? table.Rows[0][0] : null;
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            owner.Record(this);
            Fallar();
            return owner.Respuesta(owner.Commands[^1].Sql).CreateDataReader();
        }
    }
}

internal sealed class AudRecFactory(AudRecConnection connection) : IOracleConnectionFactory
{
    public IDbConnection CreateConnection() => connection;
}
