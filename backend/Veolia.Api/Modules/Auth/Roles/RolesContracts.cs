using System.Text;
using System.Text.RegularExpressions;

namespace Veolia.Api.Modules.Auth.Roles;

/// <summary>Outcome of a role change, decided inside the repository's transaction.</summary>
public enum RolResultado
{
    Aplicado,
    SinCambio,
    NoEncontrado,
    NombreDuplicado,
    ItemsInexistentes,
    EnUso,
    UsuarioNoEncontrado,
    RolInactivo
}

/// <param name="RolId">The role created or changed.</param>
/// <param name="UsuariosAsignados">Users holding the role when a delete is refused (RF-F1-5); 0 when unknown.</param>
/// <param name="ItemsInexistentes">Requested menu items missing from AUGE_MENU (RF-F1-3).</param>
public sealed record RolCambio(RolResultado Resultado, long? RolId = null, long UsuariosAsignados = 0, IReadOnlyList<long>? ItemsInexistentes = null)
{
    public bool Equals(RolCambio? other) => other is not null && Resultado == other.Resultado && RolId == other.RolId
        && UsuariosAsignados == other.UsuariosAsignados
        && (ItemsInexistentes ?? []).SequenceEqual(other.ItemsInexistentes ?? []);

    public override int GetHashCode() => HashCode.Combine(Resultado, RolId, UsuariosAsignados);
}

/// <summary>A role as listed (RF-F1-9): state, assigned-user count and item count, with the AUGE_ROL dates.</summary>
public sealed record RolResumen(
    long Id,
    string Nombre,
    string? Descripcion,
    bool Activo,
    long UsuariosAsignados,
    long CantidadItems,
    DateTime? FechaCreacion,
    DateTime? FechaModificacion,
    DateTime? FechaDesactivacion);

/// <summary>A role with its AUGE_MENU items (RF-F1-2, RF-F1-3).</summary>
public sealed record RolDetalle(RolResumen Rol, IReadOnlyList<long> Items);

/// <summary>A role held by a user (RF-F1-7, D1), with its items so the screen can tell the origin of each permission.</summary>
/// <param name="Sistemas">Systems (MENU_SISTEMA) of the role's active options, sorted. Informative only: since
/// roles-prevalecen L14 an active role prevails over the individual permissions in every system.</param>
public sealed record RolDeUsuario(long Id, string Nombre, string? Descripcion, bool Activo, IReadOnlyList<long> Items, IReadOnlyList<int> Sistemas);

/// <summary>A role as a chip of the Usuarios screen (T3b): name and state only.</summary>
public sealed record RolChip(long Id, string Nombre, bool Activo);

/// <summary>The roles held by one user (T3b bulk read for the Usuarios "Roles" column); users without roles are omitted.</summary>
public sealed record UsuarioConRoles(long SisuId, IReadOnlyList<RolChip> Roles);

/// <summary>
/// Validated role data: <see cref="Nombre"/> trimmed with inner blanks collapsed, <see cref="Descripcion"/> trimmed
/// (blank = none), <see cref="Items"/> distinct and sorted; null items on an edit keep the current set.
/// </summary>
public sealed record RolDatos(string Nombre, string? Descripcion, IReadOnlyList<long>? Items);

/// <summary>
/// F1 roles store (docs/requerimientos-seguridad-accesos.md §3, odd/tasks/roles.md T3): AUGE_ROL, AUGE_ROLMENU and
/// AUGE_USUAROL (Database/SeguridadAccesos/F1-T2-ROLES.sql). Every change writes its AUGE_AUDITORIA rows (ROL_*) in
/// the same transaction; assigning a role deactivates the user's individual permissions (AUGE_USUAMENU) outside their
/// active roles in every system (roles-prevalecen S2/S4); removing a role restores nothing.
/// </summary>
public interface IRolesRepository
{
    Task<IReadOnlyList<RolResumen>> ListarAsync(CancellationToken cancellationToken);

    Task<RolDetalle?> ObtenerAsync(long rolId, CancellationToken cancellationToken);

    Task<RolCambio> CrearAsync(RolDatos datos, long actorSisuId, CancellationToken cancellationToken);

    Task<RolCambio> EditarAsync(long rolId, RolDatos datos, long actorSisuId, CancellationToken cancellationToken);

    Task<RolCambio> CambiarEstadoAsync(long rolId, bool activo, long actorSisuId, CancellationToken cancellationToken);

    Task<RolCambio> EliminarAsync(long rolId, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>Null when the user does not exist.</summary>
    Task<IReadOnlyList<RolDeUsuario>?> RolesDeUsuarioAsync(long sisuId, CancellationToken cancellationToken);

    /// <summary>The roles (active or not) of every user that holds at least one, in one query, ordered by SISU_ID.</summary>
    Task<IReadOnlyList<UsuarioConRoles>> RolesPorUsuarioAsync(CancellationToken cancellationToken);

    /// <summary>superadmin-multisistema S5: an admin or a superadmin may assign a role to a superadmin account.</summary>
    Task<RolCambio> AsignarAsync(long sisuId, long rolId, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>superadmin-multisistema S5: an admin or a superadmin may remove a role from a superadmin account.</summary>
    Task<RolCambio> RetirarAsync(long sisuId, long rolId, long actorSisuId, CancellationToken cancellationToken);
}

public static class RolesMensajes
{
    public const string Creado = "Rol creado";
    public const string Actualizado = "Rol actualizado";
    public const string SinCambios = "No hubo cambios en el rol";
    public const string Desactivado = "Rol desactivado";
    public const string YaDesactivado = "El rol ya estaba desactivado";
    public const string Reactivado = "Rol reactivado";
    public const string YaActivo = "El rol ya estaba activo";
    public const string Eliminado = "Rol eliminado";
    public const string NoEncontrado = "Rol no encontrado";
    public const string UsuarioNoEncontrado = "Usuario no encontrado";

    // RF-F1-1: "Un nombre duplicado se rechaza con un mensaje claro".
    public const string NombreDuplicado = "Ya existe un rol con ese nombre";
    public const string NombreObligatorio = "El nombre del rol es obligatorio";
    public const string NombreLargo = "El nombre del rol es demasiado largo: máximo 100 caracteres (las letras con tilde cuentan como 2)";
    public const string DescripcionLarga = "La descripción del rol es demasiado larga: máximo 250 caracteres (las letras con tilde cuentan como 2)";
    public const string ItemsInvalidos = "Los ítems de menú deben ser identificadores positivos";
    public const string SolicitudInvalida = "La solicitud no tiene un formato válido";
    public const string RolObligatorio = "Debe indicar el rol (rolId)";

    public const string Asignado = "Rol asignado al usuario";
    public const string YaAsignado = "El usuario ya tiene ese rol";
    public const string Retirado = "Rol retirado del usuario";
    public const string NoAsignado = "El usuario no tiene ese rol";
    public const string RolInactivo = "No se puede asignar un rol desactivado: reactívelo primero";

    // T3b: an outcome the endpoint does not expect is refused (409), never a 500.
    public const string CambioNoAplicado = "No se pudo aplicar el cambio del rol. Actualice la pantalla e intente de nuevo.";

    public static string ItemsInexistentes(IEnumerable<long> ids) => $"Estos ítems de menú no existen: {string.Join(", ", ids)}";

    // RF-F1-5 / criterio: "el sistema lo impide y ofrece desactivarlo".
    public static string EnUso(long usuarios) => usuarios > 0
        ? $"No se puede eliminar el rol porque está asignado a {usuarios} usuario(s). Desactívelo en su lugar."
        : "No se puede eliminar el rol porque está asignado a usuarios. Desactívelo en su lugar.";
}

/// <summary>Request checks of the roles screen, before the repository (400 with a clear Spanish message).</summary>
public static class RolesValidacion
{
    // Column sizes of AUGE_ROL in bytes (F1-T2-ROLES.sql).
    public const int NombreMax = 100;
    public const int DescripcionMax = 250;

    /// <summary>Trimmed, inner blanks collapsed: "  Analistas   SUI " and "Analistas SUI" are the same name.</summary>
    public static string NormalizarNombre(string nombre) => Regex.Replace(nombre.Trim(), @"\s+", " ");

    public static bool TryValidar(string? nombre, string? descripcion, IReadOnlyList<long>? items, out RolDatos datos, out string error)
    {
        datos = new RolDatos(string.Empty, null, null);
        error = string.Empty;

        var nombreNormalizado = NormalizarNombre(nombre ?? string.Empty);
        if (nombreNormalizado.Length == 0)
        {
            error = RolesMensajes.NombreObligatorio;
            return false;
        }

        if (Encoding.UTF8.GetByteCount(nombreNormalizado) > NombreMax)
        {
            error = RolesMensajes.NombreLargo;
            return false;
        }

        var descripcionNormalizada = string.IsNullOrWhiteSpace(descripcion) ? null : descripcion.Trim();
        if (descripcionNormalizada is not null && Encoding.UTF8.GetByteCount(descripcionNormalizada) > DescripcionMax)
        {
            error = RolesMensajes.DescripcionLarga;
            return false;
        }

        if (items is not null && items.Any(id => id <= 0))
        {
            error = RolesMensajes.ItemsInvalidos;
            return false;
        }

        datos = new RolDatos(nombreNormalizado, descripcionNormalizada, items?.Distinct().Order().ToList());
        return true;
    }
}
