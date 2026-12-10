using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Asignaciones;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Roles;
using Veolia.Api.Modules.Auth.Usuarios;
using Veolia.Api.Modules.Regulator.Aps;
using Veolia.Api.Modules.Regulator.Empresas;
using Veolia.Api.Modules.Regulator.Proyecciones;
using Veolia.Api.Modules.Regulator.Tarifas;
using Veolia.Api.Modules.Sui853.Configuracion;

namespace Veolia.Api.Tests;

public sealed class AuthApiSmokeFactory : WebApplicationFactory<Program>
{
    internal StubSui853ReadmodelsRepository Sui853Repository { get; } = new();
    internal StubUsuariosRepository UsuariosRepository { get; }
    internal StubMenuRepository MenuRepository { get; }
    internal StubAsignacionesRepository AsignacionesRepository { get; }
    internal StubApsRepository ApsRepository { get; } = new();
    internal StubSuperAdminRepository SuperAdminRepository { get; } = new();
    internal StubPoliticaClaveRepository PoliticaClaveRepository { get; } = new();
    internal StubLogAccesoRepository LogAccesoRepository { get; } = new();
    internal StubRolesRepository RolesRepository { get; } = new();

    /// <summary>F3 (odd/tasks/doble-factor.md T4): second-factor rows read by validate-credentials and the step routes.</summary>
    internal SegundoFactorRepositorioMemoria SegundoFactorRepository { get; } = new();

    /// <summary>F5: "{operation}:actor={sisuId}" for every audited change the stubs receive (the audit "quién").</summary>
    internal ConcurrentQueue<string> Actores { get; } = new();

    public AuthApiSmokeFactory()
    {
        UsuariosRepository = new StubUsuariosRepository(Actores);
        MenuRepository = new StubMenuRepository(Actores);
        AsignacionesRepository = new StubAsignacionesRepository(Actores);
    }

    /// <summary>Login e-mail the stub login repository maps to <see cref="TestJwt.SuperAdminSisuId"/>.</summary>
    internal const string SuperAdminCorreo = "superadmin@veolia.com";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Auth:JwtSecret", TestJwt.Secret);

        builder.ConfigureServices(services =>
        {
            var sqliteFactory = new SqliteOracleConnectionFactory();

            services.RemoveAll<ILoginRepository>();
            services.AddSingleton<ILoginRepository>(new StubLoginRepository(sqliteFactory));

            services.RemoveAll<IUsuariosRepository>();
            services.AddSingleton<IUsuariosRepository>(UsuariosRepository);

            services.RemoveAll<IMenuRepository>();
            services.AddSingleton<IMenuRepository>(MenuRepository);

            services.RemoveAll<ISuperAdminRepository>();
            services.AddSingleton<ISuperAdminRepository>(SuperAdminRepository);

            services.RemoveAll<IPoliticaClaveRepository>();
            services.AddSingleton<IPoliticaClaveRepository>(PoliticaClaveRepository);

            services.RemoveAll<ILogAccesoRepository>();
            services.AddSingleton<ILogAccesoRepository>(LogAccesoRepository);

            services.RemoveAll<IRolesRepository>();
            services.AddSingleton<IRolesRepository>(RolesRepository);

            services.RemoveAll<ISegundoFactorRepository>();
            services.AddSingleton<ISegundoFactorRepository>(SegundoFactorRepository);

            services.RemoveAll<IAsignacionesRepository>();
            services.AddSingleton<IAsignacionesRepository>(AsignacionesRepository);

            services.RemoveAll<IApsRepository>();
            services.AddSingleton<IApsRepository>(ApsRepository);
            services.RemoveAll<ApsContractMapper>();
            services.AddSingleton<ApsContractMapper>();

            services.RemoveAll<IEmpresasRepository>();
            services.AddSingleton<IEmpresasRepository>(new StubEmpresasRepository());

            services.RemoveAll<ITarifasRepository>();
            services.AddSingleton<ITarifasRepository>(new StubTarifasRepository());

            services.RemoveAll<IProyeccionRepository>();
            services.AddSingleton<IProyeccionRepository>(new StubProyeccionRepository());

            services.RemoveAll<ILineaTiempoRepository>();
            services.AddSingleton<ILineaTiempoRepository>(new StubLineaTiempoRepository());

            services.RemoveAll<ICrecimientoRepository>();
            services.AddSingleton<ICrecimientoRepository>(new StubCrecimientoRepository());

            services.RemoveAll<ICrecimientoDriveService>();
            services.AddSingleton<ICrecimientoDriveService>(new StubCrecimientoDriveService());

            services.RemoveAll<ISubcontProyRepository>();
            services.AddSingleton<ISubcontProyRepository>(new StubSubcontProyRepository());

            services.RemoveAll<IEjecucionProyeccionRepository>();
            services.AddSingleton<IEjecucionProyeccionRepository>(new StubEjecucionProyeccionRepository());

            services.RemoveAll<IOracleConnectionFactory>();
            services.AddSingleton<IOracleConnectionFactory>(sqliteFactory);

            services.RemoveAll<ISui853ReadmodelsRepository>();
            services.AddSingleton<ISui853ReadmodelsRepository>(Sui853Repository);
            services.RemoveAll<Sui853ContractMapper>();
            services.AddSingleton<Sui853ContractMapper>();
        });
    }
}

internal sealed class SqliteOracleConnectionFactory : IOracleConnectionFactory
{
    private readonly string connectionString;

    public SqliteOracleConnectionFactory()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"veolia-auth-smoke-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={dbPath}";

        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        // Mirrors the legacy AUGE_DEADTOKEN column queried by AuthJwtParityMiddleware.
        command.CommandText = "CREATE TABLE IF NOT EXISTS AUGE_DEADTOKEN (DTKN_TOKEN TEXT);";
        command.ExecuteNonQuery();
    }

    public IDbConnection CreateConnection() => new SqliteConnection(connectionString);
}

internal sealed class StubLoginRepository : ILoginRepository, ILoginMotivoRepository
{
    private readonly IOracleConnectionFactory connectionFactory;

    public StubLoginRepository(IOracleConnectionFactory connectionFactory)
    {
        this.connectionFactory = connectionFactory;
    }

    public Task<IReadOnlyList<object>?> ValidateCredentialsAsync(string correo, string pass, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<object>?>([
            new Dictionary<string, object> { ["SIST_ID"] = 10, ["SIST_NOMBRE"] = "Operaciones" }
        ]);

    // T4 (doble-factor): validate-credentials must say who passed so the second-factor step is bound to that user.
    public async Task<Veolia.Api.Modules.Auth.ValidacionCredencialesResult> ValidarCredencialesAsync(string correo, string pass, CancellationToken cancellationToken)
        => new(await ValidateCredentialsAsync(correo, pass, cancellationToken), null, SisuIdDe(correo), correo);

    internal static long SisuIdDe(string correo)
        => string.Equals(correo, AuthApiSmokeFactory.SuperAdminCorreo, StringComparison.OrdinalIgnoreCase) ? TestJwt.SuperAdminSisuId : TestJwt.AdminSisuId;

    public Task<IReadOnlyList<object>> GetSistemasByCorreoAsync(string correo, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object> { ["SIST_ID"] = 10, ["SIST_NOMBRE"] = "Operaciones" }
        ]);

    public Task<object?> LoginAsync(string correo, string pass, int idSistema, CancellationToken cancellationToken)
        => Task.FromResult<object?>(new Veolia.Api.Modules.Auth.LoginRepositoryResult(
            Veolia.Api.Modules.Auth.LoginOutcomeKind.Success,
            "OK",
            // Same shape as LoginRepository (Dictionary<string, object?>) so the controller can enrich it.
            new Dictionary<string, object?>
            {
                ["SISU_ID"] = SisuIdDe(correo),
                ["SISU_NOMBRE"] = "Ada",
                ["SISU_APELLIDO"] = "Lovelace",
                ["SISU_CORREO"] = correo
            },
            new Dictionary<string, object>
            {
                ["SIST_ID"] = idSistema,
                ["SIST_NOMBRE"] = "Operaciones"
            },
            "header.payload.signature"));

    public Task<Veolia.Api.Modules.Auth.SwitchSistemaRepositoryResult> SwitchSistemaAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
        => Task.FromResult(idSistema == 999
            ? new Veolia.Api.Modules.Auth.SwitchSistemaRepositoryResult(Veolia.Api.Modules.Auth.LoginOutcomeKind.InvalidSystem, "Sistema no encontrado para el usuario")
            : new Veolia.Api.Modules.Auth.SwitchSistemaRepositoryResult(
                Veolia.Api.Modules.Auth.LoginOutcomeKind.Success,
                "OK",
                new Dictionary<string, object>
                {
                    ["SIST_ID"] = idSistema,
                    ["SIST_NOMBRE"] = "Operaciones"
                },
                "header.payload.signature"));

    public async Task<object?> LogoutAsync(long sisuId, string token, CancellationToken cancellationToken)
    {
        using var connection = connectionFactory.CreateConnection();
        if (connection is DbConnection dbConnection)
        {
            await dbConnection.OpenAsync(cancellationToken);
        }
        else
        {
            connection.Open();
        }

        const string sql = "INSERT INTO AUGE_DEADTOKEN (DTKN_TOKEN) VALUES (:token);";
        var rowsAffected = await connection.ExecuteAsync(new CommandDefinition(sql, new { token }, cancellationToken: cancellationToken));
        return new { rowsAffected };
    }

    public Task<IReadOnlyList<object>> AllSistemasAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object> { ["SIST_ID"] = 10, ["SIST_NOMBRE"] = "Operaciones" }
        ]);
}

/// <summary>
/// Records every call as "Method:arg" so authorization tests can prove a rejected request
/// never reached the repository. <see cref="StoredHashes"/> plays the SISU_PASS column: a
/// password is only stored (bcrypt, low work factor) when the repository is reached.
/// </summary>
internal sealed class StubUsuariosRepository(ConcurrentQueue<string>? actores = null) : IUsuariosRepository
{
    private readonly ConcurrentQueue<string> actores = actores ?? new();

    /// <summary>T4b: value the controller passed on the last list request.</summary>
    internal bool? UltimoMarcarProtegidos { get; private set; }

    /// <summary>
    /// T4b (L17) as amended by superadmin-multisistema T2 (S3): emulates the repositories' in-transaction rule — the
    /// users-screen writes refuse a superadmin target whoever the caller is.
    /// </summary>
    internal static void ExigirPermiso(long objetivo)
    {
        if (StubSuperAdminRepository.EsSuperAdmin(objetivo))
        {
            throw new SuperAdminProtegidoException();
        }
    }

    internal ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>SISU_PASS by SISU_ID (registered users are keyed by e-mail in <see cref="RegisteredHashes"/>).</summary>
    internal ConcurrentDictionary<long, string> StoredHashes { get; } = new();

    internal ConcurrentDictionary<string, string> RegisteredHashes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Clear password the controller asked to store on the last reset of each user.</summary>
    internal ConcurrentDictionary<long, string> ResetPasswords { get; } = new();

    private static string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, workFactor: 4);

    public Task<(int Status, string Response, string Msg)> SetChangePassAsync(long sisuId, string oldPass, string newPass, string confirmPass, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"SetChangePass:{sisuId}");
        StoredHashes[sisuId] = Hash(newPass);
        return Task.FromResult((200, "OK", "Contraseña actualizada"));
    }

    // odd/tasks/politica-clave-parametrizable.md T3 (S6): forced change at login (claims the token, then stores).
    public Task<CambioClaveObligatorioResultado> CambiarClaveObligatoriaAsync(long sisuId, string newPass, Func<bool> reclamarCambio, Action alConfirmar,
        CancellationToken cancellationToken)
    {
        Calls.Enqueue($"CambiarClaveObligatoria:{sisuId}");
        if (!reclamarCambio())
        {
            return Task.FromResult(CambioClaveObligatorioResultado.CambioNoVigente);
        }

        alConfirmar();
        StoredHashes[sisuId] = Hash(newPass);
        return Task.FromResult(CambioClaveObligatorioResultado.Cambiada);
    }

    public Task<IReadOnlyList<object>> GetAllUsersAsync(bool marcarProtegidos, CancellationToken cancellationToken)
    {
        Calls.Enqueue("GetAllUsers");
        UltimoMarcarProtegidos = marcarProtegidos;
        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["SISU_ID"] = 101,
                ["SISU_NOMBRE"] = "Ada",
                ["SISU_APELLIDO"] = "Lovelace",
                ["SISU_CORREO"] = "ada@veolia.com",
                ["SISU_ESTADO"] = 1
            }
        ]);
    }

    public Task<Veolia.Api.Modules.Auth.UserMutationRepositoryResult> RegistroAsync(string nombre, string apellido, string correo, string password, int estado, long actorSisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"Registro:{correo}");
        actores.Enqueue($"Registro:actor={actorSisuId}");
        if (correo.Contains("duplicate", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new Veolia.Api.Modules.Auth.UserMutationRepositoryResult(true, null, "El correo ya se encuentra registrado"));
        }

        RegisteredHashes[correo] = Hash(password);
        return Task.FromResult(new Veolia.Api.Modules.Auth.UserMutationRepositoryResult(false, new { rowsAffected = 1 }));
    }

    public Task<Veolia.Api.Modules.Auth.UserMutationRepositoryResult> UpdateUsuarioAsync(long id, string nombre, string apellido, string correo, int estado, long actorSisuId, CancellationToken cancellationToken)
    {
        ExigirPermiso(id);
        Calls.Enqueue($"UpdateUsuario:{id}");
        actores.Enqueue($"UpdateUsuario:actor={actorSisuId}");
        // F6 RF-F6-5: the superadmin test user is the only active superadmin.
        if (id == TestJwt.SuperAdminSisuId && estado != 1)
        {
            return Task.FromResult(new Veolia.Api.Modules.Auth.UserMutationRepositoryResult(false, null, IsUltimoSuperAdmin: true));
        }

        return Task.FromResult(correo.Contains("duplicate", StringComparison.OrdinalIgnoreCase)
            ? new Veolia.Api.Modules.Auth.UserMutationRepositoryResult(true, null, "El correo ya se encuentra registrado")
            : new Veolia.Api.Modules.Auth.UserMutationRepositoryResult(false, new { rowsAffected = 1 }));
    }

    public Task<IReadOnlyList<object>> GetUserByIdAsync(long id, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"GetUserById:{id}");
        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object> { ["SISU_ID"] = id, ["SISU_CORREO"] = "ada@veolia.com" }
        ]);
    }

    public Task ResetPassAsync(long id, string newPass, long actorSisuId, CancellationToken cancellationToken)
    {
        ExigirPermiso(id);
        Calls.Enqueue($"ResetPass:{id}");
        actores.Enqueue($"ResetPass:actor={actorSisuId}");
        ResetPasswords[id] = newPass;
        StoredHashes[id] = Hash(newPass);
        return Task.CompletedTask;
    }
}

/// <summary>
/// AUGE_POLITICACLAVE as the API sees it: starts with the defaults (15 characters, 3 numbers, 3 specials, 3 attempts)
/// and records every call so tests can prove a rejected update never reached it.
/// </summary>
internal sealed class StubPoliticaClaveRepository : IPoliticaClaveRepository
{
    private PoliticaClave politica = PoliticaClave.PorDefecto;

    internal ConcurrentQueue<string> Calls { get; } = new();

    internal PoliticaClave Politica
    {
        get => Volatile.Read(ref politica);
        set => Volatile.Write(ref politica, value);
    }

    public Task<PoliticaClave> GetAsync(CancellationToken cancellationToken)
    {
        Calls.Enqueue("Get");
        return Task.FromResult(Politica);
    }

    public Task<PoliticaClaveCambio> UpdateAsync(PoliticaClave nueva, long sisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"Update:{sisuId}:{nueva.LongitudMinima}:{nueva.MinimoNumeros}:{nueva.MinimoEspeciales}:{nueva.IntentosBloqueo}");
        var anterior = Politica;
        Politica = nueva;
        return Task.FromResult(new PoliticaClaveCambio(anterior, nueva, sisuId));
    }
}

/// <summary>
/// AUGE_LOGACCESO as the API sees it (F4): keeps every inserted event, records every query/export
/// call with its filter so authorization tests can prove a rejected request never reached it, and
/// answers queries with <see cref="Filas"/>.
/// </summary>
internal sealed class StubLogAccesoRepository : ILogAccesoRepository
{
    internal ConcurrentQueue<RegistroAcceso> Registros { get; } = new();

    internal ConcurrentQueue<string> Calls { get; } = new();

    internal ConcurrentQueue<(LogAccesoFiltro Filtro, int Pagina, int Tamano)> Consultas { get; } = new();

    internal ConcurrentQueue<(LogAccesoFiltro Filtro, int MaxFilas)> Exportaciones { get; } = new();

    internal IReadOnlyList<LogAccesoFila> Filas { get; set; } =
    [
        new LogAccesoFila(2, new DateTime(2026, 11, 20, 9, 30, 5), LogAccesoEventos.Login, LogAccesoResultados.Fallido,
            LogAccesoMotivos.ClaveIncorrecta, 202, "=HYPERLINK(\"x\")", false, 1, "10.0.0.7", "Mozilla/5.0; \"test\""),
        new LogAccesoFila(1, new DateTime(2026, 11, 20, 9, 0, 0), LogAccesoEventos.Login, LogAccesoResultados.Exitoso,
            null, 303, "superadmin@veolia.com", true, 1, "10.0.0.8", "Firefox")
    ];

    internal long Total { get; set; } = 42;

    internal ConcurrentQueue<LogAccesoFiltro> Resumenes { get; } = new();

    internal LogAccesoResumen Resumen { get; set; } = new(42, 30, 9, 1, 12, 7);

    public Task InsertarAsync(RegistroAcceso registro, CancellationToken cancellationToken)
    {
        Registros.Enqueue(registro);
        return Task.CompletedTask;
    }

    public Task<LogAccesoPagina> ConsultarAsync(LogAccesoFiltro filtro, int pagina, int tamanoPagina, CancellationToken cancellationToken)
    {
        Calls.Enqueue("Consultar");
        Consultas.Enqueue((filtro, pagina, tamanoPagina));
        return Task.FromResult(new LogAccesoPagina(Filas, Total));
    }

    public Task<IReadOnlyList<LogAccesoFila>> ExportarAsync(LogAccesoFiltro filtro, int maxFilas, CancellationToken cancellationToken)
    {
        Calls.Enqueue("Exportar");
        Exportaciones.Enqueue((filtro, maxFilas));
        return Task.FromResult(Filas);
    }

    public Task<LogAccesoResumen> ResumirAsync(LogAccesoFiltro filtro, CancellationToken cancellationToken)
    {
        Calls.Enqueue("Resumir");
        Resumenes.Enqueue(filtro);
        return Task.FromResult(Resumen);
    }
}

internal sealed class StubMenuRepository(ConcurrentQueue<string>? actores = null) : IMenuRepository
{
    private readonly ConcurrentQueue<string> actores = actores ?? new();

    internal ConcurrentQueue<string> Calls { get; } = new();

    // Menu permissions as stored in AUGE_USUAMENU: the admin test user holds menu 204
    // "Usuarios" of system 1 (VEO-Regulator); the non-admin user only regular options.
    public Task<IReadOnlyList<long>> GetUserMenuAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"GetUserMenu:{sisuId}:{idSistema}");
        return Task.FromResult<IReadOnlyList<long>>(sisuId is TestJwt.AdminSisuId or TestJwt.AdminSuperAdminSisuId or TestJwt.InactiveSuperAdminSisuId && idSistema == 1
            ? [100, 204]
            : [11, 22]);
    }

    public Task<IReadOnlyList<object>> GetGeneralMenuTreeAsync(long sisuId, int idSistema, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"GetGeneralMenuTree:{sisuId}:{idSistema}");
        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object> { ["id"] = idSistema * 100, ["label"] = $"Menu sistema {idSistema}" }
        ]);
    }

    public Task<IReadOnlyList<long>> GetMenuByUserAsync(int idSistema, long sisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"GetMenuByUser:{sisuId}:{idSistema}");
        return Task.FromResult<IReadOnlyList<long>>([11, 22]);
    }

    public Task<IReadOnlyList<long>> GetMenuUserOptionsAsync(long id, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"GetMenuUserOptions:{id}");
        return Task.FromResult<IReadOnlyList<long>>([11, 22]);
    }

    // roles-prevalecen S5: stands for a target user with an active role (the repository refuses every system then).
    internal const int SistemaConRol = 9;

    // superadmin-multisistema S5: menu assignment on a superadmin target is allowed (no L17 emulation).
    public Task<UptUserMenuResultado> UptUserMenuAsync(long id, IReadOnlyList<long> options, int sistema, long actorSisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"UptUserMenu:{id}");
        actores.Enqueue($"UptUserMenu:actor={actorSisuId}");
        return Task.FromResult(sistema == SistemaConRol ? new UptUserMenuResultado(0, RolPrevalece: true) : new UptUserMenuResultado(2, RolPrevalece: false));
    }

    public Task<IReadOnlyList<object>> GetMenuCatalogAsync(CancellationToken cancellationToken)
    {
        Calls.Enqueue("GetMenuCatalog");
        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object> { ["MENU_ID"] = 11, ["MENU_NOMBRE"] = "Dashboard" }
        ]);
    }
}

/// <summary>
/// SISU_SUPERADMIN flag as stored in AUGE_SISUSUARIO: only the superadmin test user has it.
/// That user holds no menu 204, and the admin test user (menu 204) has no flag.
/// </summary>
internal sealed class StubSuperAdminRepository : ISuperAdminRepository
{
    internal ConcurrentQueue<string> Calls { get; } = new();

    public Task<bool> IsSuperAdminAsync(long sisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"IsSuperAdmin:{sisuId}");
        return Task.FromResult(EsSuperAdmin(sisuId));
    }

    /// <summary>Active superadmin (SISU_SUPERADMIN = 1 and SISU_ESTADO = 1).</summary>
    internal static bool EsSuperAdmin(long sisuId) => sisuId is TestJwt.SuperAdminSisuId or TestJwt.AdminSuperAdminSisuId;
}

/// <summary>
/// F1 roles (odd/tasks/roles.md T3) as the API sees them. Records every call as "Method:args:actor" so authorization
/// tests can prove a rejected request never reached it. Fixed ids drive the outcomes: rol 404 does not exist, rol 8 is
/// already in the requested state (or already assigned / not assigned), rol 9 is deactivated, rol 5 is assigned to 3
/// users, sisuId 404 does not exist; the name "Analistas" (any case) is taken by rol 1 and menu item 999 does not exist.
/// Assign/remove emulate the in-transaction superadmin rule (T4b, L17).
/// </summary>
internal sealed class StubRolesRepository : IRolesRepository
{
    internal const long NoExiste = 404;
    internal const long SinCambio = 8;
    internal const long Inactivo = 9;
    internal const long EnUso = 5;

    internal ConcurrentQueue<string> Calls { get; } = new();

    private static readonly DateTime Creado = new(2026, 11, 27, 9, 15, 0);

    private static RolResumen Resumen(long id) => new(id, id == 1 ? "Analistas" : $"Rol {id}", id == 1 ? "Consulta SUI" : null, id != Inactivo,
        id == EnUso ? 3 : 1, 2, Creado, Creado, id == Inactivo ? Creado : null);

    private static bool Duplicado(string nombre, long? rolId) => string.Equals(nombre, "Analistas", StringComparison.OrdinalIgnoreCase) && rolId != 1;

    private static string Items(IReadOnlyList<long>? items) => items is null ? "null" : string.Join(",", items);

    public Task<IReadOnlyList<RolResumen>> ListarAsync(CancellationToken cancellationToken)
    {
        Calls.Enqueue("Listar");
        return Task.FromResult<IReadOnlyList<RolResumen>>([Resumen(1), Resumen(Inactivo)]);
    }

    public Task<RolDetalle?> ObtenerAsync(long rolId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"Obtener:{rolId}");
        return Task.FromResult(rolId == NoExiste ? null : new RolDetalle(Resumen(rolId), [100, 201]));
    }

    public Task<RolCambio> CrearAsync(RolDatos datos, long actorSisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"Crear:{datos.Nombre}|{datos.Descripcion ?? "null"}|{Items(datos.Items)}:{actorSisuId}");
        if (Duplicado(datos.Nombre, null))
        {
            return Task.FromResult(new RolCambio(RolResultado.NombreDuplicado));
        }

        return Task.FromResult(datos.Items?.Contains(999) == true
            ? new RolCambio(RolResultado.ItemsInexistentes, ItemsInexistentes: [999])
            : new RolCambio(RolResultado.Aplicado, RolId: 7));
    }

    public Task<RolCambio> EditarAsync(long rolId, RolDatos datos, long actorSisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"Editar:{rolId}:{datos.Nombre}|{datos.Descripcion ?? "null"}|{Items(datos.Items)}:{actorSisuId}");
        return Task.FromResult(new RolCambio(rolId switch
        {
            NoExiste => RolResultado.NoEncontrado,
            SinCambio => RolResultado.SinCambio,
            _ when Duplicado(datos.Nombre, rolId) => RolResultado.NombreDuplicado,
            _ => RolResultado.Aplicado
        }, RolId: rolId));
    }

    public Task<RolCambio> CambiarEstadoAsync(long rolId, bool activo, long actorSisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"CambiarEstado:{rolId}:{activo}:{actorSisuId}");
        return Task.FromResult(new RolCambio(rolId switch
        {
            NoExiste => RolResultado.NoEncontrado,
            SinCambio => RolResultado.SinCambio,
            _ => RolResultado.Aplicado
        }, RolId: rolId));
    }

    public Task<RolCambio> EliminarAsync(long rolId, long actorSisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"Eliminar:{rolId}:{actorSisuId}");
        return Task.FromResult(rolId switch
        {
            NoExiste => new RolCambio(RolResultado.NoEncontrado),
            EnUso => new RolCambio(RolResultado.EnUso, RolId: rolId, UsuariosAsignados: 3),
            _ => new RolCambio(RolResultado.Aplicado, RolId: rolId)
        });
    }

    public Task<IReadOnlyList<RolDeUsuario>?> RolesDeUsuarioAsync(long sisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"RolesDeUsuario:{sisuId}");
        return Task.FromResult<IReadOnlyList<RolDeUsuario>?>(sisuId == NoExiste
            ? null
            : [new RolDeUsuario(1, "Analistas", "Consulta SUI", true, [100, 201], [1]), new RolDeUsuario(Inactivo, "Rol 9", null, false, [], [])]);
    }

    // T3b: the chips of the Usuarios screen in one call; users without roles are omitted.
    public Task<IReadOnlyList<UsuarioConRoles>> RolesPorUsuarioAsync(CancellationToken cancellationToken)
    {
        Calls.Enqueue("RolesPorUsuario");
        return Task.FromResult<IReadOnlyList<UsuarioConRoles>>([
            new UsuarioConRoles(1, [new RolChip(1, "Analistas", true), new RolChip(Inactivo, "Rol 9", false)]),
            new UsuarioConRoles(44, [new RolChip(1, "Analistas", true)])
        ]);
    }

    public Task<RolCambio> AsignarAsync(long sisuId, long rolId, long actorSisuId, CancellationToken cancellationToken)
        => CambiarAsignacion("Asignar", sisuId, rolId, actorSisuId, asignar: true);

    public Task<RolCambio> RetirarAsync(long sisuId, long rolId, long actorSisuId, CancellationToken cancellationToken)
        => CambiarAsignacion("Retirar", sisuId, rolId, actorSisuId, asignar: false);

    // superadmin-multisistema S5: role assignment on a superadmin target is allowed (no L17 emulation).
    private Task<RolCambio> CambiarAsignacion(string operacion, long sisuId, long rolId, long actorSisuId, bool asignar)
    {
        Calls.Enqueue($"{operacion}:{sisuId}:{rolId}:{actorSisuId}");
        return Task.FromResult(new RolCambio((sisuId, rolId) switch
        {
            (NoExiste, _) => RolResultado.UsuarioNoEncontrado,
            (_, NoExiste) => RolResultado.NoEncontrado,
            (_, SinCambio) => RolResultado.SinCambio,
            (_, Inactivo) when asignar => RolResultado.RolInactivo,
            _ => RolResultado.Aplicado
        }, RolId: rolId));
    }
}

internal sealed class StubAsignacionesRepository(ConcurrentQueue<string>? actores = null) : IAsignacionesRepository
{
    private readonly ConcurrentQueue<string> actores = actores ?? new();

    internal ConcurrentQueue<string> Calls { get; } = new();

    public Task<(IReadOnlyList<object> Asignadas, IReadOnlyList<object> SinAsignar)> GetApsAsignadasAsync(long id, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"GetApsAsignadas:{id}");
        if (id == 500)
        {
            throw new InvalidOperationException("Simulated getApsAsignadas failure");
        }

        return Task.FromResult<(IReadOnlyList<object>, IReadOnlyList<object>)>((
            [new Dictionary<string, object> { ["APSA_ID"] = 1, ["APSA_NOMAPS"] = "APS Norte" }],
            [new Dictionary<string, object> { ["APSA_ID"] = 2, ["APSA_NOMAPS"] = "APS Sur" }]
        ));
    }

    public Task<object?> SetApsxUsuarioAsync(long id, IReadOnlyList<long> outAps, IReadOnlyList<long> inAps, long actorSisuId, CancellationToken cancellationToken)
    {
        StubUsuariosRepository.ExigirPermiso(id);
        Calls.Enqueue($"SetApsxUsuario:{id}");
        actores.Enqueue($"SetApsxUsuario:actor={actorSisuId}");
        if (id == 500)
        {
            throw new InvalidOperationException("Simulated setApsxUsuario failure");
        }

        return Task.FromResult<object?>(null);
    }

    public Task<(long SisuId, IReadOnlyList<object> Asignados, IReadOnlyList<object> SinAsignar)> GetSistemasPorUsuarioAsync(string correo, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"GetSistemasPorUsuario:{correo}");
        return Task.FromResult<(long, IReadOnlyList<object>, IReadOnlyList<object>)>((
            1,
            [new Dictionary<string, object> { ["SIST_ID"] = 10, ["SIST_NOMBRE"] = "Operaciones" }],
            [new Dictionary<string, object> { ["SIST_ID"] = 20, ["SIST_NOMBRE"] = "Finanzas" }]
        ));
    }

    // superadmin-multisistema S5: system assignment on a superadmin target is allowed (no L17 emulation).
    public Task<string> AsignarSistemaAsync(long sisuId, IReadOnlyList<long> asignados, IReadOnlyList<long> noAsignados, long actorSisuId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"AsignarSistema:{sisuId}");
        actores.Enqueue($"AsignarSistema:actor={actorSisuId}");
        return Task.FromResult("Sistemas actualizados");
    }
}

internal sealed class StubApsRepository : IApsRepository
{
    internal ConcurrentQueue<string> Calls { get; } = new();

    private static readonly IReadOnlyList<object> ApsCatalog =
    [
        new Dictionary<string, object>
        {
            ["APSA_ID"] = 1,
            ["APSA_NOMAPS"] = "APS Norte",
            ["APSA_RESOLUCION"] = 100,
            ["APSA_PROPIO"] = 1,
            ["APSA_SOLORELL"] = 0,
            ["APSA_ESTADO"] = 1,
            ["APSA_VIAT"] = 0,
            ["APSA_IDSUI"] = "123"
        },
        new Dictionary<string, object>
        {
            ["APSA_ID"] = 2,
            ["APSA_NOMAPS"] = "APS Sur",
            ["APSA_RESOLUCION"] = 200,
            ["APSA_PROPIO"] = 0,
            ["APSA_SOLORELL"] = 1,
            ["APSA_ESTADO"] = 1,
            ["APSA_VIAT"] = 1,
            ["APSA_IDSUI"] = "456"
        }
    ];

    public Task<IReadOnlyList<object>> ConsultaGeneralAsync(CancellationToken cancellationToken)
        => Task.FromResult(ApsCatalog);

    public Task<IReadOnlyList<object>> ConsultaApsAsync(long apsId, CancellationToken cancellationToken)
    {
        if (apsId <= 0 || apsId == 500)
        {
            throw new InvalidOperationException("Simulated consultaaps failure");
        }

        if (apsId == 9999)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        var row = ApsCatalog
            .Cast<Dictionary<string, object>>()
            .FirstOrDefault(item => Convert.ToInt64(item["APSA_ID"]) == apsId);

        return Task.FromResult<IReadOnlyList<object>>(row is null ? [] : [row]);
    }

    public Task<object?> CrearAsync(string nombre, string? idsui, int? resolucion, int propio, int relleno, int estado, int iat, long usuario, CancellationToken cancellationToken)
    {
        if (string.Equals(nombre, "__SQL_ERROR__", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Simulated crear failure");
        }

        return Task.FromResult<object?>(new { rowsAffected = 1 });
    }

    public Task<object?> EditarAsync(long id, string nombre, string? idsui, int? resolucion, int propio, int relleno, int estado, int iat, CancellationToken cancellationToken)
    {
        if (id <= 0 || id == 5000)
        {
            throw new InvalidOperationException("Simulated editar failure");
        }

        if (id == 4040)
        {
            return Task.FromResult<object?>(new { rowsAffected = 0 });
        }

        return Task.FromResult<object?>(new { rowsAffected = 1 });
    }

    public Task<IReadOnlyList<object>> GetApsByUsuarioAsync(long sisuId, CancellationToken cancellationToken)
    {
        if (sisuId == 500)
        {
            throw new InvalidOperationException("Simulated get aps failure");
        }

        if (sisuId == 404)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["APSA_ID"] = 1,
                ["APSA_NOMAPS"] = "APS Norte"
            }
        ]);
    }

    public Task<IReadOnlyList<object>> GetUsuarioPorApsAsync(long apsId, CancellationToken cancellationToken)
    {
        Calls.Enqueue($"GetUsuarioPorAps:{apsId}");
        if (apsId <= 0 || apsId == 500)
        {
            throw new InvalidOperationException("Simulated get usuario por aps failure");
        }

        if (apsId == 404)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["SISU_ID"] = 1,
                ["SISU_CORREO"] = "admin@veolia.com"
            }
        ]);
    }

    public Task<object?> EliminarAsync(long id, CancellationToken cancellationToken)
    {
        if (id <= 0 || id == 5000)
        {
            throw new InvalidOperationException("Simulated eliminar aps failure");
        }

        return Task.FromResult<object?>(new { rowsAffected = 1 });
    }
}

internal sealed class StubProyeccionRepository : IProyeccionRepository
{
    public Task<IReadOnlyList<ProyeccionListItem>> ConsultaAsync(long apsaId, CancellationToken cancellationToken)
    {
        if (apsaId == 9999) return Task.FromResult<IReadOnlyList<ProyeccionListItem>>([]);
        return Task.FromResult<IReadOnlyList<ProyeccionListItem>>([
            new ProyeccionListItem { ProyId = 1, ApsaId = apsaId, ProyNombre = "Proyección Test", ProyAnnoDes = 2025, ProyMesDes = 1, ProyAnnoHas = 2026, ProyMesHas = 12 }
        ]);
    }

    public Task<IReadOnlyList<ProyeccionListItem>> ConsultaGeneralAsync(long sisuId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ProyeccionListItem>>([
            new ProyeccionListItem { ProyId = 1, ApsaId = 1, ProyNombre = "Proyección General", ProyAnnoDes = 2025, ProyMesDes = 1, ProyAnnoHas = 2026, ProyMesHas = 12 }
        ]);

    public Task<ProyeccionDetail?> ConsultaProyAsync(long proyId, CancellationToken cancellationToken)
    {
        if (proyId == 4040) return Task.FromResult<ProyeccionDetail?>(null);
        return Task.FromResult<ProyeccionDetail?>(new ProyeccionDetail { ProyId = proyId, ApsaId = 1, ProyNombre = "Detalle", ProyAnnoDes = 2025, ProyMesDes = 1, ProyAnnoHas = 2026, ProyMesHas = 12 });
    }

    public Task<MutationResponse> CrearAsync(ProyeccionCreateRequest request, long usuarioId, CancellationToken cancellationToken)
    {
        if (request.ProyNombre == "__SQL_ERROR__") throw new InvalidOperationException("Simulated crear proyeccion failure");
        return Task.FromResult(new MutationResponse { Success = true, Message = "Proyección creada", Id = 1 });
    }

    public Task<MutationResponse> EditarAsync(long proyId, ProyeccionUpdateRequest request, CancellationToken cancellationToken)
    {
        if (proyId == 5000) throw new InvalidOperationException("Simulated editar proyeccion failure");
        return Task.FromResult(new MutationResponse { Success = true, Message = "Proyección actualizada", Id = proyId });
    }

    public Task<MutationResponse> EliminarAsync(long proyId, CancellationToken cancellationToken)
    {
        if (proyId == 5000) throw new InvalidOperationException("Simulated eliminar proyeccion failure");
        return Task.FromResult(new MutationResponse { Success = true, Message = "Proyección eliminada", Id = proyId });
    }

    public Task<IReadOnlyList<object>> UltimasTarifasAsync(long apsaId, CancellationToken cancellationToken)
    {
        if (apsaId == 9999) return Task.FromResult<IReadOnlyList<object>>([]);
        return Task.FromResult<IReadOnlyList<object>>([new { anno = 2025, mes = 4 }]);
    }
}

internal sealed class StubLineaTiempoRepository : ILineaTiempoRepository
{
    public Task<IReadOnlyList<LineaTiempoRow>> GetByProyeccionAsync(long proyId, CancellationToken cancellationToken)
    {
        if (proyId == 9999) return Task.FromResult<IReadOnlyList<LineaTiempoRow>>([]);
        return Task.FromResult<IReadOnlyList<LineaTiempoRow>>([
            new LineaTiempoRow { ProyId = proyId, ApsaId = 1, Anno = 2025, Mes = 1, Deltipc = 5.2m, Deltipcc = 4.8m }
        ]);
    }

    public Task<MutationResponse> UpsertAsync(LineaTiempoUpsertRequest request, long usuarioId, CancellationToken cancellationToken)
        => Task.FromResult(new MutationResponse { Success = true, Message = "Línea de tiempo guardada", Id = request.ProyId });
}

internal sealed class StubCrecimientoDriveService : ICrecimientoDriveService
{
    public Task<IReadOnlyList<CrecimientoDriveTabResponse>> CargarDesdeDriveAsync(long apsaId, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<CrecimientoDriveTabResponse>>([]);
}

internal sealed class StubCrecimientoRepository : ICrecimientoRepository
{
    public Task<CrecimientoDriveConfig?> GetDriveConfigAsync(long apsaId, CancellationToken cancellationToken)
        => Task.FromResult<CrecimientoDriveConfig?>(null);

    public Task<CrecimientoPayload> ConsultarAsync(long proyId, CancellationToken cancellationToken)
        => Task.FromResult(new CrecimientoPayload { Usuarios = [], Propia = [], Terceros = [], Descuentos = [] });

    public Task<MutationResponse> RegistrarUsuariosAsync(CrecimientoUsuariosRequest request, long usuarioId, CancellationToken cancellationToken)
        => Task.FromResult(new MutationResponse { Success = true, Message = "Usuarios registrados", Id = request.ProyId });

    public Task<MutationResponse> RegistrarPropiaAsync(CrecimientoPropiaRequest request, long usuarioId, CancellationToken cancellationToken)
        => Task.FromResult(new MutationResponse { Success = true, Message = "Info propia registrada", Id = request.ProyId });

    public Task<MutationResponse> RegistrarTercerosAsync(CrecimientoTercerosRequest request, long usuarioId, CancellationToken cancellationToken)
        => Task.FromResult(new MutationResponse { Success = true, Message = "Info terceros registrada", Id = request.ProyId });

    public Task<MutationResponse> RegistrarDescuentosAsync(DescuentosRequest request, long usuarioId, CancellationToken cancellationToken)
        => Task.FromResult(new MutationResponse { Success = true, Message = "Descuentos registrados", Id = request.ProyId });
}

internal sealed class StubSubcontProyRepository : ISubcontProyRepository
{
    public Task<IReadOnlyList<SubcontItem>> GetSubcontAsync(SubcontConsultaRequest request, CancellationToken cancellationToken)
    {
        if (request.ApsaId == 9999) return Task.FromResult<IReadOnlyList<SubcontItem>>([]);
        return Task.FromResult<IReadOnlyList<SubcontItem>>([
            new SubcontItem { ClasClase = 1, SucoValor = 15.5m }
        ]);
    }

    public Task<MutationResponse> UpsertSubcontAsync(SubcontUpsertRequest request, long usuarioId, CancellationToken cancellationToken)
        => Task.FromResult(new MutationResponse { Success = true, Message = "Subcont actualizado", Id = request.ProyId });

    public Task<IReadOnlyList<ClaseUsoItem>> GetClasesUsoAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ClaseUsoItem>>([new ClaseUsoItem { ClasClase = 1, ClasNombre = "Estrato 1" }]);
}

internal sealed class StubEjecucionProyeccionRepository : IEjecucionProyeccionRepository
{
    public Task<int> EjecutarProyectarAsync(long proyId, long apsaId, long usuarioId, CancellationToken cancellationToken)
    {
        if (proyId == 5000) throw new InvalidOperationException("Simulated ejecutar proyeccion failure");
        return Task.FromResult(1);
    }
}

internal sealed class StubSui853ReadmodelsRepository : ISui853ReadmodelsRepository
{
    private int failEmpresa;
    private int failDocumento;
    private int failTcfg;

    public void FailNextEmpresa() => Interlocked.Exchange(ref failEmpresa, 1);
    public void FailNextDocumento() => Interlocked.Exchange(ref failDocumento, 1);
    public void FailNextTcfg() => Interlocked.Exchange(ref failTcfg, 1);

    public Task<IReadOnlyList<object>> GetVcfgApsEmpresaAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref failEmpresa, 0) == 1)
        {
            throw new InvalidOperationException("Simulated vcfgapsempresa failure");
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["TCFG_APS_ID"] = 10,
                ["NOMAPS"] = "APS Norte",
                ["NUAP"] = "1001",
                ["EMPRESA"] = "Veolia",
                ["CODSUI"] = "COD-01",
                ["DEPARTAMENTO"] = "Antioquia",
                ["MUNICIPIO"] = "Medellin"
            }
        ]);
    }

    public Task<IReadOnlyList<object>> GetVcfgApsDocumentoAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref failDocumento, 0) == 1)
        {
            throw new InvalidOperationException("Simulated vcfgapsdocumento failure");
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["NOMAPS"] = "APS Norte",
                ["SEGMENTO"] = "Residencial",
                ["CODFORMATO"] = "F01",
                ["NOMFORMATO"] = "Formato 1"
            }
        ]);
    }

    public Task<IReadOnlyList<object>> GetTcfgApsAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref failTcfg, 0) == 1)
        {
            throw new InvalidOperationException("Simulated tcfgAps failure");
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["TCFG_APS_ID"] = 1,
                ["NOMBRE_APS"] = "APS Centro"
            },
            new Dictionary<string, object>
            {
                ["TCFG_APS_ID"] = 2,
                ["NOMBRE_APS"] = "APS Norte"
            }
        ]);
    }
}

internal sealed class StubEmpresasRepository : IEmpresasRepository
{
    private static readonly IReadOnlyList<object> EmpresasCatalog =
    [
        new Dictionary<string, object>
        {
            ["EMPR_EMPR"] = 1,
            ["EMPR_NOMBRE"] = "Aseo Norte",
            ["EMPR_ESTADO"] = 1,
            ["EMPR_PROPIA"] = 1,
            ["EMPR_NUAP"] = "NUAP-001"
        },
        new Dictionary<string, object>
        {
            ["EMPR_EMPR"] = 2,
            ["EMPR_NOMBRE"] = "Beta Limpieza",
            ["EMPR_ESTADO"] = 1,
            ["EMPR_PROPIA"] = 0,
            ["EMPR_NUAP"] = "NUAP-002"
        }
    ];

    public Task<IReadOnlyList<object>> GetAllAsync(CancellationToken cancellationToken)
        => Task.FromResult(EmpresasCatalog);

    public Task<object?> CreateAsync(string nombre, int estado, int propia, string? nuap, long sisuId, CancellationToken cancellationToken)
    {
        if (string.Equals(nombre, "__SQL_ERROR__", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Simulated crear empresa failure");
        }

        if (sisuId == 0)
        {
            throw new InvalidOperationException("Missing SISU_ID token context");
        }

        return Task.FromResult<object?>(new { rowsAffected = 1 });
    }

    public Task<IReadOnlyList<object>> ConsultarPropiasAsync(long aps, int propia, CancellationToken cancellationToken)
    {
        if (aps <= 0 || aps == 500)
        {
            throw new InvalidOperationException("Simulated consultarpropias failure");
        }

        if (aps == 9999)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        var filtered = EmpresasCatalog
            .Cast<Dictionary<string, object>>()
            .Where(item => Convert.ToInt32(item["EMPR_PROPIA"]) == propia)
            .Cast<object>()
            .ToList();

        return Task.FromResult<IReadOnlyList<object>>(filtered);
    }

    public Task<IReadOnlyList<object>> ConsultaEmprAsync(long empr, CancellationToken cancellationToken)
    {
        if (empr <= 0 || empr == 500)
        {
            throw new InvalidOperationException("Simulated consultaempr failure");
        }

        if (empr == 4040)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        var row = EmpresasCatalog
            .Cast<Dictionary<string, object>>()
            .FirstOrDefault(item => Convert.ToInt64(item["EMPR_EMPR"]) == empr);

        return Task.FromResult<IReadOnlyList<object>>(row is null ? [] : [row]);
    }

    public Task<object?> UpdateAsync(long id, string nombre, int estado, int propia, string? nuap, CancellationToken cancellationToken)
    {
        if (id <= 0 || id == 5000)
        {
            throw new InvalidOperationException("Simulated editar empresa failure");
        }

        if (id == 4040)
        {
            return Task.FromResult<object?>(new { rowsAffected = 0 });
        }

        return Task.FromResult<object?>(new { rowsAffected = 1 });
    }

    public Task<object?> EliminarAsync(long id, CancellationToken cancellationToken)
    {
        if (id <= 0 || id == 5000)
        {
            throw new InvalidOperationException("Simulated eliminar empresa failure");
        }

        return Task.FromResult<object?>(new { rowsAffected = 1 });
    }

    public Task<object?> ToggleEstadoAsync(long id, CancellationToken cancellationToken)
    {
        if (id <= 0 || id == 5000)
        {
            throw new InvalidOperationException("Simulated toggle estado empresa failure");
        }

        return Task.FromResult<object?>(new { rowsAffected = 1 });
    }
}

internal sealed class StubTarifasRepository : ITarifasRepository
{
    public Task<IReadOnlyList<object>> ConsultaTarifaAsync(long aps, int anno, int mes, CancellationToken cancellationToken)
    {
        if (aps <= 0 || anno <= 0 || mes <= 0)
        {
            throw new InvalidOperationException("Simulated consulta tarifa failure");
        }

        if (aps == 9999)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["APSA_ID"] = aps,
                ["TARI_ANNO"] = anno,
                ["TARI_MES"] = mes,
                ["TARI_VALOR"] = 123.456789m
            }
        ]);
    }

    public Task<IReadOnlyList<object>> ConsultaGeneralAsync(int anno, int mes, CancellationToken cancellationToken)
    {
        if (anno <= 0 || mes <= 0)
        {
            throw new InvalidOperationException("Simulated consulta general failure");
        }

        if (anno == 2099)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["APSA_ID"] = 1,
                ["TARI_ANNO"] = anno,
                ["TARI_MES"] = mes,
                ["TARI_VALOR"] = 111.111111m
            },
            new Dictionary<string, object>
            {
                ["APSA_ID"] = 2,
                ["TARI_ANNO"] = anno,
                ["TARI_MES"] = mes,
                ["TARI_VALOR"] = 222.222222m
            }
        ]);
    }

    public Task<IReadOnlyList<object>> TarifaPorComponenteAsync(long aps, int anno, int mes, CancellationToken cancellationToken)
    {
        if (aps <= 0 || anno <= 0 || mes <= 0)
        {
            throw new InvalidOperationException("Simulated tarifa por componente failure");
        }

        if (aps == 7777)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["APSA_ID"] = aps,
                ["TARI_ANNO"] = anno,
                ["TARI_MES"] = mes,
                ["TACO_CONCEPTO"] = "Barrido",
                ["TACO_VALOR"] = 10.987654m
            }
        ]);
    }

    public Task<IReadOnlyList<object>> TarifaPorComponenteGeneralAsync(int anno, int mes, CancellationToken cancellationToken)
    {
        if (anno <= 0 || mes <= 0)
        {
            throw new InvalidOperationException("Simulated tarifa por componente general failure");
        }

        if (anno == 2098)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["apsa_nomaps"] = "APS Norte",
                ["APSA_ID"] = 1,
                ["TARI_ANNO"] = anno,
                ["TARI_MES"] = mes,
                ["TACO_CONCEPTO"] = "Recolección",
                ["TACO_VALOR"] = 20.123456m
            }
        ]);
    }

    public Task<IReadOnlyList<object>> ResumenAsync(long aps, int anno, int mes, CancellationToken cancellationToken)
    {
        if (aps <= 0 || anno <= 0 || mes <= 0)
        {
            throw new InvalidOperationException("Simulated resumen failure");
        }

        if (aps == 9999)
        {
            return Task.FromResult<IReadOnlyList<object>>([]);
        }

        // VAUCO_RESUMEN is filtered by RETA_ANNO/RETA_MES, not TARI_*, in the legacy query.
        return Task.FromResult<IReadOnlyList<object>>([
            new Dictionary<string, object>
            {
                ["APSA_ID"] = aps,
                ["RETA_ANNO"] = anno,
                ["RETA_MES"] = mes
            }
        ]);
    }
}
