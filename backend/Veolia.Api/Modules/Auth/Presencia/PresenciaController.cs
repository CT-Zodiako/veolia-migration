using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Presencia;

/// <summary>
/// Presence heartbeat (odd/tasks/conectados.md T2, contract S7): <c>POST api/v1/auth/presencia</c> with body
/// <c>{activo: boolean}</c>, sent by the open Veolia page every 60 s and when the tab becomes visible again. Any
/// authenticated session (verified by the token middleware), superadmins included (<see cref="PermitirSuperAdminAttribute"/>).
/// Always 204 without body for a verified session: the body is read after authentication, and a missing or invalid
/// body counts as activo=false; a failing lookup is logged and still answers 204, so the heartbeat never breaks the
/// user's session. Calls closer than 20 s per user are accepted but not re-processed (<see cref="PresenciaUsuarios"/>).
/// </summary>
[ApiController]
[Route("api/v1/auth")]
[PermitirSuperAdmin] // conectados T2 (S7): every session, superadmins included.
public class PresenciaController(
    PresenciaUsuarios presencia,
    IPresenciaRepository presenciaRepository,
    ILogger<PresenciaController> logger) : ControllerBase
{
    [HttpPost("presencia")]
    public async Task<IActionResult> Senal(CancellationToken cancellationToken)
    {
        var token = Request.Headers["x-access-token"].FirstOrDefault();
        if (!AuthTokenContextAccessor.TryRead(token, out var caller))
        {
            return Unauthorized(new { message = AuthJwtParityMiddleware.UnauthorizedMessage });
        }

        bool activo;
        try
        {
            activo = await LeerActivoAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return NoContent();
        }
        catch (Exception)
        {
            // Unreadable body (aborted upload, server limits): still a heartbeat, without activity.
            activo = false;
        }

        try
        {
            // The lookup may be shared by concurrent heartbeats of the user, so it does not follow this request's
            // cancellation; the repository bounds it (PresenciaRepository.TiempoMaximoSegundos).
            await presencia.SenalAsync(caller.SisuId, caller.IdSistema, activo, token, () => LeerAsync(caller));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client went away; nothing to answer.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo registrar la presencia de SISU_ID {SisuId}; la sesión continúa.", caller.SisuId);
        }

        return NoContent();
    }

    // superadmin-multisistema T1 (S6): a session in the superadmin mode has no AUGE_SISTEMA row; Conectados shows the mode.
    private async Task<PresenciaDatosUsuario?> LeerAsync(AuthTokenContext caller)
    {
        var datos = await presenciaRepository.LeerAsync(caller.SisuId, caller.IdSistema, CancellationToken.None);
        return caller.ModoSuperAdmin && datos is not null ? datos with { Sistema = SistemaSuperAdmin.Nombre } : datos;
    }

    private async Task<bool> LeerActivoAsync(CancellationToken cancellationToken)
    {
        var cuerpo = await CuerpoSolicitud.LeerAsync<PresenciaRequest>(Request, cancellationToken);
        return cuerpo is { Valido: true, Valor.activo: true };
    }
}
