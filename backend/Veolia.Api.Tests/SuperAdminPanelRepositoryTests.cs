using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Panel;

namespace Veolia.Api.Tests;

/// <summary>
/// superadmin-panel T2: SQL behind the panel. Read-only aggregates over AUGE_LOGACCESO / AUGE_AUDITORIA
/// (VEOLIA_SEG via synonyms), AUGE_SISUSUARIO and AUGE_SISTEMA; every filter value is a bind variable, the
/// audit ignores Sistema / Tipo de usuario, and a missing script (ORA-00942 / ORA-00904) gives empty
/// figures with one warning per process. No database is used: a recording connection captures SQL and binds.
/// </summary>
public sealed class SuperAdminPanelRepositoryTests
{
    private static readonly DateTime D20 = new(2026, 11, 20);
    private static readonly DateTime D27 = new(2026, 11, 27);
    private static readonly PanelConsulta Filtrada = new(D20, new DateTime(2026, 11, 26), 7, 18, 77, TiposUsuario.SuperAdmin);
    private static readonly PanelConsulta SinFiltros = new(D20, new DateTime(2026, 11, 26), null, null, null, null);

    private static readonly PanelRangosResumen Rangos = new(
        new PanelRango(D20, D27),
        new PanelRango(new DateTime(2026, 11, 13), D20),
        new PanelRango(new DateTime(2026, 11, 26), D27),
        new PanelRango(D20, D27));

    private const string Ingreso = "LOAC_EVENTO = 'LOGIN' AND LOAC_RESULTADO = 'EXITOSO'";
    private const string SuperAdminCond = "(LOAC_SUPERADMIN = 1 OR EXISTS (SELECT 1 FROM AUGE_SISUSUARIO su WHERE su.SISU_ID = LOAC_SISU_ID AND su.SISU_SUPERADMIN = 1))";

    // ---------- Resumen (S2) ----------

    // T2b: log, audit and active users are three statements, so each one falls back on its own.
    [Fact]
    public async Task Resumen_LogAuditAndActiveUsersStatements_AllFiltersBound()
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(LogResumen([210m, 200m, 12m, 16m, 40m, 38m, 31m, 210m, "CLAVE_INCORRECTA", 8m]));
        db.Results.Enqueue(Tabla(["CAMBIOS", "CAMBIOS_ANTERIOR", "TIPO_PRINCIPAL", "TIPO_PRINCIPAL_N"], [9m, 6m, "ASIGNACION_MENUS", 4m]));
        db.Results.Enqueue(Habilitados(64m));

        var datos = await Repository(db).ResumenAsync(Filtrada, Rangos, default);

        Assert.Equal(new PanelResumenDatos(210, 200, 12, 16, 40, 38, 31, 210, 64, "CLAVE_INCORRECTA", 8, 9, 6, "ASIGNACION_MENUS", 4), datos);
        Assert.False(datos.Degradado);
        Assert.Equal(3, db.Commands.Count);
        var (log, binds) = db.Commands[0];
        Assert.Contains("FROM AUGE_LOGACCESO WHERE ((LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta) OR (LOAC_FECHA >= :anteriorDesde AND LOAC_FECHA < :anteriorHasta) OR (LOAC_FECHA >= :sieteDesde AND LOAC_FECHA < :sieteHasta))", log);
        Assert.Contains("AND EXTRACT(HOUR FROM LOAC_FECHA) BETWEEN :horaDesde AND :horaHasta AND LOAC_SIST_ID = :sistema AND " + SuperAdminCond, log);
        Assert.Contains("COUNT(DISTINCT CASE WHEN LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta AND " + Ingreso + " THEN LOAC_SISU_ID END) AS USUARIOS", log);
        Assert.Contains("GROUP BY LOAC_MOTIVO ORDER BY N DESC, LOAC_MOTIVO NULLS LAST FETCH FIRST 1 ROW ONLY", log);
        Assert.DoesNotContain("HABILITADOS", log);
        Assert.DoesNotContain("AUGE_SISUSUARIO hu", log);
        Assert.Equal(D20, binds["desde"]);
        Assert.Equal(D27, binds["hasta"]);
        Assert.Equal(new DateTime(2026, 11, 13), binds["anteriorDesde"]);
        Assert.Equal(D20, binds["anteriorHasta"]);
        Assert.Equal(new DateTime(2026, 11, 26), binds["hoyDesde"]);
        Assert.Equal(D27, binds["hoyHasta"]);
        Assert.Equal(D20, binds["sieteDesde"]);
        Assert.Equal(D27, binds["sieteHasta"]);
        Assert.Equal((7, 18, 77), (binds["horaDesde"], binds["horaHasta"], binds["sistema"]));
        Assert.DoesNotContain("77", log);
        Assert.DoesNotContain("2026", log);

        var (audit, auditBinds) = db.Commands[1];
        Assert.Contains("FROM AUGE_AUDITORIA WHERE ((AUDI_FECHA >= :desde AND AUDI_FECHA < :hasta) OR (AUDI_FECHA >= :anteriorDesde AND AUDI_FECHA < :anteriorHasta)) AND EXTRACT(HOUR FROM AUDI_FECHA) BETWEEN :horaDesde AND :horaHasta", audit);
        Assert.Contains("GROUP BY AUDI_TIPO ORDER BY N DESC, AUDI_TIPO FETCH FIRST 1 ROW ONLY", audit);
        Assert.DoesNotContain("SIST", audit);
        Assert.DoesNotContain("SUPERADMIN", audit);
        Assert.False(auditBinds.ContainsKey("sistema"));
        Assert.Equal((7, 18), (auditBinds["horaDesde"], auditBinds["horaHasta"]));

        var (habilitados, habilitadosBinds) = db.Commands[2];
        Assert.Equal("SELECT COUNT(*) AS HABILITADOS FROM AUGE_SISUSUARIO hu WHERE hu.SISU_ESTADO = 1 AND EXISTS (SELECT 1 FROM AUGE_USUASISTEMA us WHERE us.USUA_ID = hu.SISU_ID AND us.SIST_ID = :sistema AND us.USSI_ESTADO = 1) AND hu.SISU_SUPERADMIN = 1", habilitados);
        Assert.Equal(77, Assert.Single(habilitadosBinds, b => b.Key == "sistema").Value);
        Assert.Single(habilitadosBinds);
    }

    // Without a previous period (before retention) the previous range is empty; no optional filter appears.
    [Fact]
    public async Task Resumen_WithoutPreviousPeriodOrFilters_BindsAnEmptyPreviousRange_AndSumsOfNothingAreZero()
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(LogResumen([null, null, null, null, 0m, 0m, null, null, null, 0m]));
        db.Results.Enqueue(Tabla(["CAMBIOS", "CAMBIOS_ANTERIOR", "TIPO_PRINCIPAL", "TIPO_PRINCIPAL_N"], [null, null, null, 0m]));
        db.Results.Enqueue(Habilitados(64m));

        var datos = await Repository(db).ResumenAsync(SinFiltros, Rangos with { Anterior = null }, default);

        Assert.Equal(PanelResumenDatos.Vacio with { Habilitados = 64 }, datos);
        foreach (var (sql, binds) in db.Commands.Take(2))
        {
            Assert.Equal(D20, binds["anteriorDesde"]);
            Assert.Equal(D20, binds["anteriorHasta"]);
            Assert.DoesNotContain("BETWEEN :horaDesde", sql);
            Assert.False(binds.ContainsKey("sistema"));
            Assert.False(binds.ContainsKey("horaDesde"));
        }

        Assert.Equal("SELECT COUNT(*) AS HABILITADOS FROM AUGE_SISUSUARIO hu WHERE hu.SISU_ESTADO = 1", db.Commands[2].Sql);
        Assert.Empty(db.Commands[2].Binds);
        Assert.DoesNotContain("LOAC_SUPERADMIN", db.Commands[0].Sql);
    }

    [Fact]
    public async Task Resumen_NormalUsers_ExcludeSuperAdminsInLogAndActiveUsers()
    {
        var db = new PanelRecConnection();

        await Repository(db).ResumenAsync(SinFiltros with { TipoUsuario = TiposUsuario.Normal }, Rangos, default);

        Assert.Contains("AND NOT " + SuperAdminCond, db.Commands[0].Sql);
        Assert.EndsWith("WHERE hu.SISU_ESTADO = 1 AND NVL(hu.SISU_SUPERADMIN, 0) = 0", db.Commands[2].Sql);
    }

    // The audit script missing (ORA-00942) leaves the access figures; the log missing leaves the audit ones and
    // the active users (T2b: HABILITADOS no longer drops to 0 with the log). Both answers are flagged degraded.
    [Fact]
    public async Task Resumen_EachSourceFailsToZeroIndependently_Degraded_WithOneWarning()
    {
        var logger = new F4ListLogger<PanelRepository>();
        var latch = new OnceWarningLatch();
        var db = new PanelRecConnection();
        db.Results.Enqueue(SuperAdminRepositoryFailClosedTests.MakeOra(942));
        db.Results.Enqueue(Tabla(["CAMBIOS", "CAMBIOS_ANTERIOR", "TIPO_PRINCIPAL", "TIPO_PRINCIPAL_N"], [3m, 1m, "USUARIO_CREADO", 2m]));
        db.Results.Enqueue(Habilitados(64m));
        db.Results.Enqueue(LogResumen([5m, 0m, 0m, 0m, 1m, 0m, 5m, 5m, null, 0m]));
        db.Results.Enqueue(SuperAdminRepositoryFailClosedTests.MakeOra(942));
        db.Results.Enqueue(Habilitados(3m));
        var repository = new PanelRepository(new PanelRecFactory(db), logger, latch);

        var sinLog = await repository.ResumenAsync(SinFiltros, Rangos, default);
        var sinAuditoria = await repository.ResumenAsync(SinFiltros, Rangos, default);

        Assert.Equal(PanelResumenDatos.Vacio with { Habilitados = 64, Cambios = 3, CambiosAnterior = 1, TipoPrincipal = "USUARIO_CREADO", TipoPrincipalCantidad = 2, Degradado = true }, sinLog);
        Assert.Equal(PanelResumenDatos.Vacio with { Ingresos = 5, Usuarios = 1, IngresosHoy = 5, IngresosSieteDias = 5, Habilitados = 3, Degradado = true }, sinAuditoria);
        Assert.Equal(6, db.Commands.Count);
        var warning = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("F4-T3-LOGACCESO.sql", warning.Message);
        Assert.Contains("F5-T4-AUDITORIA.sql", warning.Message);
    }

    // F6 not applied (SISU_SUPERADMIN missing, ORA-00904): only the active users fall back.
    [Fact]
    public async Task Resumen_ActiveUsersMissingColumn_KeepsLogAndAudit_Degraded()
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(LogResumen([5m, 2m, 1m, 0m, 1m, 1m, 5m, 5m, "CLAVE_INCORRECTA", 1m]));
        db.Results.Enqueue(Tabla(["CAMBIOS", "CAMBIOS_ANTERIOR", "TIPO_PRINCIPAL", "TIPO_PRINCIPAL_N"], [3m, 1m, "USUARIO_CREADO", 2m]));
        db.Results.Enqueue(SuperAdminRepositoryFailClosedTests.MakeOra(904));

        var datos = await Repository(db).ResumenAsync(SinFiltros with { TipoUsuario = TiposUsuario.SuperAdmin }, Rangos, default);

        Assert.Equal(new PanelResumenDatos(5, 2, 1, 0, 1, 1, 5, 5, 0, "CLAVE_INCORRECTA", 1, 3, 1, "USUARIO_CREADO", 2, Degradado: true), datos);
    }

    // Only ORA-00942 / ORA-00904 fall back; any other error of any statement propagates.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Resumen_OtherOracleErrorInAnyStatement_Propagates(int sentencia)
    {
        var logger = new F4ListLogger<PanelRepository>();
        var db = new PanelRecConnection();
        object[] resultados =
        [
            LogResumen([5m, 2m, 1m, 0m, 1m, 1m, 5m, 5m, null, 0m]),
            Tabla(["CAMBIOS", "CAMBIOS_ANTERIOR", "TIPO_PRINCIPAL", "TIPO_PRINCIPAL_N"], [3m, 1m, "USUARIO_CREADO", 2m]),
            Habilitados(3m)
        ];
        resultados[sentencia] = SuperAdminRepositoryFailClosedTests.MakeOra(1031);
        foreach (var resultado in resultados)
        {
            db.Results.Enqueue(resultado);
        }

        var ex = await Assert.ThrowsAsync<OracleException>(() => new PanelRepository(new PanelRecFactory(db), logger, new OnceWarningLatch()).ResumenAsync(SinFiltros, Rangos, default));

        Assert.Equal(1031, ex.Number);
        Assert.Equal(sentencia + 1, db.Commands.Count);
        Assert.Empty(logger.Entries);
    }

    // ---------- Calendar and day (S3) ----------

    [Fact]
    public async Task Calendario_GroupsSuccessfulLoginsByDay_WithSystemAndUserTypeOnly()
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(Tabla(["DIA", "INGRESOS"], [new DateTime(2025, 11, 26), 4m], [new DateTime(2026, 11, 16), 12m]));

        var dias = await Repository(db).CalendarioAsync(new PanelRango(new DateTime(2025, 11, 26), D27), 5, TiposUsuario.Normal, default);

        Assert.Equal([new PanelConteoDia(new DateTime(2025, 11, 26), 4), new PanelConteoDia(new DateTime(2026, 11, 16), 12)], dias.Filas);
        Assert.False(dias.Degradado);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal("SELECT TRUNC(LOAC_FECHA) AS DIA, COUNT(*) AS INGRESOS FROM AUGE_LOGACCESO WHERE LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta AND "
            + Ingreso + " AND LOAC_SIST_ID = :sistema AND NOT " + SuperAdminCond + " GROUP BY TRUNC(LOAC_FECHA) ORDER BY DIA", sql);
        Assert.Equal((new DateTime(2025, 11, 26), D27, 5), (binds["desde"], binds["hasta"], binds["sistema"]));
        Assert.Equal(3, binds.Count);
    }

    [Fact]
    public async Task Dia_GroupsEventsByHour()
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(Tabla(["HORA", "INGRESOS", "FALLIDOS", "SALIDAS", "EVENTOS"], [9m, 5m, 1m, 2m, 8m], [14m, 3m, null, 0m, 3m]));

        var horas = await Repository(db).DiaAsync(new PanelRango(new DateTime(2026, 11, 16), new DateTime(2026, 11, 17)), null, null, default);

        Assert.Equal([new PanelConteoHora(9, 5, 1, 2, 8), new PanelConteoHora(14, 3, 0, 0, 3)], horas.Filas);
        Assert.False(horas.Degradado);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal("SELECT EXTRACT(HOUR FROM LOAC_FECHA) AS HORA, SUM(CASE WHEN " + Ingreso + " THEN 1 ELSE 0 END) AS INGRESOS, "
            + "SUM(CASE WHEN LOAC_EVENTO = 'LOGIN' AND LOAC_RESULTADO = 'FALLIDO' THEN 1 ELSE 0 END) AS FALLIDOS, "
            + "SUM(CASE WHEN LOAC_EVENTO = 'LOGOUT' AND LOAC_RESULTADO = 'EXITOSO' THEN 1 ELSE 0 END) AS SALIDAS, COUNT(*) AS EVENTOS "
            + "FROM AUGE_LOGACCESO WHERE LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta GROUP BY EXTRACT(HOUR FROM LOAC_FECHA) ORDER BY HORA", sql);
        Assert.Equal(2, binds.Count);
    }

    // ---------- Sistemas, Usuarios, motivos, Actividad reciente (S5) ----------

    [Fact]
    public async Task Sistemas_OneStatement_MergesTotalsHourlySeriesAndActiveSystemNames()
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(Tabla(["K", "SIST_ID", "HORA", "INGRESOS", "INGRESOS_ANTERIOR", "USUARIOS", "FALLIDOS", "NOMBRE"],
            ["S", 2m, -1m, 50m, 40m, 10m, 3m, null],
            ["S", null, -1m, 0m, 0m, 0m, 2m, null],
            ["H", 2m, 9m, 30m, 0m, 0m, 0m, null],
            ["H", 2m, 15m, 20m, 0m, 0m, 0m, null],
            ["N", 1m, -1m, 0m, 0m, 0m, 0m, "VEO-Regulator"],
            ["N", 2m, -1m, 0m, 0m, 0m, 0m, "SUI853"]));

        var resultado = await Repository(db).SistemasAsync(Filtrada with { Sistema = null }, new PanelRango(new DateTime(2026, 11, 13), D20), default);
        var filas = resultado.Filas;

        Assert.False(resultado.Degradado);
        Assert.Equal(3, filas.Count);
        var sui = Assert.Single(filas, f => f.IdSistema == 2);
        Assert.Equal(("SUI853", 50L, 40L, 10L, 3L), (sui.Nombre, sui.Ingresos, sui.IngresosAnterior, sui.Usuarios, sui.Fallidos));
        Assert.Equal(24, sui.IngresosPorHora.Count);
        Assert.Equal((30L, 20L, 50L), (sui.IngresosPorHora[9], sui.IngresosPorHora[15], sui.IngresosPorHora.Sum()));
        var veo = Assert.Single(filas, f => f.IdSistema == 1);
        Assert.Equal(("VEO-Regulator", 0L, 0L), (veo.Nombre, veo.Ingresos, veo.IngresosPorHora.Sum()));
        Assert.Equal((null, 2L), (Assert.Single(filas, f => f.IdSistema is null).Nombre, filas.Single(f => f.IdSistema is null).Fallidos));

        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Contains("WHERE ((LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta) OR (LOAC_FECHA >= :anteriorDesde AND LOAC_FECHA < :anteriorHasta)) AND EXTRACT(HOUR FROM LOAC_FECHA) BETWEEN :horaDesde AND :horaHasta AND " + SuperAdminCond, sql);
        Assert.Contains("GROUP BY LOAC_SIST_ID, EXTRACT(HOUR FROM LOAC_FECHA)", sql);
        Assert.Contains("FROM AUGE_SISTEMA WHERE SIST_ESTADO = 1", sql);
        Assert.DoesNotContain("LOAC_SIST_ID = :sistema", sql);
        Assert.False(binds.ContainsKey("sistema"));
        Assert.Equal((new DateTime(2026, 11, 13), D20), (binds["anteriorDesde"], binds["anteriorHasta"]));
    }

    [Theory]
    [InlineData(PanelOrdenUsuarios.Ingresos, "INGRESOS")]
    [InlineData(PanelOrdenUsuarios.Fallidos, "FALLIDOS")]
    public async Task Usuarios_RankingAndFailedAccounts_BoundedByLimit(string orden, string columna)
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(Tabla(["K", "SISU_ID", "CORREO", "SUPERADMIN", "INGRESOS", "FALLIDOS", "ULTIMO", "MOTIVO", "IP"],
            ["R", 303m, "superadmin@veolia.com", 1m, 20m, 1m, new DateTime(2026, 11, 26, 9, 15, 0), null, null],
            ["R", 202m, "ana@veolia.com", 0m, 0m, 4m, null, null, null],
            ["C", null, "nadie@veolia.com", 0m, 0m, 5m, new DateTime(2026, 11, 25, 8, 0, 0), "USUARIO_INEXISTENTE", "10.0.0.9"],
            ["C", 202m, "ana@veolia.com", 0m, 0m, 4m, new DateTime(2026, 11, 24, 7, 30, 0), "CLAVE_INCORRECTA", "10.0.0.7"]));

        var datos = await Repository(db).UsuariosAsync(Filtrada, orden, 6, default);

        Assert.Equal([new PanelUsuarioFila(303, "superadmin@veolia.com", true, 20, 1, new DateTime(2026, 11, 26, 9, 15, 0)), new PanelUsuarioFila(202, "ana@veolia.com", false, 0, 4, null)],
            datos.Ranking);
        Assert.Equal([new PanelCuentaFallidaFila(null, "nadie@veolia.com", false, 5, new DateTime(2026, 11, 25, 8, 0, 0), "USUARIO_INEXISTENTE", "10.0.0.9"),
                      new PanelCuentaFallidaFila(202, "ana@veolia.com", false, 4, new DateTime(2026, 11, 24, 7, 30, 0), "CLAVE_INCORRECTA", "10.0.0.7")],
            datos.Cuentas);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Contains("WHERE LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta AND EXTRACT(HOUR FROM LOAC_FECHA) BETWEEN :horaDesde AND :horaHasta AND LOAC_SIST_ID = :sistema AND " + SuperAdminCond, sql);
        var metrica = columna == "INGRESOS" ? Ingreso : "LOAC_EVENTO = 'LOGIN' AND LOAC_RESULTADO = 'FALLIDO'";
        Assert.Contains("HAVING SUM(CASE WHEN " + metrica + " THEN 1 ELSE 0 END) > 0 ORDER BY " + columna + " DESC", sql);
        Assert.Contains("FROM AUGE_LOGACCESO l LEFT JOIN AUGE_SISUSUARIO cu ON cu.SISU_ID = l.LOAC_SISU_ID", sql);
        Assert.Contains("GROUP BY LOAC_SISU_ID, CASE WHEN LOAC_SISU_ID IS NULL THEN LOWER(LOAC_CORREO) END", sql);
        Assert.Contains("MAX(LOAC_MOTIVO) KEEP (DENSE_RANK LAST ORDER BY LOAC_FECHA, LOAC_ID)", sql);
        Assert.Equal(2, Regex.Matches(sql, "FETCH FIRST :limite ROWS ONLY").Count);
        Assert.Equal(6, binds["limite"]);
        Assert.DoesNotContain("77", sql);
    }

    [Fact]
    public async Task Usuarios_UnknownOrder_IsRejectedBeforeAnySql()
    {
        var db = new PanelRecConnection();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository(db).UsuariosAsync(SinFiltros, "CORREO; DROP TABLE X", 6, default));

        Assert.Empty(db.Commands);
    }

    [Fact]
    public async Task Motivos_CountsReasonsHoursAndRepeatedAccounts_InOneStatement()
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(Tabla(["K", "CLAVE", "N"],
            ["M", "CLAVE_INCORRECTA", 12m], ["M", null, 3m], ["H", "8", 3m], ["H", "10", 7m], ["C", null, 2m]));

        var datos = await Repository(db).MotivosAsync(Filtrada, 3, default);

        Assert.Equal([new PanelMotivoConteo("CLAVE_INCORRECTA", 12), new PanelMotivoConteo(null, 3)], datos.Motivos);
        Assert.Equal((24, 3L, 7L, 10L), (datos.PorHora.Count, datos.PorHora[8], datos.PorHora[10], datos.PorHora.Sum()));
        Assert.Equal(2, datos.CuentasConMinimo);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Contains("WHERE LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta AND LOAC_EVENTO = 'LOGIN' AND LOAC_RESULTADO = 'FALLIDO' AND EXTRACT(HOUR FROM LOAC_FECHA) BETWEEN :horaDesde AND :horaHasta AND LOAC_SIST_ID = :sistema", sql);
        Assert.Contains("HAVING COUNT(*) >= :minimoCuenta", sql);
        Assert.Equal(3, binds["minimoCuenta"]);
    }

    // T2b: the newest rows are a plain top-N (no COUNT(*) OVER () before FETCH FIRST, so Oracle can stop early);
    // the period total is a separate COUNT run only when the top-N is full (otherwise it is the rows read).
    [Fact]
    public async Task Actividad_NewestAccessEventsWithFilters_AndNewestAuditRowsWithHoursOnly()
    {
        var db = new PanelRecConnection();
        db.Results.Enqueue(Tabla(["LOAC_ID", "LOAC_FECHA", "LOAC_EVENTO", "LOAC_RESULTADO", "LOAC_MOTIVO", "LOAC_SISU_ID", "LOAC_CORREO", "SUPERADMIN", "LOAC_SIST_ID", "SIST_NOMBRE", "LOAC_IP"],
            [9m, new DateTime(2026, 11, 26, 10, 31, 40), "LOGIN", "FALLIDO", "CLAVE_INCORRECTA", 202m, "ana@veolia.com", 0m, 1m, "VEO-Regulator", "10.0.0.7"],
            [8m, new DateTime(2026, 11, 26, 10, 0, 0), "LOGOUT", "EXITOSO", null, null, null, 1m, null, null, null]));
        db.Results.Enqueue(Tabla(["TOTAL"], [40m]));
        db.Results.Enqueue(Tabla(["AUDI_ID", "AUDI_FECHA", "AUDI_TIPO", "AUDI_SISU_ACTOR", "AUDI_ACTOR_CORREO", "AUDI_SISU_OBJETIVO", "AUDI_OBJETIVO_CORREO", "AUDI_CAMPO", "AUDI_VALOR_ANTERIOR", "AUDI_VALOR_NUEVO"],
            [5m, new DateTime(2026, 11, 26, 10, 15, 0), "POLITICA_CLAVE", 303m, "superadmin@veolia.com", null, null, "Vigencia (días)", "90", "60"]));

        var datos = await Repository(db).ActividadAsync(Filtrada, 2, default);

        Assert.Equal([new PanelEventoAcceso(9, new DateTime(2026, 11, 26, 10, 31, 40), "LOGIN", "FALLIDO", "CLAVE_INCORRECTA", 202, "ana@veolia.com", false, 1, "VEO-Regulator", "10.0.0.7"),
                      new PanelEventoAcceso(8, new DateTime(2026, 11, 26, 10, 0, 0), "LOGOUT", "EXITOSO", null, null, null, true, null, null, null)], datos.Accesos);
        Assert.Equal(40, datos.TotalAccesos);
        Assert.Equal([new AuditoriaFila(5, new DateTime(2026, 11, 26, 10, 15, 0), "POLITICA_CLAVE", 303, "superadmin@veolia.com", null, null, "Vigencia (días)", "90", "60")], datos.Cambios);
        Assert.Equal(1, datos.TotalCambios);
        Assert.False(datos.Degradado);

        Assert.Equal(3, db.Commands.Count);
        Assert.All(db.Commands, c => Assert.DoesNotContain("OVER", c.Sql));
        const string FiltrosAcceso = "WHERE LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta AND EXTRACT(HOUR FROM LOAC_FECHA) BETWEEN :horaDesde AND :horaHasta AND LOAC_SIST_ID = :sistema AND " + SuperAdminCond;
        var (acceso, accesoBinds) = db.Commands[0];
        Assert.Contains("LOAC_IP FROM AUGE_LOGACCESO " + FiltrosAcceso + " ORDER BY LOAC_FECHA DESC, LOAC_ID DESC FETCH FIRST :limite ROWS ONLY", acceso);
        Assert.EndsWith("FETCH FIRST :limite ROWS ONLY", acceso);
        Assert.Equal((2, 77), (accesoBinds["limite"], accesoBinds["sistema"]));
        // The whole "hasta" day (26 Nov) is read: an event at 22:43 is below the exclusive 27 Nov 00:00 bound.
        Assert.Equal((D20, D27), (accesoBinds["desde"], accesoBinds["hasta"]));
        var (conteo, conteoBinds) = db.Commands[1];
        Assert.Equal("SELECT COUNT(*) AS TOTAL FROM AUGE_LOGACCESO " + FiltrosAcceso, conteo);
        Assert.Equal(["desde", "hasta", "horaDesde", "horaHasta", "sistema"], conteoBinds.Keys.Order().ToArray());
        var (auditoria, auditoriaBinds) = db.Commands[2];
        Assert.EndsWith("FROM AUGE_AUDITORIA WHERE AUDI_FECHA >= :desde AND AUDI_FECHA < :hasta AND EXTRACT(HOUR FROM AUDI_FECHA) BETWEEN :horaDesde AND :horaHasta ORDER BY AUDI_FECHA DESC, AUDI_ID DESC FETCH FIRST :limite ROWS ONLY", auditoria);
        Assert.False(auditoriaBinds.ContainsKey("sistema"));
        Assert.Equal((D20, D27), (auditoriaBinds["desde"], auditoriaBinds["hasta"]));
    }

    // A full audit top-N counts the period's audit rows (period and hours only); the access log missing is degraded.
    [Fact]
    public async Task Actividad_FullAuditPage_CountsSeparately_AndMissingLogIsDegraded()
    {
        var logger = new F4ListLogger<PanelRepository>();
        var db = new PanelRecConnection();
        db.Results.Enqueue(SuperAdminRepositoryFailClosedTests.MakeOra(942));
        db.Results.Enqueue(Tabla(["AUDI_ID", "AUDI_FECHA", "AUDI_TIPO", "AUDI_SISU_ACTOR", "AUDI_ACTOR_CORREO", "AUDI_SISU_OBJETIVO", "AUDI_OBJETIVO_CORREO", "AUDI_CAMPO", "AUDI_VALOR_ANTERIOR", "AUDI_VALOR_NUEVO"],
            [5m, new DateTime(2026, 11, 26, 10, 15, 0), "POLITICA_CLAVE", 303m, "superadmin@veolia.com", null, null, "Vigencia (días)", "90", "60"]));
        db.Results.Enqueue(Tabla(["TOTAL"], [9m]));

        var datos = await new PanelRepository(new PanelRecFactory(db), logger, new OnceWarningLatch()).ActividadAsync(SinFiltros, 1, default);

        Assert.Equal((0, 0L, 1, 9L, true), (datos.Accesos.Count, datos.TotalAccesos, datos.Cambios.Count, datos.TotalCambios, datos.Degradado));
        Assert.Equal(3, db.Commands.Count);
        Assert.Equal("SELECT COUNT(*) AS TOTAL FROM AUGE_AUDITORIA WHERE AUDI_FECHA >= :desde AND AUDI_FECHA < :hasta", db.Commands[2].Sql);
        Assert.Equal(["desde", "hasta"], db.Commands[2].Binds.Keys.Order().ToArray());
        Assert.Single(logger.Entries);
    }

    // ---------- Scripts not applied / other errors ----------

    [Theory]
    [InlineData(942)]
    [InlineData(904)]
    public async Task EveryRead_MissingScript_IsEmpty_WithOneWarningPerLatch(int number)
    {
        var logger = new F4ListLogger<PanelRepository>();
        var repository = new PanelRepository(new PanelRecFactory(new PanelRecConnection { OpenError = SuperAdminRepositoryFailClosedTests.MakeOra(number) }), logger, new OnceWarningLatch());
        var rango = new PanelRango(D20, D27);

        Assert.Equal(PanelResumenDatos.Vacio with { Degradado = true }, await repository.ResumenAsync(SinFiltros, Rangos, default));
        var calendario = await repository.CalendarioAsync(rango, null, null, default);
        Assert.Empty(calendario.Filas);
        var dia = await repository.DiaAsync(rango, null, null, default);
        Assert.Empty(dia.Filas);
        var sistemas = await repository.SistemasAsync(SinFiltros, null, default);
        Assert.Empty(sistemas.Filas);
        Assert.True(calendario.Degradado && dia.Degradado && sistemas.Degradado);
        var usuarios = await repository.UsuariosAsync(SinFiltros, PanelOrdenUsuarios.Ingresos, 10, default);
        Assert.Empty(usuarios.Ranking);
        Assert.Empty(usuarios.Cuentas);
        Assert.True(usuarios.Degradado);
        var motivos = await repository.MotivosAsync(SinFiltros, 3, default);
        Assert.Equal((0, 24, 0L, 0L, true), (motivos.Motivos.Count, motivos.PorHora.Count, motivos.PorHora.Sum(), motivos.CuentasConMinimo, motivos.Degradado));
        var actividad = await repository.ActividadAsync(SinFiltros, 8, default);
        Assert.Equal((0, 0L, 0, 0L, true), (actividad.Accesos.Count, actividad.TotalAccesos, actividad.Cambios.Count, actividad.TotalCambios, actividad.Degradado));
        Assert.Single(logger.Entries);
    }

    [Fact]
    public async Task OtherOracleErrors_Propagate()
    {
        var repository = new PanelRepository(new PanelRecFactory(new PanelRecConnection { OpenError = SuperAdminRepositoryFailClosedTests.MakeOra(1031) }),
            new F4ListLogger<PanelRepository>(), new OnceWarningLatch());

        var ex = await Assert.ThrowsAsync<OracleException>(() => repository.CalendarioAsync(new PanelRango(D20, D27), null, null, default));

        Assert.Equal(1031, ex.Number);
    }

    private static PanelRepository Repository(PanelRecConnection db)
        => new(new PanelRecFactory(db), new F4ListLogger<PanelRepository>(), new OnceWarningLatch());

    private static DataTable LogResumen(object?[] fila)
        => Tabla(["INGRESOS", "INGRESOS_ANTERIOR", "FALLIDOS", "FALLIDOS_ANTERIOR", "USUARIOS", "USUARIOS_ANTERIOR", "INGRESOS_HOY", "INGRESOS_SIETE_DIAS", "MOTIVO_PRINCIPAL", "MOTIVO_PRINCIPAL_N"], fila);

    private static DataTable Habilitados(decimal cantidad) => Tabla(["HABILITADOS"], [cantidad]);

    internal static DataTable Tabla(string[] columnas, params object?[][] filas)
    {
        var table = new DataTable();
        foreach (var columna in columnas)
        {
            table.Columns.Add(columna, typeof(object));
        }

        foreach (var fila in filas)
        {
            table.Rows.Add(fila.Select(v => v ?? DBNull.Value).ToArray());
        }

        return table;
    }
}

internal sealed class PanelRecFactory(PanelRecConnection connection) : IOracleConnectionFactory
{
    public IDbConnection CreateConnection() => connection;
}

/// <summary>
/// Records SQL (whitespace-collapsed) and named binds; each reader dequeues a <see cref="DataTable"/> or throws
/// a queued exception (per-statement failures); an empty queue gives an empty table.
/// </summary>
internal sealed class PanelRecConnection : DbConnection
{
    private ConnectionState state = ConnectionState.Closed;
    internal List<(string Sql, Dictionary<string, object?> Binds)> Commands { get; } = [];
    internal Queue<object> Results { get; } = new();
    internal Exception? OpenError { get; init; }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string ConnectionString { get; set; } = string.Empty;
    public override string Database => "panel";
    public override string DataSource => "panel";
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

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
    protected override DbCommand CreateDbCommand() => new PanelRecCommand(this);

    internal DbDataReader Read(DbCommand command)
    {
        Commands.Add((Regex.Replace(command.CommandText, @"\s+", " ").Trim(),
            command.Parameters.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value is DBNull ? null : p.Value)));
        var next = Results.Count > 0 ? Results.Dequeue() : new DataTable();
        if (next is Exception error)
        {
            throw error;
        }

        return ((DataTable)next).CreateDataReader();
    }
}

internal sealed class PanelRecCommand(PanelRecConnection owner) : DbCommand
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
    public override int ExecuteNonQuery() => throw new NotSupportedException("read-only");
    public override object? ExecuteScalar() => throw new NotSupportedException("read-only");
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => owner.Read(this);
}
