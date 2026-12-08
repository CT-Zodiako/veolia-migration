using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.SegundoFactor;

/// <summary>A verified pending-second-factor step: the user and the login attempt it belongs to.</summary>
/// <param name="CambioClave">odd/tasks/politica-clave-parametrizable.md T3b: the password of this attempt must be changed, so a
/// valid code completes it for the change only (<see cref="SegundoFactorSesiones.CompletarParaCambioClave"/>), never with a proof.</param>
public sealed record PasoSegundoFactor(string Intento, long SisuId, string Correo, bool SuperAdmin, bool CambioClave = false)
{
    // The attempt id is half of what a proof needs; it is not printed.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("SisuId = ").Append(SisuId).Append(", SuperAdmin = ").Append(SuperAdmin).Append(", CambioClave = ").Append(CambioClave);
        return true;
    }
}

/// <summary>
/// Login attempts between the password and the session (odd/tasks/doble-factor.md T4; S3, S6, S7; RF-F3-5).
/// <para>
/// A correct password starts an attempt (<see cref="IniciarPaso"/>): a random 128-bit attempt id registered here as
/// pending, and a pending token (<see cref="PropositoPaso"/>, <see cref="Vigencia"/>) that the second-factor routes
/// accept. A valid code, first enrolment code or recovery code completes the attempt once (<see cref="Completar"/>)
/// and yields the proof token (<see cref="PropositoComprobante"/>, same attempt id); POST login spends it once
/// (<see cref="ConsumirComprobante"/>) for the user it was issued to. Both tokens are signed with keys derived per
/// purpose (<see cref="AuthJwtProposito"/>), so neither is ever a session token.
/// </para>
/// <para>
/// Replaying or skipping a step is impossible because a token is honoured only while this server-side record is in
/// the matching phase: a pending token stops working once its attempt is completed; a proof stops working once
/// spent; a proof whose attempt never completed (forged, or a pending token offered as proof) is refused; expired
/// records are dropped.
/// odd/tasks/doble-factor-por-usuario.md T2 (S6): for a user whose second factor is off (SISU_DOBLEFACTOR = 0) the
/// server, right after it has validated the password, registers the attempt directly as completed
/// (<see cref="EmitirComprobanteSinSegundoFactor"/>); that proof has the same purpose, lifetime and single use, and
/// there is no pending token. T3b (native review R1-001/R3-002 of T3): such a proof is marked as minted without second
/// factor and POST login honours it only while its own read of the flag is exactly 0; otherwise it is refused and
/// dropped (the flag was switched on after the proof was minted). The record lives in memory, so a restart fails closed
/// (users go back to the password) and a multi-instance deployment needs sticky sessions or a shared store. Nothing here stores or logs a code, secret
/// or token.
/// </para>
/// <para>
/// odd/tasks/politica-clave-parametrizable.md T3b (L10 item 1): an attempt started for a password that must be changed
/// (<see cref="IniciarPaso"/> with cambioClave, kept in this server-side record, not in the token) is never completed with a
/// proof: <see cref="Completar"/> refuses it and a valid code completes it once with <see cref="CompletarParaCambioClave"/>,
/// after which the caller hands out the change token instead.
/// </para>
/// </summary>
public sealed class SegundoFactorSesiones(IConfiguration configuration, TimeProvider reloj)
{
    public const string PropositoPaso = "segundo_factor_pendiente";
    public const string PropositoComprobante = "segundo_factor_completado";

    /// <summary>Lifetime of the pending token and of the proof (≈5 min, S7 "short-lived").</summary>
    public static readonly TimeSpan Vigencia = TimeSpan.FromMinutes(5);

    public static int VigenciaSegundos => (int)Vigencia.TotalSeconds;

    private static readonly TimeSpan IntervaloLimpieza = TimeSpan.FromSeconds(30);

    private enum Fase
    {
        Pendiente,
        Completado
    }

    /// <param name="SinSegundoFactor">T3b: minted by <see cref="EmitirComprobanteSinSegundoFactor"/>, not by a verified code.</param>
    /// <param name="CambioClave">politica-clave-parametrizable T3b: completed only for the forced password change, never with a proof.</param>
    private sealed record Intento(long SisuId, Fase Fase, DateTimeOffset Expira, bool SinSegundoFactor = false, bool CambioClave = false);

    private readonly ConcurrentDictionary<string, Intento> intentos = new(StringComparer.Ordinal);
    private long ultimaLimpieza;

    /// <summary>New attempt after a correct password; returns the pending token. <paramref name="cambioClave"/>: that password must be changed (T3b).</summary>
    public string IniciarPaso(long sisuId, string correo, bool superAdmin, bool cambioClave = false)
    {
        var ahora = reloj.GetUtcNow();
        Limpiar(ahora);
        var id = NuevoIntento();
        intentos[id] = new Intento(sisuId, Fase.Pendiente, ahora.Add(Vigencia), CambioClave: cambioClave);
        return AuthJwtProposito.Emitir(Secreto(), PropositoPaso, new Dictionary<string, object>
        {
            ["sub"] = sisuId,
            ["jti"] = id,
            ["correo"] = correo,
            ["sa"] = superAdmin
        }, ahora, Vigencia);
    }

    /// <summary>The step of a live pending token whose attempt is still pending; null otherwise (expired, forged, used).</summary>
    public PasoSegundoFactor? LeerPaso(string? token)
    {
        var ahora = reloj.GetUtcNow();
        if (AuthJwtProposito.Leer(token, Secreto(), PropositoPaso, ahora) is not { } payload
            || !TryLeerAtaduras(payload, out var id, out var sisuId)
            || !payload.TryGetProperty("correo", out var correo) || correo.ValueKind != JsonValueKind.String
            || !payload.TryGetProperty("sa", out var sa) || sa.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !intentos.TryGetValue(id, out var intento)
            || intento.Fase != Fase.Pendiente || intento.SisuId != sisuId || ahora >= intento.Expira)
        {
            return null;
        }

        return new PasoSegundoFactor(id, sisuId, correo.GetString()!, sa.GetBoolean(), intento.CambioClave);
    }

    /// <summary>
    /// Marks the attempt completed once and returns the proof token; null when the attempt is no longer pending
    /// (another request completed it first) or its pending window is over (T3b: a step read in time but checked after
    /// <see cref="Vigencia"/> gives no proof; the expired attempt is dropped).
    /// </summary>
    public string? Completar(PasoSegundoFactor paso)
    {
        // politica-clave-parametrizable T3b: an attempt whose password must be changed never gives a proof.
        if (!intentos.TryGetValue(paso.Intento, out var actual) || actual.Fase != Fase.Pendiente || actual.SisuId != paso.SisuId || actual.CambioClave)
        {
            return null;
        }

        var ahora = reloj.GetUtcNow();
        if (ahora >= actual.Expira)
        {
            intentos.TryRemove(new KeyValuePair<string, Intento>(paso.Intento, actual));
            return null;
        }

        if (!intentos.TryUpdate(paso.Intento, new Intento(paso.SisuId, Fase.Completado, ahora.Add(Vigencia)), actual))
        {
            return null;
        }

        return EmitirComprobante(paso.SisuId, paso.Intento, ahora);
    }

    /// <summary>
    /// politica-clave-parametrizable T3b (L10 item 1): ends, once, a pending attempt started for a password that must be changed,
    /// after its code was verified; no proof exists for it. False when it is not such an attempt, is no longer pending or its
    /// window is over (the expired attempt is dropped).
    /// </summary>
    public bool CompletarParaCambioClave(PasoSegundoFactor paso)
    {
        if (!intentos.TryGetValue(paso.Intento, out var actual) || actual.Fase != Fase.Pendiente || actual.SisuId != paso.SisuId || !actual.CambioClave)
        {
            return false;
        }

        var entrada = new KeyValuePair<string, Intento>(paso.Intento, actual);
        if (reloj.GetUtcNow() >= actual.Expira)
        {
            intentos.TryRemove(entrada);
            return false;
        }

        return intentos.TryRemove(entrada);
    }

    /// <summary>
    /// doble-factor-por-usuario T2 (S6): proof for a user whose second factor is off. Server only: call it solely after
    /// the password of <paramref name="sisuId"/> was validated and SISU_DOBLEFACTOR read as 0 in this request.
    /// </summary>
    public string EmitirComprobanteSinSegundoFactor(long sisuId)
    {
        var ahora = reloj.GetUtcNow();
        Limpiar(ahora);
        var id = NuevoIntento();
        intentos[id] = new Intento(sisuId, Fase.Completado, ahora.Add(Vigencia), SinSegundoFactor: true);
        return EmitirComprobante(sisuId, id, ahora);
    }

    /// <summary>
    /// odd/tasks/doble-factor-por-usuario.md T3 (native review R3-002 of T2): drops every pending step and unspent proof of
    /// the user, so nothing issued under the previous SISU_DOBLEFACTOR value (e.g. a flag-0 proof) or for a deleted
    /// enrolment can still open a session. Called after the superadmin's change has committed.
    /// </summary>
    public void RevocarDeUsuario(long sisuId)
    {
        foreach (var entrada in intentos)
        {
            if (entrada.Value.SisuId == sisuId)
            {
                intentos.TryRemove(entrada);
            }
        }
    }

    private static string NuevoIntento() => AuthJwt.EncodeBase64Url(RandomNumberGenerator.GetBytes(16));

    private string EmitirComprobante(long sisuId, string intento, DateTimeOffset ahora)
        => AuthJwtProposito.Emitir(Secreto(), PropositoComprobante, new Dictionary<string, object>
        {
            ["sub"] = sisuId,
            ["jti"] = intento
        }, ahora, Vigencia);

    /// <summary>
    /// True when <paramref name="token"/> is a live, unspent proof of <paramref name="sisuId"/>; spends nothing.
    /// <paramref name="dobleFactorRequerido"/> is SISU_DOBLEFACTOR as read by this login (false only for an exact 0): a
    /// proof minted without second factor is refused and dropped unless it is false (T3b).
    /// </summary>
    public bool ComprobanteValido(string? token, long sisuId, bool dobleFactorRequerido = true)
        => LeerComprobante(token, sisuId, dobleFactorRequerido) is not null;

    /// <summary>Spends a live proof of <paramref name="sisuId"/>; true only for the first caller. Same
    /// <paramref name="dobleFactorRequerido"/> rule as <see cref="ComprobanteValido"/>.</summary>
    public bool ConsumirComprobante(string? token, long sisuId, bool dobleFactorRequerido = true)
        => LeerComprobante(token, sisuId, dobleFactorRequerido) is { } entrada && intentos.TryRemove(entrada);

    private KeyValuePair<string, Intento>? LeerComprobante(string? token, long sisuId, bool dobleFactorRequerido)
    {
        var ahora = reloj.GetUtcNow();
        if (AuthJwtProposito.Leer(token, Secreto(), PropositoComprobante, ahora) is not { } payload
            || !TryLeerAtaduras(payload, out var id, out var sub)
            || sub != sisuId
            || !intentos.TryGetValue(id, out var intento)
            || intento.Fase != Fase.Completado || intento.SisuId != sisuId || ahora >= intento.Expira)
        {
            return null;
        }

        if (intento.SinSegundoFactor && dobleFactorRequerido)
        {
            intentos.TryRemove(new KeyValuePair<string, Intento>(id, intento));
            return null;
        }

        return new KeyValuePair<string, Intento>(id, intento);
    }

    private static bool TryLeerAtaduras(JsonElement payload, out string id, out long sisuId)
    {
        id = string.Empty;
        sisuId = 0;
        if (!payload.TryGetProperty("jti", out var jti) || jti.ValueKind != JsonValueKind.String
            || !payload.TryGetProperty("sub", out var sub) || sub.ValueKind != JsonValueKind.Number || !sub.TryGetInt64(out sisuId))
        {
            return false;
        }

        id = jti.GetString()!;
        return id.Length > 0 && sisuId > 0;
    }

    private string Secreto() => AuthJwtSecret.Read(configuration);

    // Expired attempts are dropped at most every 30 s, when a new attempt starts (bounded by password checks).
    private void Limpiar(DateTimeOffset ahora)
    {
        var anterior = Interlocked.Read(ref ultimaLimpieza);
        if (ahora.ToUnixTimeMilliseconds() - anterior < IntervaloLimpieza.TotalMilliseconds
            || Interlocked.CompareExchange(ref ultimaLimpieza, ahora.ToUnixTimeMilliseconds(), anterior) != anterior)
        {
            return;
        }

        foreach (var entrada in intentos)
        {
            if (ahora >= entrada.Value.Expira)
            {
                intentos.TryRemove(entrada);
            }
        }
    }
}
