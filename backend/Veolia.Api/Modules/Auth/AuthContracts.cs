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
/// The F3 "segundo factor inválido" reason is added with 2FA (RF-F4-4).
/// </summary>
public enum LoginMotivoFallo
{
    UsuarioInexistente,
    ClaveIncorrecta,
    UsuarioInactivo,
    SistemaNoAsignado
}

/// <param name="Motivo">F4: failure reason for the access log (null on success).</param>
/// <param name="SisuIdIntento">F4: user the failed attempt belongs to; null when the e-mail does not exist.</param>
public sealed record LoginRepositoryResult(
    LoginOutcomeKind Kind,
    string Message,
    object? Usuario = null,
    object? Sistema = null,
    string? AuthToken = null,
    LoginMotivoFallo? Motivo = null,
    long? SisuIdIntento = null);

/// <summary>F4: validate-credentials outcome; <see cref="Sistemas"/> is null when the credentials are rejected.</summary>
public sealed record ValidacionCredencialesResult(
    IReadOnlyList<object>? Sistemas,
    LoginMotivoFallo? Motivo = null,
    long? SisuIdIntento = null);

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
