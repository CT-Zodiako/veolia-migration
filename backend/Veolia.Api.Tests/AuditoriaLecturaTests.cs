using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Auditoria;

namespace Veolia.Api.Tests;

/// <summary>
/// Auditoría KPI cards (repository side): ResumirAsync is one bounded aggregate over the same WHERE and binds as
/// the list (GROUP BY ROLLUP of the change type: one row per type present plus the grand total), giving the total,
/// the distinct acting users, the distinct affected users and the count per type.
/// </summary>
public sealed class AuditoriaLecturaTests
{
    private static readonly string[] Columnas = ["GENERAL", "AUDI_TIPO", "CANTIDAD", "ACTORES", "AFECTADOS"];

    [Fact]
    public async Task Resumir_SummarizesTheFilteredSet_WithTheSameFiltersAsTheList()
    {
        var resumenDb = new AudRecConnection().Responder("GROUP BY ROLLUP(AUDI_TIPO)", AudRecConnection.Tabla(Columnas,
            [0m, "ROL_CREADO", 2m, 1m, 0m],
            [0m, "POLITICA_CLAVE", 5m, 1m, 0m],
            [0m, "ASIGNACION_MENUS", 5m, 2m, 3m],
            [1m, null, 12m, 3m, 3m]));
        var listaDb = new AudRecConnection();
        var filtro = new AuditoriaFiltro(new DateTime(2026, 11, 1), new DateTime(2026, 11, 26), "Ad_a", AuditoriaTipos.AsignacionMenus, "ana", 8, 12);

        var resumen = await Repositorio(resumenDb).ResumirAsync(filtro, CancellationToken.None);
        await Repositorio(listaDb).ConsultarAsync(filtro, 1, 10, CancellationToken.None);

        Assert.Equal((12L, 3L, 3L), (resumen.Total, resumen.Actores, resumen.Afectados));
        // Most frequent first; equal counts by code, so ties are stable.
        Assert.Equal(
            [new AuditoriaConteoTipo("ASIGNACION_MENUS", 5), new AuditoriaConteoTipo("POLITICA_CLAVE", 5), new AuditoriaConteoTipo("ROL_CREADO", 2)],
            resumen.Tipos);

        // One statement, the same WHERE and binds as the list's count.
        var (sql, binds) = Assert.Single(resumenDb.Commands);
        var (conteo, bindsConteo) = listaDb.Commands[0];
        Assert.StartsWith("SELECT COUNT(*) FROM AUGE_AUDITORIA WHERE ", conteo);
        Assert.Equal(
            "SELECT GROUPING(AUDI_TIPO) AS GENERAL, AUDI_TIPO, COUNT(*) AS CANTIDAD, COUNT(DISTINCT AUDI_SISU_ACTOR) AS ACTORES, COUNT(DISTINCT AUDI_SISU_OBJETIVO) AS AFECTADOS"
                + conteo["SELECT COUNT(*)".Length..] + " GROUP BY ROLLUP(AUDI_TIPO)",
            sql);
        Assert.Equal(bindsConteo.OrderBy(b => b.Key), binds.OrderBy(b => b.Key));
        Assert.Equal(("%ad\\_a%", "%ana%", AuditoriaTipos.AsignacionMenus), ((string)binds["usuario"]!, (string)binds["objetivo"]!, (string)binds["tipo"]!));
    }

    [Fact]
    public async Task Resumir_WithoutFiltersOrMatches_ReturnsZeros()
    {
        var connection = new AudRecConnection();

        var resumen = await Repositorio(connection).ResumirAsync(new AuditoriaFiltro(null, null, null, null), CancellationToken.None);

        Assert.Equal((0L, 0L, 0L), (resumen.Total, resumen.Actores, resumen.Afectados));
        Assert.Empty(resumen.Tipos);
        Assert.DoesNotContain(" WHERE ", Assert.Single(connection.Commands).Sql);
    }

    // Script not applied yet (ORA-00942): zeros and the same one-per-latch warning as the list.
    [Fact]
    public async Task Resumir_TableMissing_ReturnsZeros_AndWarnsOnce()
    {
        var logger = new ListLogger();
        var latch = new OnceWarningLatch();
        var factory = new ThrowingOpenFactory(SuperAdminRepositoryFailClosedTests.MakeOra(942));

        var resumen = await new AuditoriaRepository(factory, logger, latch).ResumirAsync(new AuditoriaFiltro(null, null, null, null), default);
        await new AuditoriaRepository(factory, logger, latch).ConsultarAsync(new AuditoriaFiltro(null, null, null, null), 1, 10, default);

        Assert.Equal((0L, 0L, 0L), (resumen.Total, resumen.Actores, resumen.Afectados));
        Assert.Empty(resumen.Tipos);
        Assert.Contains("F5-T4-AUDITORIA.sql", Assert.Single(logger.Entries).Message);
    }

    private static AuditoriaRepository Repositorio(AudRecConnection connection)
        => new(new AudRecFactory(connection), NullLogger<AuditoriaRepository>.Instance, new OnceWarningLatch());

    private sealed class ThrowingOpenFactory(Exception ex) : Veolia.Api.Infrastructure.Data.IOracleConnectionFactory
    {
        public System.Data.IDbConnection CreateConnection() => throw ex;
    }

    private sealed class ListLogger : ILogger<AuditoriaRepository>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
