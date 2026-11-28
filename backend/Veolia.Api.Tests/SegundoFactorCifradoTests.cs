using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T3, S7: the TOTP secret is stored encrypted (AES-GCM, versioned base64 payload)
/// with a 32-byte key read from SegundoFactor:ClaveCifrado (env SegundoFactor__ClaveCifrado), never from the
/// repository; the API refuses to start without a valid key and never echoes it.
/// </summary>
public sealed class SegundoFactorCifradoTests
{
    private const string ClaveInvalidaMensaje =
        "SegundoFactor:ClaveCifrado is not configured or is not a base64 value of exactly 32 bytes. Set the SegundoFactor__ClaveCifrado environment variable (a random 32-byte key in base64, for example the output of `openssl rand -base64 32`) before starting the API; never commit it to appsettings.";

    private static readonly byte[] Secreto = Enumerable.Range(100, 20).Select(i => (byte)i).ToArray();

    [Fact]
    public void Cifrar_Descifrar_RoundTrip_VersionedBase64_WithoutThePlainSecret()
    {
        var cifrado = new SegundoFactorCifrado(SegundoFactorTestHost.Clave);

        var almacenado = cifrado.Cifrar(Secreto, sisuId: 42);

        Assert.StartsWith("v1:", almacenado, StringComparison.Ordinal);
        var bytes = Convert.FromBase64String(almacenado["v1:".Length..]);
        Assert.Equal(12 + Secreto.Length + 16, bytes.Length); // nonce | ciphertext | tag
        Assert.DoesNotContain(Base32.Codificar(Secreto), almacenado, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Secreto), almacenado, StringComparison.Ordinal);
        Assert.True(almacenado.Length <= 512); // SEFA_SECRETO VARCHAR2(512)
        Assert.Equal(Secreto, cifrado.Descifrar(almacenado, sisuId: 42));
    }

    // T3b (L11): an empty secret would encrypt to a value Descifrar refuses as too short; it is rejected up front.
    [Fact]
    public void Cifrar_EmptySecret_IsRejected()
    {
        var cifrado = new SegundoFactorCifrado(SegundoFactorTestHost.Clave);

        var error = Assert.Throws<ArgumentException>(() => cifrado.Cifrar([], 42));

        Assert.Equal("secreto", error.ParamName);
        Assert.StartsWith("The second-factor secret cannot be empty.", error.Message, StringComparison.Ordinal);
        // PRESERVE: a one-byte secret still round-trips.
        Assert.Equal([7], cifrado.Descifrar(cifrado.Cifrar([7], 42), 42));
    }

    [Fact]
    public void Cifrar_UsesARandomNonceEveryTime()
    {
        var cifrado = new SegundoFactorCifrado(SegundoFactorTestHost.Clave);

        Assert.NotEqual(cifrado.Cifrar(Secreto, 42), cifrado.Cifrar(Secreto, 42));
    }

    [Theory]
    [InlineData(3)]   // nonce
    [InlineData(20)]  // ciphertext
    [InlineData(40)]  // tag
    public void Descifrar_TamperedPayload_Throws(int posicion)
    {
        var cifrado = new SegundoFactorCifrado(SegundoFactorTestHost.Clave);
        var bytes = Convert.FromBase64String(cifrado.Cifrar(Secreto, 42)["v1:".Length..]);
        bytes[posicion] ^= 0x01;

        Assert.ThrowsAny<CryptographicException>(() => cifrado.Descifrar("v1:" + Convert.ToBase64String(bytes), 42));
    }

    [Fact]
    public void Descifrar_WrongKey_Throws()
    {
        var almacenado = new SegundoFactorCifrado(SegundoFactorTestHost.Clave).Cifrar(Secreto, 42);
        var otraClave = SegundoFactorTestHost.Clave.Select(b => (byte)(b ^ 0xFF)).ToArray();

        Assert.ThrowsAny<CryptographicException>(() => new SegundoFactorCifrado(otraClave).Descifrar(almacenado, 42));
    }

    [Fact]
    public void Descifrar_SecretMovedToAnotherUser_Throws()
    {
        var cifrado = new SegundoFactorCifrado(SegundoFactorTestHost.Clave);

        Assert.ThrowsAny<CryptographicException>(() => cifrado.Descifrar(cifrado.Cifrar(Secreto, 42), 43));
    }

    [Theory]
    [InlineData("")]
    [InlineData("v2:AAAA")]
    [InlineData("v1:no-es-base64!")]
    [InlineData("v1:AAAA")]
    public void Descifrar_UnknownFormat_ThrowsWithoutEchoingThePayload(string almacenado)
    {
        var error = Assert.ThrowsAny<CryptographicException>(() => new SegundoFactorCifrado(SegundoFactorTestHost.Clave).Descifrar(almacenado, 42));

        if (almacenado.Length > 0)
        {
            Assert.DoesNotContain(almacenado, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Constructor_RejectsKeysThatAreNot32Bytes()
    {
        Assert.Throws<ArgumentException>(() => new SegundoFactorCifrado(new byte[31]));
        Assert.Throws<ArgumentException>(() => new SegundoFactorCifrado(new byte[33]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-es-base64!!")]
    [InlineData("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHg==")]     // 31 bytes
    [InlineData("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8g")]     // 33 bytes
    [InlineData("AAECAwQFBgcICQoLDA0ODw==")]                         // 16 bytes
    public void Clave_MissingOrNot32Bytes_ThrowsClearMessageWithoutTheValue(string? valor)
    {
        var configuracion = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [SegundoFactorClave.ConfigurationKey] = valor }).Build();

        var error = Assert.Throws<InvalidOperationException>(() => SegundoFactorClave.Read(configuracion));

        Assert.Equal(ClaveInvalidaMensaje, error.Message);
        if (!string.IsNullOrWhiteSpace(valor))
        {
            Assert.DoesNotContain(valor, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Clave_Base64Of32Bytes_IsRead()
    {
        var configuracion = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SegundoFactor:ClaveCifrado"] = " " + SegundoFactorTestHost.ClaveBase64 + " " }).Build();

        Assert.Equal(SegundoFactorTestHost.Clave, SegundoFactorClave.Read(configuracion));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-es-base64!!")]
    [InlineData("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHg==")]
    public void Startup_WithMissingOrInvalidKey_FailsFastWithClearMessage(string valor)
    {
        using var factory = new ClaveFactory(valor);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        var startupError = Buscar(exception);

        Assert.NotNull(startupError);
        Assert.Equal(ClaveInvalidaMensaje, startupError!.Message);
    }

    [Fact]
    public async Task Startup_WithA32ByteKey_Starts()
    {
        using var factory = new ClaveFactory(Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 7)).ToArray()));
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
    }

    private static InvalidOperationException? Buscar(Exception? exception)
    {
        while (exception is not null)
        {
            if (exception is InvalidOperationException invalid && invalid.Message.StartsWith("SegundoFactor:ClaveCifrado", StringComparison.Ordinal))
            {
                return invalid;
            }

            exception = exception is AggregateException { InnerExceptions.Count: > 0 } aggregate ? aggregate.InnerExceptions[0] : exception.InnerException;
        }

        return null;
    }

    private sealed class ClaveFactory(string clave) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Auth:JwtSecret", TestJwt.Secret);
            builder.UseSetting("SegundoFactor:ClaveCifrado", clave);
        }
    }
}
