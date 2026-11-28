using Veolia.Api.Modules.Auth.Panel;

namespace Veolia.Api.Tests;

/// <summary>
/// superadmin-panel T2 (S2, S3): period / previous-period / calendar date math. Today is Thursday
/// 2026-11-26 10:42:30 (the artboard's "hoy"); the access log keeps 12 months (F4-T3-LOGACCESO_PURGA.sql).
/// </summary>
public sealed class SuperAdminPanelPeriodoTests
{
    private static readonly DateTime Ahora = new(2026, 11, 26, 10, 42, 30);
    private static readonly DateTime Hoy = Ahora.Date;

    [Fact]
    public void Retencion_IsTwelveMonthsBeforeToday()
    {
        Assert.Equal(new DateTime(2025, 11, 26), PanelPeriodo.Retencion(Hoy));
        Assert.Equal(new DateTime(2025, 11, 26), PanelPeriodo.Retencion(Ahora));
        Assert.Equal(new DateTime(2023, 2, 28), PanelPeriodo.Retencion(new DateTime(2024, 2, 29)));
    }

    [Theory]
    [InlineData("2026-11-23", "2026-11-23")] // Monday
    [InlineData("2026-11-26", "2026-11-23")] // Thursday
    [InlineData("2026-11-29", "2026-11-23")] // Sunday belongs to the week that started on Monday
    [InlineData("2026-11-30", "2026-11-30")]
    public void InicioSemana_IsMonday(string dia, string lunes)
    {
        Assert.Equal(DateTime.Parse(lunes), PanelPeriodo.InicioSemana(DateTime.Parse(dia).AddHours(15)));
    }

    // S3: 53 weeks x 7 days, starting on the Monday 52 weeks before the current week.
    [Fact]
    public void InicioCalendario_IsTheMonday52WeeksBeforeTheCurrentWeek()
    {
        var inicio = PanelPeriodo.InicioCalendario(Ahora);

        Assert.Equal(new DateTime(2025, 11, 24), inicio);
        Assert.Equal(DayOfWeek.Monday, inicio.DayOfWeek);
        Assert.Equal(52 * 7, (new DateTime(2026, 11, 23) - inicio).Days);
        Assert.Equal(new DateTime(2026, 11, 16), PanelPeriodo.InicioCalendario(new DateTime(2027, 11, 21)));
    }

    [Fact]
    public void Anterior_IsThePreviousEqualLengthPeriod()
    {
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 13), new DateTime(2026, 11, 20)),
            PanelPeriodo.Anterior(new DateTime(2026, 11, 20), new DateTime(2026, 11, 26), Ahora));
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 15), new DateTime(2026, 11, 16)),
            PanelPeriodo.Anterior(new DateTime(2026, 11, 16), new DateTime(2026, 11, 16), Ahora));
        Assert.Equal(new PanelRango(new DateTime(2026, 9, 29), new DateTime(2026, 10, 27)),
            PanelPeriodo.Anterior(new DateTime(2026, 10, 27), new DateTime(2026, 11, 23), Ahora));
    }

    // Artboard 03: "Hoy" compares with the same weekday of last week up to the same time.
    [Fact]
    public void Anterior_OfTodayOnly_IsSameWeekdayLastWeekUpToNow()
    {
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 19), new DateTime(2026, 11, 19, 10, 42, 30)),
            PanelPeriodo.Anterior(Hoy, Hoy, Ahora));
    }

    // "Sin datos del período anterior": the previous period would start before the retention date.
    [Fact]
    public void Anterior_BeforeRetention_IsNull_AtRetentionIsKept()
    {
        Assert.Null(PanelPeriodo.Anterior(new DateTime(2025, 11, 26), new DateTime(2025, 12, 2), Ahora));
        Assert.Null(PanelPeriodo.Anterior(new DateTime(2025, 11, 26), new DateTime(2025, 11, 26), Ahora));
        Assert.Equal(new PanelRango(new DateTime(2025, 11, 26), new DateTime(2025, 12, 3)),
            PanelPeriodo.Anterior(new DateTime(2025, 12, 3), new DateTime(2025, 12, 9), Ahora));
    }

    [Fact]
    public void Rangos_HaveThePeriodPreviousTodayAndLastSevenDays()
    {
        var consulta = new PanelConsulta(new DateTime(2026, 11, 1), new DateTime(2026, 11, 26), null, null, null, null);

        var rangos = PanelPeriodo.Rangos(consulta, Ahora);

        Assert.Equal(new PanelRango(new DateTime(2026, 11, 1), new DateTime(2026, 11, 27)), rangos.Actual);
        Assert.Equal(new PanelRango(new DateTime(2026, 10, 6), new DateTime(2026, 11, 1)), rangos.Anterior);
        Assert.Equal(new PanelRango(Hoy, new DateTime(2026, 11, 27)), rangos.Hoy);
        Assert.Equal(new PanelRango(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27)), rangos.UltimosSieteDias);
    }

    [Theory]
    [InlineData(10L, 8L, 25)]
    [InlineData(8L, 10L, -20)]
    [InlineData(3L, 2L, 50)]
    [InlineData(2L, 3L, -33)]
    [InlineData(1L, 8L, -88)]
    [InlineData(7L, 7L, 0)]
    public void Variacion_IsRoundedPercentChange(long actual, long anterior, int esperado)
    {
        Assert.Equal(esperado, PanelPeriodo.Variacion(actual, anterior));
    }

    [Theory]
    [InlineData(5L, 0L)]
    [InlineData(0L, 0L)]
    [InlineData(5L, null)]
    public void Variacion_WithoutPreviousData_IsNull(long actual, long? anterior)
    {
        Assert.Null(PanelPeriodo.Variacion(actual, anterior));
    }

    [Theory]
    [InlineData("2025-11-26", "2025-12-01")]
    [InlineData("2026-08-27", "2026-11-26")] // exactly 92 days
    [InlineData("2026-11-26", "2026-11-26")]
    public void TryValidarDias_AcceptsRangesInsideRetentionUpTo92Days(string desde, string hasta)
    {
        Assert.True(PanelPeriodo.TryValidarDias(DateTime.Parse(desde), DateTime.Parse(hasta), Hoy, out var error));
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData("2025-11-25", "2025-12-01", "El registro de accesos guarda 12 meses: elija una fecha desde el 26/11/2025")]
    [InlineData("2026-11-20", "2026-11-27", "La fecha hasta no puede ser posterior a hoy")]
    [InlineData("2026-08-26", "2026-11-26", "El rango máximo es de 92 días")]
    [InlineData("2026-11-26", "2026-11-20", "La fecha desde no puede ser posterior a la fecha hasta")]
    [InlineData("2026-11-21", "2026-11-20", "La fecha desde no puede ser posterior a la fecha hasta")]
    public void TryValidarDias_RejectsRetentionFutureLongAndInvertedRanges(string desde, string hasta, string mensaje)
    {
        Assert.False(PanelPeriodo.TryValidarDias(DateTime.Parse(desde), DateTime.Parse(hasta), Hoy, out var error));
        Assert.Equal(mensaje, error);
    }

    // T2b: the "dia" route validates one date, so its messages speak of "la fecha".
    [Theory]
    [InlineData("2025-11-26")]
    [InlineData("2026-11-26")]
    public void TryValidarDia_AcceptsDaysInsideRetentionUpToToday(string dia)
    {
        Assert.True(PanelPeriodo.TryValidarDia(DateTime.Parse(dia), Hoy, out var error));
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData("2026-11-27", "La fecha no puede ser posterior a hoy")]
    [InlineData("2025-11-25", "El registro de accesos guarda 12 meses: elija una fecha desde el 26/11/2025")]
    public void TryValidarDia_RejectsFutureAndBeforeRetention(string dia, string mensaje)
    {
        Assert.False(PanelPeriodo.TryValidarDia(DateTime.Parse(dia), Hoy, out var error));
        Assert.Equal(mensaje, error);
    }
}
