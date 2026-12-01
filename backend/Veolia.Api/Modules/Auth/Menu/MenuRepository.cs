using Dapper;
using System.Data.Common;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Menu;

public class MenuRepository(
    IOracleConnectionFactory connectionFactory,
    ILogger<MenuRepository> logger,
    OnceWarningLatch missingRoleTablesWarning,
    RoleTablesMissingCache missingRoleTables) : IMenuRepository
{
    private static readonly OnceWarningLatch ProcessMissingRoleTablesWarning = new();
    private static readonly RoleTablesMissingCache ProcessMissingRoleTables = new(TimeProvider.System, RoleTablesMissingCache.DefaultDuration);

    // The scoped repositories of the API share the process-wide latch and cache.
    public MenuRepository(IOracleConnectionFactory connectionFactory, ILogger<MenuRepository> logger)
        : this(connectionFactory, logger, ProcessMissingRoleTablesWarning, ProcessMissingRoleTables)
    {
    }

    // Own cache per instance (tests that share only the warning latch).
    public MenuRepository(IOracleConnectionFactory connectionFactory, ILogger<MenuRepository> logger, OnceWarningLatch missingRoleTablesWarning)
        : this(connectionFactory, logger, missingRoleTablesWarning, new RoleTablesMissingCache(TimeProvider.System, RoleTablesMissingCache.DefaultDuration))
    {
    }

    public MenuRepository(IOracleConnectionFactory connectionFactory)
        : this(connectionFactory, NullLogger<MenuRepository>.Instance)
    {
    }

    /// <summary>
    /// F1 RF-F1-8 (odd/tasks/roles.md S1, S2): effective menu = direct permissions (AUGE_USUAMENU, USME_ESTADO = 1)
    /// UNION the items of the user's ACTIVE roles (AUGE_ROL.ROL_ESTADO = 1); UNION counts an item granted twice once.
    /// A deactivated role stops granting at the next call (RF-F1-6). One statement: AUGE_USUAROL by its key prefix
    /// SISU_ID (PK_AUGE_USUAROL), AUGE_ROL by PK, AUGE_ROLMENU by its key prefix ROL_ID (PK_AUGE_ROLMENU).
    /// </summary>
    public const string MenuEfectivoSql = @"
SELECT m.MENU_ID
FROM AUGE_MENU m
INNER JOIN (
    SELECT um.MENU_ID
    FROM AUGE_USUAMENU um
    WHERE um.SISU_ID = :sisuId AND um.USME_ESTADO = 1
    UNION
    SELECT rm.MENU_ID
    FROM AUGE_USUAROL ur
    INNER JOIN AUGE_ROL r ON r.ROL_ID = ur.ROL_ID
    INNER JOIN AUGE_ROLMENU rm ON rm.ROL_ID = ur.ROL_ID
    WHERE ur.SISU_ID = :sisuId AND r.ROL_ESTADO = 1
) efectivo ON efectivo.MENU_ID = m.MENU_ID
WHERE m.MENU_ESTADO = 1 AND m.MENU_SISTEMA = :idSistema
ORDER BY m.MENU_ID";

    // Direct permissions only: the pre-F1 getUserMenu query, used while the role tables do not exist yet.
    private const string MenuDirectoSql = @"
SELECT um.MENU_ID
FROM AUGE_USUAMENU um
INNER JOIN AUGE_MENU m ON m.MENU_ID = um.MENU_ID
WHERE um.SISU_ID = :sisuId
  AND um.USME_ESTADO = 1
  AND m.MENU_ESTADO = 1
  AND m.MENU_SISTEMA = :idSistema
ORDER BY um.MENU_ID";

    // ORA-00942 "table or view does not exist": Database/SeguridadAccesos/F1-T2-ROLES.sql not applied yet.
    private const int TablaInexistenteOraCode = 942;

    // Used by getUserMenu (layout/dashboard menu after login) and by UserAdminAuthorization (menu 204 = admin), so
    // both decide on the effective permissions.
    // T3b (L11): after an ORA-00942 the union is not re-run on every call: for RoleTablesMissingCache.DefaultDuration
    // the direct permissions are read straight away (fail-closed, never more access than before F1), then the union
    // is tried again, so applying the script takes effect without a restart.
    public async Task<IReadOnlyList<long>> GetUserMenuAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        if (missingRoleTables.IsMissing())
        {
            return await MenuDirectoAsync(connection, sisuId, idSistema, cancellationToken);
        }

        try
        {
            var rows = await connection.QueryAsync<long>(
                new CommandDefinition(MenuEfectivoSql, new { sisuId, idSistema }, cancellationToken: cancellationToken));
            return rows.ToList();
        }
        catch (OracleException ex) when (ex.Number == TablaInexistenteOraCode)
        {
            // Compatibility (RNF): before the roles script nobody has roles, so the direct permissions are the whole
            // effective menu; never more access than before. Logged once per process.
            missingRoleTables.MarkMissing();
            if (missingRoleTablesWarning.TryFire())
            {
                logger.LogWarning(
                    "Las tablas de roles AUGE_ROL, AUGE_ROLMENU o AUGE_USUAROL no existen (ORA-00942): aplique el script Database/SeguridadAccesos/F1-T2-ROLES.sql. Mientras tanto el menú y la verificación de administrador usan solo los permisos directos (AUGE_USUAMENU). Este aviso se registra una sola vez por proceso.");
            }

            return await MenuDirectoAsync(connection, sisuId, idSistema, cancellationToken);
        }
    }

    private static async Task<IReadOnlyList<long>> MenuDirectoAsync(System.Data.IDbConnection connection, long sisuId, int idSistema, CancellationToken cancellationToken)
    {
        var rows = await connection.QueryAsync<long>(
            new CommandDefinition(MenuDirectoSql, new { sisuId, idSistema }, cancellationToken: cancellationToken));
        return rows.ToList();
    }

    public async Task<IReadOnlyList<object>> GetGeneralMenuTreeAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT
    MENU_ID,
    MENU_NOMBRE,
    MENU_PADRE
FROM AUGE_MENU
WHERE MENU_ESTADO = 1
  AND MENU_SISTEMA = :idSistema
ORDER BY MENU_ID";

        using var connection = await OpenConnectionAsync(cancellationToken);
        var menuRows = (await connection.QueryAsync(sql, new { idSistema })).ToList();

        var byId = menuRows.ToDictionary(
            row => (long)row.MENU_ID,
            row => new MenuTreeNode((long)row.MENU_ID, (string)row.MENU_NOMBRE, new List<MenuTreeNode>()));

        var roots = new List<MenuTreeNode>();

        foreach (var row in menuRows)
        {
            var current = byId[(long)row.MENU_ID];
            MenuTreeNode? parent = null;
            if (row.MENU_PADRE != null && byId.TryGetValue((long)row.MENU_PADRE, out parent) && parent != null)
            {
                parent.children.Add(current);
                continue;
            }

            roots.Add(current);
        }

        return roots.Select(node => (object)node).ToList();
    }

    // MenuxUsuario screen: shows and edits (uptUserMenu) the DIRECT permissions only, so it never reads role items
    // (saving would otherwise turn them into direct permissions; S2).
    public async Task<IReadOnlyList<long>> GetMenuByUserAsync(int idSistema, long sisuId, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT um.MENU_ID
FROM AUGE_USUAMENU um
INNER JOIN AUGE_MENU m ON m.MENU_ID = um.MENU_ID
WHERE um.SISU_ID = :sisuId
  AND um.USME_ESTADO = 1
  AND m.MENU_ESTADO = 1
  AND m.MENU_SISTEMA = :idSistema
ORDER BY um.MENU_ID";

        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<long>(sql, new { sisuId, idSistema });
        return rows.ToList();
    }

    // Permisos screen: DIRECT permissions only, saved with uptUserMenu (same reason as GetMenuByUserAsync).
    public async Task<IReadOnlyList<long>> GetMenuUserOptionsAsync(long id, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT um.MENU_ID
FROM AUGE_USUAMENU um
INNER JOIN AUGE_MENU m ON m.MENU_ID = um.MENU_ID
WHERE um.SISU_ID = :id
  AND um.USME_ESTADO = 1
  AND m.MENU_ESTADO = 1
ORDER BY um.MENU_ID";

        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync<long>(sql, new { id });
        return rows.ToList();
    }

    // F5: active options of the user in the system, read before and after the change for the audit row.
    private const string MenusActivosSql = @"
SELECT um.MENU_ID
FROM AUGE_USUAMENU um
INNER JOIN AUGE_MENU m ON m.MENU_ID = um.MENU_ID
WHERE um.SISU_ID = :id
  AND um.USME_ESTADO = 1
  AND m.MENU_SISTEMA = :sistema
ORDER BY um.MENU_ID";

    public async Task<object?> UptUserMenuAsync(long id, IReadOnlyList<long> options, int sistema, long actorSisuId, CancellationToken cancellationToken)
    {
        const string disableSql = @"
UPDATE AUGE_USUAMENU
SET USME_ESTADO = 0
WHERE SISU_ID = :id
  AND MENU_ID IN (
      SELECT MENU_ID
      FROM AUGE_MENU
      WHERE MENU_SISTEMA = :sistema
  )";

        // T4b (R3-menu-audit-scope): only options of the request's system are activated, so the before/after
        // snapshot of that system audits every change (an option of another system is ignored).
        const string mergeSelectedSql = @"
MERGE INTO AUGE_USUAMENU t
USING (
    SELECT :id AS SISU_ID, m.MENU_ID
    FROM AUGE_MENU m
    WHERE m.MENU_ID = :menuId
      AND m.MENU_SISTEMA = :sistema
) src
ON (t.SISU_ID = src.SISU_ID AND t.MENU_ID = src.MENU_ID)
WHEN MATCHED THEN
    UPDATE SET t.USME_ESTADO = 1
WHEN NOT MATCHED THEN
    INSERT (USME_ID, SISU_ID, MENU_ID, USME_ESTADO)
    VALUES (SAUGE_USUAMENU.NEXTVAL, src.SISU_ID, src.MENU_ID, 1)";

        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        // superadmin-multisistema S5: admins and superadmins may assign menus to a superadmin (target lock only).
        await SuperAdminProteccion.BloquearObjetivoAsync(connection, transaction, id, cancellationToken);
        var antes = await AuditoriaEscritura.LeerIdsAsync(connection, transaction, MenusActivosSql, new { id, sistema }, cancellationToken);

        var rowsAffected = await connection.ExecuteAsync(
            new CommandDefinition(disableSql, new { id, sistema }, transaction, cancellationToken: cancellationToken));

        foreach (var menuId in options.Distinct())
        {
            rowsAffected += await connection.ExecuteAsync(
                new CommandDefinition(mergeSelectedSql, new { id, menuId, sistema }, transaction, cancellationToken: cancellationToken));
        }

        var despues = await AuditoriaEscritura.LeerIdsAsync(connection, transaction, MenusActivosSql, new { id, sistema }, cancellationToken);
        await AuditoriaEscritura.AuditarAsignacionAsync(connection, transaction, AuditoriaTipos.AsignacionMenus, actorSisuId, id,
            $"Menús del sistema {sistema}", antes, despues, logger, cancellationToken);
        transaction.Commit();

        return new { rowsAffected };
    }

    public async Task<IReadOnlyList<object>> GetMenuCatalogAsync(CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT
    m.MENU_ID,
    m.MENU_NOMBRE,
    m.MENU_PADRE,
    m.MENU_SISTEMA,
    s.SIST_NOMBRE
FROM AUGE_MENU m
LEFT JOIN AUGE_SISTEMA s ON s.SIST_ID = m.MENU_SISTEMA
WHERE m.MENU_ESTADO = 1
ORDER BY m.MENU_SISTEMA, m.MENU_ID";

        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync(sql);

        return rows.Select(row => (object)new MenuCatalogItem(
                (long)row.MENU_ID,
                (string)row.MENU_NOMBRE,
                row.MENU_PADRE != null ? (long?)row.MENU_PADRE : null,
                (int)row.MENU_SISTEMA,
                row.SIST_NOMBRE != null ? (string)row.SIST_NOMBRE : string.Empty))
            .ToList();
    }

    private async Task<System.Data.IDbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection();

        if (connection is DbConnection dbConnection)
        {
            await dbConnection.OpenAsync(cancellationToken);
        }
        else
        {
            connection.Open();
        }

        return connection;
    }

    private sealed record MenuTreeNode(long id, string label, List<MenuTreeNode> children);

    private sealed record MenuCatalogItem(long id, string label, long? parentId, int sistemaId, string sistemaNombre);
}

/// <summary>
/// T3b (odd/tasks/roles.md, L11): remembers for a short period that the F1 role tables are missing (ORA-00942), so
/// the effective menu does not re-run the failing union on every call. Only that error marks it; it expires by
/// itself, so the union is tried again after <see cref="DefaultDuration"/>. Thread-safe; one instance per process.
/// </summary>
public sealed class RoleTablesMissingCache(TimeProvider timeProvider, TimeSpan duration)
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromMinutes(5);

    private long missingUntilTicks = long.MinValue;

    public bool IsMissing() => timeProvider.GetUtcNow().UtcTicks < Interlocked.Read(ref missingUntilTicks);

    public void MarkMissing() => Interlocked.Exchange(ref missingUntilTicks, (timeProvider.GetUtcNow() + duration).UtcTicks);
}
