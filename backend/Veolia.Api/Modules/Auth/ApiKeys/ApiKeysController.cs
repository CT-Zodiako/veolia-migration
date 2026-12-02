using Microsoft.AspNetCore.Mvc;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.ApiKeys;

/// <summary>
/// odd/tasks/apikeys.md T3 (S1-S3, S5, S9): the superadmin section issues, lists and revokes the API keys clients use
/// with APItarifasOCI (header <c>X-Api-Key</c>). Every endpoint checks the active-superadmin flag server-side first (an
/// admin, any other user or a normal-system session gets 403 and nothing is read or written) and is allowlisted for the
/// superadmin mode ([PermitirSuperAdmin]). Route values and the body are read by the actions themselves after the guard (no
/// <c>[FromBody]</c>, which <c>[ApiController]</c> would bind and validate before the action, odd/tasks/apikeys.md L13
/// B1): a non-superadmin gets 403 whatever it sends; a superadmin with a malformed body gets 400 with a Spanish message.
/// The key is generated here (<see cref="ApiKeyGenerador"/>) and returned only in the POST answer; the repository
/// receives its hash and prefix, and the audit row (APIKEY_EMITIR / APIKEY_REVOCAR) carries neither the key nor the
/// hash. Nothing here logs the key. Tables not installed (F7-T2-APIKEYS.sql) answer 503 with a clear message.
/// S9 amended (L9): no API clock — the estado, the end of the expiry day and the "still ahead" check are the
/// database's (<see cref="ApiKeysRepository"/>).
/// </summary>
[ApiController]
[Route("api/v1/auth/apikeys")]
[PermitirSuperAdmin] // S1, S9: superadmin section.
public class ApiKeysController(
    IApiKeysRepository repositorio,
    ISuperAdminAuthorization superAdminAuthorization) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Listar(CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        IReadOnlyList<ApiKeyFila> filas;
        try
        {
            filas = await repositorio.ListarAsync(cancellationToken);
        }
        catch (ApiKeysNoInstaladasException)
        {
            return NoInstaladas();
        }

        // S9 amended (L9): the estado is the database's (its clock), passed through as is.
        return Ok(filas.Select(f => new ApiKeyResponse(f.Id, f.Cliente, f.Descripcion, f.Prefijo, f.FechaCreacion, f.CreadoPor, f.Vence,
            f.Revocada, f.FechaRevocacion, f.RevocadaPor, f.MotivoRevocacion, f.UltimoUso, f.Estado)).ToList());
    }

    [HttpPost]
    public async Task<IActionResult> Emitir(CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        var cuerpo = await CuerpoSolicitud.LeerAsync<ApiKeyEmitirRequest>(Request, cancellationToken);
        if (!cuerpo.Valido)
        {
            return BadRequest(new { message = ApiKeysMensajes.SolicitudInvalida });
        }

        if (!ApiKeysSolicitud.TryLeerEmision(cuerpo.Valor, out var datos, out var error))
        {
            return BadRequest(new { message = error });
        }

        var generada = ApiKeyGenerador.Generar();
        long? id;
        try
        {
            id = await repositorio.EmitirAsync(
                new ApiKeyNueva(datos.Cliente, datos.Descripcion, generada.Prefijo, generada.Hash, datos.VenceDia), caller.SisuId, cancellationToken);
        }
        catch (ApiKeysNoInstaladasException)
        {
            return NoInstaladas();
        }

        if (id is not { } emitida)
        {
            // The database refused the day: its end is not later than the database clock. The key is discarded.
            return BadRequest(new { message = ApiKeysMensajes.VencePasada });
        }

        // S5: shown once — the only copy of the key leaves in this answer. vence = the value the database wrote.
        var vence = datos.VenceDia is { } dia ? ApiKeysSolicitud.FinDelDia(dia) : (DateTime?)null;
        return StatusCode(StatusCodes.Status201Created, new ApiKeyEmitidaResponse(emitida, generada.Llave, generada.Prefijo, datos.Cliente, vence));
    }

    [HttpPost("{id}/revocar")]
    public async Task<IActionResult> Revocar(string id, CancellationToken cancellationToken)
    {
        if (await superAdminAuthorization.RequireSuperAdminAsync(Request, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (!AuthTokenContextAccessor.TryReadCaller(Request, out var caller))
        {
            return Unauthorized(new { message = "No Autorizado!" });
        }

        if (!ApiKeysSolicitud.TryLeerId(id, out var apikId))
        {
            return NotFound(new { message = ApiKeysMensajes.NoEncontrada });
        }

        var cuerpo = await CuerpoSolicitud.LeerAsync<ApiKeyRevocarRequest>(Request, cancellationToken);
        if (!cuerpo.Valido)
        {
            return BadRequest(new { message = ApiKeysMensajes.SolicitudInvalida });
        }

        if (!ApiKeysSolicitud.TryLeerMotivo(cuerpo.Valor, out var motivo, out var error))
        {
            return BadRequest(new { message = error });
        }

        ApiKeyRevocacionResultado resultado;
        try
        {
            resultado = await repositorio.RevocarAsync(apikId, motivo, caller.SisuId, cancellationToken);
        }
        catch (ApiKeysNoInstaladasException)
        {
            return NoInstaladas();
        }

        return resultado switch
        {
            ApiKeyRevocacionResultado.Revocada => Ok(new { message = ApiKeysMensajes.Revocada }),
            ApiKeyRevocacionResultado.YaRevocada => Conflict(new { message = ApiKeysMensajes.YaRevocada }),
            _ => NotFound(new { message = ApiKeysMensajes.NoEncontrada })
        };
    }

    private static ObjectResult NoInstaladas()
        => new(new { message = ApiKeysMensajes.NoInstaladas }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
}
