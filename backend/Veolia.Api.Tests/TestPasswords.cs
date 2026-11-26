namespace Veolia.Api.Tests;

/// <summary>
/// Obviously fake, generated test values for the F2 password policy (never real credentials):
/// runs of the letter "a" plus, where the rule needs it, the digit "1" and the special "#".
/// </summary>
internal static class TestPasswords
{
    /// <summary>Complies with the default policy (10 characters, a number, a special character).</summary>
    internal static string Compliant(int length = 12) => new string('a', length - 2) + "1#";

    internal static string LettersOnly(int length) => new string('a', length);

    internal static string WithoutSpecial(int length) => new string('a', length - 1) + "1";

    internal static string WithoutDigit(int length) => new string('a', length - 1) + "#";
}
