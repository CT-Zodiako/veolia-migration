using System.Text;
using System.Text.Json;

namespace Veolia.Api.Modules.Auth.SuperAdmin;

/// <summary>
/// odd/tasks/apikeys.md L13 B1/A1: JSON body of the superadmin POST endpoints, read by the action itself AFTER the
/// superadmin guard. With a <c>[FromBody]</c> parameter, <c>[ApiController]</c> binds and validates the body before the
/// action runs, so a non-superadmin with a malformed body got 400/415 instead of the guard's 403 (same rule as
/// RolesController: parameters are read after the authorization check).
/// An empty body (or the JSON literal <c>null</c>) is "no body" (<see cref="Cuerpo{T}.Valor"/> null), as with the
/// former optional <c>[FromBody]</c>, so each endpoint keeps its own "missing field" message. A body that is not JSON
/// (content type), is broken JSON or has the wrong JSON types is invalid: the caller answers 400 with
/// <see cref="SuperAdminMensajes.SolicitudInvalida"/>.
/// </summary>
public static class CuerpoSolicitud
{
    /// <summary>Largest body read; these requests are a few fields (the error log keeps 8 KB).</summary>
    public const int MaxBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Opciones = new(JsonSerializerDefaults.Web);

    public static async Task<Cuerpo<T>> LeerAsync<T>(HttpRequest request, CancellationToken cancellationToken) where T : class
    {
        if (request.ContentLength is > MaxBytes)
        {
            return Cuerpo<T>.Invalido;
        }

        string texto;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true))
        {
            var buffer = new char[MaxBytes + 1];
            var builder = new StringBuilder();
            int leidos;
            while ((leidos = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            {
                builder.Append(buffer, 0, leidos);
                if (builder.Length > MaxBytes)
                {
                    return Cuerpo<T>.Invalido;
                }
            }

            texto = builder.ToString();
        }

        if (request.Body.CanSeek)
        {
            // Buffered JSON bodies stay readable for the error log (RequestBodyCapture).
            request.Body.Position = 0;
        }

        if (string.IsNullOrWhiteSpace(texto))
        {
            return Cuerpo<T>.Vacio;
        }

        if (!request.HasJsonContentType())
        {
            return Cuerpo<T>.Invalido;
        }

        try
        {
            return new Cuerpo<T>(true, JsonSerializer.Deserialize<T>(texto, Opciones));
        }
        catch (JsonException)
        {
            return Cuerpo<T>.Invalido;
        }
    }
}

/// <summary>Result of <see cref="CuerpoSolicitud.LeerAsync{T}"/>: <see cref="Valido"/> false = malformed body (400).</summary>
public sealed record Cuerpo<T>(bool Valido, T? Valor) where T : class
{
    public static Cuerpo<T> Vacio { get; } = new(true, null);

    public static Cuerpo<T> Invalido { get; } = new(false, null);

    // Bodies may carry a password (restablecerClave): never printed.
    public override string ToString() => $"Cuerpo {{ Valido = {Valido} }}";
}
