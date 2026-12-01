using System.Data;
using System.Data.Common;
using System.Text;
using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Roles;

/// <summary>
/// F1 roles (docs/requerimientos-seguridad-accesos.md §3 RF-F1-1..9, §7 RF-F5-3/-7/-8; odd/tasks/roles.md T3 S1, S2,
/// S4) on the TARIFICADOR tables of Database/SeguridadAccesos/F1-T2-ROLES.sql (unqualified names, CURRENT_SCHEMA).
/// Each change is one transaction with bind variables only: lock the role (or, for an assignment, the target user
/// first through <see cref="SuperAdminProteccion.BloquearObjetivoAsync"/>), decide, write the change with the AUGE_ROL dates/actors, write
/// its AUGE_AUDITORIA rows (ROL_*), commit; every refusal returns before writing and the transaction rolls back.
/// The schema has no cascades: role links are deleted explicitly. AUGE_USUAMENU is only touched by a role assignment,
/// which deactivates the individual permissions outside the user's active roles (odd/tasks/roles-prevalecen.md S2);
/// removing a role restores nothing.
/// </summary>
public class RolesRepository(IOracleConnectionFactory connectionFactory, ILogger<RolesRepository> logger) : IRolesRepository
{
    public RolesRepository(IOracleConnectionFactory connectionFactory)
        : this(connectionFactory, NullLogger<RolesRepository>.Instance)
    {
    }

    // RF-F1-9: state, assigned users (IX_USRO_ROL) and items (PK_AUGE_ROLMENU) per role, in one query.
    private const string RolColumnasSql = @"
SELECT r.ROL_ID, r.ROL_NOMBRE, r.ROL_DESCRIPCION, r.ROL_ESTADO,
    r.ROL_FECHA_CREACION, r.ROL_FECHA_MODIFICACION, r.ROL_FECHA_DESACTIVACION,
    (SELECT COUNT(*) FROM AUGE_USUAROL ur WHERE ur.ROL_ID = r.ROL_ID) AS USUARIOS,
    (SELECT COUNT(*) FROM AUGE_ROLMENU rm WHERE rm.ROL_ID = r.ROL_ID) AS ITEMS
FROM AUGE_ROL r";

    public const string ListarSql = RolColumnasSql + @"
ORDER BY UPPER(r.ROL_NOMBRE), r.ROL_ID";

    public const string ObtenerSql = RolColumnasSql + @"
WHERE r.ROL_ID = :rolId";

    public const string ItemsSql = "SELECT MENU_ID FROM AUGE_ROLMENU WHERE ROL_ID = :rolId ORDER BY MENU_ID";

    // RF-F1-1: the same comparison as UX_ROL_NOMBRE (UPPER), excluding the role being edited (0 on create).
    public const string NombreOcupadoSql = "SELECT COUNT(*) FROM AUGE_ROL WHERE UPPER(ROL_NOMBRE) = UPPER(:nombre) AND ROL_ID <> :rolId";

    private const string NextIdSql = "SELECT SAUGE_ROL.NEXTVAL FROM DUAL";

    public const string InsertRolSql = @"
INSERT INTO AUGE_ROL (ROL_ID, ROL_NOMBRE, ROL_DESCRIPCION, ROL_ESTADO, ROL_FECHA_CREACION, ROL_FECHA_MODIFICACION, ROL_SISU_CREACION, ROL_SISU_MODIFICACION)
VALUES (:rolId, :nombre, :descripcion, 1, SYSDATE, SYSDATE, :actor, :actor)";

    // RF-F1-3: inserts only an item that exists in AUGE_MENU; 0 rows = unknown item.
    public const string InsertItemSql = @"
INSERT INTO AUGE_ROLMENU (ROL_ID, MENU_ID, ROME_FECHA_CREACION, ROME_SISU_CREACION)
SELECT :rolId, m.MENU_ID, SYSDATE, :actor
FROM AUGE_MENU m
WHERE m.MENU_ID = :menuId";

    public const string DeleteItemSql = "DELETE FROM AUGE_ROLMENU WHERE ROL_ID = :rolId AND MENU_ID = :menuId";

    public const string RolBloqueadoSql = "SELECT ROL_NOMBRE, ROL_DESCRIPCION, ROL_ESTADO FROM AUGE_ROL WHERE ROL_ID = :rolId FOR UPDATE";

    public const string UpdateRolSql = @"
UPDATE AUGE_ROL
SET ROL_NOMBRE = :nombre, ROL_DESCRIPCION = :descripcion, ROL_FECHA_MODIFICACION = SYSDATE, ROL_SISU_MODIFICACION = :actor
WHERE ROL_ID = :rolId";

    // RF-F1-4: the deactivation date is set on deactivation and cleared on reactivation (column comment of the script).
    public const string DesactivarSql = @"
UPDATE AUGE_ROL
SET ROL_ESTADO = 0, ROL_FECHA_DESACTIVACION = SYSDATE, ROL_FECHA_MODIFICACION = SYSDATE, ROL_SISU_MODIFICACION = :actor
WHERE ROL_ID = :rolId";

    public const string ReactivarSql = @"
UPDATE AUGE_ROL
SET ROL_ESTADO = 1, ROL_FECHA_DESACTIVACION = NULL, ROL_FECHA_MODIFICACION = SYSDATE, ROL_SISU_MODIFICACION = :actor
WHERE ROL_ID = :rolId";

    public const string UsuariosDelRolSql = "SELECT COUNT(*) FROM AUGE_USUAROL WHERE ROL_ID = :rolId";
    public const string DeleteItemsDelRolSql = "DELETE FROM AUGE_ROLMENU WHERE ROL_ID = :rolId";
    public const string DeleteRolSql = "DELETE FROM AUGE_ROL WHERE ROL_ID = :rolId";

    public const string UsuarioExisteSql = "SELECT COUNT(*) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId";

    // Locked after the target user (lock order user -> role; role-only changes lock the role alone, so no cycle).
    public const string RolDeAsignacionSql = "SELECT ROL_NOMBRE, ROL_ESTADO FROM AUGE_ROL WHERE ROL_ID = :rolId FOR UPDATE";
    public const string AsignadoSql = "SELECT COUNT(*) FROM AUGE_USUAROL WHERE SISU_ID = :sisuId AND ROL_ID = :rolId";

    public const string InsertAsignacionSql = @"
INSERT INTO AUGE_USUAROL (SISU_ID, ROL_ID, USRO_FECHA_CREACION, USRO_SISU_CREACION)
VALUES (:sisuId, :rolId, SYSDATE, :actor)";

    public const string DeleteAsignacionSql = "DELETE FROM AUGE_USUAROL WHERE SISU_ID = :sisuId AND ROL_ID = :rolId";

    // roles-prevalecen S2: active individual permissions of the user in the systems where the user's active roles have
    // options, read before and after the deactivation for the ASIGNACION_MENUS audit of each system.
    public const string MenusIndividualesConRolSql = @"
SELECT um.MENU_ID, m.MENU_SISTEMA
FROM AUGE_USUAMENU um
INNER JOIN AUGE_MENU m ON m.MENU_ID = um.MENU_ID
WHERE um.SISU_ID = :sisuId AND um.USME_ESTADO = 1
  AND m.MENU_SISTEMA IN (SELECT o.MENU_SISTEMA FROM (" + MenuRepository.OpcionesDeRolesActivosSql + @") o)
ORDER BY m.MENU_SISTEMA, um.MENU_ID";

    // roles-prevalecen S2 ("Al asignar el rol, desactivar el resto"): in every system where the user's active roles
    // (the new one included, inserted before in the transaction) have options, the individual permissions that are
    // not options of those roles are deactivated. Not restorable: removing the role later brings nothing back.
    public const string DesactivarMenusFueraDeRolesSql = @"
UPDATE AUGE_USUAMENU
SET USME_ESTADO = 0
WHERE SISU_ID = :sisuId AND USME_ESTADO = 1
  AND MENU_ID IN (
      SELECT m.MENU_ID
      FROM AUGE_MENU m
      WHERE m.MENU_SISTEMA IN (SELECT o.MENU_SISTEMA FROM (" + MenuRepository.OpcionesDeRolesActivosSql + @") o)
  )
  AND MENU_ID NOT IN (SELECT o.MENU_ID FROM (" + MenuRepository.OpcionesDeRolesActivosSql + @") o)";

    // roles-prevalecen S3/S4: MENU_SISTEMA of each ACTIVE option, so the screen knows in which systems the role prevails.
    public const string RolesDeUsuarioSql = @"
SELECT r.ROL_ID, r.ROL_NOMBRE, r.ROL_DESCRIPCION, r.ROL_ESTADO, rm.MENU_ID, m.MENU_SISTEMA
FROM AUGE_USUAROL ur
INNER JOIN AUGE_ROL r ON r.ROL_ID = ur.ROL_ID
LEFT JOIN AUGE_ROLMENU rm ON rm.ROL_ID = r.ROL_ID
LEFT JOIN AUGE_MENU m ON m.MENU_ID = rm.MENU_ID AND m.MENU_ESTADO = 1
WHERE ur.SISU_ID = :sisuId
ORDER BY UPPER(r.ROL_NOMBRE), r.ROL_ID, rm.MENU_ID";

    // T3b (L16): the chips of the Usuarios "Roles" column for every user in one statement instead of one request per
    // user. No input, so no literal and no bind: AUGE_USUAROL read in its key order (PK_AUGE_USUAROL, SISU_ID first),
    // AUGE_ROL by PK_AUGE_ROL (the optimizer may drive from AUGE_ROL through IX_USRO_ROL instead).
    public const string RolesPorUsuarioSql = @"
SELECT ur.SISU_ID, r.ROL_ID, r.ROL_NOMBRE, r.ROL_ESTADO
FROM AUGE_USUAROL ur
INNER JOIN AUGE_ROL r ON r.ROL_ID = ur.ROL_ID
ORDER BY ur.SISU_ID, UPPER(r.ROL_NOMBRE), r.ROL_ID";

    // ORA-00001 on UX_ROL_NOMBRE (a concurrent create/rename won the name); ORA-02292 on FK_USRO_ROL (a user was
    // assigned meanwhile). T3b (L11): ORA-00001 on any other constraint (PK_AUGE_ROL with the sequence behind the
    // data, PK_AUGE_ROLMENU...) is not a duplicate name: it is logged and propagated.
    private const int UnicoOraCode = 1;
    private const int HijosOraCode = 2292;
    public const string NombreUnicoConstraint = "UX_ROL_NOMBRE";

    public async Task<IReadOnlyList<RolResumen>> ListarAsync(CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync(new CommandDefinition(ListarSql, cancellationToken: cancellationToken));
        return rows.Select(row => Resumen((IDictionary<string, object?>)row)).ToList();
    }

    public async Task<RolDetalle?> ObtenerAsync(long rolId, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var row = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(ObtenerSql, new { rolId }, cancellationToken: cancellationToken));
        if (row is null)
        {
            return null;
        }

        var items = await connection.QueryAsync<long>(new CommandDefinition(ItemsSql, new { rolId }, cancellationToken: cancellationToken));
        return new RolDetalle(Resumen((IDictionary<string, object?>)row), items.ToList());
    }

    public async Task<RolCambio> CrearAsync(RolDatos datos, long actorSisuId, CancellationToken cancellationToken)
    {
        var items = datos.Items ?? [];
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            using var transaction = connection.BeginTransaction();

            if (await NombreOcupadoAsync(connection, transaction, datos.Nombre, 0, cancellationToken))
            {
                return new RolCambio(RolResultado.NombreDuplicado);
            }

            var rolId = await connection.ExecuteScalarAsync<long>(new CommandDefinition(NextIdSql, transaction: transaction, cancellationToken: cancellationToken));
            await connection.ExecuteAsync(new CommandDefinition(InsertRolSql,
                new { rolId, nombre = datos.Nombre, descripcion = datos.Descripcion, actor = actorSisuId }, transaction, cancellationToken: cancellationToken));

            var inexistentes = await InsertarItemsAsync(connection, transaction, rolId, items, actorSisuId, cancellationToken);
            if (inexistentes.Count > 0)
            {
                return new RolCambio(RolResultado.ItemsInexistentes, ItemsInexistentes: inexistentes);
            }

            await AuditarAsync(connection, transaction, AuditoriaTipos.RolCreado, actorSisuId, null, CampoRol(rolId, datos.Nombre, null),
                null, Descripcion(datos.Nombre, datos.Descripcion, 1, items), cancellationToken);
            transaction.Commit();
            return new RolCambio(RolResultado.Aplicado, RolId: rolId);
        }
        catch (OracleException ex) when (ex.Number == UnicoOraCode)
        {
            if (EsNombreDuplicado(ex))
            {
                return new RolCambio(RolResultado.NombreDuplicado);
            }

            RegistrarUnicoInesperado(ex, "crear", null);
            throw;
        }
    }

    public async Task<RolCambio> EditarAsync(long rolId, RolDatos datos, long actorSisuId, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            using var transaction = connection.BeginTransaction();

            var actual = await LeerRolBloqueadoAsync(connection, transaction, rolId, cancellationToken);
            if (actual is null)
            {
                return new RolCambio(RolResultado.NoEncontrado);
            }

            var (nombreAnterior, descripcionAnterior, _) = actual.Value;
            var cambiaNombre = !string.Equals(nombreAnterior, datos.Nombre, StringComparison.Ordinal);
            if (cambiaNombre && await NombreOcupadoAsync(connection, transaction, datos.Nombre, rolId, cancellationToken))
            {
                return new RolCambio(RolResultado.NombreDuplicado, RolId: rolId);
            }

            IReadOnlyList<long> agregados = [];
            IReadOnlyList<long> retirados = [];
            if (datos.Items is not null)
            {
                var antes = await AuditoriaEscritura.LeerIdsAsync(connection, transaction, ItemsSql, new { rolId }, cancellationToken);
                agregados = datos.Items.Except(antes).Order().ToList();
                retirados = antes.Except(datos.Items).Order().ToList();
            }

            var campo = (string detalle) => CampoRol(rolId, datos.Nombre, detalle);
            var cambios = new List<RegistroAuditoria>();
            if (cambiaNombre)
            {
                cambios.Add(new RegistroAuditoria(AuditoriaTipos.RolEditado, actorSisuId, null, campo("Nombre"), nombreAnterior, datos.Nombre));
            }

            if (!string.Equals(descripcionAnterior, datos.Descripcion, StringComparison.Ordinal))
            {
                cambios.Add(new RegistroAuditoria(AuditoriaTipos.RolEditado, actorSisuId, null, campo("Descripción"), descripcionAnterior, datos.Descripcion));
            }

            if (agregados.Count > 0)
            {
                cambios.Add(new RegistroAuditoria(AuditoriaTipos.RolEditado, actorSisuId, null, campo("Ítems agregados"), null, AuditoriaEscritura.Lista(agregados)));
            }

            if (retirados.Count > 0)
            {
                cambios.Add(new RegistroAuditoria(AuditoriaTipos.RolEditado, actorSisuId, null, campo("Ítems retirados"), AuditoriaEscritura.Lista(retirados), null));
            }

            if (cambios.Count == 0)
            {
                return new RolCambio(RolResultado.SinCambio, RolId: rolId);
            }

            // RF-F1-2/3: the item set is replaced in this transaction; kept items keep their creation date.
            var inexistentes = await InsertarItemsAsync(connection, transaction, rolId, agregados, actorSisuId, cancellationToken);
            if (inexistentes.Count > 0)
            {
                return new RolCambio(RolResultado.ItemsInexistentes, RolId: rolId, ItemsInexistentes: inexistentes);
            }

            foreach (var menuId in retirados)
            {
                await connection.ExecuteAsync(new CommandDefinition(DeleteItemSql, new { rolId, menuId }, transaction, cancellationToken: cancellationToken));
            }

            await connection.ExecuteAsync(new CommandDefinition(UpdateRolSql,
                new { nombre = datos.Nombre, descripcion = datos.Descripcion, actor = actorSisuId, rolId }, transaction, cancellationToken: cancellationToken));
            foreach (var cambio in cambios)
            {
                await AuditoriaEscritura.InsertarAsync(connection, transaction, cambio, logger, cancellationToken);
            }

            transaction.Commit();
            return new RolCambio(RolResultado.Aplicado, RolId: rolId);
        }
        catch (OracleException ex) when (ex.Number == UnicoOraCode)
        {
            if (EsNombreDuplicado(ex))
            {
                return new RolCambio(RolResultado.NombreDuplicado, RolId: rolId);
            }

            RegistrarUnicoInesperado(ex, "editar", rolId);
            throw;
        }
    }

    public async Task<RolCambio> CambiarEstadoAsync(long rolId, bool activo, long actorSisuId, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var actual = await LeerRolBloqueadoAsync(connection, transaction, rolId, cancellationToken);
        if (actual is null)
        {
            return new RolCambio(RolResultado.NoEncontrado);
        }

        var (nombre, _, estado) = actual.Value;
        if ((estado == 1) == activo)
        {
            return new RolCambio(RolResultado.SinCambio, RolId: rolId);
        }

        // RF-F1-6: only the role row changes; the effective menu stops (or resumes) granting its items at the next
        // menu query. Assignments and direct permissions are untouched.
        await connection.ExecuteAsync(new CommandDefinition(activo ? ReactivarSql : DesactivarSql,
            new { actor = actorSisuId, rolId }, transaction, cancellationToken: cancellationToken));
        await AuditarAsync(connection, transaction, activo ? AuditoriaTipos.RolReactivado : AuditoriaTipos.RolDesactivado, actorSisuId, null,
            CampoRol(rolId, nombre, "Estado"), AuditoriaEscritura.Estado(estado), AuditoriaEscritura.Estado(activo ? 1 : 0), cancellationToken);
        transaction.Commit();
        return new RolCambio(RolResultado.Aplicado, RolId: rolId);
    }

    public async Task<RolCambio> EliminarAsync(long rolId, long actorSisuId, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            using var transaction = connection.BeginTransaction();

            var actual = await LeerRolBloqueadoAsync(connection, transaction, rolId, cancellationToken);
            if (actual is null)
            {
                return new RolCambio(RolResultado.NoEncontrado);
            }

            // RF-F1-5: a role assigned to at least one user is never deleted; it can only be deactivated.
            var usuarios = await connection.ExecuteScalarAsync<long>(new CommandDefinition(UsuariosDelRolSql, new { rolId }, transaction, cancellationToken: cancellationToken));
            if (usuarios > 0)
            {
                return new RolCambio(RolResultado.EnUso, RolId: rolId, UsuariosAsignados: usuarios);
            }

            var (nombre, descripcion, estado) = actual.Value;
            var items = await AuditoriaEscritura.LeerIdsAsync(connection, transaction, ItemsSql, new { rolId }, cancellationToken);

            // No cascades in the schema (FK_ROME_ROL): the items go first, then the role.
            await connection.ExecuteAsync(new CommandDefinition(DeleteItemsDelRolSql, new { rolId }, transaction, cancellationToken: cancellationToken));
            await connection.ExecuteAsync(new CommandDefinition(DeleteRolSql, new { rolId }, transaction, cancellationToken: cancellationToken));
            await AuditarAsync(connection, transaction, AuditoriaTipos.RolEliminado, actorSisuId, null, CampoRol(rolId, nombre, null),
                Descripcion(nombre, descripcion, estado, items), null, cancellationToken);
            transaction.Commit();
            return new RolCambio(RolResultado.Aplicado, RolId: rolId);
        }
        catch (OracleException ex) when (ex.Number == HijosOraCode)
        {
            return new RolCambio(RolResultado.EnUso, RolId: rolId);
        }
    }

    public async Task<IReadOnlyList<RolDeUsuario>?> RolesDeUsuarioAsync(long sisuId, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var existe = await connection.ExecuteScalarAsync<long>(new CommandDefinition(UsuarioExisteSql, new { sisuId }, cancellationToken: cancellationToken));
        if (existe == 0)
        {
            return null;
        }

        var rows = (await connection.QueryAsync(new CommandDefinition(RolesDeUsuarioSql, new { sisuId }, cancellationToken: cancellationToken)))
            .Select(row => (IDictionary<string, object?>)row)
            .ToList();

        return rows
            .GroupBy(values => Convert.ToInt64(values["ROL_ID"]))
            .Select(rol =>
            {
                var values = rol.First();
                return new RolDeUsuario(
                    rol.Key,
                    Convert.ToString(values["ROL_NOMBRE"]) ?? string.Empty,
                    values["ROL_DESCRIPCION"] as string,
                    Convert.ToInt32(values["ROL_ESTADO"]) == 1,
                    rol.Where(v => v["MENU_ID"] is not null and not DBNull).Select(v => Convert.ToInt64(v["MENU_ID"])).ToList(),
                    rol.Where(v => v["MENU_SISTEMA"] is not null and not DBNull).Select(v => Convert.ToInt32(v["MENU_SISTEMA"])).Distinct().Order().ToList());
            })
            .ToList();
    }

    public async Task<IReadOnlyList<UsuarioConRoles>> RolesPorUsuarioAsync(CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync(new CommandDefinition(RolesPorUsuarioSql, cancellationToken: cancellationToken));

        // The rows come ordered by SISU_ID and role name; GroupBy keeps that order.
        return rows
            .Select(row => (IDictionary<string, object?>)row)
            .GroupBy(values => Convert.ToInt64(values["SISU_ID"]))
            .Select(usuario => new UsuarioConRoles(usuario.Key, usuario
                .Select(values => new RolChip(
                    Convert.ToInt64(values["ROL_ID"]),
                    Convert.ToString(values["ROL_NOMBRE"]) ?? string.Empty,
                    Convert.ToInt32(values["ROL_ESTADO"]) == 1))
                .ToList()))
            .ToList();
    }

    public Task<RolCambio> AsignarAsync(long sisuId, long rolId, long actorSisuId, CancellationToken cancellationToken)
        => CambiarAsignacionAsync(sisuId, rolId, actorSisuId, asignar: true, cancellationToken);

    public Task<RolCambio> RetirarAsync(long sisuId, long rolId, long actorSisuId, CancellationToken cancellationToken)
        => CambiarAsignacionAsync(sisuId, rolId, actorSisuId, asignar: false, cancellationToken);

    // RF-F1-7 (D1: several roles per user). The first statement locks the target user (SuperAdminProteccion); since
    // superadmin-multisistema S5 admins and superadmins may assign roles to a superadmin account. A user role change
    // is a change of the user (RF-F5-3: last-change date) and is audited with the target user. Assigning deactivates
    // the individual permissions outside the user's active roles in the role systems (roles-prevalecen S2, audited per
    // system like uptUserMenu); removing a role deletes only the link and restores nothing.
    private async Task<RolCambio> CambiarAsignacionAsync(long sisuId, long rolId, long actorSisuId, bool asignar, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        await SuperAdminProteccion.BloquearObjetivoAsync(connection, transaction, sisuId, cancellationToken);
        var existe = await connection.ExecuteScalarAsync<long>(new CommandDefinition(UsuarioExisteSql, new { sisuId }, transaction, cancellationToken: cancellationToken));
        if (existe == 0)
        {
            return new RolCambio(RolResultado.UsuarioNoEncontrado);
        }

        var rol = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(RolDeAsignacionSql, new { rolId }, transaction, cancellationToken: cancellationToken));
        if (rol is null)
        {
            return new RolCambio(RolResultado.NoEncontrado);
        }

        var values = (IDictionary<string, object?>)rol;
        var nombre = Convert.ToString(values["ROL_NOMBRE"]) ?? string.Empty;
        IReadOnlyList<(long MenuId, int Sistema)> menusAntes = [];
        IReadOnlyList<(long MenuId, int Sistema)> menusDespues = [];

        if (asignar)
        {
            if (Convert.ToInt32(values["ROL_ESTADO"]) != 1)
            {
                return new RolCambio(RolResultado.RolInactivo, RolId: rolId);
            }

            var asignado = await connection.ExecuteScalarAsync<long>(new CommandDefinition(AsignadoSql, new { sisuId, rolId }, transaction, cancellationToken: cancellationToken));
            if (asignado > 0)
            {
                return new RolCambio(RolResultado.SinCambio, RolId: rolId);
            }

            await connection.ExecuteAsync(new CommandDefinition(InsertAsignacionSql, new { sisuId, rolId, actor = actorSisuId }, transaction, cancellationToken: cancellationToken));
            menusAntes = await MenusIndividualesConRolAsync(connection, transaction, sisuId, cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(DesactivarMenusFueraDeRolesSql, new { sisuId }, transaction, cancellationToken: cancellationToken));
            menusDespues = await MenusIndividualesConRolAsync(connection, transaction, sisuId, cancellationToken);
        }
        else
        {
            var borradas = await connection.ExecuteAsync(new CommandDefinition(DeleteAsignacionSql, new { sisuId, rolId }, transaction, cancellationToken: cancellationToken));
            if (borradas == 0)
            {
                return new RolCambio(RolResultado.SinCambio, RolId: rolId);
            }
        }

        await connection.ExecuteAsync(new CommandDefinition(AuditoriaEscritura.UltimoCambioSql, new { sisuId }, transaction, cancellationToken: cancellationToken));
        await AuditarAsync(connection, transaction, asignar ? AuditoriaTipos.RolAsignado : AuditoriaTipos.RolRetirado, actorSisuId, sisuId,
            CampoRol(rolId, nombre, null), AuditoriaEscritura.SiNo(!asignar), AuditoriaEscritura.SiNo(asignar), cancellationToken);

        // Same audit row as uptUserMenu ("Menús del sistema N", before/after); a system without changes writes nothing.
        foreach (var sistema in menusAntes.Select(m => m.Sistema).Distinct().Order())
        {
            await AuditoriaEscritura.AuditarAsignacionAsync(connection, transaction, AuditoriaTipos.AsignacionMenus, actorSisuId, sisuId,
                $"Menús del sistema {sistema}",
                menusAntes.Where(m => m.Sistema == sistema).Select(m => m.MenuId).ToList(),
                menusDespues.Where(m => m.Sistema == sistema).Select(m => m.MenuId).ToList(),
                logger, cancellationToken);
        }

        transaction.Commit();
        return new RolCambio(RolResultado.Aplicado, RolId: rolId);
    }

    private static async Task<IReadOnlyList<(long MenuId, int Sistema)>> MenusIndividualesConRolAsync(IDbConnection connection, IDbTransaction transaction,
        long sisuId, CancellationToken cancellationToken)
        => (await connection.QueryAsync(new CommandDefinition(MenusIndividualesConRolSql, new { sisuId }, transaction, cancellationToken: cancellationToken)))
            .Select(row => (IDictionary<string, object?>)row)
            .Select(v => (Convert.ToInt64(v["MENU_ID"]), Convert.ToInt32(v["MENU_SISTEMA"])))
            .ToList();

    /// <summary>ORA-00001 names the violated constraint ("unique constraint (TARIFICADOR.UX_ROL_NOMBRE) violated").</summary>
    private static bool EsNombreDuplicado(OracleException ex)
        => ex.Message.Contains(NombreUnicoConstraint, StringComparison.OrdinalIgnoreCase);

    private void RegistrarUnicoInesperado(OracleException ex, string operacion, long? rolId)
        => logger.LogError(ex,
            "ORA-00001 al {Operacion} el rol {RolId}: la restricción violada no es " + NombreUnicoConstraint + " ({Mensaje}); se propaga el error y la transacción se revierte.",
            operacion, rolId?.ToString() ?? "nuevo", ex.Message);

    private static async Task<bool> NombreOcupadoAsync(IDbConnection connection, IDbTransaction transaction, string nombre, long rolId, CancellationToken cancellationToken)
        => await connection.ExecuteScalarAsync<long>(new CommandDefinition(NombreOcupadoSql, new { nombre, rolId }, transaction, cancellationToken: cancellationToken)) > 0;

    private static async Task<(string Nombre, string? Descripcion, int Estado)?> LeerRolBloqueadoAsync(IDbConnection connection, IDbTransaction transaction, long rolId, CancellationToken cancellationToken)
    {
        var row = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(RolBloqueadoSql, new { rolId }, transaction, cancellationToken: cancellationToken));
        if (row is null)
        {
            return null;
        }

        var values = (IDictionary<string, object?>)row;
        return (Convert.ToString(values["ROL_NOMBRE"]) ?? string.Empty, values["ROL_DESCRIPCION"] as string, Convert.ToInt32(values["ROL_ESTADO"]));
    }

    /// <summary>Inserts each item that exists in AUGE_MENU; returns the ones that do not (the caller then rolls back).</summary>
    private static async Task<IReadOnlyList<long>> InsertarItemsAsync(IDbConnection connection, IDbTransaction transaction, long rolId, IReadOnlyList<long> items, long actorSisuId, CancellationToken cancellationToken)
    {
        var inexistentes = new List<long>();
        foreach (var menuId in items)
        {
            var filas = await connection.ExecuteAsync(new CommandDefinition(InsertItemSql, new { rolId, actor = actorSisuId, menuId }, transaction, cancellationToken: cancellationToken));
            if (filas == 0)
            {
                inexistentes.Add(menuId);
            }
        }

        return inexistentes;
    }

    private Task AuditarAsync(IDbConnection connection, IDbTransaction transaction, string tipo, long actorSisuId, long? objetivoSisuId, string campo,
        string? anterior, string? nuevo, CancellationToken cancellationToken)
        => AuditoriaEscritura.InsertarAsync(connection, transaction, new RegistroAuditoria(tipo, actorSisuId, objetivoSisuId, campo, anterior, nuevo), logger, cancellationToken);

    /// <summary>
    /// AUDI_CAMPO naming the role ("Rol 7 (Analistas): Nombre"): the name is cut so the whole field fits the 100-byte
    /// column and the field suffix is never lost.
    /// </summary>
    internal static string CampoRol(long rolId, string nombre, string? detalle)
    {
        var sufijo = detalle is null ? string.Empty : $": {detalle}";
        var marco = $"Rol {rolId} ()" + sufijo;
        var disponible = Math.Max(0, AuditoriaEscritura.CampoMax - Encoding.UTF8.GetByteCount(marco));
        return $"Rol {rolId} ({LogAccesoRegistrador.CortarBytes(nombre, disponible)}){sufijo}";
    }

    /// <summary>Whole role as one audit value (creation and deletion).</summary>
    private static string Descripcion(string nombre, string? descripcion, int estado, IEnumerable<long> items)
        => $"Nombre: {nombre}; Descripción: {descripcion ?? "Sin descripción"}; Estado: {AuditoriaEscritura.Estado(estado)}; Ítems: {AuditoriaEscritura.Lista(items)}";

    private static RolResumen Resumen(IDictionary<string, object?> values) => new(
        Convert.ToInt64(values["ROL_ID"]),
        Convert.ToString(values["ROL_NOMBRE"]) ?? string.Empty,
        values["ROL_DESCRIPCION"] as string,
        Convert.ToInt32(values["ROL_ESTADO"]) == 1,
        Convert.ToInt64(values["USUARIOS"]),
        Convert.ToInt64(values["ITEMS"]),
        values["ROL_FECHA_CREACION"] as DateTime?,
        values["ROL_FECHA_MODIFICACION"] as DateTime?,
        values["ROL_FECHA_DESACTIVACION"] as DateTime?);

    private async Task<IDbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection();

        try
        {
            if (connection is DbConnection dbConnection)
            {
                await dbConnection.OpenAsync(cancellationToken);
            }
            else
            {
                connection.Open();
            }
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        return connection;
    }
}
