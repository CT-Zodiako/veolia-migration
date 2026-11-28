namespace Veolia.Api.Modules.Auth.ApiKeys;

/// <summary>
/// odd/tasks/apikeys.md S9 (amended, L9): state of a key, computed by the database (<see cref="ApiKeysRepository.EstadoSql"/>)
/// with the database server clock, never with the API clock. Precedence REVOCADA &gt; VENCIDA &gt; ACTIVA, the complement
/// of the rule APItarifasOCI applies to accept a key
/// (<c>APIK_REVOCADA = 0 AND (APIK_VENCE IS NULL OR APIK_VENCE &gt; CAST(SYSTIMESTAMP AS TIMESTAMP))</c>): a key whose
/// expiry equals "now" is already VENCIDA.
/// </summary>
public static class ApiKeyEstados
{
    public const string Activa = "ACTIVA";
    public const string Vencida = "VENCIDA";
    public const string Revocada = "REVOCADA";

    /// <summary>Readable label for the audit values.</summary>
    public static string Etiqueta(string estado) => estado switch
    {
        Activa => "Activa",
        Vencida => "Vencida",
        Revocada => "Revocada",
        _ => estado
    };
}

/// <summary>
/// S9: AUGE_AUDITORIA.AUDI_TIPO values of this feature (VARCHAR2(40), no CHECK on the column). The rows never carry
/// the key or its hash: only the id, client, prefix, expiry and the revocation reason.
/// </summary>
public static class ApiKeysAuditoriaTipos
{
    public const string Emitir = "APIKEY_EMITIR";
    public const string Revocar = "APIKEY_REVOCAR";
}

public static class ApiKeysMensajes
{
    public const string ClienteObligatorio = "El cliente es obligatorio";
    public const string SolicitudInvalida = SuperAdmin.SuperAdminMensajes.SolicitudInvalida;
    public const string ClienteLargo = "El nombre del cliente es demasiado largo: máximo 100 caracteres (las letras con tilde cuentan como 2)";
    public const string DescripcionLarga = "La descripción es demasiado larga: máximo 400 caracteres (las letras con tilde cuentan como 2)";
    public const string VenceFormato = "La fecha de vencimiento debe tener el formato AAAA-MM-DD";
    public const string VencePasada = "La fecha de vencimiento debe ser posterior a la fecha actual";
    public const string MotivoLargo = "El motivo es demasiado largo: máximo 400 caracteres (las letras con tilde cuentan como 2)";
    public const string NoEncontrada = "La llave de API no existe";
    public const string YaRevocada = "La llave de API ya está revocada";
    public const string Revocada = "Llave de API revocada";
    public const string NoInstaladas = "La gestión de llaves de API no está disponible: faltan las tablas en la base de datos (script F7-T2-APIKEYS.sql). Contacte al administrador del sistema.";
}

/// <summary>One row of VEOLIA_SEG.AUGE_APIKEY as the list reads it: never the hash; creator and revoker as e-mail.</summary>
public sealed record ApiKeyFila(
    long Id,
    string Cliente,
    string? Descripcion,
    string Prefijo,
    DateTime FechaCreacion,
    string? CreadoPor,
    DateTime? Vence,
    bool Revocada,
    DateTime? FechaRevocacion,
    string? RevocadaPor,
    string? MotivoRevocacion,
    DateTime? UltimoUso,
    string Estado);

/// <summary>GET api/v1/auth/apikeys item (S9).</summary>
public sealed record ApiKeyResponse(
    long Id,
    string Cliente,
    string? Descripcion,
    string Prefijo,
    DateTime FechaCreacion,
    string? CreadoPor,
    DateTime? Vence,
    bool Revocada,
    DateTime? FechaRevocacion,
    string? RevocadaPor,
    string? MotivoRevocacion,
    DateTime? UltimoUso,
    string Estado);

/// <summary>
/// POST api/v1/auth/apikeys answer (S9). <see cref="Llave"/> is the only place the key ever leaves the API: it is
/// not stored, logged or audited. <see cref="ToString"/> never prints it.
/// </summary>
public sealed record ApiKeyEmitidaResponse(long Id, string Llave, string Prefijo, string Cliente, DateTime? Vence)
{
    public override string ToString() => $"ApiKeyEmitidaResponse {{ Id = {Id}, Prefijo = {Prefijo}, Cliente = {Cliente} }}";
}

/// <summary>
/// S9 body: cliente required; descripcion optional; vence null (no expiry) or an ISO date AAAA-MM-DD (the key expires at
/// the end of that day, computed by the database). Text, so a bad value gets a Spanish message instead of a model error.
/// </summary>
public sealed record ApiKeyEmitirRequest(string? Cliente, string? Descripcion, string? Vence);

public sealed record ApiKeyRevocarRequest(string? Motivo);

/// <summary>
/// What the repository stores for a new key: the hash and the prefix, never the key itself. <see cref="VenceDia"/> is
/// the chosen expiry day (date only, null = no expiry); the database turns it into the end of that day.
/// </summary>
public sealed record ApiKeyNueva(string Cliente, string? Descripcion, string Prefijo, string Hash, DateTime? VenceDia)
{
    // L13 A2: never prints the hash (nor anything derived from the key beyond its visible prefix).
    public override string ToString() => $"ApiKeyNueva {{ Cliente = {Cliente}, Prefijo = {Prefijo}, VenceDia = {VenceDia:yyyy-MM-dd} }}";
}

public enum ApiKeyRevocacionResultado
{
    Revocada,
    NoEncontrada,
    YaRevocada
}

/// <summary>
/// VEOLIA_SEG.AUGE_APIKEY through the TARIFICADOR synonyms (Database/SeguridadAccesos/F7-T2-APIKEYS.sql). Every change
/// writes its AUGE_AUDITORIA row in the same transaction. A missing table or sequence (script not applied) is
/// reported as <see cref="ApiKeysNoInstaladasException"/>.
/// </summary>
public interface IApiKeysRepository
{
    Task<IReadOnlyList<ApiKeyFila>> ListarAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Inserts the key (hash and prefix only) and its APIKEY_EMITIR audit row; returns the new APIK_ID. Returns null and
    /// writes nothing when the end of <see cref="ApiKeyNueva.VenceDia"/> is not later than the database clock.
    /// </summary>
    Task<long?> EmitirAsync(ApiKeyNueva nueva, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the row, refuses an unknown or already revoked key, otherwise marks it revoked (date, actor, reason) and
    /// writes the APIKEY_REVOCAR audit row (previous state from the database clock).
    /// </summary>
    Task<ApiKeyRevocacionResultado> RevocarAsync(long id, string? motivo, long actorSisuId, CancellationToken cancellationToken);
}

/// <summary>ORA-00942 / ORA-02289 on AUGE_APIKEY or SAUGE_APIKEY: F7-T2-APIKEYS.sql is not applied (answered 503).</summary>
public sealed class ApiKeysNoInstaladasException(Exception inner)
    : Exception("Las tablas de llaves de API (AUGE_APIKEY, SAUGE_APIKEY) no están instaladas.", inner);
