namespace Veolia.Api.Modules.Auth.Login;

public interface ILoginRepository
{
    Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken);

    // F-AUTH-01 Login + selección de sistema
    Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken);
    Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken);

    // F-AUTH-01b Cambio de sistema activo sin re-loguearse (requiere token válido)
    Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken);

    // F-AUTH-02 Logout (dead token)
    Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken);

    // F-AUTH-08 Menú por usuario/sistema
    Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken);
}

/// <summary>
/// F4 (RF-F4-2): validate-credentials with the failure reason for the access log. Implemented by
/// <see cref="LoginRepository"/>; a login repository without it (test doubles) is still served by
/// <see cref="ILoginRepository.ValidateCredentialsAsync"/> and its failures are logged without a reason.
/// Kept apart from <see cref="ILoginRepository"/> so existing implementations need no change.
/// </summary>
public interface ILoginMotivoRepository
{
    Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken);
}

/// <summary>
/// odd/tasks/doble-factor-por-usuario.md T2 (S6): validate-credentials plus the per-user second-factor flag
/// (AUGE_SISUSUARIO.SISU_DOBLEFACTOR) read with the same user row. Implemented by <see cref="LoginRepository"/>; a
/// login repository without it (test doubles) is treated as "second factor required" (fail closed).
/// Kept apart from <see cref="ILoginMotivoRepository"/> so existing implementations need no change.
/// </summary>
public interface ILoginDobleFactorRepository
{
    Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken);
}

/// <summary>
/// odd/tasks/superadmin-multisistema.md T1 (S4, S6): what the "Superadministrador" option of login and the system list
/// needs from the database. Implemented by <see cref="LoginRepository"/>; without it (test doubles) the option is never
/// listed and a login with <see cref="Veolia.Api.Infrastructure.Auth.AuthJwt.IdSistemaSuperAdmin"/> goes through
/// <see cref="ILoginRepository.LoginAsync"/> like any unassigned system. Kept apart so existing implementations need no change.
/// </summary>
public interface ILoginModoSuperAdminRepository
{
    /// <summary>
    /// The password and inactive-user checks of <see cref="ILoginRepository.LoginAsync"/>, without the system check:
    /// <see cref="LoginOutcomeKind.Success"/> with <see cref="LoginRepositoryResult.Usuario"/>, the user id and the
    /// SISU_DOBLEFACTOR reading (no Sistema, no AuthToken), or <see cref="LoginOutcomeKind.InvalidCredentials"/> with the reason.
    /// Whether the user is a superadmin is decided by the caller (ISuperAdminAuthorization).
    /// </summary>
    Task<LoginRepositoryResult> ValidarUsuarioAsync(string correo, string pass, CancellationToken cancellationToken);

    /// <summary>True when <paramref name="correo"/> is the e-mail of the active account <paramref name="sisuId"/>.</summary>
    Task<bool> CorreoDelUsuarioAsync(long sisuId, string correo, CancellationToken cancellationToken);
}

/// <param name="Validacion">Same outcome as <see cref="ILoginMotivoRepository.ValidarCredencialesAsync"/>.</param>
/// <param name="DobleFactorRequerido">SISU_DOBLEFACTOR of the user who passed: false only when the column reads exactly 0;
/// a missing, null or unreadable value means required (fail closed). Meaningless when the credentials were rejected.</param>
public sealed record ValidacionDobleFactorResult(ValidacionCredencialesResult Validacion, bool DobleFactorRequerido);
