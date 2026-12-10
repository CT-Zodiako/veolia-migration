using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Tiempo;
using Veolia.Api.Modules.Auth.ApiKeys;
using Veolia.Api.Modules.Auth.Asignaciones;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.LogAcceso;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.Panel;
using Veolia.Api.Modules.Auth.Presencia;
using Veolia.Api.Modules.Auth.Roles;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Modules.Auth;

/// <summary>
/// Auth module: login y selección de sistema, CRUD de usuarios y cambio/reset de
/// clave, menú por permisos, asignaciones de APS/sistemas por usuario, perfil
/// superadministrador (F6), política de contraseñas del Módulo de Seguridad (F2), logs de acceso (F4),
/// auditoría de cambios (F5), panel de superadministración (superadmin-panel T2), roles (F1, odd/tasks/roles.md T3),
/// el doble factor (F3, odd/tasks/doble-factor.md T3 núcleo, T4 pasos del login), las llaves de API de APItarifasOCI
/// (odd/tasks/apikeys.md T3) backed by the Oracle store, and the in-memory connected users of the panel
/// (odd/tasks/conectados.md T2). The module owns its controllers, repositories, contracts,
/// contract mapper and DI registration.
/// </summary>
public static class AuthModule
{
    public static IServiceCollection AddAuthModule(this IServiceCollection services)
    {
        services.AddScoped<ILoginRepository, LoginRepository>();
        services.AddScoped<IUsuariosRepository, UsuariosRepository>();
        services.AddScoped<IMenuRepository, MenuRepository>();
        services.AddScoped<IAsignacionesRepository, AsignacionesRepository>();
        services.AddScoped<IUserAdminAuthorization, UserAdminAuthorization>();
        services.AddScoped<ISuperAdminRepository, SuperAdminRepository>();
        services.AddScoped<ISuperAdminAuthorization, SuperAdminAuthorization>();
        services.AddScoped<IPoliticaClaveRepository, PoliticaClaveRepository>();
        services.AddScoped<ILogAccesoRepository, LogAccesoRepository>();
        services.AddScoped<ILogAccesoRegistrador, LogAccesoRegistrador>();
        services.AddScoped<IAuditoriaRepository, AuditoriaRepository>();
        services.AddScoped<ISuperAdminPerfilRepository, SuperAdminPerfilRepository>();
        // odd/tasks/politica-clave-parametrizable.md T2 (S5): manual unlock of accounts locked by failed passwords.
        services.AddScoped<ICuentaDesbloqueoRepository, CuentaDesbloqueoRepository>();
        services.AddScoped<IPanelRepository, PanelRepository>();
        services.AddScoped<IRolesRepository, RolesRepository>();
        services.AddScoped<IApiKeysRepository, ApiKeysRepository>();
        // F3: the encryption key is read from configuration when first needed (Program.cs checks it at startup).
        services.AddSingleton(sp => new SegundoFactorCifrado(SegundoFactorClave.Read(sp.GetRequiredService<IConfiguration>())));
        services.AddOptions<SegundoFactorOpciones>()
            .BindConfiguration(SegundoFactorOpciones.Seccion)
            .Validate(o => o.EsValida(), "SegundoFactor:IntentosMaximos, VentanaIntentosMinutos and BloqueoMinutos must be at least 1.")
            // T3b: a bad lockout configuration stops the API at startup, not at the first second-factor request.
            .ValidateOnStart();
        services.AddScoped<ISegundoFactorRepository, SegundoFactorRepository>();
        services.AddScoped<ISegundoFactorService, SegundoFactorService>();
        // T4: login attempts between the password and the session (pending token → proof), one per process.
        services.AddSingleton<SegundoFactorSesiones>();
        // odd/tasks/politica-clave-parametrizable.md T3 (S6): forced password changes at login, one per process (same rule).
        services.AddSingleton<CambioClaveSesiones>();
        // odd/tasks/conectados.md T2 (S5): connected users, kept in memory, one per process — like the login attempts
        // above this requires a single API instance (or sticky sessions plus a shared store); see PresenciaUsuarios.
        services.AddSingleton(sp => new PresenciaUsuarios(sp.GetRequiredService<TimeProvider>()));
        services.AddScoped<IPresenciaRepository, PresenciaRepository>();
        // The API's local wall clock (panel "today", second-factor dates) in the business time zone ZonaHoraria:Id
        // (default America/Bogota, same zone as the database timestamps), never the server's OS zone
        // (odd/tasks/zona-horaria-api.md T1). UTC time comes from the system clock unchanged.
        services.TryAddSingleton<TimeProvider>(sp => ZonaHorariaNegocioTimeProvider.Crear(sp.GetRequiredService<IConfiguration>(), TimeProvider.System));
        services.AddScoped<AuthContractMapper>();
        return services;
    }
}
