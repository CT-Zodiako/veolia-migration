namespace Veolia.Api.Infrastructure.Auth;

/// <summary>
/// odd/tasks/seguridad.md T8; odd/tasks/superadmin-multisistema.md T2 (S4): marks a controller or action reachable by a
/// session in the superadmin mode. Every endpoint WITHOUT this attribute answers 403 to that mode
/// (<see cref="SuperAdminExclusivoFilter"/>); new endpoints are denied by default. It grants nothing by itself:
/// the endpoint keeps its own checks (superadmin guard, token, self-only), and normal-mode sessions (superadmins
/// included) are not affected by it.
/// The allowlist (pinned by SuperAdminExclusivoContractTests): session routes (validate-credentials, login,
/// switchSistema, allSistemas, getSistemasByCorreo, logout, the presence heartbeat presencia of
/// odd/tasks/conectados.md T2, and the F3 second-factor login steps
/// segundoFactor/estado, enrolamiento/iniciar, enrolamiento/confirmar, verificar and recuperacion, and the forced password change
/// cambioClaveObligatorio of odd/tasks/politica-clave-parametrizable.md T3), own password change (setChangePass), policy read
/// (politicaClave), the layout's menu calls (getUserMenu, getGeneralMenuTree, both empty in the superadmin mode) and the
/// superadmin section (logsAcceso, auditoria, panel — including panel/conectados of conectados T2 —, superadmin — including the T8b account actions on other
/// superadmins: superadmin/restablecerClave, superadmin/desactivar and superadmin/reactivar — and, since T9, the
/// Módulo de Seguridad policy admin endpoints seguridad/politicaClave GET and PUT, and the APItarifasOCI API keys of
/// odd/tasks/apikeys.md T3: apikeys GET, apikeys POST and apikeys/{id}/revocar POST).
/// The check only applies to requests whose token the middleware verified (/api/v1, T8c).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true, AllowMultiple = false)]
public sealed class PermitirSuperAdminAttribute : Attribute
{
    /// <summary>
    /// superadmin-multisistema T2: also reachable with a superadmin-mode token whose account is no longer an active
    /// superadmin, so the user can leave the mode: logout, switchSistema (a normal system still needs the assignment;
    /// the mode re-checks the flag), getSistemasByCorreo (no "Superadministrador" entry then) and the layout's menu
    /// calls getUserMenu/getGeneralMenuTree (always empty in the mode). None of them exposes the superadmin section;
    /// every other allowlisted route re-checks the profile on each request.
    /// </summary>
    public bool SinPerfilVigente { get; init; }
}
