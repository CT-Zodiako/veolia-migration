namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// odd/tasks/seguridad.md T8, S6: marks a controller or action a superadministrator may call. The superadmin
/// profile is exclusive, so every endpoint WITHOUT this attribute answers 403 to a superadmin
/// (<see cref="SuperAdminExclusivoFilter"/>); new endpoints are denied by default. It grants nothing by itself:
/// the endpoint keeps its own checks (superadmin guard, token, self-only), and callers that are not superadmin
/// are not affected by it.
/// The allowlist (pinned by SuperAdminExclusivoContractTests): session routes (validate-credentials, login,
/// switchSistema, allSistemas, getSistemasByCorreo, logout, the presence heartbeat presencia of
/// odd/tasks/conectados.md T2, and the F3 second-factor login steps
/// segundoFactor/estado, enrolamiento/iniciar, enrolamiento/confirmar, verificar and recuperacion), own password change (setChangePass), policy read
/// (politicaClave), the layout's menu calls (getUserMenu, getGeneralMenuTree, both empty for a superadmin) and the
/// superadmin section (logsAcceso, auditoria, panel — including panel/conectados of conectados T2 —, superadmin — including the T8b account actions on other
/// superadmins: superadmin/restablecerClave, superadmin/desactivar and superadmin/reactivar — and, since T9, the
/// Módulo de Seguridad policy admin endpoints seguridad/politicaClave GET and PUT, and the APItarifasOCI API keys of
/// odd/tasks/apikeys.md T3: apikeys GET, apikeys POST and apikeys/{id}/revocar POST).
/// The check only applies to requests whose token the middleware verified (/api/v1, T8c).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true, AllowMultiple = false)]
public sealed class PermitirSuperAdminAttribute : Attribute
{
}
