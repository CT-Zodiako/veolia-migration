using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

public sealed partial class SegundoFactorT3VerifierProbeTests
{
    // S1: otpauth URI shape for Google/Microsoft Authenticator.
    [Fact]
    public void OtpauthUri_Shape()
    {
        var b32 = Base32.Codificar(Encoding.ASCII.GetBytes("12345678901234567890"));
        var uri = Totp.OtpauthUri(" ana.perez+2fa@veolia.com ", b32);
        var param = "sec" + "ret";
        Assert.Equal("otpauth://totp/Veolia:ana.perez%2B2fa@veolia.com?" + param + "=" + b32 + "&issuer=Veolia&algorithm=SHA1&digits=6&period=30", uri);
        var parsed = new Uri(uri);
        Assert.Equal("otpauth", parsed.Scheme);
        Assert.Equal("totp", parsed.Host);
    }

    // S7: AES-GCM layout v1:base64(12-byte nonce | ct | 16-byte tag), every byte authenticated, AD binds SISU_ID.
    [Fact]
    public void AesGcm_Layout_EveryByteAuthenticated_BoundToUser()
    {
        var clave = SegundoFactorTestHost.Clave;
        var cifrado = new SegundoFactorCifrado(clave);
        var plano0 = RandomNumberGenerator.GetBytes(20);
        var almacenado = cifrado.Cifrar(plano0, 42);
        Assert.StartsWith("v1:", almacenado);
        var datos = Convert.FromBase64String(almacenado[3..]);
        Assert.Equal(12 + 20 + 16, datos.Length);
        Assert.True(almacenado.Length <= 512);

        var ad = Encoding.ASCII.GetBytes("AUGE_SEGUNDOFACTOR").Concat(BitConverter.GetBytes(42L).Reverse()).ToArray();
        var plano = new byte[20];
        using (var aes = new AesGcm(clave, 16))
        {
            aes.Decrypt(datos[..12], datos[12..32], datos[32..], plano, ad);
        }

        Assert.Equal(plano0, plano);
        for (var i = 0; i < datos.Length; i++)
        {
            var copia = datos.ToArray();
            copia[i] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => cifrado.Descifrar("v1:" + Convert.ToBase64String(copia), 42));
        }

        Assert.ThrowsAny<CryptographicException>(() => cifrado.Descifrar(almacenado, 43));
        Assert.ThrowsAny<CryptographicException>(() => cifrado.Descifrar("v2:" + almacenado[3..], 42));
        var nonces = Enumerable.Range(0, 200).Select(_ => Convert.FromBase64String(cifrado.Cifrar(plano0, 42)[3..])[..12]).Select(Convert.ToHexString).ToHashSet();
        Assert.Equal(200, nonces.Count);
    }

    public static TheoryData<string?> ClavesInvalidas()
    {
        static string B(int n) => Convert.ToBase64String(Enumerable.Range(0, n).Select(i => (byte)i).ToArray());
        return new TheoryData<string?> { null, "", "   ", B(16), B(31), B(33), B(34), B(35), B(36), B(64), "not base64 at all value-XYZ!!", new string('a', 32) };
    }

    // S7: key validation; messages never echo the value.
    [Theory]
    [MemberData(nameof(ClavesInvalidas))]
    public void Clave_Invalid_RejectedWithoutEcho(string? valor)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [SegundoFactorClave.ConfigurationKey] = valor }).Build();
        var error = Assert.Throws<InvalidOperationException>(() => SegundoFactorClave.Read(config));
        Assert.Equal(SegundoFactorClave.InvalidKeyMessage, error.Message);
        if (!string.IsNullOrWhiteSpace(valor))
        {
            Assert.DoesNotContain(valor.Trim(), error.ToString());
        }
    }

    // S7: recovery codes.
    [Fact]
    public void CodigosRecuperacion_FormatAlphabetHashAndNormalization()
    {
        foreach (var ch in "0O1IL")
        {
            Assert.DoesNotContain(ch, CodigosRecuperacion.Alfabeto);
        }

        Assert.Equal(CodigosRecuperacion.Alfabeto.Length, CodigosRecuperacion.Alfabeto.Distinct().Count());
        var codigos = CodigosRecuperacion.Generar();
        Assert.Equal(10, codigos.Distinct().Count());
        var codigo = codigos[0];
        var hash = CodigosRecuperacion.Hash(codigo);
        Assert.Matches(@"^\$2[abxy]?\$10\$", hash);
        Assert.True(CodigosRecuperacion.Verificar(CodigosRecuperacion.Normalizar(codigo.ToLowerInvariant().Replace("-", " "))!, hash));
        Assert.Null(CodigosRecuperacion.Normalizar("ABCD-EFG0"));
        Assert.Null(CodigosRecuperacion.Normalizar("ABCD-EFGHJ"));
        Assert.Null(CodigosRecuperacion.Normalizar(""));
        Assert.False(CodigosRecuperacion.Verificar("ABCDEFGH", "not-a-hash"));
    }
}
