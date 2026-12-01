using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Tests;

/// <summary>
/// KPI cards of the Logs de acceso screen (GET logsAcceso/resumen): one aggregate query over every row the list's
/// filter matches. The SQL is pinned on the recording connection (same WHERE and binds as the list count, no sort)
/// and its counts are checked by running it on SQLite (same bind-variable syntax).
/// </summary>
public sealed class LogAccesoResumenTests : IDisposable
{
    private const string Select = "SELECT COUNT(*) AS TOTAL,"
        + " COUNT(CASE WHEN LOAC_EVENTO = 'LOGIN' AND LOAC_RESULTADO = 'EXITOSO' THEN 1 END) AS INGRESOS_EXITOSOS,"
        + " COUNT(CASE WHEN LOAC_RESULTADO = 'FALLIDO' THEN 1 END) AS FALLIDOS,"
        + " COUNT(CASE WHEN LOAC_EVENTO = 'BLOQUEO_SEGUNDO_FACTOR' THEN 1 END) AS BLOQUEOS,"
        + " COUNT(DISTINCT LOAC_SISU_ID) AS USUARIOS,"
        + " COUNT(DISTINCT LOAC_IP) AS IPS"
        + " FROM AUGE_LOGACCESO";

    private readonly string ruta = Path.Combine(Path.GetTempPath(), $"veolia-logacceso-resumen-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Resumir_IsOneAggregateQuery_WithTheListWhereAndBinds_AndNoSort()
    {
        var filtro = new LogAccesoFiltro(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27), "Ana_%", "FALLIDO",
            HoraDesde: 8, HoraHasta: 17, Sistema: 77, TipoUsuario: TiposUsuario.Normal, Evento: "LOGIN", Ip: "10.0", SisuId: 4242,
            Orden: LogAccesoOrden.Usuario, Ascendente: true);
        var lista = new F4RecConnection { Scalar = 0m };
        await Repository(lista).ConsultarAsync(filtro, 1, 10, default);
        var db = new F4RecConnection();
        db.Results.Enqueue(Fila(12m, 5m, 6m, 1m, 4m, 3m));

        var resumen = await Repository(db).ResumirAsync(filtro, default);

        var (sql, binds) = Assert.Single(db.Commands);
        var where = lista.Commands[0].Sql["SELECT COUNT(*) FROM AUGE_LOGACCESO".Length..];
        Assert.StartsWith(" WHERE ", where);
        Assert.Equal(Select + where, sql);
        Assert.Equal(lista.Commands[0].Binds, binds);
        Assert.Equal(new LogAccesoResumen(12, 5, 6, 1, 4, 3), resumen);
    }

    [Fact]
    public async Task Resumir_WithoutFilters_ReadsTheWholeLog()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(Fila(0m, 0m, 0m, 0m, 0m, 0m));

        var resumen = await Repository(db).ResumirAsync(new LogAccesoFiltro(null, null, null, null), default);

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal(Select, sql);
        Assert.Empty(binds);
        Assert.Equal(LogAccesoResumen.Vacio, resumen);
    }

    [Fact]
    public async Task Resumir_Ora942_ReturnsZeros_WithOneWarning()
    {
        var logger = new F4ListLogger<LogAccesoRepository>();
        var latch = new OnceWarningLatch();
        var factory = new F4RecFactory(new F4RecConnection { OpenError = SuperAdminRepositoryFailClosedTests.MakeOra(942) });

        var primero = await new LogAccesoRepository(factory, logger, latch).ResumirAsync(new LogAccesoFiltro(null, null, null, null), default);
        var segundo = await new LogAccesoRepository(factory, logger, latch).ResumirAsync(new LogAccesoFiltro(null, null, null, "FALLIDO"), default);

        Assert.Equal(LogAccesoResumen.Vacio, primero);
        Assert.Equal(LogAccesoResumen.Vacio, segundo);
        Assert.Contains("F4-T3-LOGACCESO.sql", Assert.Single(logger.Entries).Message);
    }

    public static TheoryData<LogAccesoFiltro, LogAccesoResumen> Casos => new()
    {
        // Every row: logins ok 1 and 6; failed 2, 3, 4 and the lockout 5; accounts 1 and 2 (row 3 has none); IP of row 7 is null.
        { new LogAccesoFiltro(null, null, null, null), new LogAccesoResumen(8, 2, 4, 1, 2, 3) },
        { new LogAccesoFiltro(null, null, null, LogAccesoResultados.Fallido), new LogAccesoResumen(4, 0, 4, 1, 2, 2) },
        { new LogAccesoFiltro(null, null, "ANA", null), new LogAccesoResumen(4, 1, 1, 0, 1, 2) },
        { new LogAccesoFiltro(new DateTime(2026, 11, 20), new DateTime(2026, 11, 22), null, null), new LogAccesoResumen(6, 2, 4, 1, 2, 3) },
        // Superadmin: the event flag or the current user flag (user 2's failed rows are stored with flag 0).
        { new LogAccesoFiltro(null, null, null, null, TipoUsuario: TiposUsuario.SuperAdmin), new LogAccesoResumen(3, 1, 2, 1, 1, 1) },
        { new LogAccesoFiltro(null, null, null, null, TipoUsuario: TiposUsuario.Normal), new LogAccesoResumen(5, 1, 2, 0, 1, 2) },
        { new LogAccesoFiltro(null, null, null, null, Sistema: 1), new LogAccesoResumen(3, 1, 1, 0, 1, 2) },
        { new LogAccesoFiltro(null, null, null, null, Evento: LogAccesoEventos.Login), new LogAccesoResumen(4, 2, 2, 0, 2, 3) },
        { new LogAccesoFiltro(null, null, null, null, Ip: "0.0.2"), new LogAccesoResumen(2, 0, 2, 0, 1, 1) },
        { new LogAccesoFiltro(null, null, null, null, SisuId: 2, Orden: LogAccesoOrden.Resultado), new LogAccesoResumen(3, 1, 2, 1, 1, 1) },
        { new LogAccesoFiltro(null, null, "nadie", null), LogAccesoResumen.Vacio }
    };

    [Theory]
    [MemberData(nameof(Casos))]
    public async Task Resumir_CountsTheFilteredRows_OnSqlite(LogAccesoFiltro filtro, LogAccesoResumen esperado)
    {
        var fabrica = new FabricaSqlite($"Data Source={ruta}");
        using (var conexion = fabrica.CreateConnection())
        {
            conexion.Open();
            conexion.Execute(@"
CREATE TABLE AUGE_SISUSUARIO (SISU_ID INTEGER PRIMARY KEY, SISU_CORREO TEXT, SISU_SUPERADMIN INTEGER);
CREATE TABLE AUGE_LOGACCESO (LOAC_ID INTEGER PRIMARY KEY, LOAC_FECHA TEXT, LOAC_EVENTO TEXT, LOAC_RESULTADO TEXT, LOAC_MOTIVO TEXT,
    LOAC_SISU_ID INTEGER, LOAC_CORREO TEXT, LOAC_SUPERADMIN INTEGER, LOAC_SIST_ID INTEGER, LOAC_IP TEXT, LOAC_USERAGENT TEXT);
INSERT INTO AUGE_SISUSUARIO VALUES (1, 'ana@veolia.com', 0);
INSERT INTO AUGE_SISUSUARIO VALUES (2, 'root@veolia.com', 1);");
            var filas = new (int Id, DateTime Fecha, string Evento, string Resultado, string? Motivo, long? SisuId, string Correo, int Sa, int? Sist, string? Ip)[]
            {
                (1, new DateTime(2026, 11, 20, 8, 0, 0), "LOGIN", "EXITOSO", null, 1, "ana@veolia.com", 0, 1, "10.0.0.1"),
                (2, new DateTime(2026, 11, 20, 9, 0, 0), "LOGIN", "FALLIDO", "CLAVE_INCORRECTA", 1, "ana@veolia.com", 0, 1, "10.0.0.2"),
                (3, new DateTime(2026, 11, 20, 10, 0, 0), "LOGIN", "FALLIDO", "USUARIO_INEXISTENTE", null, "ghost@x.com", 0, null, "10.0.0.2"),
                (4, new DateTime(2026, 11, 21, 8, 0, 0), "SEGUNDO_FACTOR", "FALLIDO", "SEGUNDO_FACTOR_INVALIDO", 2, "root@veolia.com", 0, null, "10.0.0.3"),
                (5, new DateTime(2026, 11, 21, 8, 1, 0), "BLOQUEO_SEGUNDO_FACTOR", "FALLIDO", "SEGUNDO_FACTOR_BLOQUEADO", 2, "root@veolia.com", 0, null, "10.0.0.3"),
                (6, new DateTime(2026, 11, 21, 9, 0, 0), "LOGIN", "EXITOSO", null, 2, "root@veolia.com", 1, 2, "10.0.0.3"),
                (7, new DateTime(2026, 11, 22, 12, 0, 0), "LOGOUT", "EXITOSO", null, 1, "ana@veolia.com", 0, 1, null),
                (8, new DateTime(2026, 11, 22, 13, 0, 0), "SEGUNDO_FACTOR", "EXITOSO", null, 1, "ana@veolia.com", 0, null, "10.0.0.1")
            };
            foreach (var f in filas)
            {
                conexion.Execute(
                    "INSERT INTO AUGE_LOGACCESO VALUES (@Id, @Fecha, @Evento, @Resultado, @Motivo, @SisuId, @Correo, @Sa, @Sist, @Ip, NULL)",
                    new { f.Id, f.Fecha, f.Evento, f.Resultado, f.Motivo, f.SisuId, f.Correo, f.Sa, f.Sist, f.Ip });
            }
        }

        var resumen = await new LogAccesoRepository(fabrica, new F4ListLogger<LogAccesoRepository>(), new OnceWarningLatch())
            .ResumirAsync(filtro, default);

        Assert.Equal(esperado, resumen);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(ruta);
    }

    private static LogAccesoRepository Repository(F4RecConnection db)
        => new(new F4RecFactory(db), new F4ListLogger<LogAccesoRepository>(), new OnceWarningLatch());

    /// <summary>The aggregate row as Oracle returns it (NUMBER as decimal).</summary>
    private static DataTable Fila(params decimal[] valores)
    {
        var table = new DataTable();
        foreach (var columna in new[] { "TOTAL", "INGRESOS_EXITOSOS", "FALLIDOS", "BLOQUEOS", "USUARIOS", "IPS" })
        {
            table.Columns.Add(columna, typeof(decimal));
        }

        table.Rows.Add(valores.Cast<object>().ToArray());
        return table;
    }

    private sealed class FabricaSqlite(string cadena) : IOracleConnectionFactory
    {
        public IDbConnection CreateConnection() => new SqliteConnection(cadena);
    }
}
