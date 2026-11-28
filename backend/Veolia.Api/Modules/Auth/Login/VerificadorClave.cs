namespace Veolia.Api.Modules.Auth.Login;

/// <summary>Checks a password against a stored bcrypt hash (seam so tests can count verifications).</summary>
public interface IVerificadorClave
{
    bool Verificar(string clave, string hash);
}

/// <summary>bcrypt check; a malformed stored hash is a mismatch, never an exception.</summary>
public sealed class BcryptVerificadorClave : IVerificadorClave
{
    public bool Verificar(string clave, string hash)
    {
        try
        {
            return BCrypt.Net.BCrypt.Verify(clave, hash);
        }
        catch (BCrypt.Net.SaltParseException)
        {
            return false;
        }
    }
}
