using Veolia.Api.Infrastructure.Auth;

namespace Veolia.Api.Modules.Auth.Login;

/// <summary>
/// odd/tasks/superadmin-multisistema.md T1 (S4): the "Superadministrador" entry a superadmin gets next to their assigned
/// systems (validate-credentials, getSistemasByCorreo) and the <c>sistema</c> of a login or switchSistema into that
/// mode. Its SIST_ID is the reserved <see cref="AuthJwt.IdSistemaSuperAdmin"/>, never a real AUGE_SISTEMA id;
/// <c>esModoSuperAdmin</c> marks it (normal systems do not carry the key).
/// </summary>
public static class SistemaSuperAdmin
{
    public const string Nombre = "Superadministrador";

    public static Dictionary<string, object> Opcion() => new()
    {
        ["SIST_ID"] = AuthJwt.IdSistemaSuperAdmin,
        ["SIST_NOMBRE"] = Nombre,
        ["esModoSuperAdmin"] = true
    };
}
