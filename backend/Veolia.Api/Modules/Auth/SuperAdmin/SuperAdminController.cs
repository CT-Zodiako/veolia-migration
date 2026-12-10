using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// F6 exclusive superadmin screen (docs/requerimientos-seguridad-accesos.md §8 RF-F6-3..6,
/// odd/tasks/seguridad.md S1, S4): list users with their flag and grant or revoke it. Every endpoint
/// checks the superadmin flag server-side first (an admin gets 403 and nothing changes, RF-F6-4); the
/// last-superadmin rule and the audit row are decided in the repository's locked transaction.
/// T8b (S1, S4, S6; L57 "Desde Superadministradores"): a superadmin also resets the password of another superadmin
/// account (F2 policy, RF-F2-5) and deactivates or reactivates superadmin accounts here; normal accounts stay with the
/// admins in Usuarios, which stays closed to superadmins.
/// odd/tasks/doble-factor.md T5 (S7): the list carries each account's second-factor state, and a superadmin resets the
/// second factor of another superadmin account (same T8b rule, audited, RF-F4-4 access-log event).
/// odd/tasks/doble-factor-por-usuario.md T3 (S4, S5, S7): the list also carries <c>dobleFactor</c> (SISU_DOBLEFACTOR = 1:
/// the login asks this user for the second factor), and only here a superadmin turns it on or off for any user but
/// themselves (activarDobleFactor / desactivarDobleFactor); admins have no such endpoint.
/// odd/tasks/politica-clave-parametrizable.md T2 (S5): the list carries <c>bloqueado</c> (locked by failed passwords) and a
/// superadmin unlocks another superadmin account here (desbloquear; audited); normal accounts are unlocked in Usuarios.
/// </summary>
[ApiController]
[Route("api/v1/auth/superadmin")]
[PermitirSuperAdmin] // T8 (S6): superadmin section.
public class SuperAdminController(
    ISuperAdminPerfilRepository perfilRepository,
    ISuperAdminAuthorization superAdminAuthorization,
    IPoliticaClaveRepository politicaClaveRepository,
    ISegundoFactorService segundoFactor,
    ILogAccesoRegistrador logAcceso,
    SegundoFactorSesiones sesiones,
    ICuentaDesbloqueoRepository desbloqueo,
    CambioClaveSesiones cambiosClave) : ControllerBase
{
    /// <summary>
    /// Every user: <c>{ sisuId, nombre, apellido, correo, activo, superAdmin, segundoFactor, segundoFactorActivoDesde,
    /// dobleFactor }</c>. <c>segundoFactor</c> is the enrolment state (ACTIVO | PENDIENTE | SIN_ENROLAR); <c>dobleFactor</c>
    /// is whether the login asks for it (doble-factor-por-usuario T3).
    /// </summary>
    [HttpGet("usuarios")]
    public async Task<IActionResult> Usuarios(CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        var usuarios = await perfilRepository.ListarUsuariosAsync(cancellationToken);
        var estados = (await segundoFactor.ListarEstadosAsync(cancellationToken)).ToDictionary(e => e.SisuId);
        return Ok(usuarios.Select(u => estados.TryGetValue(u.SisuId, out var estado)
            ? u with { SegundoFactor = SegundoFactorRespuestas.Estado(estado.Estado), SegundoFactorActivoDesde = estado.ActivoDesde }
            : u with { SegundoFactor = SegundoFactorRespuestas.EstadoSinEnrolar }).ToList());
    }

    // L13 B1: no [FromBody] on these actions — the body is read after the superadmin guard (CuerpoSolicitud), so a
    // non-superadmin always gets 403, whatever it sends.
    [HttpPost("otorgar")]
    public Task<IActionResult> Otorgar(CancellationToken cancellationToken)
        => CambiarAsync(superAdmin: true, cancellationToken);

    [HttpPost("retirar")]
    public Task<IActionResult> Retirar(CancellationToken cancellationToken)
        => CambiarAsync(superAdmin: false, cancellationToken);

    private async Task<IActionResult> CambiarAsync(bool superAdmin, CancellationToken cancellationToken)
    {
        var (rechazo, actorSisuId, request) = await AutorizarAsync<SuperAdminCambioRequest>(r => r.sisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo;
        }

        var resultado = await perfilRepository.CambiarPerfilAsync(request!.sisuId!.Value, superAdmin, actorSisuId, cancellationToken);
        return resultado switch
        {
            CambioPerfilResultado.Aplicado => Ok(new { message = superAdmin ? SuperAdminMensajes.Otorgado : SuperAdminMensajes.Retirado }),
            CambioPerfilResultado.SinCambio => Ok(new { message = superAdmin ? SuperAdminMensajes.YaEraSuperAdmin : SuperAdminMensajes.NoEraSuperAdmin }),
            CambioPerfilResultado.UsuarioNoEncontrado => NotFound(new { message = SuperAdminMensajes.UsuarioNoEncontrado }),
            CambioPerfilResultado.UsuarioInactivo => BadRequest(new { message = SuperAdminMensajes.UsuarioInactivo }),
            CambioPerfilResultado.UltimoSuperAdmin => Conflict(new { message = SuperAdminMensajes.UltimoRetiro }),
            _ => StatusCode(StatusCodes.Status403Forbidden, new { message = SuperAdminAuthorization.NotSuperAdminMessage })
        };
    }

    [HttpPost("restablecerClave")]
    public async Task<IActionResult> RestablecerClave(CancellationToken cancellationToken)
    {
        var (rechazo, actorSisuId, request) = await AutorizarAsync<SuperAdminClaveRequest>(r => r.sisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo;
        }

        // F2 (RF-F2-5, RF-F2-8): a password that breaks the active policy never reaches the repository.
        var politica = await politicaClaveRepository.GetAsync(cancellationToken);
        var incumplimientos = PoliticaClaveValidator.Incumplimientos(request!.password, politica);
        if (incumplimientos.Count > 0)
        {
            return BadRequest(new { message = PoliticaClaveValidator.MensajeRechazo(incumplimientos), incumplimientos });
        }

        var resultado = await perfilRepository.RestablecerClaveAsync(request.sisuId!.Value, request.password!, actorSisuId, cancellationToken);
        return Mapear(resultado, SuperAdminMensajes.ClaveRestablecida, SuperAdminMensajes.ClaveRestablecida);
    }

    /// <summary>T5 (S7): second-factor reset of another superadmin account; the own account is refused (400).</summary>
    [HttpPost("restablecerSegundoFactor")]
    public async Task<IActionResult> RestablecerSegundoFactor(CancellationToken cancellationToken)
    {
        var (rechazo, actorSisuId, request) = await AutorizarAsync<SuperAdminCambioRequest>(r => r.sisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo;
        }

        var objetivo = request!.sisuId!.Value;
        var resultado = await segundoFactor.RestablecerSuperAdminAsync(objetivo, actorSisuId, cancellationToken);
        if (resultado is ResultadoSegundoFactor.Restablecido)
        {
            await SegundoFactorRestablecimiento.RegistrarAsync(logAcceso, HttpContext, objetivo, superAdmin: true, cancellationToken);
        }

        return SegundoFactorRestablecimiento.Respuesta(resultado, SegundoFactorRestablecimiento.PropioSuperAdmin);
    }

    /// <summary>
    /// doble-factor-por-usuario T3 (S4): body <c>{ sisuId }</c>. Sets SISU_DOBLEFACTOR = 1; the enrolment is untouched (a
    /// user who is not enrolled goes through the forced enrolment at the next login). 200 <c>{ message }</c> (also when it
    /// was already on, with a "ya" message and nothing written); 400 own account or missing <c>sisuId</c>; 404 unknown user;
    /// 403 not a superadmin. politica-clave-parametrizable T3c (L11 item 4): an applied change also drops the user's pending
    /// forced-password-change tokens (issued without a code).
    /// </summary>
    [HttpPost("activarDobleFactor")]
    public Task<IActionResult> ActivarDobleFactor(CancellationToken cancellationToken)
        => CambiarDobleFactorAsync(activo: true, cancellationToken);

    /// <summary>
    /// doble-factor-por-usuario T3 (S4 "Se borra"): body <c>{ sisuId }</c>. Sets SISU_DOBLEFACTOR = 0 and deletes the user's
    /// enrolment and recovery codes in the same transaction, so turning it on again forces a new QR. Same answers as
    /// <see cref="ActivarDobleFactor"/>; an applied change also writes the SEGUNDO_FACTOR_DESACTIVADO access event. Like
    /// the reset, 409 <see cref="SegundoFactorRepository.OcupadoMessage"/> when another request holds the user's enrolment
    /// row past the bounded wait: nothing written, revoked or logged (T3b).
    /// </summary>
    [HttpPost("desactivarDobleFactor")]
    public Task<IActionResult> DesactivarDobleFactor(CancellationToken cancellationToken)
        => CambiarDobleFactorAsync(activo: false, cancellationToken);

    private async Task<IActionResult> CambiarDobleFactorAsync(bool activo, CancellationToken cancellationToken)
    {
        var (rechazo, actorSisuId, request) = await AutorizarAsync<SuperAdminCambioRequest>(r => r.sisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo;
        }

        var objetivo = request!.sisuId!.Value;
        var cambio = await perfilRepository.CambiarDobleFactorAsync(objetivo, activo, actorSisuId, cancellationToken);
        if (cambio.Resultado is CuentaSuperAdminResultado.Aplicado)
        {
            // Native review R3-002 of T2: a proof minted while the flag was off (or a step of the deleted enrolment) must
            // not open a session after the change.
            sesiones.RevocarDeUsuario(objetivo);
            if (activo)
            {
                cambiosClave.RevocarDeUsuario(objetivo);
            }
            else
            {
                await logAcceso.RegistrarAsync(LogAccesoCliente.Registro(HttpContext, LogAccesoEventos.SegundoFactorDesactivado, LogAccesoResultados.Exitoso,
                    null, objetivo, null, cambio.ObjetivoSuperAdmin, null), cancellationToken);
            }
        }

        return cambio.Resultado switch
        {
            CuentaSuperAdminResultado.Aplicado => Ok(new { message = activo ? SuperAdminMensajes.DobleFactorActivado : SuperAdminMensajes.DobleFactorDesactivado }),
            CuentaSuperAdminResultado.SinCambio => Ok(new { message = activo ? SuperAdminMensajes.DobleFactorYaActivo : SuperAdminMensajes.DobleFactorYaInactivo }),
            CuentaSuperAdminResultado.UsuarioNoEncontrado => NotFound(new { message = SuperAdminMensajes.UsuarioNoEncontrado }),
            CuentaSuperAdminResultado.MismaCuenta => BadRequest(new { message = SuperAdminMensajes.DobleFactorPropio }),
            _ => StatusCode(StatusCodes.Status403Forbidden, new { message = SuperAdminAuthorization.NotSuperAdminMessage })
        };
    }

    /// <summary>
    /// politica-clave-parametrizable T2 (S5): body <c>{ sisuId }</c> of another superadmin account locked by failed passwords.
    /// 200 <c>{ message }</c> (also when it was not locked, nothing written); 400 own account, normal account or missing
    /// <c>sisuId</c>; 404 unknown user; 403 not a superadmin; 409 before F9-T2-SISU_BLOQUEO.sql (T2b).
    /// </summary>
    [HttpPost("desbloquear")]
    public async Task<IActionResult> Desbloquear(CancellationToken cancellationToken)
    {
        var (rechazo, actorSisuId, request) = await AutorizarAsync<SuperAdminCambioRequest>(r => r.sisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo;
        }

        return await desbloqueo.DesbloquearSuperAdminAsync(request!.sisuId!.Value, actorSisuId, cancellationToken) switch
        {
            CuentaSuperAdminResultado.MismaCuenta => BadRequest(new { message = SuperAdminMensajes.DesbloqueoPropio }),
            CuentaSuperAdminResultado.BloqueoNoDisponible => Conflict(new { message = UsuarioEscritura.DesbloqueoNoDisponible }),
            var resultado => Mapear(resultado, SuperAdminMensajes.Desbloqueado, SuperAdminMensajes.NoBloqueado)
        };
    }

    [HttpPost("desactivar")]
    public Task<IActionResult> Desactivar(CancellationToken cancellationToken)
        => CambiarEstadoAsync(activo: false, cancellationToken);

    [HttpPost("reactivar")]
    public Task<IActionResult> Reactivar(CancellationToken cancellationToken)
        => CambiarEstadoAsync(activo: true, cancellationToken);

    private async Task<IActionResult> CambiarEstadoAsync(bool activo, CancellationToken cancellationToken)
    {
        var (rechazo, actorSisuId, request) = await AutorizarAsync<SuperAdminCambioRequest>(r => r.sisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo;
        }

        var resultado = await perfilRepository.CambiarEstadoAsync(request!.sisuId!.Value, activo, actorSisuId, cancellationToken);
        return activo
            ? Mapear(resultado, SuperAdminMensajes.Reactivado, SuperAdminMensajes.YaActivo)
            : Mapear(resultado, SuperAdminMensajes.Desactivado, SuperAdminMensajes.YaInactivo);
    }

    /// <summary>
    /// Superadmin guard first (403, nothing read — not even the body, L13 B1), then the token's caller, then the body
    /// (malformed: 400 <see cref="SuperAdminMensajes.SolicitudInvalida"/>, A1) and the target id. Returns a rejection to
    /// answer as is, or no rejection, the caller's SISU_ID and the body.
    /// </summary>
    private async Task<(IActionResult? Rechazo, long ActorSisuId, T? Cuerpo)> AutorizarAsync<T>(Func<T, long?> sisuIdDe, CancellationToken cancellationToken)
        where T : class
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return (denied, 0, null);
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return (Unauthorized(new { message = "No Autorizado!" }), 0, null);
        }

        var cuerpo = await CuerpoSolicitud.LeerAsync<T>(Request, cancellationToken);
        if (!cuerpo.Valido)
        {
            return (BadRequest(new { message = SuperAdminMensajes.SolicitudInvalida }), 0, null);
        }

        return cuerpo.Valor is { } valor && sisuIdDe(valor) is > 0
            ? (null, caller.SisuId, valor)
            : (BadRequest(new { message = SuperAdminMensajes.UsuarioObligatorio }), 0, null);
    }

    private IActionResult Mapear(CuentaSuperAdminResultado resultado, string aplicado, string sinCambio) => resultado switch
    {
        CuentaSuperAdminResultado.Aplicado => Ok(new { message = aplicado }),
        CuentaSuperAdminResultado.SinCambio => Ok(new { message = sinCambio }),
        CuentaSuperAdminResultado.UsuarioNoEncontrado => NotFound(new { message = SuperAdminMensajes.UsuarioNoEncontrado }),
        CuentaSuperAdminResultado.ObjetivoNoSuperAdmin => BadRequest(new { message = SuperAdminMensajes.ObjetivoNoSuperAdmin }),
        CuentaSuperAdminResultado.MismaCuenta => BadRequest(new { message = SuperAdminMensajes.MismaCuentaClave }),
        CuentaSuperAdminResultado.UltimoSuperAdmin => Conflict(new { message = SuperAdminMensajes.UltimaDesactivacion }),
        _ => StatusCode(StatusCodes.Status403Forbidden, new { message = SuperAdminAuthorization.NotSuperAdminMessage })
    };
}

public sealed record SuperAdminCambioRequest(long? sisuId);

// password is nullable so a missing value gets the F2 policy message instead of a generic model error.
public sealed record SuperAdminClaveRequest(long? sisuId, string? password);
