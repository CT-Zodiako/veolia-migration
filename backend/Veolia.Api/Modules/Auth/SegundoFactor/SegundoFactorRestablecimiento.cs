using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.SuperAdmin;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>One row of GET getSegundoFactorUsuarios: estado ACTIVO | PENDIENTE; users without a row are SIN_ENROLAR.</summary>
public sealed record SegundoFactorUsuarioResponse(long SisuId, string Estado, DateTime? ActivoDesde);

/// <summary>
/// odd/tasks/doble-factor.md T5 (S7; RF-F3-8, RF-F4-4): messages and HTTP answers of the second-factor reset from
/// Usuarios (admins, normal accounts) and Superadministradores (other superadmin accounts), shared by both controllers.
/// </summary>
public static class SegundoFactorRestablecimiento
{
    public const string Restablecido = "Doble factor restablecido: deberá activarlo de nuevo en su próximo ingreso.";
    public const string SinSegundoFactor = "El usuario no tiene doble factor activo ni pendiente: no hay nada que restablecer.";
    public const string PropioAdministrador = "No puede restablecer su propio doble factor: pídaselo a otro administrador.";
    public const string PropioSuperAdmin = "No puede restablecer su propio doble factor: pídaselo a otro superadministrador.";
    public const string UsuarioObligatorio = "Debe indicar el usuario (id)";

    public static SegundoFactorUsuarioResponse Fila(EstadoSegundoFactorUsuario estado)
        => new(estado.SisuId, SegundoFactorRespuestas.Estado(estado.Estado), estado.ActivoDesde);

    /// <summary>200 with the message, or the refusal with its status; <paramref name="mismaCuenta"/> words the own-account refusal.</summary>
    public static IActionResult Respuesta(R resultado, string mismaCuenta) => resultado switch
    {
        R.Restablecido => new OkObjectResult(new { message = Restablecido }),
        R.SinEnrolamiento => Mensaje(StatusCodes.Status409Conflict, SinSegundoFactor),
        R.MismaCuenta => Mensaje(StatusCodes.Status400BadRequest, mismaCuenta),
        R.CuentaRechazada { Motivo: CuentaSuperAdminResultado.UsuarioNoEncontrado } => Mensaje(StatusCodes.Status404NotFound, SuperAdminMensajes.UsuarioNoEncontrado),
        R.CuentaRechazada { Motivo: CuentaSuperAdminResultado.ObjetivoNoSuperAdmin } => Mensaje(StatusCodes.Status400BadRequest, SuperAdminMensajes.ObjetivoNoSuperAdmin),
        R.CuentaRechazada => Mensaje(StatusCodes.Status403Forbidden, SuperAdminAuthorization.NotSuperAdminMessage),
        _ => throw new InvalidOperationException($"Resultado de restablecimiento inesperado: {resultado.GetType().Name}")
    };

    /// <summary>
    /// RF-F4-4: SEGUNDO_FACTOR_RESTABLECIDO EXITOSO on the target account (its e-mail is filled by the log insert from
    /// SISU_ID); the acting user is in the audit row. Never throws nor blocks (LogAccesoRegistrador).
    /// </summary>
    public static Task RegistrarAsync(ILogAccesoRegistrador logAcceso, HttpContext context, long objetivoSisuId, bool superAdmin, CancellationToken cancellationToken)
        => logAcceso.RegistrarAsync(LogAccesoCliente.Registro(context, LogAccesoEventos.SegundoFactorRestablecido, LogAccesoResultados.Exitoso, null,
            objetivoSisuId, null, superAdmin, null), cancellationToken);

    private static ObjectResult Mensaje(int status, string message) => new(new { message }) { StatusCode = status };
}
