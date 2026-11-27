using System.Text;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T3, S1/S4/S7: TOTP RFC 6238 (SHA-1, 6 digits, 30 s), ±1 step window, replay
/// protection, Base32 secret and the otpauth key URI.
/// </summary>
public sealed class SegundoFactorTotpTests
{
    // RFC 6238 Appendix B, SHA-1 seed: ASCII "12345678901234567890".
    private static readonly byte[] SemillaRfc = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void Generar_Rfc6238Sha1Vectors_EightDigits(long unix, string esperado)
    {
        var paso = Totp.Paso(DateTimeOffset.FromUnixTimeSeconds(unix));

        Assert.Equal(esperado, Totp.Generar(SemillaRfc, paso, 8));
        // S1: the app shows 6 digits = the same truncation mod 10^6.
        Assert.Equal(esperado[2..], Totp.Generar(SemillaRfc, paso));
    }

    [Fact]
    public void Parametros_AreSha1SixDigitsThirtySecondsWindowOne()
    {
        Assert.Equal((6, 30, 1, "SHA1"), (Totp.Digitos, Totp.PeriodoSegundos, Totp.VentanaPasos, Totp.Algoritmo));
        Assert.Equal(37037036L, Totp.Paso(DateTimeOffset.FromUnixTimeSeconds(1111111109)));
        Assert.Equal(37037037L, Totp.Paso(DateTimeOffset.FromUnixTimeSeconds(1111111111)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void Verificar_AcceptsCurrentStepAndOneStepEitherSide(int desfase)
    {
        const long actual = 37037037;
        var codigo = Totp.Generar(SemillaRfc, actual + desfase);

        var resultado = Totp.Verificar(SemillaRfc, codigo, actual, ultimoPaso: null);

        Assert.Equal(TotpVerificacion.Valido(actual + desfase), resultado);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(2)]
    [InlineData(-10)]
    public void Verificar_RejectsStepsOutsideTheWindow(int desfase)
    {
        const long actual = 37037037;
        var codigo = Totp.Generar(SemillaRfc, actual + desfase);
        Assert.NotEqual(Totp.Generar(SemillaRfc, actual), codigo);

        Assert.Equal(TotpVerificacion.Invalido, Totp.Verificar(SemillaRfc, codigo, actual, ultimoPaso: null));
    }

    [Fact]
    public void Verificar_Replay_StepLessOrEqualToLastAcceptedIsRejected()
    {
        const long actual = 37037037;

        // RF-F3-11: the same code twice.
        Assert.Equal(TotpVerificacion.Repetido, Totp.Verificar(SemillaRfc, Totp.Generar(SemillaRfc, actual), actual, ultimoPaso: actual));
        // An older step inside the window after a newer one was accepted.
        Assert.Equal(TotpVerificacion.Repetido, Totp.Verificar(SemillaRfc, Totp.Generar(SemillaRfc, actual - 1), actual, ultimoPaso: actual));
        Assert.Equal(TotpVerificacion.Repetido, Totp.Verificar(SemillaRfc, Totp.Generar(SemillaRfc, actual), actual, ultimoPaso: actual + 1));
        // A newer step is still accepted.
        Assert.Equal(TotpVerificacion.Valido(actual + 1), Totp.Verificar(SemillaRfc, Totp.Generar(SemillaRfc, actual + 1), actual, ultimoPaso: actual));
        Assert.Equal(TotpVerificacion.Valido(actual), Totp.Verificar(SemillaRfc, Totp.Generar(SemillaRfc, actual), actual, ultimoPaso: actual - 1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("28708")]
    [InlineData("2870822")]
    [InlineData("28708a")]
    [InlineData("２８７０８２")] // full-width digits are not ASCII digits
    public void Verificar_MalformedCode_IsInvalid(string? codigo)
        => Assert.Equal(TotpVerificacion.Invalido, Totp.Verificar(SemillaRfc, codigo, Totp.Paso(DateTimeOffset.FromUnixTimeSeconds(59)), null));

    [Fact]
    public void Verificar_IgnoresSpacesAsAppsDisplayThem()
    {
        var paso = Totp.Paso(DateTimeOffset.FromUnixTimeSeconds(59));

        Assert.Equal(TotpVerificacion.Valido(paso), Totp.Verificar(SemillaRfc, " 287 082 ", paso, null));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32_Rfc4648VectorsWithoutPadding(string texto, string esperado)
        => Assert.Equal(esperado, Base32.Codificar(Encoding.ASCII.GetBytes(texto)));

    [Fact]
    public void Base32_Of160BitSecret_Is32Characters()
        => Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Base32.Codificar(SemillaRfc));

    [Fact]
    public void OtpauthUri_HasTheS1Format()
        => Assert.Equal(
            "otpauth://totp/Veolia:ana.perez@veolia.com?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=Veolia&algorithm=SHA1&digits=6&period=30",
            Totp.OtpauthUri("ana.perez@veolia.com", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));

    [Fact]
    public void OtpauthUri_EscapesCharactersThatWouldBreakTheUri()
        => Assert.Equal(
            "otpauth://totp/Veolia:a%20b%26c%3Fd%23@x.com?secret=AB&issuer=Veolia&algorithm=SHA1&digits=6&period=30",
            Totp.OtpauthUri(" a b&c?d#@x.com ", "AB"));
}
