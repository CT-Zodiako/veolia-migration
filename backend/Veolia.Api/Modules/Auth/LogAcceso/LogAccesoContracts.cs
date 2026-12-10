namespace Veolia.Api.Modules.Auth.LogAcceso;

/// <summary>
/// F4 Logs de acceso (docs/requerimientos-seguridad-accesos.md §6, odd/tasks/seguridad.md S3): values
/// stored in AUGE_LOGACCESO.LOAC_EVENTO (Database/SeguridadAccesos/F4-T3-LOGACCESO.sql).
/// </summary>
public static class LogAccesoEventos
{
    public const string Login = "LOGIN";
    public const string Logout = "LOGOUT";

    // F3 doble factor (RF-F4-4; odd/tasks/doble-factor.md T3; names documented in the header of
    // Database/SeguridadAccesos/F3-T2-SEGUNDO_FACTOR.sql, no table change). Written through ILogAccesoRegistrador
    // by the second-factor login steps (T4: SEGUNDO_FACTOR, SEGUNDO_FACTOR_ACTIVADO, CODIGO_RECUPERACION,
    // BLOQUEO_SEGUNDO_FACTOR) and later by the reset / regeneration / deactivation actions; all accepted by the log filter.
    public const string SegundoFactor = "SEGUNDO_FACTOR";
    public const string SegundoFactorActivado = "SEGUNDO_FACTOR_ACTIVADO";
    public const string SegundoFactorDesactivado = "SEGUNDO_FACTOR_DESACTIVADO";
    public const string SegundoFactorRestablecido = "SEGUNDO_FACTOR_RESTABLECIDO";
    public const string CodigosRegenerados = "CODIGOS_REGENERADOS";
    public const string CodigoRecuperacion = "CODIGO_RECUPERACION";
    public const string BloqueoSegundoFactor = "BLOQUEO_SEGUNDO_FACTOR";

    /// <summary>The F3 events, in the order of the script header.</summary>
    public static readonly IReadOnlyList<string> SegundoFactorTodos =
        [SegundoFactor, SegundoFactorActivado, SegundoFactorDesactivado, SegundoFactorRestablecido, CodigosRegenerados, CodigoRecuperacion, BloqueoSegundoFactor];

    // odd/tasks/politica-clave-parametrizable.md T2 (S4): the wrong password that reached the policy's attempts locked the
    // account (FALLIDO, motivo CUENTA_BLOQUEADA), written by the login controller after that attempt's LOGIN event.
    public const string BloqueoCuenta = "BLOQUEO_CUENTA";

    // odd/tasks/politica-clave-parametrizable.md T3 (S6): the forced password change at login, written by the login
    // controller: FALLIDO with CLAVE_NO_CUMPLE_POLITICA when validate-credentials stops a correct, non-compliant password
    // (no session; the change is required), EXITOSO when POST cambioClaveObligatorio stored the new password.
    public const string CambioClaveObligatorio = "CAMBIO_CLAVE_OBLIGATORIO";

    /// <summary>Every event the log filter accepts (declared after <see cref="SegundoFactorTodos"/>: static initialization order).</summary>
    public static readonly IReadOnlyList<string> Todos = [Login, Logout, .. SegundoFactorTodos, BloqueoCuenta, CambioClaveObligatorio];

    /// <summary>
    /// Short Spanish label for screens (odd/tasks/conectados.md L11). An unknown code is never shown raw: its words are
    /// shown in sentence case ("EVENTO_NUEVO" -> "Evento nuevo"); an empty code reads "Evento".
    /// </summary>
    public static string Etiqueta(string? evento) => evento switch
    {
        Login => "Ingreso",
        Logout => "Salida",
        SegundoFactor => "Código de doble factor",
        SegundoFactorActivado => "Doble factor activado",
        SegundoFactorDesactivado => "Doble factor desactivado",
        SegundoFactorRestablecido => "Doble factor restablecido",
        CodigosRegenerados => "Códigos de recuperación regenerados",
        CodigoRecuperacion => "Código de recuperación usado",
        BloqueoSegundoFactor => "Bloqueo por códigos fallidos",
        BloqueoCuenta => "Cuenta bloqueada por contraseñas fallidas",
        CambioClaveObligatorio => "Cambio obligatorio de contraseña",
        _ => Legible(evento)
    };

    private static string Legible(string? codigo)
    {
        var texto = string.Join(' ', (codigo ?? string.Empty).Split(['_', ' '], StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        return texto.Length == 0 ? "Evento" : char.ToUpperInvariant(texto[0]) + texto[1..];
    }
}

/// <summary>AUGE_LOGACCESO.LOAC_RESULTADO (CHECK constraint EXITOSO | FALLIDO).</summary>
public static class LogAccesoResultados
{
    public const string Exitoso = "EXITOSO";
    public const string Fallido = "FALLIDO";

    public static readonly IReadOnlyList<string> Todos = [Exitoso, Fallido];
}

/// <summary>AUGE_LOGACCESO.LOAC_MOTIVO for failed attempts (RF-F4-2).</summary>
public static class LogAccesoMotivos
{
    public const string UsuarioInexistente = "USUARIO_INEXISTENTE";
    public const string ClaveIncorrecta = "CLAVE_INCORRECTA";
    public const string UsuarioInactivo = "USUARIO_INACTIVO";
    public const string SistemaNoAsignado = "SISTEMA_NO_ASIGNADO";

    // F3 (RF-F4-2 "segundo factor inválido", odd/tasks/doble-factor.md T3), written by the login flow (T4):
    // SEGUNDO_FACTOR_INVALIDO on a failed LOGIN without a valid second-factor proof and on a failed SEGUNDO_FACTOR code;
    // CODIGO_RECUPERACION_INVALIDO on a failed CODIGO_RECUPERACION; SEGUNDO_FACTOR_BLOQUEADO on BLOQUEO_SEGUNDO_FACTOR.
    public const string SegundoFactorInvalido = "SEGUNDO_FACTOR_INVALIDO";
    public const string CodigoRecuperacionInvalido = "CODIGO_RECUPERACION_INVALIDO";
    public const string SegundoFactorBloqueado = "SEGUNDO_FACTOR_BLOQUEADO";

    // odd/tasks/politica-clave-parametrizable.md T2 (S4): a LOGIN refused because the account is locked by failed
    // passwords (any password), and the reason of the BLOQUEO_CUENTA event.
    public const string CuentaBloqueada = "CUENTA_BLOQUEADA";

    // odd/tasks/politica-clave-parametrizable.md T3 (S6): reason of CAMBIO_CLAVE_OBLIGATORIO FALLIDO (the typed password is
    // correct but does not comply with the current policy). Never written on LOGIN, so it stays out of Todos (panel chart).
    public const string ClaveNoCumplePolitica = "CLAVE_NO_CUMPLE_POLITICA";

    /// <summary>
    /// Every known reason, in the order the superadmin panel lists them. The panel's "motivos" chart counts failed
    /// LOGIN events only (PanelRepository), so this lists the reasons a failed LOGIN can carry. T4 decision:
    /// CODIGO_RECUPERACION_INVALIDO and SEGUNDO_FACTOR_BLOQUEADO are only written on the F3 events
    /// (CODIGO_RECUPERACION, BLOQUEO_SEGUNDO_FACTOR), never on LOGIN, so they stay out (they would always show 0);
    /// they keep their labels in <see cref="Etiqueta"/> for the access list and exports.
    /// </summary>
    public static readonly IReadOnlyList<string> Todos = [ClaveIncorrecta, UsuarioInexistente, UsuarioInactivo, SistemaNoAsignado, SegundoFactorInvalido, CuentaBloqueada];

    public static string? Desde(LoginMotivoFallo? motivo) => motivo switch
    {
        LoginMotivoFallo.UsuarioInexistente => UsuarioInexistente,
        LoginMotivoFallo.ClaveIncorrecta => ClaveIncorrecta,
        LoginMotivoFallo.UsuarioInactivo => UsuarioInactivo,
        LoginMotivoFallo.SistemaNoAsignado => SistemaNoAsignado,
        LoginMotivoFallo.CuentaBloqueada => CuentaBloqueada,
        _ => null
    };

    /// <summary>Spanish label for screens and exports; unknown codes are shown as stored.</summary>
    public static string? Etiqueta(string? motivo) => motivo switch
    {
        null => null,
        UsuarioInexistente => "Usuario inexistente",
        ClaveIncorrecta => "Contraseña incorrecta",
        UsuarioInactivo => "Usuario inactivo",
        SistemaNoAsignado => "Sistema no asignado",
        SegundoFactorInvalido => "Segundo factor inválido",
        CodigoRecuperacionInvalido => "Código de recuperación inválido",
        SegundoFactorBloqueado => "Segundo factor bloqueado por intentos",
        CuentaBloqueada => "Cuenta bloqueada por intentos fallidos",
        ClaveNoCumplePolitica => "La contraseña no cumple la política",
        _ => motivo
    };
}

/// <summary>
/// One access event to insert (RF-F4-5). It has no password or verification code field on purpose
/// (RF-F4-6): nothing secret can reach the table.
/// </summary>
public sealed record RegistroAcceso(
    string Evento,
    string Resultado,
    string? Motivo,
    long? SisuId,
    string? Correo,
    bool SuperAdmin,
    int? IdSistema,
    string? Ip,
    string? UserAgent);

/// <summary>
/// Query filters (RF-F4-7). <see cref="HastaExclusivo"/> is the day after the "hasta" date. The optional
/// tail was added for the superadmin panel list (superadmin-panel T2, S5) and defaults to "no filter":
/// hour range (null = whole day), system, user type (<see cref="TiposUsuario"/>, null = todos), event,
/// IP (contains), user id, and the sort column (<see cref="LogAccesoOrden"/>, null = newest first).
/// </summary>
public sealed record LogAccesoFiltro(
    DateTime? Desde,
    DateTime? HastaExclusivo,
    string? Usuario,
    string? Resultado,
    int? HoraDesde = null,
    int? HoraHasta = null,
    int? Sistema = null,
    string? TipoUsuario = null,
    string? Evento = null,
    string? Ip = null,
    long? SisuId = null,
    string? Orden = null,
    bool Ascendente = false);

/// <summary>Sort columns of the access list (superadmin-panel S5 "Lista de accesos").</summary>
public static class LogAccesoOrden
{
    public const string Fecha = "fecha";
    public const string Sistema = "sistema";
    public const string Usuario = "usuario";
    public const string Resultado = "resultado";

    public static readonly IReadOnlyList<string> Todos = [Fecha, Sistema, Usuario, Resultado];
}

public sealed record LogAccesoFila(
    long Id,
    DateTime Fecha,
    string Evento,
    string Resultado,
    string? Motivo,
    long? SisuId,
    string? Correo,
    bool SuperAdmin,
    int? IdSistema,
    string? Ip,
    string? UserAgent);

public sealed record LogAccesoPagina(IReadOnlyList<LogAccesoFila> Filas, long Total);

/// <summary>
/// KPI cards of the Logs de acceso screen over every row a filter matches (not only the page): events, successful
/// logins (LOGIN EXITOSO), failed attempts (every FALLIDO: login, second-factor and recovery codes, lockouts),
/// second-factor lockouts (BLOQUEO_SEGUNDO_FACTOR), distinct user accounts (SISU_ID) and distinct IPs.
/// </summary>
public sealed record LogAccesoResumen(long Total, long IngresosExitosos, long Fallidos, long Bloqueos, long Usuarios, long Ips)
{
    public static readonly LogAccesoResumen Vacio = new(0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Insert-only access log store: insert and read, nothing else. There is deliberately no update or
/// delete (business rule of F4); expired rows are purged by Database/SeguridadAccesos/F4-T3-LOGACCESO_PURGA.sql.
/// </summary>
public interface ILogAccesoRepository
{
    Task InsertarAsync(RegistroAcceso registro, CancellationToken cancellationToken);

    /// <summary>Newest first; <paramref name="pagina"/> is 1-based.</summary>
    Task<LogAccesoPagina> ConsultarAsync(LogAccesoFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken);

    /// <summary>Newest first, at most <paramref name="maxFilas"/> rows.</summary>
    Task<IReadOnlyList<LogAccesoFila>> ExportarAsync(LogAccesoFiltro filtro, int maxFilas, CancellationToken cancellationToken);

    /// <summary>KPIs over every row the filter matches, in one aggregate query (the sort of the filter is ignored).</summary>
    Task<LogAccesoResumen> ResumirAsync(LogAccesoFiltro filtro, CancellationToken cancellationToken);
}

/// <summary>
/// Writes access events for login/logout and the F3 second-factor steps without ever failing or noticeably delaying
/// them (RF-F4-10): a failed or slow write is logged as a warning in the technical log and dropped.
/// </summary>
public interface ILogAccesoRegistrador
{
    Task RegistrarAsync(RegistroAcceso registro, CancellationToken cancellationToken);
}
