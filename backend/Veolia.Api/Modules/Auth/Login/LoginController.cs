using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Presencia;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Modules.Auth.Login;

/// <summary>
/// Session routes. odd/tasks/doble-factor.md T4 (RF-F3-5) and odd/tasks/doble-factor-por-usuario.md T2 (S6): the
/// second factor is decided per user by the superadmin (AUGE_SISUSUARIO.SISU_DOBLEFACTOR, read on the server with the
/// password check; nothing the client sends changes it). validate-credentials checks the password and, when correct:
/// flag on → starts a login attempt and returns the systems plus a short-lived pending token
/// (<see cref="SegundoFactorSesiones"/>) and whether the user must enrol or type a code (SegundoFactorController),
/// asked at every login; flag off → no step: the server mints the proof itself and returns it
/// (<see cref="SegundoFactorNoRequeridoResponse"/>). POST login is the same for both: it checks the password,
/// inactive user and system exactly as before, and only issues the session token with a live, unspent proof of that
/// user (<see cref="LoginRequest.segundoFactorToken"/>), which it spends. switchSistema keeps working for an
/// authenticated session without asking the code again.
/// odd/tasks/conectados.md T2 (S7): logout also removes the user from the connected users
/// (<see cref="PresenciaUsuarios"/>) at once, without changing its response.
/// odd/tasks/superadmin-multisistema.md T1 (S2, S4, S6): an active superadmin also gets the "Control" entry
/// (<see cref="SistemaSuperAdmin"/>, SIST_ID <see cref="AuthJwt.IdSistemaSuperAdmin"/>) in validate-credentials and, for
/// their own account, getSistemasByCorreo. Choosing it in login or switchSistema re-checks the flag on the server and
/// issues a superadmin-mode token (<see cref="AuthJwt.IssueModoSuperAdmin"/>) without needing an assigned system;
/// anyone else gets the unassigned-system 404. A normal system keeps requiring the assignment, superadmins included.
/// The access log stores no system for the superadmin mode.
/// odd/tasks/politica-clave-parametrizable.md T2 (S4, L8): a locked account (or the wrong password that locks it) gets
/// exactly the generic wrong-credentials 401 from validate-credentials, login and the superadmin mode, whatever the typed
/// password: nothing in the response says it is locked. Only the access log does (LOGIN FALLIDO CUENTA_BLOQUEADA), and
/// the attempt that locks it also writes the BLOQUEO_CUENTA event.
/// odd/tasks/politica-clave-parametrizable.md T3 (S6, "Forzar cambio en el próximo login"): when the password validate-credentials
/// just accepted (active, unlocked account) does not comply with the current policy, it returns only a short-lived,
/// single-use change token bound to the user plus the policy (<see cref="CambioClaveRequeridoResponse"/>,
/// <see cref="CambioClaveSesiones"/>): no systems, no second-factor step, no proof, so POST login (which needs a proof only
/// validate-credentials or the second-factor steps mint) cannot open a session with that password, in any mode.
/// POST cambioClaveObligatorio (anonymous route; the change token is the credential) checks the new password against the
/// current policy, refuses the current one, stores it with the user's own-change write and audit and spends the token. The
/// user then goes through the normal flow again with the new password (the screen re-sends validate-credentials). Access
/// log: CAMBIO_CLAVE_OBLIGATORIO FALLIDO CLAVE_NO_CUMPLE_POLITICA when the change is required, EXITOSO when it is done.
/// L9: a policy that cannot be read is replaced by the most lenient one (<see cref="PoliticaClaveLectura"/>).
/// T3b (L10): with the second factor on, the password alone is not enough to rotate it: validate-credentials answers the
/// normal second-factor step (systems included, as for any correct password) whose attempt is marked for the change, and
/// only a valid code there yields the change token, instead of the proof (SegundoFactorController). Without second factor
/// the change token comes straight from validate-credentials, as in T3. cambioClaveObligatorio reads the policy with the
/// same fallback; the token is spent only together with the stored password (given back when the write fails), and the
/// same request after a lost answer gets the same 200 without writing again (so nobody is sent back to type the old,
/// replaced password, which would count as a failed attempt). A locked account is refused (CAMBIO_CLAVE_VENCIDO, so the
/// screen goes back to the password, whose answer stays the generic 401). POST login re-checks the typed password against
/// the current policy: a proof issued before a tightening opens no session (the proof is dropped, LOGIN FALLIDO
/// CLAVE_NO_CUMPLE_POLITICA, SEGUNDO_FACTOR_REQUERIDO so the screen asks for the password again).
/// </summary>
[ApiController]
[Route("api/v1/auth")]
[PermitirSuperAdmin] // T8 (S6): every session route (login, switchSistema, systems lists, logout).
public class LoginController(
    ILoginRepository loginRepository,
    AuthContractMapper contractMapper,
    IConfiguration configuration,
    ISuperAdminAuthorization superAdminAuthorization,
    ILogAccesoRegistrador logAcceso,
    ILogger<LoginController> logger,
    ISegundoFactorService segundoFactor,
    SegundoFactorSesiones sesiones,
    PresenciaUsuarios presencia,
    IPoliticaClaveRepository politicaClave,
    CambioClaveSesiones cambiosClave,
    IUsuariosRepository usuarios) : ControllerBase
{
    private const string InvalidCredentialsMessage = "Correo o contraseña inválida";
    private const string SistemaNoEncontradoMessage = "Sistema no encontrado para el usuario";

    [HttpPost("validate-credentials")]
    public async Task<IActionResult> ValidateCredentials([FromBody] ValidateCredentialsRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        // politica-clave-parametrizable T3d (L12): taken before the flag is read, so a change token issued below without the
        // second factor is refused if the second factor is turned on for the user meanwhile (CambioClaveSesiones).
        var marcaCambioClave = cambiosClave.MarcaRevocacion();
        // doble-factor-por-usuario T2 (S6): a repository that cannot report the flag means "second factor required".
        var (validacion, dobleFactorRequerido) = loginRepository switch
        {
            ILoginDobleFactorRepository conBandera => await conBandera.ValidarCredencialesDobleFactorAsync(request.correo, request.pass, cancellationToken),
            ILoginMotivoRepository conMotivo => new(await conMotivo.ValidarCredencialesAsync(request.correo, request.pass, cancellationToken), true),
            _ => new ValidacionDobleFactorResult(new ValidacionCredencialesResult(
                await loginRepository.ValidateCredentialsAsync(request.correo, request.pass, cancellationToken)), true)
        };
        if (validacion.Sistemas is null)
        {
            // F4 (RF-F4-2): first step of the login screen, so a rejected attempt is a failed login.
            // A success here issues no session and is logged by /login instead.
            await RegistrarLoginAsync(LogAccesoResultados.Fallido, validacion.Motivo, validacion.SisuIdIntento,
                request.correo, superAdmin: false, idSistema: null, cancellationToken);
            if (validacion.BloqueoAplicado)
            {
                await RegistrarBloqueoAsync(validacion.SisuIdIntento, request.correo, idSistema: null, cancellationToken);
            }

            return Unauthorized(contractMapper.MapLoginError(401, InvalidCredentialsMessage));
        }

        // T4: the attempt is bound to the user, so the repository must say who passed the password check.
        if (validacion.SisuIdIntento is not { } sisuId || sisuId <= 0)
        {
            logger.LogError("validate-credentials aceptó la contraseña sin informar SISU_ID; no se puede iniciar el segundo factor.");
            return StatusCode(StatusCodes.Status500InternalServerError, contractMapper.MapLoginError(500, "Error de autenticación"));
        }

        // politica-clave-parametrizable T3 (S6): a correct password that does not comply with the current policy is changed
        // before anything else. T3b: without second factor only the change token and the policy come out; with it, the
        // normal step below, marked so that a valid code yields the change token instead of the proof.
        var politica = await LeerPoliticaAsync(cancellationToken);
        var cambioClave = PoliticaClaveValidator.Incumplimientos(request.pass, politica).Count > 0;
        if (cambioClave)
        {
            await logAcceso.RegistrarAsync(LogAccesoCliente.Registro(HttpContext, LogAccesoEventos.CambioClaveObligatorio, LogAccesoResultados.Fallido,
                LogAccesoMotivos.ClaveNoCumplePolitica, sisuId, request.correo, false, null), cancellationToken);
            if (!dobleFactorRequerido)
            {
                return Ok(new CambioClaveRequeridoResponse(new CambioClavePasoResponse(
                    cambiosClave.EmitirSinSegundoFactor(sisuId, marcaCambioClave), CambioClaveSesiones.VigenciaSegundos, SeguridadController.ToResponse(politica))));
            }
        }

        // superadmin-multisistema T1 (S4): a superadmin also picks the "Control" mode, even with no system.
        var esSuperAdmin = await ReadEsSuperAdminAsync(sisuId, cancellationToken);
        IReadOnlyList<object> sistemas = esSuperAdmin ? [.. validacion.Sistemas, SistemaSuperAdmin.Opcion()] : validacion.Sistemas;

        // T2 (S6): second factor off → the password was just validated here, so the server mints the proof that
        // POST login spends. No step, no enrolment, no second-factor event in the access log (none took place).
        if (!dobleFactorRequerido)
        {
            return Ok(new ValidarCredencialesResponse(sistemas, new SegundoFactorNoRequeridoResponse(
                sesiones.EmitirComprobanteSinSegundoFactor(sisuId), SegundoFactorSesiones.VigenciaSegundos)));
        }

        var estado = await segundoFactor.ObtenerEstadoAsync(sisuId, cancellationToken);
        var correo = string.IsNullOrWhiteSpace(validacion.Correo) ? request.correo.Trim() : validacion.Correo.Trim();
        var paso = sesiones.IniciarPaso(sisuId, correo, esSuperAdmin, cambioClave);
        return Ok(new ValidarCredencialesResponse(sistemas, new SegundoFactorPasoResponse(paso,
            SegundoFactorRespuestas.Estado(estado), SegundoFactorRespuestas.RequiereEnrolamiento(estado), SegundoFactorSesiones.VigenciaSegundos)));
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        // T1 (S4, S6): the superadmin mode has no AUGE_SISTEMA row, so nothing about it is stored as a system.
        var modo = request.idSistema == AuthJwt.IdSistemaSuperAdmin ? loginRepository as ILoginModoSuperAdminRepository : null;
        int? idSistemaLog = request.idSistema == AuthJwt.IdSistemaSuperAdmin ? null : request.idSistema;
        var result = modo is not null
            ? await LoginModoSuperAdminAsync(modo, request, cancellationToken)
            : await loginRepository.LoginAsync(request.correo, request.pass, request.idSistema, cancellationToken);

        if (result is not LoginRepositoryResult loginResult)
        {
            await RegistrarLoginAsync(LogAccesoResultados.Fallido, null, null, request.correo, false, idSistemaLog, cancellationToken);
            return Unauthorized(contractMapper.MapLoginError(401, InvalidCredentialsMessage));
        }

        // T4 (RF-F3-5): past the password, nothing comes out (session token, or which systems the user has)
        // without the second-factor proof of this user. Wrong credentials keep their identical 401 above and
        // never touch the proof. The proof is spent only when the session token is actually returned.
        // doble-factor-por-usuario T3b: a proof minted without second factor needs the flag read by this login to be 0.
        var usuario = loginResult.Usuario as Dictionary<string, object?>;
        var emiteSesion = loginResult.Kind == LoginOutcomeKind.Success && loginResult.Usuario is not null
            && loginResult.Sistema is not null && !string.IsNullOrWhiteSpace(loginResult.AuthToken);
        long? sisuIdSesion = null;
        if (emiteSesion || loginResult.Kind == LoginOutcomeKind.InvalidSystem)
        {
            sisuIdSesion = loginResult.Kind == LoginOutcomeKind.InvalidSystem
                ? loginResult.SisuIdIntento
                : usuario is not null && TryReadSisuId(usuario, out var leido) ? leido : null;
            var comprobado = sisuIdSesion is { } dueno && (emiteSesion
                ? sesiones.ConsumirComprobante(request.segundoFactorToken, dueno, loginResult.DobleFactorRequerido)
                : sesiones.ComprobanteValido(request.segundoFactorToken, dueno, loginResult.DobleFactorRequerido));
            if (!comprobado)
            {
                await RegistrarLoginMotivoAsync(LogAccesoResultados.Fallido, LogAccesoMotivos.SegundoFactorInvalido, sisuIdSesion,
                    request.correo, false, idSistemaLog, cancellationToken);
                return SegundoFactorRespuestas.Requerido();
            }

            // politica-clave-parametrizable T3b (L10 item 7): a proof issued before the policy was tightened opens no session with
            // a password that no longer complies. The proof was just spent; the screen goes back to the password, whose
            // validate-credentials then asks for the change.
            if (emiteSesion && PoliticaClaveValidator.Incumplimientos(request.pass, await LeerPoliticaAsync(cancellationToken)).Count > 0)
            {
                await RegistrarLoginMotivoAsync(LogAccesoResultados.Fallido, LogAccesoMotivos.ClaveNoCumplePolitica, sisuIdSesion,
                    request.correo, false, idSistemaLog, cancellationToken);
                return SegundoFactorRespuestas.Requerido();
            }
        }

        var esSuperAdmin = false;
        if (loginResult.Kind == LoginOutcomeKind.Success && usuario is not null)
        {
            var supportCorreo = configuration["Support:Correo"];
            usuario["esSoporte"] = !string.IsNullOrWhiteSpace(supportCorreo)
                && string.Equals(request.correo, supportCorreo, StringComparison.OrdinalIgnoreCase);

            // F6: additive flag so the frontend can show superadmin-only menus. It only drives the UI;
            // every superadmin endpoint still checks the flag server-side (ISuperAdminAuthorization).
            if (sisuIdSesion is { } sisuId)
            {
                esSuperAdmin = await ReadEsSuperAdminAsync(sisuId, cancellationToken);
            }

            usuario["esSuperAdmin"] = esSuperAdmin;
        }

        IActionResult response = loginResult.Kind switch
        {
            LoginOutcomeKind.Success when loginResult.Usuario is not null && loginResult.Sistema is not null && !string.IsNullOrWhiteSpace(loginResult.AuthToken)
                => Ok(contractMapper.MapLoginSuccess(loginResult.Usuario, loginResult.AuthToken!, loginResult.Sistema, loginResult.Message)),

            LoginOutcomeKind.InvalidSystem
                => StatusCode(StatusCodes.Status404NotFound, contractMapper.MapLoginError(404, loginResult.Message)),

            LoginOutcomeKind.InvalidCredentials
                => Unauthorized(contractMapper.MapLoginError(401, loginResult.Message)),

            _ => StatusCode(StatusCodes.Status500InternalServerError, contractMapper.MapLoginError(500, "Error de autenticación"))
        };

        // F4 (RF-F4-1, RF-F4-2) and F6 (RF-F6-7): one event per attempt, after the outcome is known.
        // A session is only "exitoso" when a token is actually returned.
        if (response is OkObjectResult)
        {
            await RegistrarLoginAsync(LogAccesoResultados.Exitoso, null, sisuIdSesion, request.correo, esSuperAdmin, idSistemaLog, cancellationToken);
        }
        else
        {
            await RegistrarLoginAsync(LogAccesoResultados.Fallido, loginResult.Motivo, loginResult.SisuIdIntento ?? sisuIdSesion,
                request.correo, false, idSistemaLog, cancellationToken);
            if (loginResult.BloqueoAplicado)
            {
                await RegistrarBloqueoAsync(loginResult.SisuIdIntento, request.correo, idSistemaLog, cancellationToken);
            }
        }

        return response;
    }

    /// <summary>
    /// T3 (S6): the forced password change. Anonymous route (Program.cs) whose credential is the change token of
    /// validate-credentials (T3b: or of the second-factor step): missing, forged, expired or spent → 401 CAMBIO_CLAVE_VENCIDO.
    /// The confirmation must match and the new password must comply with the current policy (exact validator message and its
    /// list; T3b: the most lenient policy while it cannot be read, as at validate-credentials) and differ from the current
    /// one (400; nothing stored, the token is kept for another try). Then the token is spent and the password stored.
    /// T3b (L10 items 3, 4): the token is given back when the write fails or changes nothing; a token already used for a write
    /// answers the same request (same new password, now the stored one) with the same 200 and writes nothing; an inactive or
    /// locked account is 401 CAMBIO_CLAVE_VENCIDO.
    /// T3c (L11 items 1, 2): only a failure before the commit (nothing stored) gives the token back, without a replay mark, so
    /// the current password typed next is 400 CLAVE_REPETIDA. A stored password, or a commit that failed and may have stored
    /// it, keeps the token claimed and marked: another password is 401 CAMBIO_CLAVE_VENCIDO, the identical request the 200.
    /// T3d (L12): a token issued without the second factor whose user had the second factor turned on after validate-credentials
    /// read the flag (even while that request was still in flight) is 401 CAMBIO_CLAVE_VENCIDO before anything is claimed:
    /// it is dropped and nothing is written or logged. Tokens issued after a valid code are unaffected.
    /// </summary>
    [HttpPost("cambioClaveObligatorio")]
    public async Task<IActionResult> CambioClaveObligatorio([FromBody] CambioClaveObligatorioRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var token = request.cambioClaveToken;
        if ((cambiosClave.Leer(token) ?? cambiosClave.DuenoTrasEscritura(token)) is not { } sisuId)
        {
            return CambioClaveRespuestas.Vencido();
        }

        if (!string.Equals(request.newPass, request.confirmPass, StringComparison.Ordinal))
        {
            return CambioClaveRespuestas.Error(StatusCodes.Status400BadRequest, CambioClaveRespuestas.NoCoincidenMessage, CambioClaveRespuestas.CodigoNoCoinciden);
        }

        var incumplimientos = PoliticaClaveValidator.Incumplimientos(request.newPass, await LeerPoliticaAsync(cancellationToken));
        if (incumplimientos.Count > 0)
        {
            return CambioClaveRespuestas.Error(StatusCodes.Status400BadRequest, PoliticaClaveValidator.MensajeRechazo(incumplimientos)!,
                CambioClaveRespuestas.CodigoNoCumplePolitica, incumplimientos);
        }

        var reclamado = false;
        var confirmando = false;
        CambioClaveObligatorioResultado resultado;
        try
        {
            resultado = await usuarios.CambiarClaveObligatoriaAsync(sisuId, request.newPass!, () => reclamado = cambiosClave.Consumir(token, sisuId),
                () => confirmando = true, cancellationToken);
        }
        catch
        {
            if (reclamado && confirmando)
            {
                // The commit failed and may have stored the password: only the identical request may be answered again.
                cambiosClave.MarcarEscritura(token, sisuId);
            }
            else if (reclamado)
            {
                // Nothing stored: the token stays usable for the retry.
                cambiosClave.Devolver(token, sisuId);
            }

            throw;
        }

        switch (resultado)
        {
            case CambioClaveObligatorioResultado.Cambiada:
                cambiosClave.MarcarEscritura(token, sisuId);
                // The e-mail is filled from the user by the insert (as for LOGOUT).
                await logAcceso.RegistrarAsync(LogAccesoCliente.Registro(HttpContext, LogAccesoEventos.CambioClaveObligatorio, LogAccesoResultados.Exitoso,
                    null, sisuId, null, false, null), cancellationToken);
                return CambioClaveRespuestas.Actualizada();
            case CambioClaveObligatorioResultado.ClaveRepetida when cambiosClave.DuenoTrasEscritura(token) == sisuId:
                // An earlier request with this token stored this very password and its answer was lost: same answer, the token
                // stays spent (a marked token is claimed), nothing is written or logged again.
                return CambioClaveRespuestas.Actualizada();
            case CambioClaveObligatorioResultado.ClaveRepetida:
                return CambioClaveRespuestas.Error(StatusCodes.Status400BadRequest, CambioClaveRespuestas.RepetidaMessage, CambioClaveRespuestas.CodigoRepetida);
            default:
                // Spent meanwhile by another request, or the account is no longer active or is locked.
                if (reclamado)
                {
                    cambiosClave.Devolver(token, sisuId);
                }

                return CambioClaveRespuestas.Vencido();
        }
    }

    // T3 (L9), T3b (L10 item 6): every login path reads the policy the same way, on the shared warning latch.
    private Task<PoliticaClave> LeerPoliticaAsync(CancellationToken cancellationToken)
        => PoliticaClaveLectura.LeerOMasPermisivaAsync(politicaClave, logger, PoliticaClaveLectura.AvisoProceso, cancellationToken);

    // T2 (S4): the lockout itself, after the failed LOGIN event of the attempt that caused it. Never throws (RF-F4-10).
    private Task RegistrarBloqueoAsync(long? sisuId, string? correo, int? idSistema, CancellationToken cancellationToken)
        => logAcceso.RegistrarAsync(LogAccesoCliente.Registro(HttpContext, LogAccesoEventos.BloqueoCuenta, LogAccesoResultados.Fallido,
            LogAccesoMotivos.CuentaBloqueada, sisuId, correo, false, idSistema), cancellationToken);

    // T1 (S4, S6): same password/inactive checks as any login, no assigned system needed; the superadmin flag is read
    // here on the server (a lookup error propagates: the mode is never granted on doubt). Not a superadmin → the
    // unassigned-system outcome, so the rest of Login (proof check, 404, access log) treats it exactly like one.
    private async Task<LoginRepositoryResult> LoginModoSuperAdminAsync(ILoginModoSuperAdminRepository modo, LoginRequest request, CancellationToken cancellationToken)
    {
        var validacion = await modo.ValidarUsuarioAsync(request.correo, request.pass, cancellationToken);
        if (validacion.Kind != LoginOutcomeKind.Success
            || validacion.Usuario is not Dictionary<string, object?> usuario || !TryReadSisuId(usuario, out var sisuId))
        {
            return validacion;
        }

        if (!await superAdminAuthorization.IsSuperAdminAsync(sisuId, cancellationToken))
        {
            return new LoginRepositoryResult(LoginOutcomeKind.InvalidSystem, SistemaNoEncontradoMessage,
                Motivo: LoginMotivoFallo.SistemaNoAsignado, SisuIdIntento: sisuId, DobleFactorRequerido: validacion.DobleFactorRequerido);
        }

        return validacion with
        {
            Sistema = SistemaSuperAdmin.Opcion(),
            AuthToken = AuthJwt.IssueModoSuperAdmin(AuthJwtSecret.Read(configuration), sisuId, DateTimeOffset.UtcNow)
        };
    }

    [HttpPost("switchSistema")]
    [PermitirSuperAdmin(SinPerfilVigente = true)] // T2: a revoked superadmin's mode token can move to an assigned system.
    public async Task<IActionResult> SwitchSistema([FromBody] SwitchSistemaRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadTokenContext(out var tokenContext))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        // T1 (S4, S6): entering the superadmin mode re-checks the flag on the server; a lookup error propagates.
        if (request.idSistema == AuthJwt.IdSistemaSuperAdmin)
        {
            return await superAdminAuthorization.IsSuperAdminAsync(tokenContext.SisuId, cancellationToken)
                ? Ok(contractMapper.MapSwitchSistemaSuccess(
                    AuthJwt.IssueModoSuperAdmin(AuthJwtSecret.Read(configuration), tokenContext.SisuId, DateTimeOffset.UtcNow), SistemaSuperAdmin.Opcion()))
                : StatusCode(StatusCodes.Status404NotFound, contractMapper.MapLoginError(404, SistemaNoEncontradoMessage));
        }

        var result = await loginRepository.SwitchSistemaAsync(tokenContext.SisuId, request.idSistema, cancellationToken);

        return result.Kind switch
        {
            LoginOutcomeKind.Success when result.Sistema is not null && !string.IsNullOrWhiteSpace(result.AuthToken)
                => Ok(contractMapper.MapSwitchSistemaSuccess(result.AuthToken!, result.Sistema)),

            LoginOutcomeKind.InvalidSystem
                => StatusCode(StatusCodes.Status404NotFound, contractMapper.MapLoginError(404, result.Message)),

            _ => StatusCode(StatusCodes.Status500InternalServerError, contractMapper.MapLoginError(500, "Error al cambiar de sistema"))
        };
    }

    [HttpGet("allSistemas")]
    public async Task<IActionResult> AllSistemas(CancellationToken cancellationToken)
    {
        var sistemas = await loginRepository.AllSistemasAsync(cancellationToken);
        return Ok(sistemas);
    }

    [HttpGet("getSistemasByCorreo")]
    [PermitirSuperAdmin(SinPerfilVigente = true)] // T2: the system selector of a revoked superadmin's mode token.
    public async Task<IActionResult> GetSistemasByCorreo([FromQuery] string correo, CancellationToken cancellationToken)
    {
        IReadOnlyList<object> sistemas = await loginRepository.GetSistemasByCorreoAsync(correo, cancellationToken);
        if (await OfreceModoSuperAdminAsync(correo, cancellationToken))
        {
            sistemas = [.. sistemas, SistemaSuperAdmin.Opcion()];
        }

        return Ok(sistemas);
    }

    // T1 (S4): only the caller's own account gets the "Control" entry, so nobody learns from this route
    // whether another e-mail is a superadmin. The flag drives a list only (degrades to false, like the login flag).
    private async Task<bool> OfreceModoSuperAdminAsync(string correo, CancellationToken cancellationToken)
        => TryReadTokenContext(out var caller)
            && loginRepository is ILoginModoSuperAdminRepository modo
            && await ReadEsSuperAdminAsync(caller.SisuId, cancellationToken)
            && await modo.CorreoDelUsuarioAsync(caller.SisuId, correo, cancellationToken);

    [HttpPost("logout")]
    [PermitirSuperAdmin(SinPerfilVigente = true)] // T2: a revoked superadmin's mode token can still end its session.
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var token = Request.Headers["x-access-token"].FirstOrDefault();
        if (!TryReadTokenContext(out var tokenContext) || string.IsNullOrWhiteSpace(token))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var response = await loginRepository.LogoutAsync(tokenContext.SisuId, token, cancellationToken);
        QuitarPresencia(tokenContext.SisuId, token);

        // F4 (RF-F4-3): the session ended (dead token stored). The e-mail is filled from the user by the insert.
        await logAcceso.RegistrarAsync(LogAccesoCliente.Registro(HttpContext, LogAccesoEventos.Logout, LogAccesoResultados.Exitoso,
            null, tokenContext.SisuId, null, false, tokenContext.ModoSuperAdmin ? null : tokenContext.IdSistema), cancellationToken);
        return Ok(response);
    }

    // conectados T2 (S7): in memory only; whatever happens here, logout keeps its response.
    private void QuitarPresencia(long sisuId, string token)
    {
        try
        {
            presencia.Quitar(sisuId, token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "No se pudo quitar de los conectados a SISU_ID {SisuId}; el logout continúa.", sisuId);
        }
    }

    // Never throws nor blocks: see LogAccesoRegistrador (RF-F4-10).
    private Task RegistrarLoginAsync(string resultado, LoginMotivoFallo? motivo, long? sisuId, string? correo, bool superAdmin, int? idSistema, CancellationToken cancellationToken)
        => RegistrarLoginMotivoAsync(resultado, LogAccesoMotivos.Desde(motivo), sisuId, correo, superAdmin, idSistema, cancellationToken);

    private Task RegistrarLoginMotivoAsync(string resultado, string? motivo, long? sisuId, string? correo, bool superAdmin, int? idSistema, CancellationToken cancellationToken)
        => logAcceso.RegistrarAsync(LogAccesoCliente.Registro(HttpContext, LogAccesoEventos.Login, resultado,
            motivo, sisuId, correo, superAdmin, idSistema), cancellationToken);

    // T1b (review advisory R3-001): the flag is UI-only, so a failing lookup must not block login.
    // It degrades to false with a warning (SISU_ID only, no e-mail); a cancelled request still
    // propagates. The server-side guard stays fail-closed and keeps propagating errors.
    private async Task<bool> ReadEsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
    {
        try
        {
            return await superAdminAuthorization.IsSuperAdminAsync(sisuId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "No se pudo leer el perfil superadministrador de SISU_ID {SisuId}; el login continúa con esSuperAdmin = false.",
                sisuId);
            return false;
        }
    }

    // T1b (R3-002): any integral numeric SISU_ID shape is read without OverflowException. Missing
    // values yield false; unknown, fractional, non-positive or out-of-range shapes yield false and
    // log a warning with the type only. T4: without a SISU_ID the second-factor proof cannot be bound to the
    // user, so such a login is refused (401 SEGUNDO_FACTOR_REQUERIDO).
    private bool TryReadSisuId(Dictionary<string, object?> usuario, out long sisuId)
    {
        sisuId = 0;
        if (!usuario.TryGetValue("SISU_ID", out var value) || value is null)
        {
            return false;
        }

        if (TryConvertToLong(value, out var parsed) && parsed > 0)
        {
            sisuId = parsed;
            return true;
        }

        logger.LogWarning(
            "SISU_ID de login con forma no reconocida ({SisuIdType}); el login se rechaza porque el segundo factor no puede verificarse.",
            value.GetType().Name);
        return false;
    }

    private static bool TryConvertToLong(object value, out long result)
    {
        result = 0;
        switch (value)
        {
            case long v:
                result = v;
                return true;
            case int v:
                result = v;
                return true;
            case string v:
                return long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
        }

        if (value is not IConvertible convertible || !IsNumeric(convertible.GetTypeCode()))
        {
            return false;
        }

        decimal number;
        try
        {
            number = convertible.ToDecimal(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
        {
            return false;
        }

        if (number != decimal.Truncate(number) || number < long.MinValue || number > long.MaxValue)
        {
            return false;
        }

        result = (long)number;
        return true;
    }

    private static bool IsNumeric(TypeCode typeCode)
        => typeCode is >= TypeCode.SByte and <= TypeCode.Decimal;

    private bool TryReadTokenContext(out AuthTokenContext tokenContext)
    {
        var token = Request.Headers["x-access-token"].FirstOrDefault();
        return AuthTokenContextAccessor.TryRead(token, out tokenContext);
    }
}

public sealed record ValidateCredentialsRequest(string correo, string pass);
/// <param name="segundoFactorToken">T4: single-use proof returned by the second-factor step (verificar,
/// enrolamiento/confirmar or recuperacion), or by validate-credentials itself for a user with the second factor off
/// (doble-factor-por-usuario T2). The name contains "token" so the error log masks it (RequestBodyCapture).</param>
public sealed record LoginRequest(string correo, string pass, int idSistema, string? segundoFactorToken = null);
public sealed record SwitchSistemaRequest(int idSistema);
