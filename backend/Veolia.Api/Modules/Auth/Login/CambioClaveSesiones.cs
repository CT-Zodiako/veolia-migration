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
/// user and within <see cref="Vigencia"/>; <see cref="Consumir"/> claims it (single use). The record lives in memory, so
/// a restart fails closed (the user types the password again). Nothing here stores or logs a token or a password.
/// T3b (L10 item 3): the claim is taken right before the password write and given back (<see cref="Devolver"/>) when the write
/// fails, so the token is spent only together with a stored password. A claimed record stays until it expires so that
/// <see cref="DuenoTrasEscritura"/> recognises the same token again (a retry after a lost answer); it never becomes
/// claimable again unless given back. Issued for an account with the second factor on only after its code was verified
/// (SegundoFactorController).
/// T3c (L11 items 1, 2, 4): the replay mark means "a write committed or may have committed" (<see cref="MarcarEscritura"/>,
/// set once the commit returned or failed), not "a write was attempted": a claim given back after a definite pre-write failure
/// carries no mark, and a claim whose commit is in doubt is never given back (only the identical request is answered again).
/// Turning the second factor on for a user drops that user's tokens (<see cref="RevocarDeUsuario"/>).
/// T3d (L12): a token issued without the second-factor step (<see cref="EmitirSinSegundoFactor"/>) carries the revocation
/// mark (<see cref="MarcaRevocacion"/>) its request took before reading the second-factor flag; once the second factor was
/// turned on for the user after that mark, the token is dropped at its next use and honoured nowhere (also when it was issued
/// after the activation by a request that read the flag before it). Tokens issued after a valid code (<see cref="Emitir"/>)
/// carry no mark.
/// </summary>
public sealed class CambioClaveSesiones(IConfiguration configuration, TimeProvider reloj)
{
    public const string Proposito = "cambio_clave_obligatorio";

    /// <summary>Lifetime of the change token (same ≈5 min as the second-factor step).</summary>
    public static readonly TimeSpan Vigencia = TimeSpan.FromMinutes(5);

    public static int VigenciaSegundos => (int)Vigencia.TotalSeconds;

    private static readonly TimeSpan IntervaloLimpieza = TimeSpan.FromSeconds(30);

    /// <param name="Reclamado">Claimed for a write in progress or done (<see cref="Consumir"/>).</param>
    /// <param name="EscrituraPosible">T3c: a write with it committed or may have committed (<see cref="MarcarEscritura"/>).</param>
    /// <param name="MarcaSinSegundoFactor">T3d: issued without the second-factor step, with the revocation mark taken before
    /// the flag was read; null when issued after a valid code.</param>
    private sealed record Cambio(long SisuId, DateTimeOffset Expira, bool Reclamado = false, bool EscrituraPosible = false,
        long? MarcaSinSegundoFactor = null);

    private readonly ConcurrentDictionary<string, Cambio> cambios = new(StringComparer.Ordinal);
    // T3d: per user, the sequence number of the last time the second factor was turned on (in memory, like the tokens).
    private readonly ConcurrentDictionary<long, long> revocaciones = new();
    private long secuenciaRevocacion;
    private long ultimaLimpieza;

    /// <summary>
    /// T3d: take it before reading the second-factor flag of the user that <see cref="EmitirSinSegundoFactor"/> may serve.
    /// </summary>
    public long MarcaRevocacion() => Interlocked.Read(ref secuenciaRevocacion);

    /// <summary>
    /// Server only: call it solely after the password of <paramref name="sisuId"/> was validated and its second-factor code
    /// verified in this request.
    /// </summary>
    public string Emitir(long sisuId) => Emitir(sisuId, null);

    /// <summary>
    /// T3d: server only, after the password of <paramref name="sisuId"/> was validated in this request and its second-factor
    /// flag read as off; <paramref name="marca"/> is the <see cref="MarcaRevocacion"/> taken before that read.
    /// </summary>
    public string EmitirSinSegundoFactor(long sisuId, long marca) => Emitir(sisuId, (long?)marca);

    private string Emitir(long sisuId, long? marcaSinSegundoFactor)
    {
        var ahora = reloj.GetUtcNow();
        Limpiar(ahora);
        var id = AuthJwt.EncodeBase64Url(RandomNumberGenerator.GetBytes(16));
        cambios[id] = new Cambio(sisuId, ahora.Add(Vigencia), MarcaSinSegundoFactor: marcaSinSegundoFactor);
        return AuthJwtProposito.Emitir(Secreto(), Proposito, new Dictionary<string, object> { ["sub"] = sisuId, ["jti"] = id }, ahora, Vigencia);
    }

    /// <summary>The user of a live, unspent change token; null otherwise (missing, forged, expired, spent). Spends nothing.</summary>
    public long? Leer(string? token) => LeerEntrada(token) is { Value.Reclamado: false } entrada ? entrada.Value.SisuId : null;

    /// <summary>Spends (claims) the live token of <paramref name="sisuId"/>; true only for the first caller.</summary>
    public bool Consumir(string? token, long sisuId)
        => LeerEntrada(token) is { Value.Reclamado: false } entrada && entrada.Value.SisuId == sisuId
            && cambios.TryUpdate(entrada.Key, entrada.Value with { Reclamado = true }, entrada.Value);

    /// <summary>
    /// T3b: gives back the claim of <paramref name="sisuId"/> after a write that definitely stored nothing; true when it was
    /// claimed. T3c: such a claim was never marked (the mark comes only with or after the commit, and a marked claim is
    /// never given back), so the token is usable again with no replay mark.
    /// </summary>
    public bool Devolver(string? token, long sisuId)
        => LeerEntrada(token) is { Value.Reclamado: true } entrada && entrada.Value.SisuId == sisuId
            && cambios.TryUpdate(entrada.Key, entrada.Value with { Reclamado = false }, entrada.Value);

    /// <summary>
    /// T3c (L11 items 1, 2): the claimed token of <paramref name="sisuId"/> stored a password, or its commit failed and may
    /// have stored it. The claim is kept, so only the identical request can be answered again (<see cref="DuenoTrasEscritura"/>).
    /// </summary>
    public bool MarcarEscritura(string? token, long sisuId)
        => LeerEntrada(token) is { Value.Reclamado: true } entrada && entrada.Value.SisuId == sisuId
            && cambios.TryUpdate(entrada.Key, entrada.Value with { EscrituraPosible = true }, entrada.Value);

    /// <summary>T3b, T3c: the user of a live token whose write committed or may have committed; null otherwise.</summary>
    public long? DuenoTrasEscritura(string? token) => LeerEntrada(token) is { Value.EscrituraPosible: true } entrada ? entrada.Value.SisuId : null;

    /// <summary>
    /// T3c (L11 item 4): drops every change token of the user (pending, claimed or marked), e.g. when an administrator turns
    /// the second factor on: a token issued without a code must not rotate the password afterwards. T3d: also every token
    /// issued later without a code by a request that read the flag before this call.
    /// </summary>
    public void RevocarDeUsuario(long sisuId)
    {
        var revocacion = Interlocked.Increment(ref secuenciaRevocacion);
        revocaciones.AddOrUpdate(sisuId, revocacion, (_, anterior) => Math.Max(anterior, revocacion));
        foreach (var entrada in cambios)
        {
            // By key: a record never changes user, and a claim taken meanwhile must not keep it alive.
            if (entrada.Value.SisuId == sisuId)
            {
                cambios.TryRemove(entrada.Key, out _);
            }
        }
    }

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

        // T3d (L12): issued without a code, and the second factor was turned on after its flag was read: dropped.
        if (cambio.MarcaSinSegundoFactor is { } marca && revocaciones.TryGetValue(sisuId, out var revocacion) && revocacion > marca)
        {
            cambios.TryRemove(id, out _);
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
