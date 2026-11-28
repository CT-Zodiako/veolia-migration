using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Menu;

[ApiController]
[Route("api/v1/auth")]
[SuperAdminProtegidoFilter] // T4b (L17): a write on a superadmin target by a non-superadmin answers 403.
public class MenuController(
    IMenuRepository menuRepository,
    AuthContractMapper contractMapper,
    IUserAdminAuthorization userAdminAuthorization,
    ISuperAdminAuthorization superAdminAuthorization,
    ILogger<MenuController> logger) : ControllerBase
{
    // T8 (S6): a superadmin has no normal menu items (exclusive profile); the frontend shows only its static
    // superadmin section. Everyone else keeps the union of direct permissions and active roles.
    [HttpPost("getUserMenu")]
    [PermitirSuperAdmin]
    public async Task<IActionResult> GetUserMenu(CancellationToken cancellationToken)
    {
        if (!TryReadTokenContext(out var tokenContext))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        if (await EsSuperAdminAsync(tokenContext.SisuId, cancellationToken) is not { } esSuperAdmin)
        {
            return SuperAdminExclusivoFilter.VerificacionNoDisponible();
        }

        if (esSuperAdmin)
        {
            return Ok(contractMapper.MapUserMenuIds([]));
        }

        var menuIds = await menuRepository.GetUserMenuAsync(tokenContext.SisuId, tokenContext.IdSistema, cancellationToken);
        return Ok(contractMapper.MapUserMenuIds(menuIds));
    }

    [HttpPost("getMenuByUser")]
    public async Task<IActionResult> GetMenuByUser([FromBody] GetMenuByUserRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireSelfOrAdminAsync(Request, request.sisuId, cancellationToken) is { } denied)
        {
            return denied;
        }

        var menuIds = await menuRepository.GetMenuByUserAsync(request.idSistema, request.sisuId, cancellationToken);
        return Ok(menuIds);
    }

    // Legacy MenuxUsuario.vue loads the tree of the system selected on screen. Only a user
    // administrator may read another system's tree; anyone else gets the session system's tree,
    // which is what the layout and dashboard request.
    // T8 (S6): the layout requests it on every page, so it is allowlisted; a superadmin gets an empty tree.
    [HttpPost("getGeneralMenuTree")]
    [PermitirSuperAdmin]
    public async Task<IActionResult> GetGeneralMenuTree(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] GetGeneralMenuTreeRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryReadTokenContext(out var tokenContext))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        if (await EsSuperAdminAsync(tokenContext.SisuId, cancellationToken) is not { } esSuperAdmin)
        {
            return SuperAdminExclusivoFilter.VerificacionNoDisponible();
        }

        if (esSuperAdmin)
        {
            return Ok(Array.Empty<object>());
        }

        var idSistema = tokenContext.IdSistema;
        if (request is { idSistema: > 0 } && request.idSistema != tokenContext.IdSistema
            && await userAdminAuthorization.IsAdminAsync(tokenContext.SisuId, cancellationToken))
        {
            idSistema = request.idSistema;
        }

        var tree = await menuRepository.GetGeneralMenuTreeAsync(tokenContext.SisuId, idSistema, cancellationToken);
        return Ok(tree);
    }

    [HttpPost("getMenuUserOptions")]
    public async Task<IActionResult> GetMenuUserOptions([FromBody] IdRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireSelfOrAdminAsync(Request, request.id, cancellationToken) is { } denied)
        {
            return denied;
        }

        var menuIds = await menuRepository.GetMenuUserOptionsAsync(request.id, cancellationToken);
        return Ok(menuIds);
    }

    [HttpPost("uptUserMenu")]
    public async Task<IActionResult> UptUserMenu([FromBody] UptUserMenuRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var response = await menuRepository.UptUserMenuAsync(request.id, request.options, request.sistema, caller.SisuId, cancellationToken);
        return Ok(response);
    }

    [HttpPost("getMenuCatalog")]
    public async Task<IActionResult> GetMenuCatalog(CancellationToken cancellationToken)
    {
        var catalog = await menuRepository.GetMenuCatalogAsync(cancellationToken);
        return Ok(catalog);
    }

    // Fail closed like SuperAdminExclusivoFilter: null (logged; the action answers 503) when the flag cannot be
    // read, so a possible superadmin never gets the normal menu; a cancelled request propagates.
    // T9 (L67): same lookup as the exclusive filter, the superadmin ACCOUNT whatever its estado (T8d), so a
    // superadmin deactivated with a live token gets the empty menu too instead of normal items it cannot open.
    private async Task<bool?> EsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
    {
        try
        {
            return await superAdminAuthorization.EsCuentaSuperAdminAsync(sisuId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "No se pudo leer el perfil superadministrador de SISU_ID {SisuId}; se rechaza {Ruta} con 503 (fail closed).",
                sisuId, Request.Path.Value);
            return null;
        }
    }

    private bool TryReadTokenContext(out AuthTokenContext tokenContext)
    {
        var token = Request.Headers["x-access-token"].FirstOrDefault();
        return AuthTokenContextAccessor.TryRead(token, out tokenContext);
    }
}

public sealed record IdRequest(long id);
public sealed record GetMenuByUserRequest(int idSistema, long sisuId);
public sealed record GetGeneralMenuTreeRequest(int idSistema);
public sealed record UptUserMenuRequest(long id, IReadOnlyList<long> options, int sistema);
