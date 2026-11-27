using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Usuarios;

[ApiController]
[Route("api/v1/auth")]
[SuperAdminProtegidoFilter] // T4b (L17): a write on a superadmin target by a non-superadmin answers 403.
public class UsuariosController(
    IUsuariosRepository usuariosRepository,
    AuthContractMapper contractMapper,
    IUserAdminAuthorization userAdminAuthorization,
    IPoliticaClaveRepository politicaClaveRepository,
    ISuperAdminAuthorization superAdminAuthorization) : ControllerBase
{
    [HttpPost("registro")]
    public async Task<IActionResult> Registro([FromBody] RegistroRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        // F2 (RF-F2-5): a password that breaks the active policy never reaches the repository.
        var politica = await politicaClaveRepository.GetAsync(cancellationToken);
        var incumplimientos = PoliticaClaveValidator.Incumplimientos(request.password, politica);
        if (incumplimientos.Count > 0)
        {
            return BadRequest(new { message = PoliticaClaveValidator.MensajeRechazo(incumplimientos), incumplimientos });
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var result = await usuariosRepository.RegistroAsync(
            request.nombre,
            request.apellido,
            request.correo,
            request.password!,
            request.estado,
            caller.SisuId,
            cancellationToken);

        if (result.IsDuplicateEmail)
        {
            return BadRequest(new { message = result.Message ?? "El correo ya se encuentra registrado" });
        }

        return Ok(result.Payload);
    }

    [HttpPost("updateUsuario")]
    public async Task<IActionResult> UpdateUsuario([FromBody] UpdateUsuarioRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var result = await usuariosRepository.UpdateUsuarioAsync(
            request.id,
            request.nombre,
            request.apellido,
            request.correo,
            request.estado,
            caller.SisuId,
            cancellationToken);

        // F6 RF-F6-5: the last active superadmin cannot be deactivated from the users screen either.
        if (result.IsUltimoSuperAdmin)
        {
            return Conflict(new { message = SuperAdminMensajes.UltimaDesactivacion });
        }

        if (result.IsDuplicateEmail)
        {
            return BadRequest(new { message = result.Message ?? "El correo ya se encuentra registrado" });
        }

        return Ok(result.Payload);
    }

    [HttpPost("setChangePass")]
    [PermitirSuperAdmin] // T8 (S6): own password only (the token's SISU_ID).
    public async Task<IActionResult> SetChangePass([FromBody] SetChangePassRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadTokenContext(out var tokenContext))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        // F2 (RF-F2-5): checked before the repository, so a rejected password leaves SISU_PASS untouched.
        var politica = await politicaClaveRepository.GetAsync(cancellationToken);
        if (PoliticaClaveValidator.MensajeRechazo(request.newPass, politica) is { } rechazo)
        {
            return StatusCode(StatusCodes.Status400BadRequest, contractMapper.MapChangePassResponse(StatusCodes.Status400BadRequest, rechazo, rechazo));
        }

        var result = await usuariosRepository.SetChangePassAsync(
            tokenContext.SisuId,
            request.oldPass,
            request.newPass,
            request.confirmPass,
            cancellationToken);

        return StatusCode(result.Status, contractMapper.MapChangePassResponse(result.Status, result.Response, result.Msg));
    }

    [HttpGet("getAllUsers")]
    public async Task<IActionResult> GetAllUsers(CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        // T4b (L17): superadmin rows are marked protected unless the caller is a superadmin too.
        var marcarProtegidos = !AuthTokenContextAccessor.TryReadCaller(Request, out var caller)
            || !await superAdminAuthorization.IsSuperAdminAsync(caller.SisuId, cancellationToken);
        var users = await usuariosRepository.GetAllUsersAsync(marcarProtegidos, cancellationToken);
        return Ok(users);
    }

    [HttpPost("getUserbyId")]
    public async Task<IActionResult> GetUserById([FromBody] IdRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireSelfOrAdminAsync(Request, request.id, cancellationToken) is { } denied)
        {
            return denied;
        }

        var users = await usuariosRepository.GetUserByIdAsync(request.id, cancellationToken);
        return Ok(users);
    }

    [HttpPost("resetPass")]
    public async Task<IActionResult> ResetPass([FromBody] IdRequest request, CancellationToken cancellationToken)
    {
        if (await userAdminAuthorization.RequireSelfOrAdminAsync(Request, request.id, cancellationToken) is { } denied)
        {
            return denied;
        }

        // F2 (RF-F2-5): the generated password complies with the active policy.
        var politica = await politicaClaveRepository.GetAsync(cancellationToken);
        var newPass = PoliticaClaveGenerador.Generar(politica);
        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        await usuariosRepository.ResetPassAsync(request.id, newPass, caller.SisuId, cancellationToken);
        return Content(contractMapper.MapResetPassPlainText(newPass), "text/plain");
    }

    private bool TryReadTokenContext(out AuthTokenContext tokenContext)
    {
        var token = Request.Headers["x-access-token"].FirstOrDefault();
        return AuthTokenContextAccessor.TryRead(token, out tokenContext);
    }
}

// password is nullable so a missing value gets the F2 policy message instead of a generic model error.
public sealed record RegistroRequest(string nombre, string apellido, string correo, string? password, int estado);
public sealed record UpdateUsuarioRequest(long id, string nombre, string apellido, string correo, int estado);
public sealed record SetChangePassRequest(string oldPass, string newPass, string confirmPass);
public sealed record IdRequest(long id);
