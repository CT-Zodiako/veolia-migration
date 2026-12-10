namespace Veolia.Api.Tests;

/// <summary>
/// Obviously fake, generated test values for the F2 password policy (never real credentials):
/// runs of the letter "a" plus, where the rule needs it, the digits "123" and the specials "#$%",
/// sized for the default policy (odd/tasks/politica-clave-parametrizable.md S1-S3: 15 characters, 3 digits, 3 specials).
/// </summary>
internal static class TestPasswords
{
    /// <summary>Complies with the default policy (15 characters, 3 numbers, 3 special characters).</summary>
    internal static string Compliant(int length = 15) => new string('a', length - 6) + "123#$%";

    internal static string LettersOnly(int length) => new string('a', length);

    /// <summary>Three digits, no special character.</summary>
    internal static string WithoutSpecial(int length) => new string('a', length - 3) + "123";

    /// <summary>Three special characters, no digit.</summary>
    internal static string WithoutDigit(int length) => new string('a', length - 3) + "#$%";
}
