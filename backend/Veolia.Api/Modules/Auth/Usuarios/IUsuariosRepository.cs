namespace Veolia.Api.Modules.Auth.Usuarios;

public interface IUsuariosRepository
{
    // F-AUTH-04 Cambio de clave
    Task<(int Status, string Response, string Msg)> SetChangePassAsync(long sisuId, string oldPass, string newPass, string confirmPass, CancellationToken cancellationToken);

    // F-AUTH-05 CRUD usuarios + reset. F5 (odd/tasks/seguridad.md T4): every change records the user
    // dates and writes its audit rows, with the acting user, in the same transaction.
    // T4b (L17): marcarProtegidos adds SISU_PROTEGIDO = 1 on superadmin rows (caller is not superadmin).
    Task<IReadOnlyList<object>> GetAllUsersAsync(bool marcarProtegidos, CancellationToken cancellationToken);
    Task<UserMutationRepositoryResult> RegistroAsync(string nombre, string apellido, string correo, string password, int estado, long actorSisuId, CancellationToken cancellationToken);
    // F6 RF-F6-5: refuses (IsUltimoSuperAdmin) to deactivate the last active superadmin.
    Task<UserMutationRepositoryResult> UpdateUsuarioAsync(long id, string nombre, string apellido, string correo, int estado, long actorSisuId, CancellationToken cancellationToken);
    Task<IReadOnlyList<object>> GetUserByIdAsync(long id, CancellationToken cancellationToken);
    // F2 (RF-F2-5): the controller generates the new password from the active policy; the
    // repository only stores its bcrypt hash (never audited).
    Task ResetPassAsync(long id, string newPass, long actorSisuId, CancellationToken cancellationToken);

    // odd/tasks/politica-clave-parametrizable.md T3 (S6): forced change at login of an active user (the caller already
    // checked the policy). Refuses the current password; otherwise calls reclamarCambio (spends the single-use change
    // token) right before storing it with the same write and audit as SetChangePassAsync. T3b: a locked account is
    // UsuarioNoEncontrado (also when locked between the read and the write). T3c (L11 items 1, 2): alConfirmar runs right
    // before the commit; an error thrown before it stored nothing, one thrown after it may have stored the password.
    Task<CambioClaveObligatorioResultado> CambiarClaveObligatoriaAsync(long sisuId, string newPass, Func<bool> reclamarCambio, Action alConfirmar,
        CancellationToken cancellationToken);
}

/// <summary>odd/tasks/politica-clave-parametrizable.md T3 (S6): outcome of <see cref="IUsuariosRepository.CambiarClaveObligatoriaAsync"/>.</summary>
public enum CambioClaveObligatorioResultado
{
    Cambiada,
    /// <summary>The new password is the current one; nothing claimed nor written.</summary>
    ClaveRepetida,
    /// <summary>No active, unlocked user with that id (T3b: locked counts as missing); nothing written.</summary>
    UsuarioNoEncontrado,
    /// <summary>The change token was spent by another request first; nothing written.</summary>
    CambioNoVigente
}
