namespace Veolia.Api.Modules.Auth.Auditoria;

/// <summary>
/// F5 Auditoría (docs/requerimientos-seguridad-accesos.md §7, odd/tasks/seguridad.md S4): values stored
/// in AUGE_AUDITORIA.AUDI_TIPO (Database/SeguridadAccesos/F5-T4-AUDITORIA.sql).
/// </summary>
public static class AuditoriaTipos
{
    public const string UsuarioCreado = "USUARIO_CREADO";
    public const string UsuarioModificado = "USUARIO_MODIFICADO";
    public const string UsuarioActivado = "USUARIO_ACTIVADO";
    public const string UsuarioDesactivado = "USUARIO_DESACTIVADO";
    public const string ClaveRestablecida = "CLAVE_RESTABLECIDA";
    public const string ClaveCambiada = "CLAVE_CAMBIADA";
    public const string AsignacionSistemas = "ASIGNACION_SISTEMAS";
    public const string AsignacionMenus = "ASIGNACION_MENUS";
    public const string AsignacionAps = "ASIGNACION_APS";
    public const string PoliticaClave = "POLITICA_CLAVE";
    // odd/tasks/politica-clave-parametrizable.md T2 (S5): an account locked by failed passwords unlocked by hand (Usuarios,
    // or Superadministradores for another superadmin account). Campo "Bloqueo por intentos fallidos", "Sí" -> "No".
    public const string UsuarioDesbloqueado = "USUARIO_DESBLOQUEADO";
    public const string SuperAdminOtorgado = "SUPERADMIN_OTORGADO";
    public const string SuperAdminRetirado = "SUPERADMIN_RETIRADO";

    // F1 Roles (RF-F5-7, odd/tasks/roles.md T3 S4): written by RolesRepository through AuditoriaEscritura in the
    // transaction of the role change. Role rows have no target user (AUDI_SISU_OBJETIVO NULL) and name the role in
    // AUDI_CAMPO ("Rol 7 (Analistas): Nombre"); assignment rows target the user.
    public const string RolCreado = "ROL_CREADO";
    public const string RolEditado = "ROL_EDITADO";
    public const string RolDesactivado = "ROL_DESACTIVADO";
    public const string RolReactivado = "ROL_REACTIVADO";
    public const string RolEliminado = "ROL_ELIMINADO";
    public const string RolAsignado = "ROL_ASIGNADO";
    public const string RolRetirado = "ROL_RETIRADO";

    // F3 doble factor (odd/tasks/doble-factor.md T3, S7): written by SegundoFactorService through the repository
    // transaction. Target = the user; actor = the user (activation, regeneration) or the admin (reset). Values
    // are states or counts, never the secret or a code.
    public const string SegundoFactorActivado = "SEGUNDO_FACTOR_ACTIVADO";
    public const string SegundoFactorRestablecido = "SEGUNDO_FACTOR_RESTABLECIDO";
    public const string CodigosRegenerados = "CODIGOS_REGENERADOS";

    // odd/tasks/doble-factor-por-usuario.md T3 (S7): the superadmin turns a user's second factor on or off
    // (SISU_DOBLEFACTOR). Actor = the superadmin, target = the user, values "No"/"Sí". Turning it off also deletes the
    // enrolment, audited as SEGUNDO_FACTOR_RESTABLECIDO in the same transaction when there was one.
    public const string SegundoFactorHabilitado = "SEGUNDO_FACTOR_HABILITADO";
    public const string SegundoFactorDeshabilitado = "SEGUNDO_FACTOR_DESHABILITADO";

    // Llaves de API de APItarifasOCI (odd/tasks/apikeys.md T3, S9): written by ApiKeysRepository in the transaction of
    // the issue/revoke; the codes are defined once in ApiKeysAuditoriaTipos. Rows never carry the key or its hash.
    public const string ApiKeyEmitir = Veolia.Api.Modules.Auth.ApiKeys.ApiKeysAuditoriaTipos.Emitir;
    public const string ApiKeyRevocar = Veolia.Api.Modules.Auth.ApiKeys.ApiKeysAuditoriaTipos.Revocar;

    private static readonly IReadOnlyDictionary<string, string> Etiquetas = new Dictionary<string, string>
    {
        [UsuarioCreado] = "Usuario creado",
        [UsuarioModificado] = "Usuario modificado",
        [UsuarioActivado] = "Usuario activado",
        [UsuarioDesactivado] = "Usuario desactivado",
        [UsuarioDesbloqueado] = "Usuario desbloqueado",
        [ClaveRestablecida] = "Contraseña restablecida por el administrador",
        [ClaveCambiada] = "Contraseña cambiada por el usuario",
        [AsignacionSistemas] = "Asignación de sistemas",
        [AsignacionMenus] = "Asignación de menús",
        [AsignacionAps] = "Asignación de APS",
        [PoliticaClave] = "Política de contraseñas",
        [SuperAdminOtorgado] = "Perfil superadministrador otorgado",
        [SuperAdminRetirado] = "Perfil superadministrador retirado",
        [RolCreado] = "Rol creado",
        [RolEditado] = "Rol editado",
        [RolDesactivado] = "Rol desactivado",
        [RolReactivado] = "Rol reactivado",
        [RolEliminado] = "Rol eliminado",
        [RolAsignado] = "Rol asignado al usuario",
        [RolRetirado] = "Rol retirado del usuario",
        [SegundoFactorActivado] = "Doble factor activado",
        [SegundoFactorRestablecido] = "Doble factor restablecido",
        [CodigosRegenerados] = "Códigos de recuperación regenerados",
        [SegundoFactorHabilitado] = "Doble factor exigido por el superadministrador",
        [SegundoFactorDeshabilitado] = "Doble factor retirado por el superadministrador",
        [ApiKeyEmitir] = "Llave de API emitida",
        [ApiKeyRevocar] = "Llave de API revocada"
    };

    public static IReadOnlyList<string> Todos { get; } = Etiquetas.Keys.ToList();

    /// <summary>Spanish label for screens and exports; unknown codes are shown as stored.</summary>
    public static string Etiqueta(string tipo) => Etiquetas.TryGetValue(tipo, out var etiqueta) ? etiqueta : tipo;
}

/// <summary>
/// One audit row (RF-F5-8): who (<see cref="ActorSisuId"/>), target user, change type, what changed
/// (<see cref="Campo"/>) and readable previous/new values; the date-time is set by the insert. There is
/// no password field and callers never pass a password or hash as a value (RNF seguridad).
/// </summary>
public sealed record RegistroAuditoria(
    string Tipo,
    long ActorSisuId,
    long? ObjetivoSisuId,
    string Campo,
    string? ValorAnterior,
    string? ValorNuevo);

/// <summary>
/// Query filters (RF-F5-10). <see cref="Usuario"/> is the acting user's e-mail (contains). The optional tail
/// was added for the superadmin panel (superadmin-panel T2, S5 "Cambios auditados"): target user's e-mail
/// (contains) and hour range (null = whole day).
/// </summary>
public sealed record AuditoriaFiltro(
    DateTime? Desde,
    DateTime? HastaExclusivo,
    string? Usuario,
    string? Tipo,
    string? Objetivo = null,
    int? HoraDesde = null,
    int? HoraHasta = null);

public sealed record AuditoriaFila(
    long Id,
    DateTime Fecha,
    string Tipo,
    long ActorSisuId,
    string? ActorCorreo,
    long? ObjetivoSisuId,
    string? ObjetivoCorreo,
    string Campo,
    string? ValorAnterior,
    string? ValorNuevo);

public sealed record AuditoriaPagina(IReadOnlyList<AuditoriaFila> Filas, long Total);

/// <summary>
/// Auditoría KPI cards: every row the filter matches (not just a page): total, distinct acting users, distinct
/// affected users (role and password-policy rows have none) and the count per change type present, most
/// frequent first (equal counts by code).
/// </summary>
public sealed record AuditoriaResumen(long Total, long Actores, long Afectados, IReadOnlyList<AuditoriaConteoTipo> Tipos);

public sealed record AuditoriaConteoTipo(string Tipo, long Cantidad);

/// <summary>
/// Read side of the insert-only audit (RF-F5-10, -11). Rows are written only by
/// <see cref="AuditoriaEscritura"/> inside the transaction of each change; there is no update or delete.
/// </summary>
public interface IAuditoriaRepository
{
    /// <summary>Newest first; <paramref name="pagina"/> is 1-based.</summary>
    Task<AuditoriaPagina> ConsultarAsync(AuditoriaFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken);

    /// <summary>Newest first, at most <paramref name="maxFilas"/> rows.</summary>
    Task<IReadOnlyList<AuditoriaFila>> ExportarAsync(AuditoriaFiltro filtro, int maxFilas, CancellationToken cancellationToken);

    /// <summary>KPI summary of the same filtered set as <see cref="ConsultarAsync"/>.</summary>
    Task<AuditoriaResumen> ResumirAsync(AuditoriaFiltro filtro, CancellationToken cancellationToken);
}
