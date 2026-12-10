namespace Veolia.Api.Modules.Auth.Login;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2b (L7): remembers that the F9-T2 lockout columns of AUGE_SISUSUARIO are
/// missing (ORA-00904, Database/SeguridadAccesos/F9-T2-SISU_BLOQUEO.sql not applied), so <see cref="LoginRepository"/> does
/// not send the failing SELECT on every login. It reads them again once <see cref="Reintento"/> has passed since the last
/// ORA-00904, so the lockout starts working without restarting the API once the script is applied.
/// T3 (L9): the period is measured with the monotonic clock (<see cref="TimeProvider.GetTimestamp"/>), so a wall-clock
/// change neither ends it early nor extends it.
/// </summary>
public sealed class ColumnasBloqueoFaltantes(TimeProvider reloj)
{
    /// <summary>How long the missing columns are taken for granted before they are read again.</summary>
    public static readonly TimeSpan Reintento = TimeSpan.FromMinutes(5);

    // Monotonic timestamp of the last ORA-00904, valid only while visto is 1.
    private long faltanDesde;
    private int visto;

    /// <summary>True while the last ORA-00904 on the lockout columns is more recent than <see cref="Reintento"/>.</summary>
    public bool Faltan => Volatile.Read(ref visto) == 1 && reloj.GetElapsedTime(Interlocked.Read(ref faltanDesde)) < Reintento;

    /// <summary>The lockout columns answered ORA-00904 now.</summary>
    public void Registrar()
    {
        Interlocked.Exchange(ref faltanDesde, reloj.GetTimestamp());
        Volatile.Write(ref visto, 1);
    }
}
