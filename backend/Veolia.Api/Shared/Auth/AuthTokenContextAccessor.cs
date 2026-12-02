using System.Text.Json;

namespace Veolia.Api.Infrastructure.Auth;

/// <param name="ModoSuperAdmin">odd/tasks/superadmin-multisistema.md T1 (S4, S6): the session was opened in the
/// "Superadministrador" mode (claim <see cref="AuthJwt.ModoClaim"/>; <see cref="IdSistema"/> is then
/// <see cref="AuthJwt.IdSistemaSuperAdmin"/>). Taken from the token payload only, never from the request body; like the
/// other fields it is trustworthy only on requests the token middleware verified (<see cref="AuthTokenValidado"/>).</param>
public sealed record AuthTokenContext(long SisuId, int IdSistema, bool ModoSuperAdmin = false);

public static class AuthTokenContextAccessor
{
    /// <summary>Caller of the request (x-access-token), e.g. the acting user recorded by the F5 audit.</summary>
    public static bool TryReadCaller(HttpRequest request, out AuthTokenContext context)
        => TryRead(request.Headers["x-access-token"].FirstOrDefault(), out context);

    public static bool TryRead(string? jwtToken, out AuthTokenContext context)
    {
        context = default!;

        if (string.IsNullOrWhiteSpace(jwtToken))
        {
            return false;
        }

        var parts = jwtToken.Split('.');
        if (parts.Length != 3)
        {
            return false;
        }

        try
        {
            var payloadBytes = DecodeBase64Url(parts[1]);
            using var doc = JsonDocument.Parse(payloadBytes);

            var root = doc.RootElement;
            var hasSisuId = TryReadLong(root, out var sisuId, "SISU_ID", "sisu_id", "sisuId", "SisuId", "id");
            var hasSistema = TryReadInt(root, out var idSistema, "idSistema", "ID_SISTEMA", "sistema", "SISTEMA");

            if (!hasSisuId || !hasSistema)
            {
                return false;
            }

            // T1 (S6): the reserved id and the mode claim only go together; any other combination is unreadable.
            var modoSuperAdmin = root.TryGetProperty(AuthJwt.ModoClaim, out var modo);
            if ((modoSuperAdmin && (modo.ValueKind != JsonValueKind.String || modo.GetString() != AuthJwt.ModoSuperAdmin))
                || modoSuperAdmin != (idSistema == AuthJwt.IdSistemaSuperAdmin))
            {
                return false;
            }

            context = new AuthTokenContext(sisuId, idSistema, modoSuperAdmin);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] DecodeBase64Url(string input)
    {
        var normalized = input.Replace('-', '+').Replace('_', '/');

        var padding = normalized.Length % 4;
        if (padding > 0)
        {
            normalized = normalized.PadRight(normalized.Length + (4 - padding), '=');
        }

        return Convert.FromBase64String(normalized);
    }

    private static bool TryReadLong(JsonElement root, out long value, params string[] candidateKeys)
    {
        value = default;

        foreach (var key in candidateKeys)
        {
            if (!root.TryGetProperty(key, out var element))
            {
                continue;
            }

            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value))
            {
                return true;
            }

            if (element.ValueKind == JsonValueKind.String && long.TryParse(element.GetString(), out value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadInt(JsonElement root, out int value, params string[] candidateKeys)
    {
        value = default;

        foreach (var key in candidateKeys)
        {
            if (!root.TryGetProperty(key, out var element))
            {
                continue;
            }

            if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value))
            {
                return true;
            }

            if (element.ValueKind == JsonValueKind.String && int.TryParse(element.GetString(), out value))
            {
                return true;
            }
        }

        return false;
    }
}
