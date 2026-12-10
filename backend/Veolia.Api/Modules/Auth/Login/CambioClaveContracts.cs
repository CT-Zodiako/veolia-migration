using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Modules.Auth.Login;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T3 (S6): body of POST cambioClaveObligatorio. Every name matches the error-log
/// mask (pass|clave|contra|token|secret, RequestBodyCapture), and the record never prints its values.
/// </summary>
public sealed record CambioClaveObligatorioRequest(string? cambioClaveToken, string? newPass, string? confirmPass)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("cambioClaveToken = [oculto], newPass = [oculto], confirmPass = [oculto]");
        return true;
    }
}

/// <summary>validate-credentials when the typed (correct) password does not comply with the current policy: only this.</summary>
public sealed record CambioClaveRequeridoResponse(CambioClavePasoResponse CambioClave);

/// <summary>The change token, its lifetime and the policy the new password must meet (the screen has no session to read it).</summary>
public sealed record CambioClavePasoResponse(string Token, int ExpiraEnSegundos, PoliticaClaveResponse Politica)
{
    public bool Requerido => true;
}

/// <summary>
/// T3b (L10 item 1): login code or recovery code accepted for an attempt whose password must be changed: the change token
/// instead of the proof (and, for a recovery code, how many remain).
/// </summary>
public sealed record SegundoFactorCambioClaveResponse(
    CambioClavePasoResponse CambioClave,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CodigosRecuperacionRestantes = null);

/// <summary>T3b: first enrolment code of such an attempt: the 10 recovery codes (shown only now) and the change token instead of the proof.</summary>
public sealed record SegundoFactorActivadoCambioClaveResponse(IReadOnlyList<string> CodigosRecuperacion, CambioClavePasoResponse CambioClave);

/// <summary>Error of POST cambioClaveObligatorio; <see cref="Incumplimientos"/> only for a password that breaks the policy.</summary>
public sealed record CambioClaveErrorResponse(
    int Status,
    string Message,
    string Codigo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Incumplimientos = null);

/// <summary>Messages, codes and HTTP mapping of the forced password change (T3, S6).</summary>
public static class CambioClaveRespuestas
{
    public const string CodigoVencido = "CAMBIO_CLAVE_VENCIDO";
    public const string CodigoNoCoinciden = "CLAVES_NO_COINCIDEN";
    public const string CodigoNoCumplePolitica = "CLAVE_NO_CUMPLE_POLITICA";
    public const string CodigoRepetida = "CLAVE_REPETIDA";

    public const string VencidoMessage = "El cambio de contraseña venció. Vuelva a ingresar su contraseña.";
    /// <summary>Same text as the user's own change (UsuariosRepository.SetChangePassAsync).</summary>
    public const string NoCoincidenMessage = "Las contraseñas no coinciden";
    public const string RepetidaMessage = "La nueva contraseña debe ser distinta de la actual.";
    public const string ActualizadaMessage = "Contraseña actualizada";

    /// <summary>401: missing, forged, expired or spent change token; the screen goes back to the password.</summary>
    public static IActionResult Vencido() => Error(StatusCodes.Status401Unauthorized, VencidoMessage, CodigoVencido);

    /// <summary>200: the new password is stored.</summary>
    public static IActionResult Actualizada() => new OkObjectResult(new { status = StatusCodes.Status200OK, message = ActualizadaMessage });

    public static IActionResult Error(int status, string message, string codigo, IReadOnlyList<string>? incumplimientos = null)
        => new ObjectResult(new CambioClaveErrorResponse(status, message, codigo, incumplimientos)) { StatusCode = status };
}
