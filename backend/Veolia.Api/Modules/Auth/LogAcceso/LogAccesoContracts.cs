namespace Veolia.Api.Modules.Auth.LogAcceso;

/// <summary>
/// F4 Logs de acceso (docs/requerimientos-seguridad-accesos.md §6, odd/tasks/seguridad.md S3): values
/// stored in AUGE_LOGACCESO.LOAC_EVENTO (Database/SeguridadAccesos/F4-T3-LOGACCESO.sql).
/// </summary>
public static class LogAccesoEventos
{
    public const string Login = "LOGIN";
    public const string Logout = "LOGOUT";

    // Extension point for F3 (RF-F4-4, waits for D5/D7/D8): the 2FA events (activación, desactivación,
    // regeneración de códigos, uso de código de recuperación, restablecimiento por el administrador,
    // limitación de intentos) are added here as new LOAC_EVENTO values and written through
    // ILogAccesoRegistrador like login/logout; the table needs no change.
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

    // Reserved for F3 (RF-F4-2 "segundo factor inválido"): written once 2FA exists.
    public const string SegundoFactorInvalido = "SEGUNDO_FACTOR_INVALIDO";

    public static string? Desde(LoginMotivoFallo? motivo) => motivo switch
    {
        LoginMotivoFallo.UsuarioInexistente => UsuarioInexistente,
        LoginMotivoFallo.ClaveIncorrecta => ClaveIncorrecta,
        LoginMotivoFallo.UsuarioInactivo => UsuarioInactivo,
        LoginMotivoFallo.SistemaNoAsignado => SistemaNoAsignado,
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

/// <summary>Query filters (RF-F4-7). <see cref="HastaExclusivo"/> is the day after the "hasta" date.</summary>
public sealed record LogAccesoFiltro(
    DateTime? Desde,
    DateTime? HastaExclusivo,
    string? Usuario,
    string? Resultado);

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
}

/// <summary>
/// Writes access events for login/logout (and F3 later) without ever failing or noticeably delaying
/// them (RF-F4-10): a failed or slow write is logged as a warning in the technical log and dropped.
/// </summary>
public interface ILogAccesoRegistrador
{
    Task RegistrarAsync(RegistroAcceso registro, CancellationToken cancellationToken);
}
