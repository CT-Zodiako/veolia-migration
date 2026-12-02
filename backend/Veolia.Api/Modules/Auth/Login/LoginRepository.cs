using Dapper;
using System.Globalization;
using System.Data.Common;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;

namespace Veolia.Api.Modules.Auth.Login;

public class LoginRepository(IOracleConnectionFactory connectionFactory, IConfiguration configuration, IVerificadorClave verificador) : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository, ILoginModoSuperAdminRepository
{
    // superadmin-multisistema T1 (S4): the checks of LoginAsync without AUGE_USUASISTEMA; the caller decides the mode.
    public async Task<LoginRepositoryResult> ValidarUsuarioAsync(string correo, string pass, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var validation = await ValidateUserAsync(connection, correo, pass, cancellationToken);
        return validation.User is { } user
            ? new LoginRepositoryResult(LoginOutcomeKind.Success, "OK", Usuario: user,
                SisuIdIntento: validation.SisuIdIntento, DobleFactorRequerido: validation.DobleFactorRequerido)
            : new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, InvalidCredentialsMessage,
                Motivo: validation.Motivo, SisuIdIntento: validation.SisuIdIntento);
    }

    public async Task<bool> CorreoDelUsuarioAsync(long sisuId, string correo, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT COUNT(1)
FROM AUGE_SISUSUARIO
WHERE SISU_ID = :sisuId
  AND LOWER(SISU_CORREO) = LOWER(:correo)
  AND SISU_ESTADO = 1";

        using var connection = await OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(sql, new { sisuId, correo }, cancellationToken: cancellationToken)) > 0;
    }

    // T3b (L12): bcrypt hash of a random value with the production work factor (10, UsuariosRepository).
    // Unknown and blank e-mails are verified against it so every rejection costs one bcrypt check and
    // "inexistente" cannot be told from an existing or inactive account by response time.
    private static readonly Lazy<string> DummyHash = new(
        () => BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString("N"), workFactor: 10),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static string HashFicticio => DummyHash.Value;

    public LoginRepository(IOracleConnectionFactory connectionFactory, IConfiguration configuration)
        : this(connectionFactory, configuration, new BcryptVerificadorClave())
    {
    }

    public async Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT
    s.SIST_ID,
    s.SIST_NOMBRE
FROM AUGE_SISUSUARIO su
INNER JOIN AUGE_USUASISTEMA us ON us.USUA_ID = su.SISU_ID
INNER JOIN AUGE_SISTEMA s ON s.SIST_ID = us.SIST_ID
WHERE LOWER(su.SISU_CORREO) = LOWER(:correo)
  AND su.SISU_ESTADO = 1
  AND us.USSI_ESTADO = 1
  AND s.SIST_ESTADO = 1
ORDER BY s.SIST_NOMBRE";

        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync(sql, new { correo });
        return rows.Select(ToDictionaryObject).ToList();
    }

    private const string InvalidCredentialsMessage = "Correo o contraseña inválida";

    /// <summary>User after a password check plus, when rejected, why (F4 RF-F4-2, only for the access log).</summary>
    /// <param name="DobleFactorRequerido">doble-factor-por-usuario T2 (S6): SISU_DOBLEFACTOR of the user; false only for an exact 0.</param>
    private sealed record UserValidation(Dictionary<string, object?>? User, LoginMotivoFallo? Motivo, long? SisuIdIntento, bool DobleFactorRequerido = true);

    private async Task<UserValidation> ValidateUserAsync(System.Data.IDbConnection connection, string correo, string pass, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(correo))
        {
            VerificarFicticio(pass);
            return new(null, LoginMotivoFallo.UsuarioInexistente, null);
        }

        // F4: inactive users are read too so the access log can tell "usuario inactivo" from
        // "usuario inexistente"; they are still rejected below. The active row wins when an e-mail is
        // duplicated, as with the former SISU_ESTADO = 1 filter.
        // doble-factor-por-usuario T2 (S6): the per-user second-factor flag is read with the same row.
        const string userSql = @"
SELECT
    SISU_ID,
    SISU_NOMBRES AS SISU_NOMBRE,
    SISU_APELLIDOS AS SISU_APELLIDO,
    SISU_CORREO,
    SISU_PASS,
    SISU_ESTADO,
    SISU_DOBLEFACTOR
FROM AUGE_SISUSUARIO
WHERE LOWER(SISU_CORREO) = LOWER(:correo)
ORDER BY CASE WHEN SISU_ESTADO = 1 THEN 0 ELSE 1 END";

        var userRow = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(userSql, new { correo }, cancellationToken: cancellationToken));
        var user = userRow is null ? null : ToDictionary(userRow);
        var sisuId = user is null ? 0 : ReadLong(user, "SISU_ID");
        if (user is null || sisuId <= 0)
        {
            VerificarFicticio(pass);
            return new(null, LoginMotivoFallo.UsuarioInexistente, null);
        }

        // Exactly one bcrypt check whatever the stored hash or the typed password look like.
        user.TryGetValue("SISU_PASS", out object? storedHashObj);
        var storedHash = storedHashObj as string;
        var hashUsable = !string.IsNullOrWhiteSpace(storedHash);
        var coincide = verificador.Verificar(pass ?? string.Empty, hashUsable ? storedHash! : HashFicticio);
        if (!hashUsable || string.IsNullOrEmpty(pass) || !coincide)
        {
            return new(null, LoginMotivoFallo.ClaveIncorrecta, sisuId);
        }

        if (ReadLong(user, "SISU_ESTADO") != 1)
        {
            return new(null, LoginMotivoFallo.UsuarioInactivo, sisuId);
        }

        user.Remove("SISU_PASS");
        // T2 (S6): the flag only drives validate-credentials; it is not part of the login response.
        user.Remove("SISU_DOBLEFACTOR", out object? dobleFactor);
        return new(user, null, sisuId, !EsCero(dobleFactor));
    }

    // T2 (S6): only an integral 0 turns the second factor off; null, missing or any other value keeps it (fail closed).
    private static bool EsCero(object? value)
    {
        if (value is not IConvertible convertible || convertible.GetTypeCode() is < TypeCode.SByte or > TypeCode.Decimal)
        {
            return false;
        }

        try
        {
            return convertible.ToDecimal(CultureInfo.InvariantCulture) == 0m;
        }
        catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
        {
            return false;
        }
    }

    private void VerificarFicticio(string? pass) => _ = verificador.Verificar(pass ?? string.Empty, HashFicticio);

    public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
        => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion;

    public async Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var validation = await ValidateUserAsync(connection, correo, pass, cancellationToken);
        if (validation.User is null) return new(new(null, validation.Motivo, validation.SisuIdIntento), DobleFactorRequerido: true);

        const string sql = @"
SELECT DISTINCT s.SIST_ID, s.SIST_NOMBRE
FROM AUGE_USUASISTEMA us
INNER JOIN AUGE_SISTEMA s ON s.SIST_ID = us.SIST_ID
WHERE us.USUA_ID = :sisuId
  AND us.USSI_ESTADO = 1
  AND s.SIST_ESTADO = 1
ORDER BY s.SIST_NOMBRE";
        var rows = await connection.QueryAsync(new CommandDefinition(sql,
            new { sisuId = validation.SisuIdIntento!.Value }, cancellationToken: cancellationToken));
        // T4 (doble-factor): who passed, so the controller binds the second-factor step to that user.
        return new(new(rows.Select(ToDictionaryObject).ToList(), null, validation.SisuIdIntento,
            validation.User.TryGetValue("SISU_CORREO", out var correoGuardado) ? correoGuardado as string : null),
            validation.DobleFactorRequerido);
    }

    public async Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
        => (await ValidarCredencialesAsync(correo, pass, cancellationToken)).Sistemas;

    public async Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var validation = await ValidateUserAsync(connection, correo, pass, cancellationToken);
        if (validation.User is not { } user)
        {
            return new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, InvalidCredentialsMessage,
                Motivo: validation.Motivo, SisuIdIntento: validation.SisuIdIntento);
        }

        var sisuId = validation.SisuIdIntento!.Value;
        var sistemaRow = await GetSistemaParaUsuarioAsync(connection, sisuId, idSistema);
        if (sistemaRow is null)
        {
            return new LoginRepositoryResult(LoginOutcomeKind.InvalidSystem, "Sistema no encontrado para el usuario",
                Motivo: LoginMotivoFallo.SistemaNoAsignado, SisuIdIntento: sisuId, DobleFactorRequerido: validation.DobleFactorRequerido);
        }

        var sistema = ToDictionaryObject(sistemaRow);
        var authToken = BuildParityJwtToken(sisuId, idSistema);

        return new LoginRepositoryResult(
            LoginOutcomeKind.Success,
            "OK",
            Usuario: user,
            Sistema: sistema,
            AuthToken: authToken,
            DobleFactorRequerido: validation.DobleFactorRequerido);
    }

    public async Task<SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);

        var sistemaRow = await GetSistemaParaUsuarioAsync(connection, sisuId, idSistema);
        if (sistemaRow is null)
        {
            return new SwitchSistemaRepositoryResult(LoginOutcomeKind.InvalidSystem, "Sistema no encontrado para el usuario");
        }

        var sistema = ToDictionaryObject(sistemaRow);
        var authToken = BuildParityJwtToken(sisuId, idSistema);

        return new SwitchSistemaRepositoryResult(LoginOutcomeKind.Success, "OK", Sistema: sistema, AuthToken: authToken);
    }

    private static Task<dynamic?> GetSistemaParaUsuarioAsync(System.Data.IDbConnection connection, long sisuId, int idSistema)
    {
        const string sistemaSql = @"
SELECT
    s.SIST_ID,
    s.SIST_NOMBRE
FROM AUGE_USUASISTEMA us
INNER JOIN AUGE_SISTEMA s ON s.SIST_ID = us.SIST_ID
WHERE us.USUA_ID = :sisuId
  AND us.SIST_ID = :idSistema
  AND us.USSI_ESTADO = 1
  AND s.SIST_ESTADO = 1";

        return connection.QueryFirstOrDefaultAsync(sistemaSql, new { sisuId, idSistema });
    }

    public async Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);

        // AS-IS parity with legacy auth/controller.js:
        // INSERT INTO AUGE_DEADTOKEN VALUES (SAUGE_DEADTOKEN.NEXTVAL, :token, :usuario, sysdate)
        const string sql = "INSERT INTO AUGE_DEADTOKEN VALUES (SAUGE_DEADTOKEN.NEXTVAL, :token, :sisuId, SYSDATE)";

        var rowsAffected = await connection.ExecuteAsync(
            new CommandDefinition(sql, new { token, sisuId }, cancellationToken: cancellationToken));

        return new { rowsAffected };
    }

    public async Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT
    SIST_ID,
    SIST_NOMBRE
FROM AUGE_SISTEMA
WHERE SIST_ESTADO = 1
ORDER BY SIST_NOMBRE";

        using var connection = await OpenConnectionAsync(cancellationToken);
        var rows = await connection.QueryAsync(sql);
        return rows.Select(ToDictionaryObject).ToList();
    }

    private async Task<System.Data.IDbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection();

        if (connection is DbConnection dbConnection)
        {
            await dbConnection.OpenAsync(cancellationToken);
        }
        else
        {
            connection.Open();
        }

        return connection;
    }

    private object ToDictionaryObject(dynamic row)
        => ToDictionary(row);

    private static Dictionary<string, object?> ToDictionary(dynamic row)
    {
        if (row is IDictionary<string, object> dictionary)
        {
            return dictionary.ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        }

        return ((object)row)
            .GetType()
            .GetProperties()
            .ToDictionary(prop => prop.Name, prop => prop.GetValue(row));
    }

    private static long ReadLong(Dictionary<string, object?> dictionary, string key)
    {
        if (!dictionary.TryGetValue(key, out var value) || value is null)
        {
            return 0;
        }

        // T3 verifier A1: Oracle NUMBER can reach Dapper as any numeric CLR type (decimal, short, byte,
        // double...). Any integral value is read; fractional, out-of-range or non-numeric values give 0,
        // which callers treat as "missing" (unknown user / not active).
        switch (value)
        {
            case long v:
                return v;
            case int v:
                return v;
            case string v:
                return long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        }

        if (value is not IConvertible convertible || convertible.GetTypeCode() is < TypeCode.SByte or > TypeCode.Decimal)
        {
            return 0;
        }

        decimal number;
        try
        {
            number = convertible.ToDecimal(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is OverflowException or FormatException or InvalidCastException)
        {
            return 0;
        }

        return number == decimal.Truncate(number) && number >= long.MinValue && number <= long.MaxValue ? (long)number : 0;
    }

    private string BuildParityJwtToken(long sisuId, int idSistema)
        => AuthJwt.Issue(AuthJwtSecret.Read(configuration), sisuId, idSistema, DateTimeOffset.UtcNow);
}
