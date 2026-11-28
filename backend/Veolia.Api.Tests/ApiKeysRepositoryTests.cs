using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.ApiKeys;
using Veolia.Api.Modules.Auth.Auditoria;
using static Veolia.Api.Tests.AudRecConnection;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/apikeys.md T3 (S2, S5, S9): the Oracle side of the keys. VEOLIA_SEG.AUGE_APIKEY is reached unqualified
/// through the TARIFICADOR synonyms; values only as bind variables. Issuing inserts the hash and the prefix (never the
/// key) and its APIKEY_EMITIR audit row in one transaction; revoking locks the row, refuses unknown or revoked keys
/// (nothing written) and writes the revocation and its APIKEY_REVOCAR row together. The list never selects the hash.
/// A missing table or sequence (F7-T2-APIKEYS.sql not applied) becomes <see cref="ApiKeysNoInstaladasException"/>,
/// logged once per process; a missing audit table is not mistaken for it.
/// S9 amended (L9): every "now" is the database server clock without session time-zone conversion,
/// <c>CAST(SYSTIMESTAMP AS TIMESTAMP)</c>: the estado (list and revocation audit), the end of the chosen expiry day
/// (<c>TRUNC(:venceDia) + 1 - 1/86400</c>) and the "must be in the future" check are SQL, pinned here as text.
/// </summary>
public sealed class ApiKeysRepositoryTests
{
    private const long Actor = 303;
    private const string Hash = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
    private const string Estado = "CASE WHEN k.APIK_REVOCADA <> 0 THEN 'REVOCADA' "
        + "WHEN k.APIK_VENCE IS NOT NULL AND k.APIK_VENCE <= CAST(SYSTIMESTAMP AS TIMESTAMP) THEN 'VENCIDA' ELSE 'ACTIVA' END AS APIK_ESTADO";
    private static readonly string[] FilaRevocar = ["APIK_ID", "APIK_CLIENTE", "APIK_PREFIJO", "APIK_REVOCADA", "APIK_ESTADO"];

    private static string Colapsar(string sql) => System.Text.RegularExpressions.Regex.Replace(sql, @"\s+", " ").Trim();

    // The validity rule shared with APItarifasOCI (S9 amended): the estado is its exact complement, in this order.
    [Fact]
    public void EstadoSql_IsTheComplementOfTheSharedValidityRule_WithTheDatabaseClock()
    {
        Assert.Equal(Estado, Colapsar(ApiKeysRepository.EstadoSql));
        foreach (var sql in new[] { ApiKeysRepository.ListarSql, ApiKeysRepository.InsertarSql, ApiKeysRepository.BloquearSql, ApiKeysRepository.RevocarSql })
        {
            // Never a TIMESTAMP compared with a bare SYSTIMESTAMP (session time-zone conversion).
            Assert.DoesNotMatch(@"[<>]=?\s*SYSTIMESTAMP|SYSTIMESTAMP\s*[<>]", sql);
        }
    }

    private static (ApiKeysRepository Repositorio, ListLogger Logger) Repo(AudRecConnection db, OnceWarningLatch? aviso = null)
    {
        var logger = new ListLogger();
        return (new ApiKeysRepository(new AudRecFactory(db), logger, aviso ?? new OnceWarningLatch()), logger);
    }

    // ---------- List ----------

    [Fact]
    public async Task Listar_ReadsEveryKeyWithCreatorAndRevokerEmails_NewestFirst_AndNeverTheHash()
    {
        var columnas = new[] { "APIK_ID", "APIK_CLIENTE", "APIK_DESCRIPCION", "APIK_PREFIJO", "APIK_FECHACREACION", "CREADOPOR_CORREO", "APIK_VENCE",
            "APIK_REVOCADA", "APIK_FECHAREVOCACION", "REVOCADAPOR_CORREO", "APIK_MOTIVOREVOCACION", "APIK_ULTIMOUSO", "APIK_ESTADO" };
        var db = new AudRecConnection().Responder("FROM AUGE_APIKEY", Tabla(columnas,
            [7m, "Acueducto", "Tarifas", "ato_AbC1d2E3", new DateTime(2026, 11, 1, 8, 0, 0), "ana@veolia.com", new DateTime(2027, 1, 1, 23, 59, 59),
                1m, new DateTime(2026, 11, 20, 9, 0, 0), "luis@veolia.com", "Fin del contrato", new DateTime(2026, 11, 19, 7, 30, 0), "REVOCADA"],
            [6m, "Aseo", null, "ato_ZzYy0099", new DateTime(2026, 10, 1, 8, 0, 0), null, null, 0m, null, null, null, null, "ACTIVA"]));

        var filas = await Repo(db).Repositorio.ListarAsync(default);

        var sql = Assert.Single(db.Sqls);
        Assert.Equal("SELECT k.APIK_ID, k.APIK_CLIENTE, k.APIK_DESCRIPCION, k.APIK_PREFIJO, k.APIK_FECHACREACION, c.SISU_CORREO AS CREADOPOR_CORREO, "
            + "k.APIK_VENCE, k.APIK_REVOCADA, k.APIK_FECHAREVOCACION, r.SISU_CORREO AS REVOCADAPOR_CORREO, k.APIK_MOTIVOREVOCACION, k.APIK_ULTIMOUSO, "
            + Estado + " FROM AUGE_APIKEY k "
            + "LEFT JOIN AUGE_SISUSUARIO c ON c.SISU_ID = k.APIK_CREADOPOR LEFT JOIN AUGE_SISUSUARIO r ON r.SISU_ID = k.APIK_REVOCADAPOR "
            + "ORDER BY k.APIK_FECHACREACION DESC, k.APIK_ID DESC", sql);
        Assert.DoesNotContain("APIK_HASH", sql);
        Assert.Contains("LEFT JOIN AUGE_SISUSUARIO c ON c.SISU_ID = k.APIK_CREADOPOR", sql);
        Assert.Contains("LEFT JOIN AUGE_SISUSUARIO r ON r.SISU_ID = k.APIK_REVOCADAPOR", sql);
        Assert.EndsWith("ORDER BY k.APIK_FECHACREACION DESC, k.APIK_ID DESC", sql);
        Assert.Equal(
            [
                new ApiKeyFila(7, "Acueducto", "Tarifas", "ato_AbC1d2E3", new DateTime(2026, 11, 1, 8, 0, 0), "ana@veolia.com", new DateTime(2027, 1, 1, 23, 59, 59),
                    true, new DateTime(2026, 11, 20, 9, 0, 0), "luis@veolia.com", "Fin del contrato", new DateTime(2026, 11, 19, 7, 30, 0), "REVOCADA"),
                new ApiKeyFila(6, "Aseo", null, "ato_ZzYy0099", new DateTime(2026, 10, 1, 8, 0, 0), null, null, false, null, null, null, null, "ACTIVA")
            ],
            filas);
        Assert.Empty(db.TransactionEvents);
    }

    // ---------- Issue ----------

    [Fact]
    public async Task Emitir_InsertsHashAndPrefix_WithItsAuditRow_InOneTransaction_AndNeverTheKeyOrHashInTheAudit()
    {
        var db = new AudRecConnection().Responder("SAUGE_APIKEY.NEXTVAL", Ids("ID", 41));
        var dia = new DateTime(2027, 11, 27);

        var id = await Repo(db).Repositorio.EmitirAsync(new ApiKeyNueva("Acueducto Norte", "Consulta", "ato_AbC1d2E3", Hash, dia), Actor, default);

        Assert.Equal(41, id);
        Assert.Equal("SELECT SAUGE_APIKEY.NEXTVAL FROM DUAL", db.Commands[0].Sql);
        var (sql, binds) = Assert.Single(db.Commands, c => c.Sql.StartsWith("INSERT INTO AUGE_APIKEY", StringComparison.Ordinal));
        // S9 amended: the end of the chosen day and the "later than now" check are computed by the database.
        Assert.Equal("INSERT INTO AUGE_APIKEY (APIK_ID, APIK_CLIENTE, APIK_DESCRIPCION, APIK_PREFIJO, APIK_HASH, APIK_FECHACREACION, APIK_CREADOPOR, APIK_VENCE, APIK_REVOCADA) "
            + "SELECT :id, :cliente, :descripcion, :prefijo, :hash, SYSTIMESTAMP, :creadoPor, TRUNC(:venceDia) + 1 - 1/86400, 0 FROM DUAL "
            + "WHERE :venceDia IS NULL OR TRUNC(:venceDia) + 1 - 1/86400 > CAST(SYSTIMESTAMP AS TIMESTAMP)", sql);
        Assert.Equal(41L, Convert.ToInt64(binds["id"]));
        Assert.Equal("Acueducto Norte", binds["cliente"]);
        Assert.Equal("Consulta", binds["descripcion"]);
        Assert.Equal("ato_AbC1d2E3", binds["prefijo"]);
        Assert.Equal(Hash, binds["hash"]);
        Assert.Equal(Actor, Convert.ToInt64(binds["creadoPor"]));
        Assert.Equal(dia, binds["venceDia"]);

        Assert.Equal(new RegistroAuditoria(ApiKeysAuditoriaTipos.Emitir, Actor, null, "Llave de API 41 (Acueducto Norte)", null,
            "Prefijo ato_AbC1d2E3, vence 2027-11-27 23:59:59"), Assert.Single(db.Auditorias));
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.All(db.CommandTransactions.Skip(1), Assert.NotNull);
        // The hash only travels in the INSERT of the key; no other statement (the audit included) carries it.
        Assert.Single(db.Commands, c => c.Binds.Values.OfType<string>().Any(v => v.Contains(Hash, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Emitir_WithoutExpiry_AuditsSinVencimiento()
    {
        var db = new AudRecConnection().Responder("SAUGE_APIKEY.NEXTVAL", Ids("ID", 42));

        await Repo(db).Repositorio.EmitirAsync(new ApiKeyNueva("Aseo", null, "ato_ZzYy0099", Hash, null), Actor, default);

        var insert = Assert.Single(db.Commands, c => c.Sql.StartsWith("INSERT INTO AUGE_APIKEY", StringComparison.Ordinal));
        Assert.Null(insert.Binds["venceDia"]);
        Assert.Null(insert.Binds["descripcion"]);
        Assert.Equal("Prefijo ato_ZzYy0099, sin vencimiento", Assert.Single(db.Auditorias).ValorNuevo);
    }

    // The database refuses an expiry day whose end is not later than its clock: nothing inserted, nothing audited.
    [Fact]
    public async Task Emitir_ExpiryNotLaterThanTheDatabaseClock_ReturnsNull_AndWritesNothing()
    {
        var db = new AudRecConnection { FilasAfectadas = (sql, _) => sql.StartsWith("INSERT INTO AUGE_APIKEY", StringComparison.Ordinal) ? 0 : 1 }
            .Responder("SAUGE_APIKEY.NEXTVAL", Ids("ID", 43));

        var id = await Repo(db).Repositorio.EmitirAsync(new ApiKeyNueva("Aseo", null, "ato_ZzYy0099", Hash, new DateTime(2026, 11, 26)), Actor, default);

        Assert.Null(id);
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // ---------- Revoke ----------

    [Theory]
    [InlineData("ACTIVA", "Activa")]
    [InlineData("VENCIDA", "Vencida")]
    public async Task Revocar_LocksTheRow_MarksItRevoked_AndAuditsInOneTransaction(string estado, string anterior)
    {
        var db = new AudRecConnection().Responder("FOR UPDATE", Tabla(FilaRevocar, [9m, "Acueducto", "ato_AbC1d2E3", 0m, estado]));

        var resultado = await Repo(db).Repositorio.RevocarAsync(9, "Fin del contrato", Actor, default);

        Assert.Equal(ApiKeyRevocacionResultado.Revocada, resultado);
        Assert.Equal("SELECT k.APIK_ID, k.APIK_CLIENTE, k.APIK_PREFIJO, k.APIK_REVOCADA, " + Estado + " FROM AUGE_APIKEY k WHERE k.APIK_ID = :id FOR UPDATE",
            db.Commands[0].Sql);
        var (sql, binds) = Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE AUGE_APIKEY", StringComparison.Ordinal));
        Assert.Equal("UPDATE AUGE_APIKEY SET APIK_REVOCADA = 1, APIK_FECHAREVOCACION = SYSTIMESTAMP, APIK_REVOCADAPOR = :actor, APIK_MOTIVOREVOCACION = :motivo "
            + "WHERE APIK_ID = :id AND APIK_REVOCADA = 0", sql);
        Assert.Equal(9L, Convert.ToInt64(binds["id"]));
        Assert.Equal(Actor, Convert.ToInt64(binds["actor"]));
        Assert.Equal("Fin del contrato", binds["motivo"]);
        Assert.Equal(new RegistroAuditoria(ApiKeysAuditoriaTipos.Revocar, Actor, null, "Llave de API 9 (Acueducto)", anterior,
            "Revocada (prefijo ato_AbC1d2E3). Motivo: Fin del contrato"), Assert.Single(db.Auditorias));
        Assert.All(db.CommandTransactions, Assert.NotNull);
        Assert.Equal(["begin", "commit"], db.TransactionEvents);
        Assert.DoesNotContain(db.Sqls, s => s.Contains("APIK_HASH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Revocar_WithoutReason_StoresNull_AndAuditsRevocada()
    {
        var db = new AudRecConnection().Responder("FOR UPDATE", Tabla(FilaRevocar, [9m, "Acueducto", "ato_AbC1d2E3", 0m, "ACTIVA"]));

        await Repo(db).Repositorio.RevocarAsync(9, null, Actor, default);

        Assert.Null(Assert.Single(db.Commands, c => c.Sql.StartsWith("UPDATE AUGE_APIKEY", StringComparison.Ordinal)).Binds["motivo"]);
        Assert.Equal("Revocada (prefijo ato_AbC1d2E3)", Assert.Single(db.Auditorias).ValorNuevo);
    }

    [Fact]
    public async Task Revocar_UnknownKey_IsNoEncontrada_AndWritesNothing()
    {
        var db = new AudRecConnection();

        var resultado = await Repo(db).Repositorio.RevocarAsync(404, "x", Actor, default);

        Assert.Equal(ApiKeyRevocacionResultado.NoEncontrada, resultado);
        Assert.Single(db.Commands);
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    [Fact]
    public async Task Revocar_AlreadyRevoked_IsYaRevocada_AndWritesNothing()
    {
        var db = new AudRecConnection().Responder("FOR UPDATE", Tabla(FilaRevocar, [9m, "Acueducto", "ato_AbC1d2E3", 1m, "REVOCADA"]));

        var resultado = await Repo(db).Repositorio.RevocarAsync(9, "x", Actor, default);

        Assert.Equal(ApiKeyRevocacionResultado.YaRevocada, resultado);
        Assert.DoesNotContain(db.Sqls, s => s.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Empty(db.Auditorias);
        Assert.Equal(["begin", "rollback"], db.TransactionEvents);
    }

    // ---------- Script not applied ----------

    [Theory]
    [InlineData(942, "FROM AUGE_APIKEY", "listar")]
    [InlineData(942, "INSERT INTO AUGE_APIKEY", "emitir")]
    [InlineData(2289, "SAUGE_APIKEY.NEXTVAL", "emitir")]
    [InlineData(942, "FOR UPDATE", "revocar")]
    public async Task MissingTableOrSequence_IsApiKeysNoInstaladas_LoggedOncePerProcess(int ora, string fragmento, string operacion)
    {
        var aviso = new OnceWarningLatch();
        var db = new AudRecConnection { FailWith = sql => sql.Contains(fragmento, StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(ora) : null }
            .Responder("SAUGE_APIKEY.NEXTVAL", Ids("ID", 41), Ids("ID", 42));
        var (repositorio, logger) = Repo(db, aviso);

        for (var vez = 0; vez < 2; vez++)
        {
            Func<Task> llamada = operacion switch
            {
                "listar" => () => repositorio.ListarAsync(default),
                "emitir" => () => repositorio.EmitirAsync(new ApiKeyNueva("Aseo", null, "ato_ZzYy0099", Hash, null), Actor, default),
                _ => () => repositorio.RevocarAsync(9, null, Actor, default)
            };
            var error = await Assert.ThrowsAsync<ApiKeysNoInstaladasException>(llamada);
            Assert.Equal(ora, Assert.IsType<OracleException>(error.InnerException).Number);
        }

        var (nivel, mensaje) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, nivel);
        Assert.Contains("F7-T2-APIKEYS.sql", mensaje);
        Assert.DoesNotContain(Hash, mensaje);
        Assert.Empty(db.Auditorias);
        Assert.DoesNotContain("commit", db.TransactionEvents);
    }

    // The audit table missing (F5 scripts) is reported by AuditoriaEscritura as usual, not as missing key tables.
    [Fact]
    public async Task MissingAuditTable_IsNotMistakenForMissingKeyTables_AndNothingCommits()
    {
        var db = new AudRecConnection { FailWith = sql => sql.StartsWith("INSERT INTO AUGE_AUDITORIA", StringComparison.Ordinal) ? SuperAdminRepositoryFailClosedTests.MakeOra(942) : null }
            .Responder("SAUGE_APIKEY.NEXTVAL", Ids("ID", 41));
        var (repositorio, logger) = Repo(db);

        var error = await Assert.ThrowsAsync<OracleException>(() => repositorio.EmitirAsync(new ApiKeyNueva("Aseo", null, "ato_ZzYy0099", Hash, null), Actor, default));

        Assert.Equal(942, error.Number);
        Assert.DoesNotContain("commit", db.TransactionEvents);
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains("F7-T2-APIKEYS.sql", StringComparison.Ordinal));
    }

    private sealed class ListLogger : ILogger<ApiKeysRepository>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
