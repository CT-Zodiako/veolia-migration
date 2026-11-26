namespace Veolia.Api.Modules.Auth.Usuarios;

public interface IUsuariosRepository
{
    // F-AUTH-04 Cambio de clave
    Task<(int Status, string Response, string Msg)> SetChangePassAsync(long sisuId, string oldPass, string newPass, string confirmPass, CancellationToken cancellationToken);

    // F-AUTH-05 CRUD usuarios + reset
    Task<IReadOnlyList<object>> GetAllUsersAsync(CancellationToken cancellationToken);
    Task<UserMutationRepositoryResult> RegistroAsync(string nombre, string apellido, string correo, string password, int estado, CancellationToken cancellationToken);
    Task<UserMutationRepositoryResult> UpdateUsuarioAsync(long id, string nombre, string apellido, string correo, int estado, CancellationToken cancellationToken);
    Task<IReadOnlyList<object>> GetUserByIdAsync(long id, CancellationToken cancellationToken);
    // F2 (RF-F2-5): the controller generates the new password from the active policy; the
    // repository only stores its bcrypt hash.
    Task ResetPassAsync(long id, string newPass, CancellationToken cancellationToken);
}
