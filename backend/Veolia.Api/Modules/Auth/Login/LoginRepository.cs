using Dapper;
using System.Globalization;
using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Seguridad;

namespace Veolia.Api.Modules.Auth.Login;

/// <summary>
/// Password check of every login path (validate-credentials, login, the superadmin mode) and the session data.
/// odd/tasks/politica-clave-parametrizable.md T2 (S4): the same check counts consecutive wrong passwords per user and locks
/// the account at the policy's IntentosBloqueo (<see cref="CuentaBloqueo"/>); <paramref name="politicaClave"/> gives that
/// limit (the default policy when absent; T3 (L9): the most lenient one, warned once (<paramref name="avisoPoliticaIlegible"/>),
/// when it cannot be read). Without the F9-T2 columns the login works
/// without lockout, warned once per process (<paramref name="avisoBloqueoFaltante"/>); T2b (L7): that state is remembered
/// (<paramref name="columnasBloqueoFaltantes"/>, process-wide under DI, per instance otherwise) so the failing SELECT is
/// not sent on every login.
/// </summary>
public class LoginRepository(
    IOracleConnectionFactory connectionFactory,
    IConfiguration configuration,
    IVerificadorClave verificador,
    IPoliticaClaveRepository? politicaClave,
    ILogger<LoginRepository> logger,
    OnceWarningLatch avisoBloqueoFaltante,
    ColumnasBloqueoFaltantes? columnasBloqueoFaltantes = null,
    OnceWarningLatch? avisoPoliticaIlegible = null) : ILoginRepository, ILoginMotivoRepository, ILoginDobleFactorRepository, ILoginModoSuperAdminRepository
{
    private static readonly OnceWarningLatch ProcesoAvisoBloqueoFaltante = new();
    private static readonly ColumnasBloqueoFaltantes ProcesoColumnasBloqueoFaltantes = new(TimeProvider.System);
    private static readonly OnceWarningLatch ProcesoAvisoPoliticaIlegible = new();

    private readonly ColumnasBloqueoFaltantes columnasBloqueo = columnasBloqueoFaltantes ?? new(TimeProvider.System);
    private readonly OnceWarningLatch avisoPolitica = avisoPoliticaIlegible ?? new();

    // T3 (L9): what a failed policy read means for the lockout count.
    private static readonly string PoliticaIlegibleMensaje =
        $"No se pudo leer la política de contraseñas: los intentos fallidos se cuentan con el límite más permisivo ({PoliticaClave.MasPermisiva.IntentosBloqueo} intentos) "
        + "mientras no se pueda leer. Este aviso se registra una sola vez por proceso.";

    // ORA-00904 "invalid identifier": the F9-T2 lockout columns have not been added yet.
    private const int InvalidIdentifierOraCode = 904;

    /// <summary>DI: bcrypt, the stored policy and the process-wide warning latch.</summary>
    public LoginRepository(IOracleConnectionFactory connectionFactory, IConfiguration configuration, IPoliticaClaveRepository politicaClave, ILogger<LoginRepository> logger)
        : this(connectionFactory, configuration, new BcryptVerificadorClave(), politicaClave, logger, ProcesoAvisoBloqueoFaltante, ProcesoColumnasBloqueoFaltantes,
            ProcesoAvisoPoliticaIlegible)
    {
    }

    public LoginRepository(IOracleConnectionFactory connectionFactory, IConfiguration configuration, IVerificadorClave verificador)
        : this(connectionFactory, configuration, verificador, null, NullLogger<LoginRepository>.Instance, ProcesoAvisoBloqueoFaltante)
    {
    }

    // superadmin-multisistema T1 (S4): the checks of LoginAsync without AUGE_USUASISTEMA; the caller decides the mode.
    public async Task<LoginRepositoryResult> ValidarUsuarioAsync(string correo, string pass, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var validation = await ValidateUserAsync(connection, correo, pass, cancellationToken);
        return validation.User is { } user
            ? new LoginRepositoryResult(LoginOutcomeKind.Success, "OK", Usuario: user,
                SisuIdIntento: validation.SisuIdIntento, DobleFactorRequerido: validation.DobleFactorRequerido)
            : new LoginRepositoryResult(LoginOutcomeKind.InvalidCredentials, InvalidCredentialsMessage,
                Motivo: validation.Motivo, SisuIdIntento: validation.SisuIdIntento, BloqueoAplicado: validation.BloqueoAplicado);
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
    /// <param name="BloqueoAplicado">politica-clave-parametrizable T2 (S4): this wrong password locked the account.</param>
    private sealed record UserValidation(Dictionary<string, object?>? User, LoginMotivoFallo? Motivo, long? SisuIdIntento, bool DobleFactorRequerido = true,
        bool BloqueoAplicado = false);

    // F4: inactive users are read too so the access log can tell "usuario inactivo" from "usuario inexistente"; they are
    // still rejected. The active row wins when an e-mail is duplicated, as with the former SISU_ESTADO = 1 filter.
    // doble-factor-por-usuario T2 (S6): the per-user second-factor flag is read with the same row; politica-clave-parametrizable
    // T2 (S4): so is the lockout state (UserBloqueoSql), and UserSql is the same read before F9-T2 (ORA-00904).
    private const string UserColumnasSql = @"
SELECT
    SISU_ID,
    SISU_NOMBRES AS SISU_NOMBRE,
    SISU_APELLIDOS AS SISU_APELLIDO,
    SISU_CORREO,
    SISU_PASS,
    SISU_ESTADO,
    SISU_DOBLEFACTOR";

    private const string UserFiltroSql = @"
FROM AUGE_SISUSUARIO
WHERE LOWER(SISU_CORREO) = LOWER(:correo)
ORDER BY CASE WHEN SISU_ESTADO = 1 THEN 0 ELSE 1 END";

    private const string UserBloqueoSql = UserColumnasSql + @",
    SISU_INTENTOS_FALLIDOS,
    SISU_BLOQUEADO" + UserFiltroSql;

    private const string UserSql = UserColumnasSql + UserFiltroSql;

    private async Task<UserValidation> ValidateUserAsync(System.Data.IDbConnection connection, string correo, string pass, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(correo))
        {
            VerificarFicticio(pass);
            return new(null, LoginMotivoFallo.UsuarioInexistente, null);
        }

        var user = await LeerUsuarioAsync(connection, correo, cancellationToken);
        var sisuId = user is null ? 0 : ReadLong(user, "SISU_ID");
        if (user is null || sisuId <= 0)
        {
            VerificarFicticio(pass);
            return new(null, LoginMotivoFallo.UsuarioInexistente, null);
        }

        // T2 (S4): lockout applies when the row carries its columns (F9-T2 applied); they never reach the login response.
        var conBloqueo = user.ContainsKey("SISU_BLOQUEADO");
        var bloqueada = conBloqueo && ReadLong(user, "SISU_BLOQUEADO") != 0;
        user.Remove("SISU_BLOQUEADO");
        user.Remove("SISU_INTENTOS_FALLIDOS");

        // Exactly one bcrypt check whatever the stored hash, the typed password or the lock look like.
        user.TryGetValue("SISU_PASS", out object? storedHashObj);
        var storedHash = storedHashObj as string;
        var hashUsable = !string.IsNullOrWhiteSpace(storedHash);
        var coincide = verificador.Verificar(pass ?? string.Empty, hashUsable ? storedHash! : HashFicticio);

        // T2 (S4): a locked account is refused whatever the password, and nothing is written.
        if (bloqueada)
        {
            return new(null, LoginMotivoFallo.CuentaBloqueada, sisuId);
        }

        if (!hashUsable || string.IsNullOrEmpty(pass) || !coincide)
        {
            if (!conBloqueo)
            {
                return new(null, LoginMotivoFallo.ClaveIncorrecta, sisuId);
            }

            // null: another attempt locked the account first.
            return await RegistrarFalloAsync(connection, sisuId, cancellationToken) is { } bloqueoAplicado
                ? new(null, LoginMotivoFallo.ClaveIncorrecta, sisuId, BloqueoAplicado: bloqueoAplicado)
                : new(null, LoginMotivoFallo.CuentaBloqueada, sisuId);
        }

        // T2 (S4): a correct password resets the consecutive failures; 0 rows means a concurrent failure locked it meanwhile.
        // T2b (L7): always run, whatever counter was read, so the lock is checked by what is stored when the reset commits.
        if (conBloqueo && await connection.ExecuteAsync(
                new CommandDefinition(CuentaBloqueo.ReiniciarSql, new { sisuId }, cancellationToken: cancellationToken)) == 0)
        {
            return new(null, LoginMotivoFallo.CuentaBloqueada, sisuId);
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

    // T2 (S4): the user row with its lockout state; before F9-T2 (ORA-00904) the same row without it, warned once per process.
    // T2b (L7): after an ORA-00904 the row is read without them until ColumnasBloqueoFaltantes.Reintento has passed.
    private async Task<Dictionary<string, object?>?> LeerUsuarioAsync(System.Data.IDbConnection connection, string correo, CancellationToken cancellationToken)
    {
        if (!columnasBloqueo.Faltan)
        {
            try
            {
                var conBloqueo = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(UserBloqueoSql, new { correo }, cancellationToken: cancellationToken));
                return conBloqueo is null ? null : ToDictionary(conBloqueo);
            }
            catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
            {
                columnasBloqueo.Registrar();
                if (avisoBloqueoFaltante.TryFire())
                {
                    logger.LogWarning(
                        "Faltan las columnas de bloqueo por intentos de AUGE_SISUSUARIO (ORA-00904): aplique el script Database/SeguridadAccesos/F9-T2-SISU_BLOQUEO.sql. Mientras tanto el login funciona sin bloqueo por intentos fallidos. Este aviso se registra una sola vez por proceso.");
                }
            }
        }

        var row = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(UserSql, new { correo }, cancellationToken: cancellationToken));
        return row is null ? null : ToDictionary(row);
    }

    /// <summary>
    /// T2 (S4): one wrong password, counted by <see cref="CuentaBloqueo.RegistrarFalloSql"/> and read back under its row
    /// lock. True when this attempt locked the account, false when it is still below the limit, null when another attempt
    /// had already locked it (nothing written).
    /// </summary>
    private async Task<bool?> RegistrarFalloAsync(System.Data.IDbConnection connection, long sisuId, CancellationToken cancellationToken)
    {
        var maximo = await LeerIntentosBloqueoAsync(cancellationToken);

        using var transaction = connection.BeginTransaction();
        var filas = await connection.ExecuteAsync(new CommandDefinition(CuentaBloqueo.RegistrarFalloSql, new { maximo, sisuId }, transaction, cancellationToken: cancellationToken));
        if (filas == 0)
        {
            return null;
        }

        var contador = await connection.QueryFirstOrDefaultAsync(new CommandDefinition(CuentaBloqueo.LeerContadorSql, new { sisuId }, transaction, cancellationToken: cancellationToken));
        transaction.Commit();
        return contador is not null && ReadLong(ToDictionary(contador), "SISU_BLOQUEADO") != 0;
    }

    // T2b (L7): a policy that cannot be read never turns a wrong password into an error, so the caller still answers the
    // usual 401 and logs the failed login. T3 (L9): it is counted against the most lenient limit (10), never earlier than
    // any configured policy, and warned once (PoliticaClaveLectura). A cancelled request propagates.
    private async Task<int> LeerIntentosBloqueoAsync(CancellationToken cancellationToken)
        => politicaClave is null
            ? PoliticaClave.PorDefecto.IntentosBloqueo
            : (await PoliticaClaveLectura.LeerOMasPermisivaAsync(politicaClave, logger, avisoPolitica, PoliticaIlegibleMensaje, cancellationToken)).IntentosBloqueo;

    public async Task<ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
        => (await ValidarCredencialesDobleFactorAsync(correo, pass, cancellationToken)).Validacion;

    public async Task<ValidacionDobleFactorResult> ValidarCredencialesDobleFactorAsync(string correo, string pass, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        var validation = await ValidateUserAsync(connection, correo, pass, cancellationToken);
        if (validation.User is null)
        {
            return new(new(null, validation.Motivo, validation.SisuIdIntento, BloqueoAplicado: validation.BloqueoAplicado), DobleFactorRequerido: true);
        }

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
                Motivo: validation.Motivo, SisuIdIntento: validation.SisuIdIntento, BloqueoAplicado: validation.BloqueoAplicado);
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
