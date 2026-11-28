using Veolia.Api.Modules.Auth.SegundoFactor;
using R = Veolia.Api.Modules.Auth.SegundoFactor.ResultadoSegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor.md T3b (S7, L11): one-time recovery codes — 10 distinct XXXX-XXXX codes from the alphabet
/// without look-alike characters, normalized before bcrypt (work factor 10); a malformed stored hash is a mismatch,
/// never an exception; the outcomes that carry the key or the plain codes redact them in ToString().
/// </summary>
public sealed class SegundoFactorCodigosRecuperacionTests
{
    private const string Alfabeto = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    [Fact]
    public void Generar_TenDistinctCodes_XXXX_XXXX_FromTheAlphabetWithoutLookAlikes()
    {
        Assert.Equal(Alfabeto, CodigosRecuperacion.Alfabeto);
        Assert.Equal(10, CodigosRecuperacion.Cantidad);
        foreach (var parecido in "0O1IL")
        {
            Assert.DoesNotContain(parecido, CodigosRecuperacion.Alfabeto);
        }

        for (var vuelta = 0; vuelta < 20; vuelta++)
        {
            var codigos = CodigosRecuperacion.Generar();

            Assert.Equal(10, codigos.Count);
            Assert.Equal(10, codigos.Distinct(StringComparer.Ordinal).Count());
            Assert.All(codigos, c => Assert.Matches("^[ABCDEFGHJKMNPQRSTUVWXYZ2-9]{4}-[ABCDEFGHJKMNPQRSTUVWXYZ2-9]{4}$", c));
            Assert.All(codigos, c => Assert.Equal(c.Replace("-", string.Empty, StringComparison.Ordinal), CodigosRecuperacion.Normalizar(c)));
        }
    }

    [Theory]
    [InlineData("ABCD-EFGH", "ABCDEFGH")]
    [InlineData("abcd-efgh", "ABCDEFGH")]
    [InlineData(" abcd efgh ", "ABCDEFGH")]
    [InlineData("AB-CD-EF-GH", "ABCDEFGH")]
    [InlineData("ABCDEFGH", "ABCDEFGH")]
    [InlineData("2345\t6789", "23456789")]
    public void Normalizar_UpperCase_WithoutSpacesOrHyphens(string entrada, string esperado)
        => Assert.Equal(esperado, CodigosRecuperacion.Normalizar(entrada));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("----")]
    [InlineData("ABCD-EFG")]     // 7 characters
    [InlineData("ABCD-EFGHJ")]   // 9 characters
    [InlineData("ABCD-EFG0")]    // 0 is not in the alphabet
    [InlineData("ABCD-EFGO")]    // O
    [InlineData("ABCD-EFG1")]    // 1
    [InlineData("ABCD-EFGI")]    // I
    [InlineData("ABCD-EFGL")]    // L
    [InlineData("ABCD-EFG_")]
    [InlineData("ÁBCD-EFGH")]
    public void Normalizar_AnythingButEightAlphabetCharacters_IsNull(string? entrada)
        => Assert.Null(CodigosRecuperacion.Normalizar(entrada));

    [Fact]
    public void Hash_Verificar_RoundTrip_OnTheNormalizedForm_Bcrypt10()
    {
        var hash = CodigosRecuperacion.Hash("abcd efgh");

        Assert.Matches(@"^\$2[abxy]\$10\$.{53}$", hash);
        Assert.DoesNotContain("ABCDEFGH", hash, StringComparison.Ordinal);
        Assert.True(CodigosRecuperacion.Verificar("ABCDEFGH", hash));
        Assert.True(CodigosRecuperacion.Verificar(CodigosRecuperacion.Normalizar("AbCd-EfGh")!, hash));
        Assert.False(CodigosRecuperacion.Verificar("ABCDEFGJ", hash));
        Assert.False(CodigosRecuperacion.Verificar("ABCD-EFGH", hash)); // only the normalized form is compared
        Assert.NotEqual(hash, CodigosRecuperacion.Hash("ABCD-EFGH")); // salted
    }

    [Theory]
    [InlineData("")]
    [InlineData("ABCD-EFG0")]
    [InlineData("ABC")]
    public void Hash_InvalidCode_ThrowsWithoutEchoingIt(string codigo)
    {
        var error = Assert.Throws<ArgumentException>(() => CodigosRecuperacion.Hash(codigo));

        Assert.Equal("codigo", error.ParamName);
        if (codigo.Length > 0)
        {
            Assert.DoesNotContain(codigo, error.Message, StringComparison.Ordinal);
        }
    }

    public static TheoryData<string?> HashesMalformados()
    {
        var valido = CodigosRecuperacion.Hash("ABCD-EFGH");
        return new TheoryData<string?>
        {
            null,
            "",
            " ",
            "not-a-hash",
            "$",
            "$2a$",
            "$2a$10$",
            "$2a$10$short",
            valido[..20],
            valido[..29],
            "$2a$xx$" + valido[7..],
            "$2a$99$" + valido[7..],
            "$2a$03$" + valido[7..],
            "$9z$10$" + valido[7..],
            "$2a$10$" + new string('ñ', 53),
            "$2a$10$" + new string('$', 53),
            valido.Replace('$', '#'),
            "  " + valido
        };
    }

    // L11 advisory: a null, empty or otherwise malformed stored hash never throws; it simply does not match.
    [Theory]
    [MemberData(nameof(HashesMalformados))]
    public void Verificar_MalformedStoredHash_IsAMismatch_NeverAnException(string? hash)
        => Assert.False(CodigosRecuperacion.Verificar("ABCDEFGH", hash!));

    [Fact]
    public void Verificar_NullCode_IsAMismatch()
        => Assert.False(CodigosRecuperacion.Verificar(null!, CodigosRecuperacion.Hash("ABCD-EFGH")));

    // S7 / RF-F4-6: an outcome logged by mistake leaks neither the key, the URI nor a plain recovery code.
    [Fact]
    public void ToString_RedactsTheEnrolmentKeyAndUri()
    {
        const string clave = "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP";
        var uri = Totp.OtpauthUri("ana@veolia.com", clave);
        var resultado = new R.EnrolamientoIniciado(uri, clave);

        var texto = resultado.ToString();

        Assert.Equal("EnrolamientoIniciado { OtpauthUri = [oculto], ClaveManual = [oculto] }", texto);
        Assert.DoesNotContain(clave, texto, StringComparison.Ordinal);
        Assert.DoesNotContain("otpauth", texto, StringComparison.Ordinal);
        Assert.DoesNotContain("ana@veolia.com", texto, StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_RedactsThePlainRecoveryCodes_KeepingOnlyTheCount()
    {
        var codigos = CodigosRecuperacion.Generar();

        var activado = new R.Activado(codigos).ToString();
        var generados = new R.CodigosGenerados(codigos).ToString();

        Assert.Equal("Activado { CodigosRecuperacion = [10 ocultos] }", activado);
        Assert.Equal("CodigosGenerados { CodigosRecuperacion = [10 ocultos] }", generados);
        foreach (var codigo in codigos)
        {
            Assert.DoesNotContain(codigo, activado, StringComparison.Ordinal);
            Assert.DoesNotContain(codigo, generados, StringComparison.Ordinal);
            Assert.DoesNotContain(codigo[..4], activado + generados, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ToString_OfTheStoredRow_OmitsTheEncryptedSecret()
    {
        var fila = new SegundoFactorFila(42, "v1:c2VjcmV0by1jaWZyYWRv", 1, 37037037, 2, null, null);

        var texto = fila.ToString();

        Assert.DoesNotContain("v1:", texto, StringComparison.Ordinal);
        Assert.DoesNotContain("c2VjcmV0by1jaWZyYWRv", texto, StringComparison.Ordinal);
        Assert.Contains("SisuId = 42", texto, StringComparison.Ordinal);
    }
}
