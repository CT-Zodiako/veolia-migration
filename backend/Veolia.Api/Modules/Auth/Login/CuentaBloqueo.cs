namespace Veolia.Api.Modules.Auth.Login;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2 (S4, S5): lockout by consecutive wrong passwords, stored per user in
/// TARIFICADOR.AUGE_SISUSUARIO (SISU_INTENTOS_FALLIDOS, SISU_BLOQUEADO, SISU_FECHA_BLOQUEO;
/// Database/SeguridadAccesos/F9-T2-SISU_BLOQUEO.sql). The limit is the policy's IntentosBloqueo (Módulo de Seguridad).
/// <see cref="LoginRepository"/> runs these statements on every password check; the unlock is manual
/// (Usuarios/UsuarioEscritura.DesbloquearAsync), never by time.
/// </summary>
public static class CuentaBloqueo
{
    /// <summary>Answer to every attempt on a locked account and to the attempt that locks it, whatever the password.</summary>
    public const string Mensaje = "Su cuenta está bloqueada por intentos fallidos de contraseña. Solicite a un administrador que la desbloquee.";

    /// <summary><c>codigo</c> of that 401, so the login screen shows <see cref="Mensaje"/> instead of its generic text.</summary>
    public const string Codigo = "CUENTA_BLOQUEADA";

    /// <summary>
    /// One wrong password. The increment is computed by the statement on the stored value under the row lock Oracle takes,
    /// so concurrent failures never lose one; the attempt that reaches <c>:maximo</c> locks the account and stamps the date.
    /// A locked row is not touched (0 rows: another attempt locked it first). Runs in a transaction followed by
    /// <see cref="LeerContadorSql"/>, which reads what this attempt wrote while the lock is still held.
    /// </summary>
    public const string RegistrarFalloSql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_INTENTOS_FALLIDOS = SISU_INTENTOS_FALLIDOS + 1,
    SISU_BLOQUEADO = CASE WHEN SISU_INTENTOS_FALLIDOS + 1 >= :maximo THEN 1 ELSE 0 END,
    SISU_FECHA_BLOQUEO = CASE WHEN SISU_INTENTOS_FALLIDOS + 1 >= :maximo THEN SYSDATE ELSE NULL END
WHERE SISU_ID = :sisuId
  AND SISU_BLOQUEADO = 0";

    public const string LeerContadorSql = @"
SELECT SISU_INTENTOS_FALLIDOS, SISU_BLOQUEADO
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :sisuId";

    /// <summary>A correct password on an unlocked account: only the counter, only while unlocked (0 rows = locked meanwhile).</summary>
    public const string ReiniciarSql = @"
UPDATE AUGE_SISUSUARIO
SET SISU_INTENTOS_FALLIDOS = 0
WHERE SISU_ID = :sisuId
  AND SISU_BLOQUEADO = 0";
}
