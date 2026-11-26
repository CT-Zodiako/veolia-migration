using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Tests;

/// <summary>
/// F2 shared validator and reset generator (odd/tasks/seguridad.md S2; doc §4 RF-F2-5, RF-F2-8,
/// D3 default: a special character is any character that is not a letter or a digit).
/// </summary>
public sealed class PoliticaClaveValidatorTests
{
    private const string Prefijo = "La contraseña no cumple la política de seguridad: ";
    private const string ReglaNumero = "debe incluir al menos un número";
    private const string ReglaEspecial = "debe incluir al menos un carácter especial (cualquier carácter que no sea letra ni número)";

    private static readonly PoliticaClave Defecto = PoliticaClave.PorDefecto;

    [Fact]
    public void PorDefecto_IsTheDocDefaults()
    {
        Assert.Equal(new PoliticaClave(10, ExigirNumeros: true, ExigirEspecial: true), Defecto);
        Assert.Equal(10, PoliticaClave.LongitudMinimaPiso);
        Assert.Equal(72, PoliticaClave.LongitudMinimaTecho);
    }

    [Fact]
    public void Length_NineRejected_TenAccepted()
    {
        Assert.Equal(["debe tener al menos 10 caracteres"], PoliticaClaveValidator.Incumplimientos(TestPasswords.Compliant(9), Defecto));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(TestPasswords.Compliant(10), Defecto));
    }

    [Fact]
    public void Length_UsesTheConfiguredMinimum()
    {
        var politica = new PoliticaClave(15, false, false);

        Assert.Equal(["debe tener al menos 15 caracteres"], PoliticaClaveValidator.Incumplimientos(TestPasswords.LettersOnly(14), politica));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(TestPasswords.LettersOnly(15), politica));
    }

    [Fact]
    public void Number_RequiredOnlyWhenSwitchIsOn()
    {
        Assert.Equal([ReglaNumero], PoliticaClaveValidator.Incumplimientos(TestPasswords.WithoutDigit(12), Defecto));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(TestPasswords.WithoutDigit(12), Defecto with { ExigirNumeros = false }));
    }

    [Fact]
    public void Special_RequiredOnlyWhenSwitchIsOn()
    {
        Assert.Equal([ReglaEspecial], PoliticaClaveValidator.Incumplimientos(TestPasswords.WithoutSpecial(12), Defecto));
        Assert.Empty(PoliticaClaveValidator.Incumplimientos(TestPasswords.WithoutSpecial(12), Defecto with { ExigirEspecial = false }));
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

        Assert.Equal(esEspecial, !PoliticaClaveValidator.Incumplimientos(clave, Defecto).Contains(ReglaEspecial));
    }

    [Fact]
    public void Null_FailsEveryActiveRule()
    {
        Assert.Equal(["debe tener al menos 10 caracteres", ReglaNumero, ReglaEspecial], PoliticaClaveValidator.Incumplimientos(null, Defecto));
    }

    [Fact]
    public void MensajeRechazo_ListsUnmetRulesInOrder_OrNullWhenCompliant()
    {
        Assert.Equal(Prefijo + "debe tener al menos 10 caracteres; " + ReglaNumero + "; " + ReglaEspecial + ".",
            PoliticaClaveValidator.MensajeRechazo(TestPasswords.LettersOnly(3), Defecto));
        Assert.Equal(Prefijo + ReglaEspecial + ".", PoliticaClaveValidator.MensajeRechazo(TestPasswords.WithoutSpecial(12), Defecto));
        Assert.Null(PoliticaClaveValidator.MensajeRechazo(TestPasswords.Compliant(12), Defecto));
    }

    public static TheoryData<int, bool, bool> Politicas => new()
    {
        { 10, true, true },
        { 10, false, false },
        { 11, true, false },
        { 25, false, true },
        { 72, true, true }
    };

    // RF-F2-5: the admin reset password always complies with the active policy; it always carries a
    // digit and a special character so it also complies after either switch is turned on.
    [Theory]
    [MemberData(nameof(Politicas))]
    public void Generador_AlwaysCompliesWithThePolicy(int longitudMinima, bool exigirNumeros, bool exigirEspecial)
    {
        var politica = new PoliticaClave(longitudMinima, exigirNumeros, exigirEspecial);

        for (var i = 0; i < 200; i++)
        {
            var clave = PoliticaClaveGenerador.Generar(politica);

            Assert.Equal(longitudMinima, clave.Length);
            Assert.Contains(clave, char.IsDigit);
            Assert.Contains(clave, c => !char.IsLetter(c) && !char.IsDigit(c));
            Assert.Empty(PoliticaClaveValidator.Incumplimientos(clave, PoliticaClave.PorDefecto with { LongitudMinima = longitudMinima }));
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
