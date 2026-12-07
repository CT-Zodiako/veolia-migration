namespace Veolia.Api.Modules.Auth.Login;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2b (L7): remembers that the F9-T2 lockout columns of AUGE_SISUSUARIO are
/// missing (ORA-00904, Database/SeguridadAccesos/F9-T2-SISU_BLOQUEO.sql not applied), so <see cref="LoginRepository"/> does
/// not send the failing SELECT on every login. It reads them again once <see cref="Reintento"/> has passed since the last
/// ORA-00904, so the lockout starts working without restarting the API once the script is applied.
/// </summary>
public sealed class ColumnasBloqueoFaltantes(TimeProvider reloj)
{
    /// <summary>How long the missing columns are taken for granted before they are read again.</summary>
    public static readonly TimeSpan Reintento = TimeSpan.FromMinutes(5);

    // UTC ticks of the last ORA-00904; 0 = not seen.
    private long faltanDesde;

    /// <summary>True while the last ORA-00904 on the lockout columns is more recent than <see cref="Reintento"/>.</summary>
    public bool Faltan
    {
        get
        {
            var desde = Interlocked.Read(ref faltanDesde);
            return desde != 0 && reloj.GetUtcNow().UtcTicks - desde < Reintento.Ticks;
        }
    }

    /// <summary>The lockout columns answered ORA-00904 now.</summary>
    public void Registrar() => Interlocked.Exchange(ref faltanDesde, reloj.GetUtcNow().UtcTicks);
}
