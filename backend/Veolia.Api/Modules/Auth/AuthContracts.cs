namespace Veolia.Api.Modules.Auth;

public enum LoginOutcomeKind
{
    Success,
    InvalidCredentials,
    InvalidSystem
}

/// <summary>
/// F4 (RF-F4-2): why a login attempt failed. Only written to the access log; the HTTP response keeps
/// the same message for every credential failure so it never reveals which one happened.
/// The F3 "segundo factor inválido" reason (LogAccesoMotivos.SegundoFactorInvalido) is written by the login
/// controller itself when the second-factor proof is missing (odd/tasks/doble-factor.md T4).
/// </summary>
public enum LoginMotivoFallo
{
    UsuarioInexistente,
    ClaveIncorrecta,
    UsuarioInactivo,
    SistemaNoAsignado,

    /// <summary>
    /// odd/tasks/politica-clave-parametrizable.md T2 (S4): the account is locked by failed passwords; refused whatever
    /// the typed password (Login/CuentaBloqueo).
    /// </summary>
    CuentaBloqueada
}

/// <param name="Motivo">F4: failure reason for the access log (null on success).</param>
/// <param name="SisuIdIntento">F4: user the failed attempt belongs to; null when the e-mail does not exist.</param>
/// <param name="DobleFactorRequerido">odd/tasks/doble-factor-por-usuario.md T3b: SISU_DOBLEFACTOR of the user read by this
/// login (false only for an exact 0; the default, for results that do not report it, is required: fail closed). POST
/// login refuses a proof minted without second factor unless this is false.</param>
/// <param name="BloqueoAplicado">politica-clave-parametrizable T2 (S4): this wrong password reached the policy's
/// IntentosBloqueo and locked the account (Login/CuentaBloqueo).</param>
public sealed record LoginRepositoryResult(
    LoginOutcomeKind Kind,
    string Message,
    object? Usuario = null,
    object? Sistema = null,
    string? AuthToken = null,
    LoginMotivoFallo? Motivo = null,
    long? SisuIdIntento = null,
    bool DobleFactorRequerido = true,
    bool BloqueoAplicado = false);

/// <summary>F4: validate-credentials outcome; <see cref="Sistemas"/> is null when the credentials are rejected.</summary>
/// <param name="SisuIdIntento">F4: user of a failed attempt; T4 (doble-factor): also the user who passed, so the
/// second-factor step is bound to them.</param>
/// <param name="Correo">T4: stored e-mail of the user who passed (label of the authenticator entry).</param>
/// <param name="BloqueoAplicado">politica-clave-parametrizable T2 (S4): this wrong password locked the account.</param>
public sealed record ValidacionCredencialesResult(
    IReadOnlyList<object>? Sistemas,
    LoginMotivoFallo? Motivo = null,
    long? SisuIdIntento = null,
    string? Correo = null,
    bool BloqueoAplicado = false);

public sealed record SwitchSistemaRepositoryResult(
    LoginOutcomeKind Kind,
    string Message,
    object? Sistema = null,
    string? AuthToken = null);

/// <param name="IsUltimoSuperAdmin">F6 RF-F6-5: the update would deactivate the last active superadmin; nothing was written.</param>
public sealed record UserMutationRepositoryResult(
    bool IsDuplicateEmail,
    object? Payload,
    string? Message = null,
    bool IsUltimoSuperAdmin = false);
