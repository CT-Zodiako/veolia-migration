using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Veolia.Api.Modules.Auth.SegundoFactor;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;

namespace Veolia.Api.Tests;

public sealed partial class SegundoFactorT3VerifierProbeTests
{
    private sealed class Reloj(DateTime inicio) : TimeProvider
    {
        public DateTime Ahora { get; set; } = inicio;
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Ahora, DateTimeKind.Utc));
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static readonly DateTime Inicio = new(2026, 11, 27, 8, 0, 10);

    private static async Task<(SegundoFactorService s, SegundoFactorRepositorioMemoria db, Reloj reloj, byte[] k, IReadOnlyList<string> codigos)> Activo()
    {
        var db = new SegundoFactorRepositorioMemoria();
        var reloj = new Reloj(Inicio);
        var cifrado = new SegundoFactorCifrado(SegundoFactorTestHost.Clave);
        var s = new SegundoFactorService(db, cifrado, reloj, Options.Create(new SegundoFactorOpciones()));
        Assert.IsType<R.EnrolamientoIniciado>(await s.IniciarEnrolamientoAsync(42, "a@b.co", default));
        var k = cifrado.Descifrar(db.Filas[42].SecretoCifrado, 42);
        var act = Assert.IsType<R.Activado>(await s.ConfirmarEnrolamientoAsync(42, Totp.Generar(k, Totp.Paso(reloj.GetUtcNow())), default));
        reloj.Ahora += TimeSpan.FromSeconds(60);
        return (s, db, reloj, k, act.CodigosRecuperacion);
    }

    private static string Actual(byte[] k, Reloj reloj) => Totp.Generar(k, Totp.Paso(reloj.GetUtcNow()));

    // S5: 5th failure locks 5 minutes; while locked neither TOTP nor recovery codes are checked; exact boundary.
    [Fact]
    public async Task Lockout_FifthFailureLocks_LockedRejectsValidCodes_EndsExactlyAtFiveMinutes()
    {
        var (s, db, reloj, k, codigos) = await Activo();
        for (var i = 1; i <= 4; i++)
        {
            Assert.Equal(new R.CodigoInvalido(5 - i), await s.VerificarAsync(42, "abc", default));
            reloj.Ahora += TimeSpan.FromMinutes(2);
        }

        var bloqueo = Assert.IsType<R.Bloqueado>(await s.VerificarAsync(42, "abc", default));
        Assert.Equal(reloj.Ahora.AddMinutes(5), bloqueo.Hasta);
        var filaBloqueada = db.Filas[42];
        Assert.IsType<R.Bloqueado>(await s.VerificarAsync(42, Actual(k, reloj), default));
        Assert.IsType<R.Bloqueado>(await s.VerificarCodigoRecuperacionAsync(42, codigos[0], default));
        Assert.Equal(filaBloqueada, db.Filas[42]);
        Assert.All(db.Codigos[42], c => Assert.False(c.Usado));
        reloj.Ahora = bloqueo.Hasta.AddTicks(-1);
        Assert.IsType<R.Bloqueado>(await s.VerificarAsync(42, Actual(k, reloj), default));
        reloj.Ahora = bloqueo.Hasta;
        Assert.Equal(new R.Ok(), await s.VerificarAsync(42, Actual(k, reloj), default));
    }

    // S5: all failure kinds count; after an expired lock a failure restarts the count.
    [Fact]
    public async Task Lockout_CountRestartsAfterExpiredLock_AndAllFailureKindsCount()
    {
        var (s, _, reloj, k, codigos) = await Activo();
        var ok = Actual(k, reloj);
        Assert.Equal(new R.Ok(), await s.VerificarAsync(42, ok, default));
        Assert.Equal(new R.CodigoYaUsado(4), await s.VerificarAsync(42, ok, default));
        Assert.Equal(new R.CodigoInvalido(3), await s.VerificarCodigoRecuperacionAsync(42, "ZZZZ-ZZZZ", default));
        Assert.Equal(new R.Ok(9), await s.VerificarCodigoRecuperacionAsync(42, codigos[0], default));
        Assert.Equal(new R.CodigoYaUsado(4), await s.VerificarCodigoRecuperacionAsync(42, codigos[0], default));
        Assert.Equal(new R.CodigoInvalido(3), await s.VerificarCodigoRecuperacionAsync(42, "malformed", default));
        Assert.Equal(new R.CodigoInvalido(2), await s.VerificarAsync(42, "12", default));
        Assert.Equal(new R.CodigoInvalido(1), await s.VerificarAsync(42, null, default));
        var b = Assert.IsType<R.Bloqueado>(await s.VerificarAsync(42, "x", default));
        reloj.Ahora = b.Hasta.AddSeconds(1);
        Assert.Equal(new R.CodigoInvalido(4), await s.VerificarAsync(42, "x", default));
    }

    // S5: failures more than 10 minutes apart never lock; exactly 10 minutes apart still chain.
    [Fact]
    public async Task Lockout_WindowBoundaries()
    {
        var (s, _, reloj, _, _) = await Activo();
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(new R.CodigoInvalido(4), await s.VerificarAsync(42, "x", default));
            reloj.Ahora += TimeSpan.FromMinutes(10).Add(TimeSpan.FromTicks(1));
        }

        for (var i = 0; i < 4; i++)
        {
            Assert.IsType<R.CodigoInvalido>(await s.VerificarAsync(42, "x", default));
            reloj.Ahora += TimeSpan.FromMinutes(10);
        }

        Assert.IsType<R.Bloqueado>(await s.VerificarAsync(42, "x", default));
    }

    // S5 window semantics, kept sliding-window rule (odd/tasks/doble-factor.md L12): each failure within 10 minutes of the
    // previous one chains, so 5 failures 8 minutes apart (32 min span, never more than 2 in any 10-minute window) lock.
    // Stricter than the literal RF-F3-10 "5 consecutive failures in 10 minutes"; kept by parent decision (no schema change).
    [Fact]
    public async Task Lockout_SlidingWindow_FailuresEightMinutesApart_Lock_KeptRuleL12()
    {
        var (s, _, reloj, _, _) = await Activo();
        ResultadoSegundoFactor? ultimo = null;
        for (var i = 0; i < 5; i++)
        {
            ultimo = await s.VerificarAsync(42, "x", default);
            reloj.Ahora += TimeSpan.FromMinutes(8);
        }

        Assert.IsType<R.Bloqueado>(ultimo);
    }

    // S5: enrolment confirmation shares the lockout; restarting enrolment does not lift it.
    [Fact]
    public async Task Lockout_DuringEnrolmentConfirmation()
    {
        var db = new SegundoFactorRepositorioMemoria();
        var reloj = new Reloj(Inicio);
        var cifrado = new SegundoFactorCifrado(SegundoFactorTestHost.Clave);
        var s = new SegundoFactorService(db, cifrado, reloj, Options.Create(new SegundoFactorOpciones()));
        await s.IniciarEnrolamientoAsync(42, "a@b.co", default);
        for (var i = 0; i < 4; i++)
        {
            Assert.IsType<R.CodigoInvalido>(await s.ConfirmarEnrolamientoAsync(42, "x", default));
        }

        Assert.IsType<R.Bloqueado>(await s.ConfirmarEnrolamientoAsync(42, "x", default));
        Assert.IsType<R.EnrolamientoIniciado>(await s.IniciarEnrolamientoAsync(42, "a@b.co", default));
        var k = cifrado.Descifrar(db.Filas[42].SecretoCifrado, 42);
        Assert.IsType<R.Bloqueado>(await s.ConfirmarEnrolamientoAsync(42, Actual(k, reloj), default));
        Assert.Equal(0, db.Filas[42].Estado);
    }

    // Fail closed: an undecryptable stored value throws, never Ok.
    [Fact]
    public async Task CorruptStoredValue_FailsClosed()
    {
        var (s, db, reloj, k, _) = await Activo();
        db.Filas[42] = db.Filas[42] with { SecretoCifrado = "v1:AAAA" };
        await Assert.ThrowsAnyAsync<CryptographicException>(() => s.VerificarAsync(42, Actual(k, reloj), default));
    }

    // S7: ToString redaction; regeneration invalidates previous codes.
    [Fact]
    public async Task ToString_Redacts_AndRegenerationInvalidatesOldCodes()
    {
        var (s, db, _, _, codigos) = await Activo();
        var regen = Assert.IsType<R.CodigosGenerados>(await s.RegenerarCodigosAsync(42, default));
        Assert.DoesNotContain(regen.CodigosRecuperacion[0], regen.ToString());
        Assert.DoesNotContain(db.Filas[42].SecretoCifrado, db.Filas[42].ToString());
        Assert.DoesNotContain("ABCDEF", new R.EnrolamientoIniciado("otpauth://x", "ABCDEF").ToString());
        Assert.DoesNotContain(codigos[0], new R.Activado(codigos).ToString());
        Assert.IsType<R.CodigoInvalido>(await s.VerificarCodigoRecuperacionAsync(42, codigos[1], default));
    }
}
