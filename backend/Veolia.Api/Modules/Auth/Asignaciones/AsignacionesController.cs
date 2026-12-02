using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Asignaciones;

[ApiController]
[Route("api/v1/auth")]
[SuperAdminProtegidoFilter] // T4b (L17): an APS write on a superadmin target by a non-superadmin answers 403 (systems: S5, allowed).
public class AsignacionesController(
    IAsignacionesRepository asignacionesRepository,
    AuthContractMapper contractMapper,
    IUserAdminAuthorization userAdminAuthorization) : ControllerBase
{
    [HttpPost("getApsAsignadas")]
    public async Task<IActionResult> GetApsAsignadas([FromBody] IdRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireSelfOrAdminAsync(Request, request.id, cancellationToken) is { } denied)
        {
            return denied;
        }

        var (asignadas, sinAsignar) = await asignacionesRepository.GetApsAsignadasAsync(request.id, cancellationToken);
        return Ok(contractMapper.MapApsAsignadas(asignadas, sinAsignar));
    }

    [HttpPost("setApsxUsuario")]
    public async Task<IActionResult> SetApsxUsuario([FromBody] SetApsxUsuarioRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var response = await asignacionesRepository.SetApsxUsuarioAsync(request.id, request.outAps, request.inAps, caller.SisuId, cancellationToken);
        var mapped = contractMapper.MapSetApsxUsuarioResult(response);

        return mapped is null
            ? StatusCode(StatusCodes.Status200OK)
            : Ok(mapped);
    }

    [HttpPost("getSistemasPorUsuario")]
    public async Task<IActionResult> GetSistemasPorUsuario([FromBody] GetSistemasPorUsuarioRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var (sisuId, asignados, sinAsignar) = await asignacionesRepository.GetSistemasPorUsuarioAsync(request.correo, cancellationToken);
        return Ok(new { sisuId, asignados, sinAsignar });
    }

    [HttpPost("asignarSistema")]
    public async Task<IActionResult> AsignarSistema([FromBody] AsignarSistemaRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var message = await asignacionesRepository.AsignarSistemaAsync(request.sisuId, request.asignados, request.noAsignados, caller.SisuId, cancellationToken);
        return Ok(contractMapper.MapAsignarSistemaSuccess(message));
    }
}

public sealed record IdRequest(long id);
public sealed record SetApsxUsuarioRequest(long id, IReadOnlyList<long> outAps, IReadOnlyList<long> inAps);
public sealed record GetSistemasPorUsuarioRequest(string correo);
public sealed record AsignarSistemaRequest(long sisuId, IReadOnlyList<long> asignados, IReadOnlyList<long> noAsignados);
