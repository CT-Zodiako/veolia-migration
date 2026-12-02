namespace Veolia.Api.Modules.Auth.LogAcceso;

/// <summary>
/// RF-F4-5: IP and user agent of the request that produced an access event. The IP is the
/// connection's remote address (IPv4-mapped IPv6 shown as IPv4). X-Forwarded-For is not read here:
/// it is client-controlled. Behind the IIS ARR / nginx reverse proxy, the forwarded headers middleware
/// (<see cref="Veolia.Api.Infrastructure.Http.ProxiesConfiables"/>, first in Program.cs) has already
/// replaced the remote address with the client IP, but only when the request came from a trusted proxy.
/// </summary>
public static class LogAccesoCliente
{
    public static (string? Ip, string? UserAgent) Leer(HttpContext? context)
    {
        if (context is null)
        {
            return (null, null);
        }

        var address = context.Connection.RemoteIpAddress;
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        var userAgent = context.Request.Headers.UserAgent.ToString();
        return (address?.ToString(), string.IsNullOrWhiteSpace(userAgent) ? null : userAgent);
    }

    public static RegistroAcceso Registro(HttpContext? context, string evento, string resultado, string? motivo,
        long? sisuId, string? correo, bool superAdmin, int? idSistema)
    {
        var (ip, userAgent) = Leer(context);
        return new RegistroAcceso(evento, resultado, motivo, sisuId, correo, superAdmin, idSistema, ip, userAgent);
    }
}
