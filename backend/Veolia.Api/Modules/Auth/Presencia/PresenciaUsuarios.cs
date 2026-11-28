using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Veolia.Api.Modules.Auth.Presencia;

/// <summary>
/// Users connected right now (odd/tasks/conectados.md T2; S3, S5, S7). Registered as a singleton: the open Veolia page
/// sends a heartbeat (<c>POST api/v1/auth/presencia</c>) and the superadmin Panel reads the list
/// (<c>GET api/v1/auth/panel/conectados</c>). No table and no Oracle load beyond one lookup per presence.
/// <para>
/// One entry per SISU_ID: several tabs or devices of a user merge into it. <c>desde</c> is the first heartbeat of the
/// current presence, <c>ultimaSenal</c> the last processed heartbeat, <c>ultimaActividad</c> the last heartbeat with
/// activo=true (or the first heartbeat). An entry whose <c>ultimaSenal</c> is older than <see cref="Ventana"/> (5 min)
/// is dropped: on every read and in a sweep at most once per <see cref="IntervaloLimpieza"/> on heartbeats. Estado is
/// ACTIVO while <c>ultimaActividad</c> is within the window, INACTIVO otherwise.
/// </para>
/// <para>
/// Throttle: a heartbeat less than <see cref="IntervaloMinimo"/> (20 s) after the last processed one of the same user is
/// accepted but not re-processed, except that activo=true still moves <c>ultimaActividad</c>. A heartbeat whose system
/// differs from the stored one (switchSistema) is processed even inside those 20 s, with one lookup, so the Panel shows
/// the new system right away; later heartbeats of the new system are throttled again.
/// </para>
/// <para>
/// correo, nombre, sistema and the superadmin flag come from one cheap lookup (<see cref="IPresenciaRepository"/>)
/// when a presence starts, or when the session's system changes (switchSistema); they are kept in the entry, never
/// read per heartbeat. Concurrent first heartbeats of a user share one lookup. A deactivated or deleted user (lookup
/// null) is not shown; the check happens on lookup only.
/// </para>
/// <para>
/// Rejections are remembered: when the lookup returns null or the store is full, that outcome is kept per SISU_ID for
/// <see cref="IntervaloMinimo"/> (20 s), so repeated heartbeats of that user (any system) do not run the lookup again
/// until then. Bounded like the closed sessions and pruned with the expired entries.
/// </para>
/// <para>
/// Logout (<see cref="Quitar"/>) removes the user at once and remembers the closed session (SHA-256 of the token, for
/// one window) so a heartbeat already in flight with that token cannot bring the user back; another session of the
/// same user still can.
/// </para>
/// <para>
/// Bounded: at most <see cref="MaximoEntradasPorDefecto"/> users (beyond that new users are not added until expired
/// ones are swept) and the same bound for remembered closed sessions and remembered rejections.
/// </para>
/// <para>
/// Single API instance required (S5), like the second-factor login attempts (SegundoFactorSesiones): presence lives in
/// this process's memory. With several instances each one would see only its own heartbeats, so the deployment needs
/// one instance (or sticky sessions plus a shared store). After an API restart the list is empty and refills with the
/// next heartbeats (about 1 minute, the frontend sends one every 60 s).
/// </para>
/// </summary>
public sealed class PresenciaUsuarios(TimeProvider reloj, int maximoEntradas = PresenciaUsuarios.MaximoEntradasPorDefecto)
{
    public const int VentanaMinutos = 5;
    public static readonly TimeSpan Ventana = TimeSpan.FromMinutes(VentanaMinutos);
    public static readonly TimeSpan IntervaloMinimo = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan IntervaloLimpieza = TimeSpan.FromMinutes(1);
    public const int MaximoEntradasPorDefecto = 10_000;

    /// <summary>System label when the session's system no longer exists.</summary>
    public const string SinSistemaNombre = "Sin sistema";

    private sealed class Entrada
    {
        public required int IdSistema { get; set; }
        public required PresenciaDatosUsuario Datos { get; set; }
        public required DateTimeOffset Desde { get; set; }
        public required DateTimeOffset UltimaSenal { get; set; }
        public required DateTimeOffset UltimaActividad { get; set; }
    }

    private readonly object candado = new();
    private readonly Dictionary<long, Entrada> entradas = new();
    private readonly Dictionary<string, DateTimeOffset> sesionesCerradas = new(StringComparer.Ordinal);
    private readonly Dictionary<long, DateTimeOffset> rechazos = new();
    private readonly ConcurrentDictionary<(long SisuId, int IdSistema), Lazy<Task<PresenciaDatosUsuario?>>> lecturas = new();
    private DateTimeOffset ultimaLimpieza = DateTimeOffset.MinValue;

    /// <summary>Raw number of stored entries (expired ones included until swept).</summary>
    public int CantidadEntradas
    {
        get
        {
            lock (candado)
            {
                return entradas.Count;
            }
        }
    }

    /// <summary>
    /// Heartbeat of the session <paramref name="sesion"/> (its token) of user <paramref name="sisuId"/> in system
    /// <paramref name="idSistema"/>. <paramref name="leerDatos"/> runs only when the presence starts or the system
    /// changes; its exception propagates (nothing is stored, the next heartbeat retries).
    /// </summary>
    public async Task SenalAsync(long sisuId, int idSistema, bool activo, string? sesion, Func<Task<PresenciaDatosUsuario?>> leerDatos)
    {
        var huella = Huella(sesion);
        lock (candado)
        {
            var ahora = reloj.GetUtcNow();
            LimpiarSiToca(ahora);
            if (SesionCerrada(huella, ahora) || Rechazado(sisuId, ahora))
            {
                return;
            }

            if (entradas.TryGetValue(sisuId, out var entrada))
            {
                if (Vencida(entrada, ahora))
                {
                    entradas.Remove(sisuId);
                }
                else if (entrada.IdSistema == idSistema)
                {
                    if (ahora - entrada.UltimaSenal < IntervaloMinimo)
                    {
                        if (activo)
                        {
                            entrada.UltimaActividad = Mayor(entrada.UltimaActividad, ahora);
                        }
                    }
                    else
                    {
                        Procesar(entrada, activo, ahora);
                    }

                    return;
                }

                // Expired (a new presence) or a system switch: looked up now, the switch even inside the throttle.
            }
        }

        var clave = (sisuId, idSistema);
        var lectura = lecturas.GetOrAdd(clave, _ => new Lazy<Task<PresenciaDatosUsuario?>>(leerDatos));
        PresenciaDatosUsuario? datos;
        try
        {
            datos = await lectura.Value;
        }
        catch
        {
            lecturas.TryRemove(KeyValuePair.Create(clave, lectura));
            throw;
        }

        try
        {
            Aplicar(sisuId, idSistema, activo, huella, datos);
        }
        finally
        {
            // Only after the entry exists, so a heartbeat arriving now finds either the entry or this lookup.
            lecturas.TryRemove(KeyValuePair.Create(clave, lectura));
        }
    }

    private void Aplicar(long sisuId, int idSistema, bool activo, string? huella, PresenciaDatosUsuario? datos)
    {
        lock (candado)
        {
            var ahora = reloj.GetUtcNow();
            if (SesionCerrada(huella, ahora))
            {
                return;
            }

            if (datos is null)
            {
                entradas.Remove(sisuId);
                Rechazar(sisuId, ahora);
                return;
            }

            rechazos.Remove(sisuId);

            if (entradas.TryGetValue(sisuId, out var entrada) && !Vencida(entrada, ahora))
            {
                // Another heartbeat of the user (other tab, shared lookup) got here first, or the system changed.
                entrada.IdSistema = idSistema;
                entrada.Datos = datos;
                Procesar(entrada, activo, ahora);
                return;
            }

            if (entrada is null && entradas.Count >= maximoEntradas)
            {
                Limpiar(ahora);
                if (entradas.Count >= maximoEntradas)
                {
                    Rechazar(sisuId, ahora);
                    return;
                }
            }

            entradas[sisuId] = new Entrada
            {
                IdSistema = idSistema,
                Datos = datos,
                Desde = ahora,
                UltimaSenal = ahora,
                UltimaActividad = ahora
            };
        }
    }

    /// <summary>Logout: the user leaves the list now; the closed session can no longer bring it back.</summary>
    public void Quitar(long sisuId, string? sesion)
    {
        var huella = Huella(sesion);
        lock (candado)
        {
            var ahora = reloj.GetUtcNow();
            entradas.Remove(sisuId);
            if (huella is not null && (sesionesCerradas.Count < maximoEntradas || sesionesCerradas.ContainsKey(huella)))
            {
                sesionesCerradas[huella] = ahora + Ventana;
            }
        }
    }

    /// <summary>Connected users now, expired entries dropped first.</summary>
    public PresenciaInstantanea Listar()
    {
        List<PresenciaUsuario> usuarios;
        DateTimeOffset ahora;
        lock (candado)
        {
            ahora = reloj.GetUtcNow();
            Limpiar(ahora);
            usuarios = entradas.Select(par => new PresenciaUsuario(
                    par.Key,
                    par.Value.Datos.Correo,
                    par.Value.Datos.Nombre,
                    string.IsNullOrWhiteSpace(par.Value.Datos.Sistema) ? SinSistemaNombre : par.Value.Datos.Sistema,
                    par.Value.Desde,
                    par.Value.UltimaSenal,
                    par.Value.UltimaActividad,
                    ahora - par.Value.UltimaActividad <= Ventana,
                    par.Value.Datos.EsSuperAdmin))
                .ToList();
        }

        usuarios.Sort((a, b) =>
        {
            var porEstado = b.Activo.CompareTo(a.Activo);
            if (porEstado != 0)
            {
                return porEstado;
            }

            var porActividad = b.UltimaActividad.CompareTo(a.UltimaActividad);
            return porActividad != 0 ? porActividad : a.SisuId.CompareTo(b.SisuId);
        });
        return new PresenciaInstantanea(ahora, usuarios);
    }

    private static void Procesar(Entrada entrada, bool activo, DateTimeOffset ahora)
    {
        entrada.UltimaSenal = Mayor(entrada.UltimaSenal, ahora);
        if (activo)
        {
            entrada.UltimaActividad = Mayor(entrada.UltimaActividad, ahora);
        }
    }

    private static DateTimeOffset Mayor(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;

    private static bool Vencida(Entrada entrada, DateTimeOffset ahora) => ahora - entrada.UltimaSenal > Ventana;

    private bool SesionCerrada(string? huella, DateTimeOffset ahora)
        => huella is not null && sesionesCerradas.TryGetValue(huella, out var hasta) && ahora <= hasta;

    // Caller holds the lock.
    private bool Rechazado(long sisuId, DateTimeOffset ahora)
        => rechazos.TryGetValue(sisuId, out var desde) && ahora >= desde && ahora - desde < IntervaloMinimo;

    // Caller holds the lock. Remembers a null lookup or a full store for IntervaloMinimo; when the memory is full,
    // forgotten rejections are pruned first, and if it is still full this one is not remembered.
    private void Rechazar(long sisuId, DateTimeOffset ahora)
    {
        if (rechazos.Count >= maximoEntradas && !rechazos.ContainsKey(sisuId))
        {
            LimpiarRechazos(ahora);
            if (rechazos.Count >= maximoEntradas)
            {
                return;
            }
        }

        rechazos[sisuId] = ahora;
    }

    // Caller holds the lock.
    private void LimpiarRechazos(DateTimeOffset ahora)
    {
        foreach (var olvidado in rechazos.Where(par => !Rechazado(par.Key, ahora)).Select(par => par.Key).ToList())
        {
            rechazos.Remove(olvidado);
        }
    }

    // Caller holds the lock.
    private void LimpiarSiToca(DateTimeOffset ahora)
    {
        if (ahora - ultimaLimpieza >= IntervaloLimpieza || ahora < ultimaLimpieza)
        {
            Limpiar(ahora);
        }
    }

    // Caller holds the lock.
    private void Limpiar(DateTimeOffset ahora)
    {
        ultimaLimpieza = ahora;
        foreach (var vencida in entradas.Where(par => Vencida(par.Value, ahora)).Select(par => par.Key).ToList())
        {
            entradas.Remove(vencida);
        }

        foreach (var cerrada in sesionesCerradas.Where(par => ahora > par.Value).Select(par => par.Key).ToList())
        {
            sesionesCerradas.Remove(cerrada);
        }

        LimpiarRechazos(ahora);
    }

    // The token itself is never kept: only its SHA-256, for one window after logout.
    private static string? Huella(string? sesion)
        => string.IsNullOrEmpty(sesion) ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sesion)));
}
