using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.Seguridad;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;
using Respuestas = Veolia.Api.Modules.Auth.SegundoFactor.SegundoFactorRespuestas;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>
/// Second-factor login steps (odd/tasks/doble-factor.md T4; S5 lockout, S6 no trusted device, S7 single-purpose
/// pending token; RF-F3-4/-5/-6, RF-F4-4) for users whose second factor is on (odd/tasks/doble-factor-por-usuario.md
/// S6, SISU_DOBLEFACTOR = 1; it replaces doble-factor.md S3 "mandatory for everyone"). A user with it off gets no
/// pending token, so these routes are never reached in that login. Anonymous for the session-token middleware
/// (Program.cs) but every action first requires the pending token issued by validate-credentials in the
/// <see cref="CabeceraPaso"/> header; without a live one it answers 401 <see cref="Respuestas.PasoVencido"/>.
/// A successful code, first enrolment code or recovery code returns the single-use proof that POST login requires.
/// Superadmins go through the same steps ([PermitirSuperAdmin], S3). Each code attempt writes one access-log event
/// with IP, user agent and the superadmin flag; codes, secrets and tokens are never logged.
/// odd/tasks/politica-clave-parametrizable.md T3b (L10 item 1): when the attempt was started for a password that must be
/// changed (<see cref="PasoSegundoFactor.CambioClave"/>), the same successful code answers the change token and the policy
/// (<see cref="CambioClavePasoResponse"/>, read like validate-credentials does) instead of the proof, so the password of an
/// account with the second factor on is changed only after its second factor; the first enrolment code still returns its
/// recovery codes and a recovery code its remaining count.
/// </summary>
[ApiController]
[Route("api/v1/auth/segundoFactor")]
[PermitirSuperAdmin]
public sealed class SegundoFactorController(
    ISegundoFactorService servicio,
    SegundoFactorSesiones sesiones,
    ILogAccesoRegistrador logAcceso,
    TimeProvider reloj,
    CambioClaveSesiones cambiosClave,
    IPoliticaClaveRepository politicaClave,
    ILogger<SegundoFactorController> logger) : ControllerBase
{
    public const string CabeceraPaso = "x-segundo-factor-token";

    [HttpGet("estado")]
    public async Task<IActionResult> Estado(CancellationToken cancellationToken)
    {
        if (Paso() is not { } paso)
        {
            return Respuestas.PasoVencido();
        }

        var estado = await servicio.ObtenerEstadoAsync(paso.SisuId, cancellationToken);
        return Ok(new SegundoFactorEstadoResponse(Respuestas.Estado(estado), Respuestas.RequiereEnrolamiento(estado)));
    }

    /// <summary>New (or replaced pending) enrolment: key URI for the QR, drawn by the frontend, and the manual key.</summary>
    [HttpPost("enrolamiento/iniciar")]
    public async Task<IActionResult> IniciarEnrolamiento(CancellationToken cancellationToken)
    {
        if (Paso() is not { } paso)
        {
            return Respuestas.PasoVencido();
        }

        return await servicio.IniciarEnrolamientoAsync(paso.SisuId, paso.Correo, cancellationToken) switch
        {
            R.EnrolamientoIniciado iniciado => Ok(new SegundoFactorEnrolamientoResponse(iniciado.OtpauthUri, iniciado.ClaveManual)),
            var otro => Respuestas.Fallo(otro, recuperacion: false, AhoraLocal(), Response)
        };
    }

    /// <summary>First valid code: activates the second factor, returns the 10 recovery codes once and the proof.</summary>
    [HttpPost("enrolamiento/confirmar")]
    public async Task<IActionResult> ConfirmarEnrolamiento(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SegundoFactorCodigoRequest? request, CancellationToken cancellationToken)
    {
        if (Paso() is not { } paso)
        {
            return Respuestas.PasoVencido();
        }

        var resultado = await servicio.ConfirmarEnrolamientoAsync(paso.SisuId, request?.codigoSecreto, cancellationToken);
        await RegistrarAsync(paso, resultado, LogAccesoEventos.SegundoFactorActivado, LogAccesoEventos.SegundoFactor,
            LogAccesoMotivos.SegundoFactorInvalido, cancellationToken);
        if (resultado is R.Activado activado)
        {
            return await CompletarAsync(paso,
                comprobante => new SegundoFactorActivadoResponse(activado.CodigosRecuperacion, comprobante, SegundoFactorSesiones.VigenciaSegundos),
                cambio => new SegundoFactorActivadoCambioClaveResponse(activado.CodigosRecuperacion, cambio), cancellationToken);
        }

        return resultado switch
        {
            R.SinEnrolamiento => Respuestas.Error(StatusCodes.Status409Conflict, Respuestas.EnrolamientoNoIniciadoMessage, Respuestas.CodigoEnrolamientoNoIniciado),
            var otro => Respuestas.Fallo(otro, recuperacion: false, AhoraLocal(), Response)
        };
    }

    /// <summary>Login code (RF-F3-4), asked at every login (S6).</summary>
    [HttpPost("verificar")]
    public async Task<IActionResult> Verificar(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SegundoFactorCodigoRequest? request, CancellationToken cancellationToken)
    {
        if (Paso() is not { } paso)
        {
            return Respuestas.PasoVencido();
        }

        var resultado = await servicio.VerificarAsync(paso.SisuId, request?.codigoSecreto, cancellationToken);
        await RegistrarAsync(paso, resultado, LogAccesoEventos.SegundoFactor, LogAccesoEventos.SegundoFactor,
            LogAccesoMotivos.SegundoFactorInvalido, cancellationToken);
        return resultado is R.Ok ? await ComprobanteAsync(paso, null, cancellationToken) : Respuestas.Fallo(resultado, recuperacion: false, AhoraLocal(), Response);
    }

    /// <summary>One-time recovery code (RF-F3-6, lost phone); shares the lockout with the TOTP codes.</summary>
    [HttpPost("recuperacion")]
    public async Task<IActionResult> Recuperacion(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SegundoFactorCodigoRequest? request, CancellationToken cancellationToken)
    {
        if (Paso() is not { } paso)
        {
            return Respuestas.PasoVencido();
        }

        var resultado = await servicio.VerificarCodigoRecuperacionAsync(paso.SisuId, request?.codigoSecreto, cancellationToken);
        await RegistrarAsync(paso, resultado, LogAccesoEventos.CodigoRecuperacion, LogAccesoEventos.CodigoRecuperacion,
            LogAccesoMotivos.CodigoRecuperacionInvalido, cancellationToken);
        return resultado is R.Ok ok
            ? await ComprobanteAsync(paso, ok.CodigosRecuperacionRestantes, cancellationToken)
            : Respuestas.Fallo(resultado, recuperacion: true, AhoraLocal(), Response);
    }

    private PasoSegundoFactor? Paso()
    {
        // Every answer of these routes may carry a key, codes or a proof: never cached.
        Response.Headers.CacheControl = "no-store";
        return sesiones.LeerPaso(Request.Headers[CabeceraPaso].FirstOrDefault());
    }

    private Task<IActionResult> ComprobanteAsync(PasoSegundoFactor paso, int? restantes, CancellationToken cancellationToken)
        => CompletarAsync(paso,
            comprobante => new SegundoFactorComprobanteResponse(comprobante, SegundoFactorSesiones.VigenciaSegundos, restantes),
            cambio => new SegundoFactorCambioClaveResponse(cambio, restantes), cancellationToken);

    // A successful code completes the attempt once: the proof, or (T3b) the change token when its password must be changed.
    // The policy is read before the attempt is completed, so a cancelled read leaves the step usable.
    private async Task<IActionResult> CompletarAsync(PasoSegundoFactor paso, Func<string, object> conComprobante,
        Func<CambioClavePasoResponse, object> conCambioClave, CancellationToken cancellationToken)
    {
        if (!paso.CambioClave)
        {
            return sesiones.Completar(paso) is { } comprobante ? Ok(conComprobante(comprobante)) : Respuestas.PasoVencido();
        }

        var politica = await PoliticaClaveLectura.LeerOMasPermisivaAsync(politicaClave, logger, PoliticaClaveLectura.AvisoProceso, cancellationToken);
        return sesiones.CompletarParaCambioClave(paso)
            ? Ok(conCambioClave(new CambioClavePasoResponse(cambiosClave.Emitir(paso.SisuId), CambioClaveSesiones.VigenciaSegundos,
                SeguridadController.ToResponse(politica))))
            : Respuestas.PasoVencido();
    }

    private DateTime AhoraLocal() => reloj.GetLocalNow().DateTime;

    // RF-F4-4: one event per code attempt (success, wrong / replayed code, lockout); conflicts are not attempts.
    // Never throws nor blocks (RF-F4-10, LogAccesoRegistrador). The system is not chosen yet: no SIST_ID.
    private Task RegistrarAsync(PasoSegundoFactor paso, R resultado, string eventoExito, string eventoFallo, string motivoFallo,
        CancellationToken cancellationToken)
    {
        (string Evento, string Resultado, string? Motivo)? evento = resultado switch
        {
            R.Ok or R.Activado => (eventoExito, LogAccesoResultados.Exitoso, null),
            R.CodigoInvalido or R.CodigoYaUsado => (eventoFallo, LogAccesoResultados.Fallido, motivoFallo),
            R.Bloqueado => (LogAccesoEventos.BloqueoSegundoFactor, LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorBloqueado),
            _ => null
        };

        return evento is { } e
            ? logAcceso.RegistrarAsync(LogAccesoCliente.Registro(HttpContext, e.Evento, e.Resultado, e.Motivo, paso.SisuId, paso.Correo,
                paso.SuperAdmin, null), cancellationToken)
            : Task.CompletedTask;
    }
}
