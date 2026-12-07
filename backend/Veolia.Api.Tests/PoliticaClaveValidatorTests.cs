using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Tests;

/// <summary>
/// F2 shared validator and reset generator (odd/tasks/seguridad.md S2; doc §4 RF-F2-5, RF-F2-8,
/// D3 default: a special character is any character that is not a letter or a digit), with the counts of
/// odd/tasks/politica-clave-parametrizable.md S1-S3 (defaults 15 characters, 3 numbers, 3 specials; 0 = none required)
/// and the lockout attempts stored with the policy (S4, default 3).
/// </summary>
public sealed class PoliticaClaveValidatorTests
{
    private const string Prefijo = "La contraseña no cumple la política de seguridad: ";
    private const string Especial = "(cualquier carácter que no sea letra ni número)";

    private static readonly PoliticaClave Defecto = PoliticaClave.PorDefecto;

    [Fact]
    public void PorDefecto_Is15Characters3Numbers3Specials3Attempts_WithTheS7Limits()
    {
        Assert.Equal(new PoliticaClave(15, MinimoNumeros: 3, MinimoEspeciales: 3, IntentosBloqueo: 3), Defecto);
        Assert.Equal(10, PoliticaClave.LongitudMinimaPiso);
        Assert.Equal(72, PoliticaClave.LongitudMinimaTecho);
        Assert.Equal(1, PoliticaClave.IntentosBloqueoMinimo);
        Assert.Equal(10, PoliticaClave.IntentosBloqueoMaximo);
    }

    [Fact]
    public void Length_FourteenRejected_FifteenAccepted_UnderTheDefaults()
    {
        Assert.Equal(["debe tener al menos 15 caracteres"], PoliticaClaveValidator.Incumplimientos(TestPasswords.Compliant(14), Defecto));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(TestPasswords.Compliant(15), Defecto));
    }

    // The task example: 14 characters with 2 digits and 2 specials breaks the three rules of the defaults.
    [Fact]
    public void Example_Abcdefghij12_WithTwoSpecials_FailsEveryRule_WithTheCounts()
    {
        Assert.Equal(
            Prefijo + "debe tener al menos 15 caracteres; debe incluir al menos 3 números; debe incluir al menos 3 caracteres especiales " + Especial + ".",
            PoliticaClaveValidator.MensajeRechazo("Abcdefghij12!!", Defecto));
    }

    [Fact]
    public void Numbers_AreCounted_TwoRejected_ThreeAccepted()
    {
        Assert.Equal(["debe incluir al menos 3 números"], PoliticaClaveValidator.Incumplimientos("aaaaaaaaaa12#$%", Defecto));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos("aaaaaaaaa123#$%", Defecto));
    }

    [Fact]
    public void Specials_AreCounted_TwoRejected_ThreeAccepted()
    {
        Assert.Equal(["debe incluir al menos 3 caracteres especiales " + Especial], PoliticaClaveValidator.Incumplimientos("aaaaaaaaaa123#$", Defecto));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos("aaaaaaaaa123#$%", Defecto));
    }

    [Fact]
    public void OneRequired_UsesTheSingular()
    {
        var politica = new PoliticaClave(10, 1, 1, 3);

        Assert.Equal(["debe incluir al menos 1 número", "debe incluir al menos 1 carácter especial " + Especial],
            PoliticaClaveValidator.Incumplimientos(TestPasswords.LettersOnly(10), politica));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(new string('a', 8) + "1#", politica));
    }

    // S2/S3: 0 means none required.
    [Fact]
    public void Zero_RequiresNone()
    {
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(TestPasswords.LettersOnly(12), new PoliticaClave(12, 0, 0, 3)));
        Assert.Equal(["debe incluir al menos 2 caracteres especiales " + Especial],
            PoliticaClaveValidator.Incumplimientos(TestPasswords.LettersOnly(12), new PoliticaClave(12, 0, 2, 3)));
    }

    [Fact]
    public void Length_UsesTheConfiguredMinimum()
    {
        var politica = new PoliticaClave(20, 0, 0, 3);

        Assert.Equal(["debe tener al menos 20 caracteres"], PoliticaClaveValidator.Incumplimientos(TestPasswords.LettersOnly(19), politica));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(TestPasswords.LettersOnly(20), politica));
    }

    // D3: anything that is not a letter or a digit is special (punctuation, symbols, space);
    // accented letters and ñ are letters, not special characters.
    [Theory]
    [InlineData('#', true)]
    [InlineData('_', true)]
    [InlineData('-', true)]
    [InlineData(' ', true)]
    [InlineData('€', true)]
    [InlineData('¿', true)]
    [InlineData('ñ', false)]
    [InlineData('É', false)]
    [InlineData('z', false)]
    [InlineData('7', false)]
    public void Special_FollowsD3(char caracter, bool esEspecial)
    {
        var clave = new string('a', 10) + "1" + caracter;

        Assert.Equal(esEspecial, PoliticaClaveValidator.Incumplimientos(clave, new PoliticaClave(10, 1, 1, 3)).Count == 0);
    }

    [Fact]
    public void Null_FailsEveryActiveRule()
    {
        Assert.Equal(
            ["debe tener al menos 15 caracteres", "debe incluir al menos 3 números", "debe incluir al menos 3 caracteres especiales " + Especial],
            PoliticaClaveValidator.Incumplimientos(null, Defecto));
    }

    [Fact]
    public void MensajeRechazo_ListsUnmetRulesInOrder_OrNullWhenCompliant()
    {
        Assert.Equal(Prefijo + "debe incluir al menos 3 caracteres especiales " + Especial + ".",
            PoliticaClaveValidator.MensajeRechazo(TestPasswords.WithoutSpecial(15), Defecto));
        Assert.Null(PoliticaClaveValidator.MensajeRechazo(TestPasswords.Compliant(15), Defecto));
    }

    public static TheoryData<int, int, int> Politicas => new()
    {
        { 15, 3, 3 },
        { 10, 0, 0 },
        { 10, 10, 0 },
        { 10, 0, 10 },
        { 10, 5, 5 },
        { 25, 1, 7 },
        { 72, 36, 36 },
        { 72, 0, 0 }
    };

    // RF-F2-5: the admin reset password has exactly the minimum length and at least the required digits and specials.
    [Theory]
    [MemberData(nameof(Politicas))]
    public void Generador_AlwaysCompliesWithThePolicy(int longitudMinima, int minimoNumeros, int minimoEspeciales)
    {
        var politica = new PoliticaClave(longitudMinima, minimoNumeros, minimoEspeciales, 3);

        for (var i = 0; i < 200; i++)
        {
            var clave = PoliticaClaveGenerador.Generar(politica);

            Assert.Equal(longitudMinima, clave.Length);
            Assert.True(clave.Count(char.IsDigit) >= minimoNumeros, clave);
            Assert.True(clave.Count(PoliticaClaveValidator.EsEspecial) >= minimoEspeciales, clave);
            Assert.Empty(PoliticaClaveValidator.Incumplimientos(clave, politica));
        }
    }

    [Fact]
    public void Generador_UsesUnambiguousCharacters_AndVaries()
    {
        var claves = Enumerable.Range(0, 50).Select(_ => PoliticaClaveGenerador.Generar(Defecto)).ToList();

        Assert.All(claves, clave => Assert.Matches("^[A-HJ-NP-Za-km-np-z2-9#$%*+=?@]+$", clave));
        Assert.Equal(claves.Count, claves.Distinct().Count());
    }

    // T2b (L9 R2): code and summary agree: no look-alikes I, O, l, o, 0, 1; no quotes, slashes or spaces.
    [Fact]
    public void Generador_Alphabet_ExcludesLookAlikesAndUnsafeCharacters()
    {
        foreach (var excluido in "IOlo01\"'\\/ ")
        {
            Assert.DoesNotContain(excluido, PoliticaClaveGenerador.Alfabeto);
        }
    }
}
