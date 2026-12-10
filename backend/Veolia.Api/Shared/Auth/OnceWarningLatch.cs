namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// Thread-safe "first time only" switch for fallback warnings that would otherwise repeat on every
/// request until a pending database script is applied (odd/tasks/seguridad.md L7, L9 R4-003).
/// Repositories keep one static instance, so the warning is logged once per process; tests pass
/// their own instance to stay independent of each other.
/// </summary>
public sealed class OnceWarningLatch
{
    private int fired;

    /// <summary>True only for the first caller.</summary>
    public bool TryFire() => Interlocked.Exchange(ref fired, 1) == 0;

    /// <summary>
    /// odd/tasks/politica-clave-parametrizable.md T3b (L10 item 6): the condition is over (e.g. the policy was read again),
    /// so the next occurrence warns again.
    /// </summary>
    public void Rearmar() => Interlocked.Exchange(ref fired, 0);
}
