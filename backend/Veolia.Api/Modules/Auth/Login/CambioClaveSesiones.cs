using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.Login;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T3 (S6, "Forzar cambio en el próximo login"): the forced password change
/// between a correct, non-compliant password (validate-credentials) and POST cambioClaveObligatorio. Same pattern as the
/// second-factor proof (<see cref="SegundoFactor.SegundoFactorSesiones"/>): a random 128-bit id registered here for the user
/// and a token signed with its own purpose key (<see cref="AuthJwtProposito"/>, <see cref="Proposito"/>), so it is never a
/// session token, a second-factor step or a proof. A token is honoured only while its server-side record exists, for its
/// user and within <see cref="Vigencia"/>; <see cref="Consumir"/> removes it (single use). The record lives in memory, so
/// a restart fails closed (the user types the password again). Nothing here stores or logs a token or a password.
/// </summary>
public sealed class CambioClaveSesiones(IConfiguration configuration, TimeProvider reloj)
{
    public const string Proposito = "cambio_clave_obligatorio";

    /// <summary>Lifetime of the change token (same ≈5 min as the second-factor step).</summary>
    public static readonly TimeSpan Vigencia = TimeSpan.FromMinutes(5);

    public static int VigenciaSegundos => (int)Vigencia.TotalSeconds;

    private static readonly TimeSpan IntervaloLimpieza = TimeSpan.FromSeconds(30);

    private sealed record Cambio(long SisuId, DateTimeOffset Expira);

    private readonly ConcurrentDictionary<string, Cambio> cambios = new(StringComparer.Ordinal);
    private long ultimaLimpieza;

    /// <summary>Server only: call it solely after the password of <paramref name="sisuId"/> was validated in this request.</summary>
    public string Emitir(long sisuId)
    {
        var ahora = reloj.GetUtcNow();
        Limpiar(ahora);
        var id = AuthJwt.EncodeBase64Url(RandomNumberGenerator.GetBytes(16));
        cambios[id] = new Cambio(sisuId, ahora.Add(Vigencia));
        return AuthJwtProposito.Emitir(Secreto(), Proposito, new Dictionary<string, object> { ["sub"] = sisuId, ["jti"] = id }, ahora, Vigencia);
    }

    /// <summary>The user of a live, unspent change token; null otherwise (missing, forged, expired, spent). Spends nothing.</summary>
    public long? Leer(string? token) => LeerEntrada(token)?.Value.SisuId;

    /// <summary>Spends the live token of <paramref name="sisuId"/>; true only for the first caller.</summary>
    public bool Consumir(string? token, long sisuId)
        => LeerEntrada(token) is { } entrada && entrada.Value.SisuId == sisuId && cambios.TryRemove(entrada);

    private KeyValuePair<string, Cambio>? LeerEntrada(string? token)
    {
        var ahora = reloj.GetUtcNow();
        if (AuthJwtProposito.Leer(token, Secreto(), Proposito, ahora) is not { } payload
            || !payload.TryGetProperty("jti", out var jti) || jti.ValueKind != JsonValueKind.String
            || !payload.TryGetProperty("sub", out var sub) || sub.ValueKind != JsonValueKind.Number || !sub.TryGetInt64(out var sisuId)
            || jti.GetString() is not { Length: > 0 } id
            || !cambios.TryGetValue(id, out var cambio)
            || cambio.SisuId != sisuId || ahora >= cambio.Expira)
        {
            return null;
        }

        return new KeyValuePair<string, Cambio>(id, cambio);
    }

    private string Secreto() => AuthJwtSecret.Read(configuration);

    // Expired records are dropped at most every 30 s, when a new one is issued (bounded by password checks).
    private void Limpiar(DateTimeOffset ahora)
    {
        var anterior = Interlocked.Read(ref ultimaLimpieza);
        if (ahora.ToUnixTimeMilliseconds() - anterior < IntervaloLimpieza.TotalMilliseconds
            || Interlocked.CompareExchange(ref ultimaLimpieza, ahora.ToUnixTimeMilliseconds(), anterior) != anterior)
        {
            return;
        }

        foreach (var entrada in cambios)
        {
            if (ahora >= entrada.Value.Expira)
            {
                cambios.TryRemove(entrada);
            }
        }
    }
}
