using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.SegundoFactor;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T3 (S1, S4, S5, S7): enrolment start/confirm, login code with ±1 window and replay
/// protection, lockout 5 failures / 10 minutes / 5 minutes with time travel, one-time recovery codes,
/// regeneration and reset, against an in-memory store with the repository's transaction contract.
/// </summary>
public sealed class SegundoFactorServiceTests
{
    private const long Usuario = 42;
    private const long Admin = 7;
    private const string Correo = "ana.perez@veolia.com";
    private static readonly DateTime Inicio = new(2026, 11, 27, 8, 0, 10);
    private static readonly Regex FormatoCodigo = new("^[ABCDEFGHJKMNPQRSTUVWXYZ23456789]{4}-[ABCDEFGHJKMNPQRSTUVWXYZ23456789]{4}$");

    private readonly SegundoFactorRepositorioMemoria db = new();
    private readonly SegundoFactorReloj reloj = new(Inicio);
    private readonly SegundoFactorCifrado cifrado = new(SegundoFactorTestHost.Clave);
    private readonly SegundoFactorService servicio;

    public SegundoFactorServiceTests()
        => servicio = new SegundoFactorService(db, cifrado, reloj, Options.Create(new SegundoFactorOpciones()));

    [Fact]
    public async Task Iniciar_WithoutRow_CreatesPendingRowWithEncrypted160BitSecret_AndReturnsUriAndManualKey()
    {
        var resultado = Assert.IsType<R.EnrolamientoIniciado>(await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default));

        var fila = db.Filas[Usuario];
        var secreto = cifrado.Descifrar(fila.SecretoCifrado, Usuario);
        Assert.Equal(20, secreto.Length);
        Assert.Equal((0, null, 0), (fila.Estado, fila.UltimoPaso, fila.IntentosFallidos));
        Assert.Equal(Base32.Codificar(secreto), resultado.ClaveManual);
        Assert.Equal(32, resultado.ClaveManual.Length);
        Assert.Equal($"otpauth://totp/Veolia:{Correo}?secret={resultado.ClaveManual}&issuer=Veolia&algorithm=SHA1&digits=6&period=30", resultado.OtpauthUri);
        Assert.DoesNotContain(resultado.ClaveManual, fila.SecretoCifrado, StringComparison.Ordinal);
        Assert.DoesNotContain(resultado.ClaveManual, resultado.ToString(), StringComparison.Ordinal);
        Assert.Empty(db.Auditorias);
        Assert.Equal(EstadoSegundoFactor.Pendiente, await servicio.ObtenerEstadoAsync(Usuario, default));
    }

    [Fact]
    public async Task Iniciar_OnPendingRow_ReplacesTheSecret_KeepingAttemptsAndLock()
    {
        var primero = Assert.IsType<R.EnrolamientoIniciado>(await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default));
        await servicio.ConfirmarEnrolamientoAsync(Usuario, "000000", default);

        var segundo = Assert.IsType<R.EnrolamientoIniciado>(await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default));

        Assert.NotEqual(primero.ClaveManual, segundo.ClaveManual);
        Assert.Equal(segundo.ClaveManual, Base32.Codificar(cifrado.Descifrar(db.Filas[Usuario].SecretoCifrado, Usuario)));
        Assert.Equal((0, 1), (db.Filas[Usuario].Estado, db.Filas[Usuario].IntentosFallidos));
    }

    [Fact]
    public async Task Iniciar_OnActiveRow_ReturnsYaActivo_AndNeverOverwritesIt()
    {
        await ActivarAsync();
        var antes = db.Filas[Usuario];

        Assert.IsType<R.YaActivo>(await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default));
        Assert.Equal(antes, db.Filas[Usuario]);
    }

    [Fact]
    public async Task Confirmar_FirstValidCode_ActivatesWithStep_AndReturnsTenOneTimeCodesStoredAsBcryptHashes()
    {
        await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default);

        var activado = Assert.IsType<R.Activado>(await servicio.ConfirmarEnrolamientoAsync(Usuario, CodigoActual(), default));

        var fila = db.Filas[Usuario];
        Assert.Equal((1, Totp.Paso(reloj.GetUtcNow()), 0), (fila.Estado, fila.UltimoPaso, fila.IntentosFallidos));
        Assert.Equal(10, activado.CodigosRecuperacion.Count);
        Assert.Equal(10, activado.CodigosRecuperacion.Distinct().Count());
        Assert.All(activado.CodigosRecuperacion, c => Assert.Matches(FormatoCodigo, c));
        var hashes = db.Codigos[Usuario];
        Assert.Equal(10, hashes.Count);
        Assert.All(hashes, h => Assert.Matches("^\\$2[aby]\\$10\\$", h.Hash));
        Assert.All(activado.CodigosRecuperacion.Zip(hashes), p => Assert.True(BCrypt.Net.BCrypt.Verify(p.First.Replace("-", ""), p.Second.Hash)));
        Assert.All(activado.CodigosRecuperacion, c => Assert.DoesNotContain(c, activado.ToString(), StringComparison.Ordinal));
        var auditoria = Assert.Single(db.Auditorias);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorActivado, Usuario, Usuario, "Doble factor", "Pendiente", "Activo"), auditoria);
        Assert.Equal(EstadoSegundoFactor.Activo, await servicio.ObtenerEstadoAsync(Usuario, default));
    }

    [Fact]
    public async Task Confirmar_WrongCode_StaysPending_AndCountsTowardTheLockout()
    {
        await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default);

        Assert.Equal(new R.CodigoInvalido(4), await servicio.ConfirmarEnrolamientoAsync(Usuario, CodigoDesfasado(300), default));
        Assert.Equal((0, 1, reloj.Ahora), (db.Filas[Usuario].Estado, db.Filas[Usuario].IntentosFallidos, db.Filas[Usuario].FechaUltimoFallo!.Value));
        Assert.False(db.Codigos.ContainsKey(Usuario));
        Assert.Empty(db.Auditorias);
    }

    [Fact]
    public async Task Confirmar_WithoutRowOrAlreadyActive()
    {
        Assert.IsType<R.SinEnrolamiento>(await servicio.ConfirmarEnrolamientoAsync(Usuario, "123456", default));
        await ActivarAsync();
        Assert.IsType<R.YaActivo>(await servicio.ConfirmarEnrolamientoAsync(Usuario, CodigoActual(), default));
    }

    [Fact]
    public async Task Verificar_WithoutRow_OrPending_DoesNotCheckTheCode()
    {
        Assert.IsType<R.SinEnrolamiento>(await servicio.VerificarAsync(Usuario, "123456", default));
        await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default);
        Assert.IsType<R.Pendiente>(await servicio.VerificarAsync(Usuario, CodigoActual(), default));
        Assert.Equal(0, db.Filas[Usuario].IntentosFallidos);
        Assert.Equal(EstadoSegundoFactor.SinEnrolar, await servicio.ObtenerEstadoAsync(999, default));
    }

    [Fact]
    public async Task Verificar_CurrentCode_Ok_ThenTheSameCodeIsRejectedAsReplay()
    {
        await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromSeconds(30));
        var codigo = CodigoActual();

        Assert.IsType<R.Ok>(await servicio.VerificarAsync(Usuario, codigo, default));
        Assert.Equal(Totp.Paso(reloj.GetUtcNow()), db.Filas[Usuario].UltimoPaso);
        Assert.Equal(new R.CodigoYaUsado(4), await servicio.VerificarAsync(Usuario, codigo, default));
        Assert.Equal(1, db.Filas[Usuario].IntentosFallidos);
    }

    [Theory]
    [InlineData(-30, true)]
    [InlineData(30, true)]
    [InlineData(-60, false)]
    [InlineData(60, false)]
    public async Task Verificar_WindowOfOneStep_WithAFixedClock(int segundos, bool aceptado)
    {
        await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(5));

        var resultado = await servicio.VerificarAsync(Usuario, CodigoDesfasado(segundos), default);

        Assert.Equal(aceptado, resultado is R.Ok);
    }

    [Fact]
    public async Task Verificar_OlderStepAfterANewerOneWasAccepted_IsReplay()
    {
        await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(1));

        Assert.IsType<R.Ok>(await servicio.VerificarAsync(Usuario, CodigoDesfasado(30), default));
        Assert.IsType<R.CodigoYaUsado>(await servicio.VerificarAsync(Usuario, CodigoActual(), default));
    }

    [Fact]
    public async Task Lockout_FiveFailures_LocksFiveMinutes_EvenAValidCode_ThenUnlocks()
    {
        await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(1));

        for (var restantes = 4; restantes >= 1; restantes--)
        {
            Assert.Equal(new R.CodigoInvalido(restantes), await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default));
            reloj.Avanzar(TimeSpan.FromSeconds(10));
        }

        var hasta = reloj.Ahora.AddMinutes(5);
        Assert.Equal(new R.Bloqueado(hasta), await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default));
        var bloqueada = db.Filas[Usuario];
        Assert.Equal((5, hasta), (bloqueada.IntentosFallidos, bloqueada.BloqueadoHasta!.Value));

        // Sixth attempt, even with the right code: rejected without checking it or touching the row.
        Assert.Equal(new R.Bloqueado(hasta), await servicio.VerificarAsync(Usuario, CodigoActual(), default));
        reloj.Avanzar(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(new R.Bloqueado(hasta), await servicio.VerificarAsync(Usuario, CodigoActual(), default));
        Assert.Equal(bloqueada, db.Filas[Usuario]);

        reloj.Avanzar(TimeSpan.FromSeconds(1));
        Assert.IsType<R.Ok>(await servicio.VerificarAsync(Usuario, CodigoActual(), default));
        Assert.Equal((0, null, null), (db.Filas[Usuario].IntentosFallidos, db.Filas[Usuario].FechaUltimoFallo, db.Filas[Usuario].BloqueadoHasta));
    }

    [Fact]
    public async Task Lockout_AfterTheLockExpires_AWrongCodeStartsANewCount()
    {
        await BloquearAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(5));

        Assert.Equal(new R.CodigoInvalido(4), await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default));
        Assert.Null(db.Filas[Usuario].BloqueadoHasta);
    }

    [Fact]
    public async Task Lockout_FailuresMoreThanTenMinutesApart_RestartTheCount()
    {
        await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(1));

        Assert.Equal(new R.CodigoInvalido(4), await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default));
        reloj.Avanzar(TimeSpan.FromMinutes(10));
        Assert.Equal(new R.CodigoInvalido(3), await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default));
        reloj.Avanzar(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        Assert.Equal(new R.CodigoInvalido(4), await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default));
    }

    [Fact]
    public async Task Lockout_ASuccessResetsTheCounter()
    {
        await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(1));
        for (var i = 0; i < 4; i++)
        {
            await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default);
        }

        Assert.IsType<R.Ok>(await servicio.VerificarAsync(Usuario, CodigoActual(), default));
        Assert.Equal(new R.CodigoInvalido(4), await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default));
    }

    [Fact]
    public async Task Lockout_IsAdjustableThroughOptions()
    {
        var corto = new SegundoFactorService(db, cifrado, reloj, Options.Create(new SegundoFactorOpciones { IntentosMaximos = 2, BloqueoMinutos = 1 }));
        await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(1));

        Assert.Equal(new R.CodigoInvalido(1), await corto.VerificarAsync(Usuario, "000000", default));
        Assert.Equal(new R.Bloqueado(reloj.Ahora.AddMinutes(1)), await corto.VerificarAsync(Usuario, "000000", default));
        Assert.True(new SegundoFactorOpciones().EsValida());
        Assert.False(new SegundoFactorOpciones { IntentosMaximos = 0 }.EsValida());
    }

    [Fact]
    public async Task Recuperacion_CodeWorksOnce_InAnyCaseOrWithoutHyphen()
    {
        var codigos = await ActivarAsync();

        Assert.Equal(new R.Ok(9), await servicio.VerificarCodigoRecuperacionAsync(Usuario, codigos[0], default));
        Assert.Equal(new R.CodigoYaUsado(4), await servicio.VerificarCodigoRecuperacionAsync(Usuario, codigos[0], default));
        Assert.Equal(new R.Ok(8), await servicio.VerificarCodigoRecuperacionAsync(Usuario, " " + codigos[1].Replace("-", "").ToLowerInvariant() + " ", default));
        Assert.Equal(2, db.Codigos[Usuario].Count(c => c.Usado));
        Assert.Equal(0, db.Filas[Usuario].IntentosFallidos);
    }

    [Fact]
    public async Task Recuperacion_FailuresShareTheLockoutWithTotpCodes()
    {
        var codigos = await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(1));
        for (var i = 0; i < 3; i++)
        {
            await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default);
        }

        Assert.Equal(new R.CodigoInvalido(1), await servicio.VerificarCodigoRecuperacionAsync(Usuario, "AAAA-AAAA", default));
        var bloqueo = Assert.IsType<R.Bloqueado>(await servicio.VerificarCodigoRecuperacionAsync(Usuario, "no-valido", default));

        Assert.Equal(bloqueo, await servicio.VerificarCodigoRecuperacionAsync(Usuario, codigos[0], default));
        Assert.DoesNotContain(db.Codigos[Usuario], c => c.Usado);
    }

    [Fact]
    public async Task Recuperacion_WithoutRowOrPending()
    {
        Assert.IsType<R.SinEnrolamiento>(await servicio.VerificarCodigoRecuperacionAsync(Usuario, "AAAA-AAAA", default));
        await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default);
        Assert.IsType<R.Pendiente>(await servicio.VerificarCodigoRecuperacionAsync(Usuario, "AAAA-AAAA", default));
    }

    [Fact]
    public async Task Regenerar_ReplacesTheCodes_OldOnesStopWorking_Audited()
    {
        var anteriores = await ActivarAsync();
        db.Auditorias.Clear();

        var nuevos = Assert.IsType<R.CodigosGenerados>(await servicio.RegenerarCodigosAsync(Usuario, default));

        Assert.Equal(10, nuevos.CodigosRecuperacion.Count);
        Assert.Empty(nuevos.CodigosRecuperacion.Intersect(anteriores));
        Assert.Equal(10, db.Codigos[Usuario].Count);
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.CodigosRegenerados, Usuario, Usuario, "Códigos de recuperación", null, "10 códigos nuevos"), Assert.Single(db.Auditorias));
        Assert.IsType<R.CodigoInvalido>(await servicio.VerificarCodigoRecuperacionAsync(Usuario, anteriores[0], default));
        Assert.IsType<R.Ok>(await servicio.VerificarCodigoRecuperacionAsync(Usuario, nuevos.CodigosRecuperacion[0], default));
    }

    [Fact]
    public async Task Regenerar_WithoutRowOrPending()
    {
        Assert.IsType<R.SinEnrolamiento>(await servicio.RegenerarCodigosAsync(Usuario, default));
        await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default);
        Assert.IsType<R.Pendiente>(await servicio.RegenerarCodigosAsync(Usuario, default));
        Assert.Empty(db.Auditorias);
    }

    [Fact]
    public async Task Restablecer_DeletesCodesAndRow_AuditedWithTheActor_UserMustEnrolAgain()
    {
        await ActivarAsync();
        db.Auditorias.Clear();

        Assert.IsType<R.Restablecido>(await servicio.RestablecerAsync(Usuario, Admin, default));

        Assert.False(db.Filas.ContainsKey(Usuario));
        Assert.False(db.Codigos.ContainsKey(Usuario));
        Assert.Equal(new RegistroAuditoria(AuditoriaTipos.SegundoFactorRestablecido, Admin, Usuario, "Doble factor", "Activo", "Sin enrolar"), Assert.Single(db.Auditorias));
        Assert.Equal(EstadoSegundoFactor.SinEnrolar, await servicio.ObtenerEstadoAsync(Usuario, default));
        Assert.IsType<R.EnrolamientoIniciado>(await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default));
    }

    [Fact]
    public async Task Restablecer_PendingEnrolment_AuditsPreviousState_WithoutRow_DoesNothing()
    {
        Assert.IsType<R.SinEnrolamiento>(await servicio.RestablecerAsync(Usuario, Admin, default));
        Assert.Empty(db.Auditorias);

        await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default);
        Assert.IsType<R.Restablecido>(await servicio.RestablecerAsync(Usuario, Admin, default));
        Assert.Equal("Pendiente", Assert.Single(db.Auditorias).ValorAnterior);
    }

    [Fact]
    public void CodigosRecuperacion_UnambiguousAlphabet_AndNormalization()
    {
        Assert.Equal("ABCDEFGHJKMNPQRSTUVWXYZ23456789", CodigosRecuperacion.Alfabeto);
        Assert.Equal(10, CodigosRecuperacion.Cantidad);
        Assert.Equal(10, CodigosRecuperacion.FactorTrabajoBcrypt);
        Assert.Equal("ABCD2345", CodigosRecuperacion.Normalizar(" abcd-2345 "));
        Assert.Null(CodigosRecuperacion.Normalizar("ABCD-234O")); // O is not in the alphabet
        Assert.Null(CodigosRecuperacion.Normalizar("ABCD-234"));
        Assert.Null(CodigosRecuperacion.Normalizar(null));
    }

    [Fact]
    public async Task UndecryptableSecret_FailsWithoutWritingAnything()
    {
        await ActivarAsync();
        var otro = new SegundoFactorService(db, new SegundoFactorCifrado(new byte[32]), reloj, Options.Create(new SegundoFactorOpciones()));
        var antes = db.Filas[Usuario];

        await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() => otro.VerificarAsync(Usuario, CodigoActual(), default));
        Assert.Equal(antes, db.Filas[Usuario]);
    }

    private async Task<IReadOnlyList<string>> ActivarAsync()
    {
        await servicio.IniciarEnrolamientoAsync(Usuario, Correo, default);
        return Assert.IsType<R.Activado>(await servicio.ConfirmarEnrolamientoAsync(Usuario, CodigoActual(), default)).CodigosRecuperacion;
    }

    private async Task BloquearAsync()
    {
        await ActivarAsync();
        reloj.Avanzar(TimeSpan.FromMinutes(1));
        for (var i = 0; i < 5; i++)
        {
            await servicio.VerificarAsync(Usuario, CodigoDesfasado(300), default);
        }

        Assert.NotNull(db.Filas[Usuario].BloqueadoHasta);
    }

    private string CodigoActual() => CodigoDesfasado(0);

    private string CodigoDesfasado(int segundos)
        => Totp.Generar(cifrado.Descifrar(db.Filas[Usuario].SecretoCifrado, Usuario), Totp.Paso(reloj.GetUtcNow().AddSeconds(segundos)));
}
