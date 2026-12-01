# Feature: superadmin-multisistema (superadmin also works in normal systems)

Supersedes `odd/tasks/seguridad.md` S6 (exclusive superadmin profile: "Menú + API: perfil exclusivo de verdad") and roles L15. A superadmin picks either "Superadministrador" or one of their assigned normal systems at login/system switch; each mode is separate. Branch `seguridad`.
Never execute DDL/DML against any Oracle database: scripts are versioned only; the user applies them in DBeaver (backend/Veolia.Api/Database/SeguridadAccesos/README.md).

## Specs

- **S1** — Request (user, verbatim, 2026-11-30): "tan enunta ahora lgo importnae un super usuario puede tambine tener acceso al os otors istemas mas el de super uusario asi que debmos acmodarlo"
- **S2** — Systems (user choice, verbatim): "Solo los que tenga asignados (Recomendado)" — a superadmin can enter only the normal systems assigned to them (AUGE_USUASISTEMA, active link and active system), exactly like any user.
- **S3** — Permissions (user choice, verbatim): "Sus menús y roles de ese sistema (Recomendado)" — inside a normal system the superadmin works only with their own menus and roles of that system, like any user; being superadmin grants nothing extra there.
- **S4** — Selection (user, verbatim): "debemos ver los 4 \"sistemas\"" and confirmed "Sí, y cada uno separado": at login and in the system switch, a superadmin sees their assigned normal systems plus a "Superadministrador" option. Choosing "Superadministrador" gives today's superadmin-only view (superadmin screens and endpoints only, landing on /panel). Choosing a normal system gives only that system's menus/roles, without the Superadministrador group, and superadmin screens/endpoints are refused there. The superadmin moves between them with the system selector. A superadmin with no assigned normal system still gets the "Superadministrador" option.
- **S5** — Who assigns (user choice, verbatim): "Admins y superadmins" — admins (within their admin rights) and superadmins can assign systems, menus and roles to a superadmin account. Other protections on superadmin accounts (password reset, deactivate, second-factor reset, superadmin flag) are unchanged.
- **S6** — The server enforces the mode from the session token, never from client input; non-superadmin users are unaffected (they never see the "Superadministrador" option and cannot select it). Second factor, access log, audit and the Conectados panel keep working for both modes.
- **S7** — Help/documentation and seguridad.md reflect the new rule (S6 of seguridad.md superseded).

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S2, S4, S6 | API login + system switch: "Superadministrador" option for superadmins (validate-credentials, getSistemasByCorreo, login, switchSistema), session token carries the mode; zero assigned systems still allowed for superadmin mode; access log/presence handle the mode; tests | worker | |
| T2 | S3, S4, S6 | API authorization by mode: superadmin mode → only [PermitirSuperAdmin] endpoints; normal mode → normal authorization with the user's menus/roles, superadmin endpoints refused; menu endpoints return the real menu in normal mode; tests (replace exclusivity tests) | worker | |
| T3 | S5 | API assignments: admins and superadmins may assign systems/menus/roles to superadmin targets (SuperAdminProteccion relaxed on those paths only); other superadmin-target protections unchanged; tests | worker | |
| T4 | S4, S5 | Frontend: selector shows "Superadministrador"; guards, sidebar, landing by mode; Usuarios/Asignaciones unlock systems/menus/roles for superadmin rows; tests | worker | |
| T5 | S7 | Help/documentation audience by mode; seguridad.md S6 superseded note; roles.md L15 note; tests | worker | |

Risk: item 2 (authorization guard and session mode), item 3 (changes the exclusive-superadmin contract in production).

## Log

- **L1** — User request (verbatim): "lavantalo el proyecot vmaos hacer revision, tan enunta ahora lgo importnae un super usuario puede tambine tener acceso al os otors istemas mas el de super uusario asi que debmos acmodarlo"
- **L2** — Decisions (ask_user_question / ask_user_choice, 2026-11-30): systems → "Solo los que tenga asignados (Recomendado)"; permissions → "Sus menús y roles de ese sistema (Recomendado)"; landing → "debemos ver los 4 \"sistemas\"", confirmed "Sí, y cada uno separado"; who assigns → "Admins y superadmins".
- **L3** — Exploration (explorer): superadmin is only AUGE_SISUSUARIO.SISU_SUPERADMIN; login lists AUGE_USUASISTEMA systems and requires an assigned system; exclusivity enforced by SuperAdminExclusivoFilter (global, per-request DB lookup, [PermitirSuperAdmin] allowlist), MenuController returns [] for superadmins, frontend SuperAdminExclusivoGuard (app.routes.ts:74), sidebar-menu.service.ts gruposVisibles, layout rutaInicio /panel; SuperAdminProteccion.ExigirPermisoSobreObjetivoAsync blocks writes on superadmin targets (Asignaciones, Menu, Roles, Usuarios, SegundoFactor). Exclusivity tests: SuperAdminExclusivoContractTests, T8VerifierProbeTests P1, SuperAdminAuthorizationContractTests, RolesContractTests, T4bVerifierProbeTests P7, AuditoriaContractTests, super-admin-exclusivo.guard.spec, sidebar-menu.service.spec, layout.component.spec.
- **L4** — Local run (parent): API on 127.0.0.1:5000 with ephemeral Auth__JwtSecret and SegundoFactor__ClaveCifrado, frontend on localhost:4200; /api/health/db OK, but validate-credentials fails with ORA-00904 "SISU_DOBLEFACTOR" because F8-T1-SISU_DOBLEFACTOR.sql has not been run on the configured database → no login possible until the user runs it.
- **L5** — T3 (writer): systems (AsignarSistemaAsync), menus (UptUserMenuAsync) and roles (CambiarAsignacionAsync) on superadmin targets use SuperAdminProteccion.BloquearObjetivoAsync (target row lock first, no caller check) → admins and superadmins allowed, audited as before; ExigirPermisoSobreObjetivoAsync kept for password reset, edit, deactivate, APS (decision: APS stays protected, S5 names only systems/menus/roles) and 2FA reset; RolesController [SuperAdminProtegidoFilter] removed (no throw site left). Tests moved to S5: RolesRepositoryTests, RolesContractTests, SuperAdminProteccionTests, AuditoriaContractTests, AuthApiSmokeFactory (3 stubs). RED 8 failed → GREEN 13; full suite 2988 passed / 5 skipped.
