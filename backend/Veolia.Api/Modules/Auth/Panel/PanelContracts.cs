using Veolia.Api.Modules.Auth.Auditoria;

namespace Veolia.Api.Modules.Auth.Panel;

/// <summary>Half-open time range [Desde, HastaExclusivo) over the stored wall-clock timestamps.</summary>
public sealed record PanelRango(DateTime Desde, DateTime HastaExclusivo);

/// <summary>
/// Validated panel query (superadmin-panel T2, S2, S5): inclusive days <see cref="Desde"/>..<see cref="Hasta"/>,
/// optional hour range (null = whole day), system (SIST_ID) and user type (null = todos).
/// </summary>
public sealed record PanelConsulta(DateTime Desde, DateTime Hasta, int? HoraDesde, int? HoraHasta, int? Sistema, string? TipoUsuario)
{
    public PanelRango Rango => new(Desde, Hasta.AddDays(1));
}

/// <summary>
/// Ranges behind the summary cards: the period, the previous comparable one (null when it starts before the
/// 12-month retention), today and the last 7 days (both up to now).
/// </summary>
public sealed record PanelRangosResumen(PanelRango Actual, PanelRango? Anterior, PanelRango Hoy, PanelRango UltimosSieteDias);

public sealed record PanelResumenDatos(
    long Ingresos,
    long IngresosAnterior,
    long Fallidos,
    long FallidosAnterior,
    long Usuarios,
    long UsuariosAnterior,
    long IngresosHoy,
    long IngresosSieteDias,
    long Habilitados,
    string? MotivoPrincipal,
    long MotivoPrincipalCantidad,
    long Cambios,
    long CambiosAnterior,
    string? TipoPrincipal,
    long TipoPrincipalCantidad,
    bool Degradado = false)
{
    public static readonly PanelResumenDatos Vacio = new(0, 0, 0, 0, 0, 0, 0, 0, 0, null, 0, 0, 0, null, 0);
}

/// <summary>
/// Rows of one panel read. <see cref="Degradado"/> = a security script is missing (ORA-00942 / ORA-00904) and
/// the affected figures are empty, as opposed to real zeros (T2b).
/// </summary>
public sealed record PanelFilas<T>(IReadOnlyList<T> Filas, bool Degradado = false);

public sealed record PanelConteoDia(DateTime Dia, long Ingresos);

public sealed record PanelConteoHora(int Hora, long Ingresos, long Fallidos, long Salidas, long Eventos);

public sealed record PanelSistemaFila(
    int? IdSistema,
    string? Nombre,
    long Ingresos,
    long IngresosAnterior,
    long Usuarios,
    long Fallidos,
    IReadOnlyList<long> IngresosPorHora);

public sealed record PanelUsuarioFila(long SisuId, string? Correo, bool SuperAdmin, long Ingresos, long Fallidos, DateTime? UltimoIngreso);

public sealed record PanelCuentaFallidaFila(
    long? SisuId,
    string? Correo,
    bool SuperAdmin,
    long Fallidos,
    DateTime UltimoFallo,
    string? UltimoMotivo,
    string? UltimaIp);

public sealed record PanelUsuariosDatos(IReadOnlyList<PanelUsuarioFila> Ranking, IReadOnlyList<PanelCuentaFallidaFila> Cuentas, bool Degradado = false);

public sealed record PanelMotivoConteo(string? Motivo, long Cantidad);

public sealed record PanelMotivosDatos(IReadOnlyList<PanelMotivoConteo> Motivos, IReadOnlyList<long> PorHora, long CuentasConMinimo, bool Degradado = false);

public sealed record PanelEventoAcceso(
    long Id,
    DateTime Fecha,
    string Evento,
    string Resultado,
    string? Motivo,
    long? SisuId,
    string? Correo,
    bool SuperAdmin,
    int? IdSistema,
    string? SistemaNombre,
    string? Ip);

public sealed record PanelActividadDatos(
    IReadOnlyList<PanelEventoAcceso> Accesos,
    long TotalAccesos,
    IReadOnlyList<AuditoriaFila> Cambios,
    long TotalCambios,
    bool Degradado = false);

/// <summary>Panel ordering of the users ranking.</summary>
public static class PanelOrdenUsuarios
{
    public const string Ingresos = "ingresos";
    public const string Fallidos = "fallidos";
}

/// <summary>
/// Read-only aggregates over AUGE_LOGACCESO, AUGE_AUDITORIA, AUGE_SISUSUARIO and AUGE_SISTEMA for the
/// superadmin panel. Every query is bounded by a validated date range (or the 53-week calendar) and a row
/// limit; filter values are bind variables. Every result carries <c>Degradado</c>: true when a security script
/// is missing and the affected figures fell back to empty.
/// </summary>
public interface IPanelRepository
{
    Task<PanelResumenDatos> ResumenAsync(PanelConsulta consulta, PanelRangosResumen rangos, CancellationToken cancellationToken);

    /// <summary>Successful logins per day (TRUNC(LOAC_FECHA)) in <paramref name="rango"/>; days without logins are absent.</summary>
    Task<PanelFilas<PanelConteoDia>> CalendarioAsync(PanelRango rango, int? sistema, string? tipoUsuario, CancellationToken cancellationToken);

    /// <summary>Events per hour (EXTRACT(HOUR ...)) in <paramref name="rango"/>; hours without events are absent.</summary>
    Task<PanelFilas<PanelConteoHora>> DiaAsync(PanelRango rango, int? sistema, string? tipoUsuario, CancellationToken cancellationToken);

    /// <summary>Every active system plus any system id found in the log; <paramref name="anterior"/> null = no comparison.</summary>
    Task<PanelFilas<PanelSistemaFila>> SistemasAsync(PanelConsulta consulta, PanelRango? anterior, CancellationToken cancellationToken);

    Task<PanelUsuariosDatos> UsuariosAsync(PanelConsulta consulta, string orden, int limite, CancellationToken cancellationToken);

    Task<PanelMotivosDatos> MotivosAsync(PanelConsulta consulta, int minimoCuenta, CancellationToken cancellationToken);

    /// <summary>
    /// Newest <paramref name="limite"/> access events (filters applied) and audit rows (period and hours only), each a
    /// plain top-N; the period totals are separate counts, run only when a top-N is full.
    /// </summary>
    Task<PanelActividadDatos> ActividadAsync(PanelConsulta consulta, int limite, CancellationToken cancellationToken);
}
