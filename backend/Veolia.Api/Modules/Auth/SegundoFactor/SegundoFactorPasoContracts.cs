using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>
/// Code typed in a second-factor step (TOTP or recovery code). The property name contains "secret" on purpose:
/// the error log masks request-body keys matching pass|clave|contra|token|secret (RequestBodyCapture), so a code
/// never reaches the technical log even when a request fails (RF-F4-6, T4 point 5).
/// </summary>
public sealed record SegundoFactorCodigoRequest(string? codigoSecreto)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("codigoSecreto = [oculto]");
        return true;
    }
}

/// <summary>"segundoFactor" of a successful validate-credentials for a user with the second factor on
/// (doble-factor-por-usuario T2, S6): requerido = true, the pending token and what the user must do.</summary>
public sealed record SegundoFactorPasoResponse(string Token, string Estado, bool RequiereEnrolamiento, int ExpiraEnSegundos)
{
    public bool Requerido => true;
}

/// <summary>"segundoFactor" of a successful validate-credentials for a user with the second factor off
/// (doble-factor-por-usuario T2, S6): requerido = false and the server-minted proof for POST login
/// (same field names as the proof of the second-factor steps).</summary>
public sealed record SegundoFactorNoRequeridoResponse(string SegundoFactorToken, int ExpiraEnSegundos)
{
    public bool Requerido => false;
}

/// <summary>validate-credentials success (T4): the systems list plus <see cref="SegundoFactorPasoResponse"/> or
/// <see cref="SegundoFactorNoRequeridoResponse"/> (typed object so the runtime shape is serialized).</summary>
public sealed record ValidarCredencialesResponse(IReadOnlyList<object> Sistemas, object SegundoFactor);

public sealed record SegundoFactorEstadoResponse(string Estado, bool RequiereEnrolamiento);

public sealed record SegundoFactorEnrolamientoResponse(string OtpauthUri, string ClaveManual);

/// <summary>First valid code: the 10 recovery codes (shown only now, RF-F3-3) and the proof for POST login.</summary>
public sealed record SegundoFactorActivadoResponse(IReadOnlyList<string> CodigosRecuperacion, string SegundoFactorToken, int ExpiraEnSegundos);

/// <summary>Code or recovery code accepted: the proof for POST login.</summary>
public sealed record SegundoFactorComprobanteResponse(
    string SegundoFactorToken,
    int ExpiraEnSegundos,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? CodigosRecuperacionRestantes = null);

/// <summary>Error of the second-factor steps and of POST login without a valid proof.</summary>
public sealed record SegundoFactorErrorResponse(
    int Status,
    string Message,
    string Codigo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? IntentosRestantes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SegundosRestantes = null);

/// <summary>Messages, error codes and HTTP mapping of the second-factor login steps (odd/tasks/doble-factor.md T4, S5).</summary>
public static class SegundoFactorRespuestas
{
    public const string CodigoPasoVencido = "PASO_VENCIDO";
    public const string CodigoRequerido = "SEGUNDO_FACTOR_REQUERIDO";
    public const string CodigoInvalido = "CODIGO_INVALIDO";
    public const string CodigoYaUsado = "CODIGO_YA_USADO";
    public const string CodigoBloqueado = "BLOQUEADO";
    public const string CodigoEnrolamientoRequerido = "ENROLAMIENTO_REQUERIDO";
    public const string CodigoEnrolamientoNoIniciado = "ENROLAMIENTO_NO_INICIADO";
    public const string CodigoYaActivo = "YA_ACTIVO";

    public const string PasoVencidoMessage = "La verificación venció. Vuelva a ingresar su contraseña.";
    public const string RequeridoMessage = "Complete la verificación en dos pasos para iniciar sesión.";
    public const string EnrolamientoRequeridoMessage = "Primero active la verificación en dos pasos.";
    public const string EnrolamientoNoIniciadoMessage = "Primero inicie la activación de la verificación en dos pasos.";
    public const string YaActivoMessage = "La verificación en dos pasos ya está activa. Ingrese el código de la app.";

    public const string EstadoSinEnrolar = "SIN_ENROLAR";
    public const string EstadoPendiente = "PENDIENTE";
    public const string EstadoActivo = "ACTIVO";

    public static string Estado(EstadoSegundoFactor estado) => estado switch
    {
        EstadoSegundoFactor.Activo => EstadoActivo,
        EstadoSegundoFactor.Pendiente => EstadoPendiente,
        _ => EstadoSinEnrolar
    };

    /// <summary>S3: every state but an active second factor means a forced enrolment.</summary>
    public static bool RequiereEnrolamiento(EstadoSegundoFactor estado) => estado != EstadoSegundoFactor.Activo;

    /// <summary>401: expired, forged, missing or already used pending token; the UI goes back to the password step.</summary>
    public static IActionResult PasoVencido() => Error(StatusCodes.Status401Unauthorized, PasoVencidoMessage, CodigoPasoVencido);

    /// <summary>401 of POST login without a live, unspent proof of this user.</summary>
    public static IActionResult Requerido() => Error(StatusCodes.Status401Unauthorized, RequeridoMessage, CodigoRequerido);

    public static IActionResult Error(int status, string message, string codigo, int? intentosRestantes = null, int? segundosRestantes = null)
        => new ObjectResult(new SegundoFactorErrorResponse(status, message, codigo, intentosRestantes, segundosRestantes)) { StatusCode = status };

    /// <summary>HTTP answer for a failure outcome of the service; <paramref name="recuperacion"/> picks the recovery-code wording.</summary>
    public static IActionResult Fallo(R resultado, bool recuperacion, DateTime ahoraLocal, HttpResponse response) => resultado switch
    {
        R.CodigoInvalido c => Error(StatusCodes.Status400BadRequest,
            (recuperacion ? "El código de recuperación no es correcto. " : "El código no es correcto. ") + Quedan(c.IntentosRestantes),
            CodigoInvalido, c.IntentosRestantes),
        R.CodigoYaUsado c => Error(StatusCodes.Status400BadRequest,
            (recuperacion ? "Ese código de recuperación ya fue usado. " : "Ese código ya fue usado. Espere el siguiente código de la app. ") + Quedan(c.IntentosRestantes),
            CodigoYaUsado, c.IntentosRestantes),
        R.Bloqueado b => Bloqueado(b.Hasta, ahoraLocal, response),
        R.SinEnrolamiento or R.Pendiente => Error(StatusCodes.Status409Conflict, EnrolamientoRequeridoMessage, CodigoEnrolamientoRequerido),
        R.YaActivo => Error(StatusCodes.Status409Conflict, YaActivoMessage, CodigoYaActivo),
        _ => throw new InvalidOperationException($"Resultado de segundo factor inesperado: {resultado.GetType().Name}")
    };

    /// <summary>429 with the remaining lock time (S5) in the message, the body and Retry-After.</summary>
    public static IActionResult Bloqueado(DateTime hasta, DateTime ahoraLocal, HttpResponse response)
    {
        var segundos = Math.Max(1, (int)Math.Ceiling((hasta - ahoraLocal).TotalSeconds));
        var minutos = (segundos + 59) / 60;
        response.Headers.RetryAfter = segundos.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Error(StatusCodes.Status429TooManyRequests,
            $"Demasiados intentos fallidos. Podrá intentar de nuevo en {minutos} {(minutos == 1 ? "minuto" : "minutos")}.",
            CodigoBloqueado, segundosRestantes: segundos);
    }

    private static string Quedan(int intentos) => intentos == 1 ? "Le queda 1 intento." : $"Le quedan {intentos} intentos.";
}
