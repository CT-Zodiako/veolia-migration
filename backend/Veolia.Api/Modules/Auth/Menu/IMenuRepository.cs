namespace Veolia.Api.Modules.Auth.Menu;

public interface IMenuRepository
{
    // F-AUTH-03 Menú por permisos
    Task<IReadOnlyList<long>> GetUserMenuAsync(long sisuId, int idSistema, CancellationToken cancellationToken);

    // F-AUTH-08 Menú por usuario/sistema
    Task<IReadOnlyList<object>> GetGeneralMenuTreeAsync(long sisuId, int idSistema, CancellationToken cancellationToken);
    Task<IReadOnlyList<long>> GetMenuByUserAsync(int idSistema, long sisuId, CancellationToken cancellationToken);
    Task<IReadOnlyList<long>> GetMenuUserOptionsAsync(long id, CancellationToken cancellationToken);
    // F5 (odd/tasks/seguridad.md T4): audited with the acting user in the same transaction.
    // roles-prevalecen S5: refused (nothing written) when an active role of the user has options of the system.
    Task<UptUserMenuResultado> UptUserMenuAsync(long id, IReadOnlyList<long> options, int sistema, long actorSisuId, CancellationToken cancellationToken);
    Task<IReadOnlyList<object>> GetMenuCatalogAsync(CancellationToken cancellationToken);
}

/// <param name="RowsAffected">Rows of the menu statements (disable + merges), as the legacy answer.</param>
/// <param name="RolPrevalece">odd/tasks/roles-prevalecen.md S5: the user has an active role with options of the system,
/// so its individual permissions there are not editable; nothing was written.</param>
public sealed record UptUserMenuResultado(int RowsAffected, bool RolPrevalece)
{
    public const string RolPrevaleceMensaje =
        "Este usuario tiene un rol con opciones en este sistema: sus permisos los define el rol. Retire el rol para editar los permisos individuales.";
}
