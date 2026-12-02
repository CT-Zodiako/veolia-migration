using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Roles;

/// <summary>
/// F1 roles screen and the user-role assignment of the Usuarios screen (docs/requerimientos-seguridad-accesos.md §3
/// RF-F1-1..10; odd/tasks/roles.md T3 S1, S2, S4). Every endpoint first checks, server-side, that the caller is a
/// user administrator (menu 204 of system 1 in the effective permissions, <see cref="UserAdminAuthorization"/>):
/// a non-admin gets 403 before the body is even read and nothing is touched (RF-F1-10, RNF seguridad). Bodies are read
/// after that check, so a malformed body never reveals more than the 403. Role changes, their dates and their audit
/// rows are decided in the repository's transaction.
/// </summary>
[ApiController]
[Route("api/v1/auth/roles")]
public class RolesController(
    IRolesRepository rolesRepository,
    IUserAdminAuthorization userAdminAuthorization) : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    // RF-F1-9: roles with their state and assigned-user count.
    [HttpGet]
    public async Task<IActionResult> Listar(CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var roles = await rolesRepository.ListarAsync(cancellationToken);
        return Ok(roles.Select(ToResponse).ToList());
    }

    [HttpGet("{rolId:long}")]
    public async Task<IActionResult> Obtener(long rolId, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var rol = await rolesRepository.ObtenerAsync(rolId, cancellationToken);
        return rol is null
            ? NotFound(new { message = RolesMensajes.NoEncontrado })
            : Ok(ToDetalleResponse(rol));
    }

    // RF-F1-1, RF-F1-3: body { nombre, descripcion?, items?: [MENU_ID] }.
    [HttpPost]
    public async Task<IActionResult> Crear(CancellationToken cancellationToken)
    {
        var (denied, caller) = await RequireAdminCallerAsync(cancellationToken);
        if (denied is not null)
        {
            return denied;
        }

        var (body, invalid) = await LeerCuerpoAsync<RolRequest>(cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        if (!RolesValidacion.TryValidar(body!.nombre, body.descripcion, body.items ?? [], out var datos, out var error))
        {
            return BadRequest(new { message = error });
        }

        var cambio = await rolesRepository.CrearAsync(datos, caller.SisuId, cancellationToken);
        return cambio.Resultado == RolResultado.Aplicado
            ? StatusCode(StatusCodes.Status201Created, new { id = cambio.RolId, message = RolesMensajes.Creado })
            : RolesRespuestas.Rechazo(cambio);
    }

    // RF-F1-2, RF-F1-3: body { nombre, descripcion?, items? }; items omitted keeps the current set, [] clears it.
    [HttpPut("{rolId:long}")]
    public async Task<IActionResult> Editar(long rolId, CancellationToken cancellationToken)
    {
        var (denied, caller) = await RequireAdminCallerAsync(cancellationToken);
        if (denied is not null)
        {
            return denied;
        }

        var (body, invalid) = await LeerCuerpoAsync<RolRequest>(cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        if (!RolesValidacion.TryValidar(body!.nombre, body.descripcion, body.items, out var datos, out var error))
        {
            return BadRequest(new { message = error });
        }

        var cambio = await rolesRepository.EditarAsync(rolId, datos, caller.SisuId, cancellationToken);
        return cambio.Resultado switch
        {
            RolResultado.Aplicado => Ok(new { message = RolesMensajes.Actualizado }),
            RolResultado.SinCambio => Ok(new { message = RolesMensajes.SinCambios }),
            _ => RolesRespuestas.Rechazo(cambio)
        };
    }

    // RF-F1-4, RF-F1-6.
    [HttpPost("{rolId:long}/desactivar")]
    public Task<IActionResult> Desactivar(long rolId, CancellationToken cancellationToken)
        => CambiarEstadoAsync(rolId, activo: false, cancellationToken);

    [HttpPost("{rolId:long}/reactivar")]
    public Task<IActionResult> Reactivar(long rolId, CancellationToken cancellationToken)
        => CambiarEstadoAsync(rolId, activo: true, cancellationToken);

    // RF-F1-5: only a role no user holds; otherwise 409 offering to deactivate it.
    [HttpDelete("{rolId:long}")]
    public async Task<IActionResult> Eliminar(long rolId, CancellationToken cancellationToken)
    {
        var (denied, caller) = await RequireAdminCallerAsync(cancellationToken);
        if (denied is not null)
        {
            return denied;
        }

        var cambio = await rolesRepository.EliminarAsync(rolId, caller.SisuId, cancellationToken);
        return cambio.Resultado == RolResultado.Aplicado
            ? Ok(new { message = RolesMensajes.Eliminado })
            : RolesRespuestas.Rechazo(cambio);
    }

    // T3b (L16): the chips of the Usuarios "Roles" column for every user in one call; users without roles are omitted.
    [HttpGet("usuarios")]
    public async Task<IActionResult> RolesPorUsuario(CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var usuarios = await rolesRepository.RolesPorUsuarioAsync(cancellationToken);
        return Ok(usuarios
            .Select(u => new UsuarioConRolesResponse(u.SisuId, u.Roles.Select(r => new RolChipResponse(r.Id, r.Nombre, r.Activo)).ToList()))
            .ToList());
    }

    // RF-F1-7 (D1): the roles of a user, active or not, with their items and the systems of their active options
    // (informative; roles-prevalecen S4 as rewritten by L14: an active role prevails in every system).
    [HttpGet("usuarios/{sisuId:long}")]
    public async Task<IActionResult> RolesDeUsuario(long sisuId, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var roles = await rolesRepository.RolesDeUsuarioAsync(sisuId, cancellationToken);
        return roles is null
            ? NotFound(new { message = RolesMensajes.UsuarioNoEncontrado })
            : Ok(roles.Select(r => new RolDeUsuarioResponse(r.Id, r.Nombre, r.Descripcion, r.Activo ? 1 : 0, r.Activo, r.Items, r.Sistemas)).ToList());
    }

    // RF-F1-7: body { rolId }.
    [HttpPost("usuarios/{sisuId:long}/asignar")]
    public Task<IActionResult> Asignar(long sisuId, CancellationToken cancellationToken)
        => CambiarAsignacionAsync(sisuId, asignar: true, cancellationToken);

    // RF-F1-7: removes the role only; the individual permissions it deactivated are not restored (roles-prevalecen S2).
    [HttpPost("usuarios/{sisuId:long}/retirar")]
    public Task<IActionResult> Retirar(long sisuId, CancellationToken cancellationToken)
        => CambiarAsignacionAsync(sisuId, asignar: false, cancellationToken);

    private async Task<IActionResult> CambiarEstadoAsync(long rolId, bool activo, CancellationToken cancellationToken)
    {
        var (denied, caller) = await RequireAdminCallerAsync(cancellationToken);
        if (denied is not null)
        {
            return denied;
        }

        var cambio = await rolesRepository.CambiarEstadoAsync(rolId, activo, caller.SisuId, cancellationToken);
        return cambio.Resultado switch
        {
            RolResultado.Aplicado => Ok(new { message = activo ? RolesMensajes.Reactivado : RolesMensajes.Desactivado }),
            RolResultado.SinCambio => Ok(new { message = activo ? RolesMensajes.YaActivo : RolesMensajes.YaDesactivado }),
            _ => RolesRespuestas.Rechazo(cambio)
        };
    }

    private async Task<IActionResult> CambiarAsignacionAsync(long sisuId, bool asignar, CancellationToken cancellationToken)
    {
        var (denied, caller) = await RequireAdminCallerAsync(cancellationToken);
        if (denied is not null)
        {
            return denied;
        }

        var (body, invalid) = await LeerCuerpoAsync<RolAsignacionRequest>(cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        if (body!.rolId is not > 0)
        {
            return BadRequest(new { message = RolesMensajes.RolObligatorio });
        }

        var cambio = asignar
            ? await rolesRepository.AsignarAsync(sisuId, body.rolId.Value, caller.SisuId, cancellationToken)
            : await rolesRepository.RetirarAsync(sisuId, body.rolId.Value, caller.SisuId, cancellationToken);
        return cambio.Resultado switch
        {
            RolResultado.Aplicado => Ok(new { message = asignar ? RolesMensajes.Asignado : RolesMensajes.Retirado }),
            RolResultado.SinCambio => Ok(new { message = asignar ? RolesMensajes.YaAsignado : RolesMensajes.NoAsignado }),
            _ => RolesRespuestas.Rechazo(cambio)
        };
    }

    /// <summary>
    /// Admin check first (403/401 as is); then the acting user for the dates and the audit, returned to the action
    /// (T3b, L11: no per-request state kept on the controller).
    /// </summary>
    private async Task<(IActionResult? Denied, AuthTokenContext Caller)> RequireAdminCallerAsync(CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return (denied, default!);
        }

        return AuthTokenContextAccessor.TryReadCaller(Request, out var caller)
            ? (null, caller)
            : (Unauthorized(new { message = "No Autorizado!" }), default!);
    }

    private async Task<(T? Body, IActionResult? Invalid)> LeerCuerpoAsync<T>(CancellationToken cancellationToken) where T : class
    {
        try
        {
            var body = await Request.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
            return body is null ? (null, BadRequest(new { message = RolesMensajes.SolicitudInvalida })) : (body, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return (null, BadRequest(new { message = RolesMensajes.SolicitudInvalida }));
        }
    }

    private static RolResponse ToResponse(RolResumen rol) => new(
        rol.Id,
        rol.Nombre,
        rol.Descripcion,
        rol.Activo ? 1 : 0,
        rol.Activo,
        rol.UsuariosAsignados,
        rol.CantidadItems,
        Fecha(rol.FechaCreacion),
        Fecha(rol.FechaModificacion),
        Fecha(rol.FechaDesactivacion));

    private static RolDetalleResponse ToDetalleResponse(RolDetalle detalle)
    {
        var rol = detalle.Rol;
        return new RolDetalleResponse(rol.Id, rol.Nombre, rol.Descripcion, rol.Activo ? 1 : 0, rol.Activo, rol.UsuariosAsignados,
            rol.CantidadItems, Fecha(rol.FechaCreacion), Fecha(rol.FechaModificacion), Fecha(rol.FechaDesactivacion), detalle.Items);
    }

    private static string? Fecha(DateTime? fecha) => fecha is { } valor ? ConsultaSuperAdmin.Fecha(valor) : null;
}

// password-free, Spanish field names like the rest of the auth contracts; ids are AUGE_MENU.MENU_ID.
public sealed record RolRequest(string? nombre, string? descripcion, IReadOnlyList<long>? items);
public sealed record RolAsignacionRequest(long? rolId);

public sealed record RolResponse(
    long id,
    string nombre,
    string? descripcion,
    int estado,
    bool activo,
    long usuariosAsignados,
    long cantidadItems,
    string? fechaCreacion,
    string? fechaModificacion,
    string? fechaDesactivacion);

public sealed record RolDetalleResponse(
    long id,
    string nombre,
    string? descripcion,
    int estado,
    bool activo,
    long usuariosAsignados,
    long cantidadItems,
    string? fechaCreacion,
    string? fechaModificacion,
    string? fechaDesactivacion,
    IReadOnlyList<long> items);

public sealed record RolDeUsuarioResponse(long id, string nombre, string? descripcion, int estado, bool activo, IReadOnlyList<long> items, IReadOnlyList<int> sistemas);

public sealed record RolChipResponse(long id, string nombre, bool activo);

public sealed record UsuarioConRolesResponse(long sisuId, IReadOnlyList<RolChipResponse> roles);

/// <summary>
/// Answer of a role change the repository refused (T3b, L11): every <see cref="RolResultado"/> has an arm. Aplicado
/// and SinCambio are answered by each endpoint before reaching here; if one does arrive (an outcome that endpoint does
/// not expect), or an unknown value, the answer is a 409 with a clear message instead of an exception (500).
/// </summary>
public static class RolesRespuestas
{
    public static IActionResult Rechazo(RolCambio cambio) => cambio.Resultado switch
    {
        RolResultado.NoEncontrado => new NotFoundObjectResult(new { message = RolesMensajes.NoEncontrado }),
        RolResultado.UsuarioNoEncontrado => new NotFoundObjectResult(new { message = RolesMensajes.UsuarioNoEncontrado }),
        RolResultado.NombreDuplicado => new ConflictObjectResult(new { message = RolesMensajes.NombreDuplicado }),
        RolResultado.EnUso => new ConflictObjectResult(new { message = RolesMensajes.EnUso(cambio.UsuariosAsignados) }),
        RolResultado.ItemsInexistentes => new BadRequestObjectResult(new { message = RolesMensajes.ItemsInexistentes(cambio.ItemsInexistentes ?? []) }),
        RolResultado.RolInactivo => new BadRequestObjectResult(new { message = RolesMensajes.RolInactivo }),
        RolResultado.Aplicado or RolResultado.SinCambio => NoAplicado(),
        _ => NoAplicado()
    };

    private static ConflictObjectResult NoAplicado() => new(new { message = RolesMensajes.CambioNoAplicado });
}
