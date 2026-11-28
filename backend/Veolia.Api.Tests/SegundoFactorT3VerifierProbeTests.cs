using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Veolia.Api.Modules.Auth.SegundoFactor;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>odd/tasks/doble-factor.md T3 independent verifier probes (S1, S4, S5, S7).</summary>
public sealed partial class SegundoFactorT3VerifierProbeTests
{
    private static readonly byte[] RfcSeed = Encoding.ASCII.GetBytes("12345678901234567890");

    // S1/S4: RFC 6238 Appendix B, SHA-1, 8 digits.
    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void Rfc6238_Sha1_Vectors(long unix, string esperado)
        => Assert.Equal(esperado, Totp.Generar(RfcSeed, Totp.Paso(DateTimeOffset.FromUnixTimeSeconds(unix)), 8));

    // S1: RFC 4226 Appendix D (6 digits, counter 0..9).
    [Fact]
    public void Rfc4226_Hotp_Vectors()
    {
        string[] esperado = ["755224", "287082", "359152", "969429", "338314", "254676", "287922", "162583", "399871", "520489"];
        for (var i = 0; i < esperado.Length; i++)
        {
            Assert.Equal(esperado[i], Totp.Generar(RfcSeed, i));
        }
    }

    // S7 (D6): ±1 step accepted, ±2 rejected; whitespace tolerated; non-ASCII digits and wrong lengths rejected.
    [Fact]
    public void Window_PlusMinusOne_Only_AndInputShape()
    {
        const long p = 1000;
        Assert.Equal(TotpVerificacion.Valido(p - 1), Totp.Verificar(RfcSeed, Totp.Generar(RfcSeed, p - 1), p, null));
        Assert.Equal(TotpVerificacion.Valido(p + 1), Totp.Verificar(RfcSeed, Totp.Generar(RfcSeed, p + 1), p, null));
        foreach (var lejos in new[] { p - 2, p + 2 })
        {
            var c = Totp.Generar(RfcSeed, lejos);
            if (c != Totp.Generar(RfcSeed, p - 1) && c != Totp.Generar(RfcSeed, p) && c != Totp.Generar(RfcSeed, p + 1))
            {
                Assert.Equal(TotpEstado.Invalido, Totp.Verificar(RfcSeed, c, p, null).Estado);
            }
        }

        var actual = Totp.Generar(RfcSeed, p);
        Assert.Equal(TotpEstado.Valido, Totp.Verificar(RfcSeed, " " + actual[..3] + " " + actual[3..] + " ", p, null).Estado);
        var arabe = new string(actual.Select(ch => (char)('٠' + (ch - '0'))).ToArray());
        Assert.Equal(TotpEstado.Invalido, Totp.Verificar(RfcSeed, arabe, p, null).Estado);
        Assert.Equal(TotpEstado.Invalido, Totp.Verificar(RfcSeed, actual[..5], p, null).Estado);
        Assert.Equal(TotpEstado.Invalido, Totp.Verificar(RfcSeed, actual + "0", p, null).Estado);
        Assert.Equal(TotpEstado.Invalido, Totp.Verificar(RfcSeed, "", p, null).Estado);
        Assert.Equal(TotpEstado.Invalido, Totp.Verificar(RfcSeed, null, p, null).Estado);
    }

    // S7 replay: step == last and step < last are replays; step > last accepted.
    [Fact]
    public void Replay_StepAtOrBelowLastAccepted_IsRejected()
    {
        const long p = 5000;
        var actual = Totp.Generar(RfcSeed, p);
        Assert.Equal(TotpEstado.Repetido, Totp.Verificar(RfcSeed, actual, p, p).Estado);
        Assert.Equal(TotpEstado.Repetido, Totp.Verificar(RfcSeed, actual, p, p + 1).Estado);
        Assert.Equal(TotpVerificacion.Valido(p), Totp.Verificar(RfcSeed, actual, p, p - 1));
        Assert.Equal(TotpEstado.Repetido, Totp.Verificar(RfcSeed, Totp.Generar(RfcSeed, p - 1), p, p - 1).Estado);
    }

    // S7: when one code matches two window steps, the highest unused one is chosen.
    [Fact]
    public void Collision_HighestMatchingStepIsAccepted()
    {
        const long p = 777;
        var clave = new byte[20];
        long bajo = 0, alto = 0;
        for (var i = 0; i < 20_000_000; i++)
        {
            BitConverter.TryWriteBytes(clave, i);
            var a = Totp.Generar(clave, p - 1);
            var b = Totp.Generar(clave, p);
            var c = Totp.Generar(clave, p + 1);
            if (a == c) { bajo = p - 1; alto = p + 1; break; }
            if (a == b) { bajo = p - 1; alto = p; break; }
            if (b == c) { bajo = p; alto = p + 1; break; }
        }

        Assert.NotEqual(0, alto);
        var codigo = Totp.Generar(clave, alto);
        Assert.Equal(TotpVerificacion.Valido(alto), Totp.Verificar(clave, codigo, p, null));
        Assert.Equal(TotpVerificacion.Valido(alto), Totp.Verificar(clave, codigo, p, bajo));
        Assert.Equal(TotpEstado.Repetido, Totp.Verificar(clave, codigo, p, alto).Estado);
    }

    // S1: RFC 4648 Base32 vectors without padding.
    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32_Rfc4648_Vectors_NoPadding(string entrada, string esperado)
        => Assert.Equal(esperado, Base32.Codificar(Encoding.ASCII.GetBytes(entrada)));
}
