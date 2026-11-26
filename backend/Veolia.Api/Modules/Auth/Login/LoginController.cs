using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.Login;

[ApiController]
[Route("api/v1/auth")]
public class LoginController(
    ILoginRepository loginRepository,
    AuthContractMapper contractMapper,
    IConfiguration configuration,
    ISuperAdminAuthorization superAdminAuthorization,
    ILogger<LoginController> logger) : ControllerBase
{
    [HttpPost("validate-credentials")]
    public async Task<IActionResult> ValidateCredentials([FromBody] ValidateCredentialsRequest request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        var sistemas = await loginRepository.ValidateCredentialsAsync(request.correo, request.pass, cancellationToken);
        return sistemas is null
            ? Unauthorized(contractMapper.MapLoginError(401, "Correo o contraseña inválida"))
            : Ok(sistemas);
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await loginRepository.LoginAsync(request.correo, request.pass, request.idSistema, cancellationToken);

        if (result is not LoginRepositoryResult loginResult)
        {
            return Unauthorized(contractMapper.MapLoginError(401, "Correo o contraseña inválida"));
        }

        if (loginResult.Kind == LoginOutcomeKind.Success && loginResult.Usuario is Dictionary<string, object?> usuario)
        {
            var supportCorreo = configuration["Support:Correo"];
            usuario["esSoporte"] = !string.IsNullOrWhiteSpace(supportCorreo)
                && string.Equals(request.correo, supportCorreo, StringComparison.OrdinalIgnoreCase);

            // F6: additive flag so the frontend can show superadmin-only menus. It only drives the UI;
            // every superadmin endpoint still checks the flag server-side (ISuperAdminAuthorization).
            usuario["esSuperAdmin"] = await ReadEsSuperAdminAsync(usuario, cancellationToken);
        }

        return loginResult.Kind switch
        {
            LoginOutcomeKind.Success when loginResult.Usuario is not null && loginResult.Sistema is not null && !string.IsNullOrWhiteSpace(loginResult.AuthToken)
                => Ok(contractMapper.MapLoginSuccess(loginResult.Usuario, loginResult.AuthToken!, loginResult.Sistema, loginResult.Message)),

            LoginOutcomeKind.InvalidSystem
                => StatusCode(StatusCodes.Status404NotFound, contractMapper.MapLoginError(404, loginResult.Message)),

            LoginOutcomeKind.InvalidCredentials
                => Unauthorized(contractMapper.MapLoginError(401, loginResult.Message)),

            _ => StatusCode(StatusCodes.Status500InternalServerError, contractMapper.MapLoginError(500, "Error de autenticación"))
        };
    }

    [HttpPost("switchSistema")]
    public async Task<IActionResult> SwitchSistema([FromBody] SwitchSistemaRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadTokenContext(out var tokenContext))
        {
            return Unauthorized(new { message = "No Autorizado!" });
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
    public async Task<IActionResult> GetSistemasByCorreo([FromQuery] string correo, CancellationToken cancellationToken)
    {
        var sistemas = await loginRepository.GetSistemasByCorreoAsync(correo, cancellationToken);
        return Ok(sistemas);
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var token = Request.Headers["x-access-token"].FirstOrDefault();
        if (!TryReadTokenContext(out var tokenContext) || string.IsNullOrWhiteSpace(token))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var response = await loginRepository.LogoutAsync(tokenContext.SisuId, token, cancellationToken);
        return Ok(response);
    }

    // T1b (review advisory R3-001): the flag is UI-only, so a failing lookup must not block login.
    // It degrades to false with a warning (SISU_ID only, no e-mail); a cancelled request still
    // propagates. The server-side guard stays fail-closed and keeps propagating errors.
    private async Task<bool> ReadEsSuperAdminAsync(Dictionary<string, object?> usuario, CancellationToken cancellationToken)
    {
        if (!TryReadSisuId(usuario, out var sisuId))
        {
            return false;
        }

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
    // log a warning with the type only.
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
            "SISU_ID de login con forma no reconocida ({SisuIdType}); el login continúa con esSuperAdmin = false.",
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
public sealed record LoginRequest(string correo, string pass, int idSistema);
public sealed record SwitchSistemaRequest(int idSistema);
